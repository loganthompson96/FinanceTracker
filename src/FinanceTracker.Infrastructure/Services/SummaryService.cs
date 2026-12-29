using FinanceTracker.Core;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Loans;
using FinanceTracker.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Infrastructure.Services;

public sealed record CategoryTotal(string Category, decimal Assets, decimal Liabilities);

public sealed record NetWorthSummary(decimal Assets, decimal Liabilities, decimal NetWorth, IReadOnlyList<CategoryTotal> Breakdown);

public sealed record LoanStatus(Loan Loan, decimal EstimatedBalance, AmortizationResult Schedule);

public sealed class SummaryService(FinanceDbContext db, TimeProvider time)
{
    public DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public LoanStatus GetLoanStatus(Loan loan, decimal? extraOverride = null)
    {
        var extra = extraOverride ?? loan.ExtraMonthlyPayment;
        var estimated = AmortizationCalculator.ProjectBalance(
            loan.CurrentBalance, loan.Apr, loan.MonthlyPayment, loan.DueDay, loan.BalanceAsOf, Today, loan.ExtraMonthlyPayment);
        var schedule = AmortizationCalculator.Build(estimated, loan.Apr, loan.MonthlyPayment, loan.DueDay, Today, extra);
        return new LoanStatus(loan, estimated, schedule);
    }

    public async Task<NetWorthSummary> GetNetWorthAsync(CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Include(a => a.Holdings).Where(a => !a.IsHidden).ToListAsync(ct);
        var loans = await db.Loans.AsNoTracking().ToListAsync(ct);
        var manual = await db.ManualAssets.AsNoTracking().ToListAsync(ct);

        var buckets = new Dictionary<string, (decimal Assets, decimal Liabilities)>();
        void Add(string bucket, decimal amount)
        {
            buckets.TryGetValue(bucket, out var b);
            buckets[bucket] = amount >= 0 ? (b.Assets + amount, b.Liabilities) : (b.Assets, b.Liabilities - amount);
        }

        foreach (var a in accounts)
        {
            var fbtc = BitcoinHoldings.FbtcValue(a);
            Add(BucketFor(a.Type), a.Balance - fbtc);
            if (fbtc > 0m) Add("Crypto", fbtc);
        }

        foreach (var l in loans)
        {
            Add(l.Kind == LoanKind.Auto ? "Auto loans" : l.Kind == LoanKind.Student ? "Student loans" : "Other loans", -GetLoanStatus(l).EstimatedBalance);
        }

        foreach (var m in manual)
        {
            Add(m.Category == "Equity" ? "Company stock" : m.Category, m.Value);
        }

        var breakdown = buckets.Select(kv => new CategoryTotal(kv.Key, kv.Value.Assets, kv.Value.Liabilities))
            .OrderByDescending(c => c.Assets).ThenByDescending(c => c.Liabilities).ToList();
        var assets = breakdown.Sum(b => b.Assets);
        var liabilities = breakdown.Sum(b => b.Liabilities);
        return new NetWorthSummary(assets, liabilities, assets - liabilities, breakdown);
    }

    /// <summary>
    /// Estimated daily net worth before <paramref name="before"/>, back to the earliest bank or card transaction
    /// (at most <paramref name="maxDays"/> days). See <see cref="NetWorthEstimator"/> for how.
    /// </summary>
    public async Task<List<NetWorthPoint>> EstimateHistoryAsync(DateOnly before, int maxDays, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking().Where(a => !a.IsHidden)
            .Select(a => new EstimateAccount(a.Id, a.Type, a.Balance, a.IncludePending)).ToListAsync(ct);
        var bankAndCard = accounts.Where(a => a.Type is AccountType.Checking or AccountType.Savings or AccountType.CreditCard).Select(a => a.Id).ToList();
        var earliest = before.AddDays(-maxDays);
        var transactions = await db.Transactions.AsNoTracking()
            .Where(t => bankAndCard.Contains(t.AccountId) && t.Date >= earliest)
            .Select(t => new EstimateTransaction(t.AccountId, t.Date, t.Amount, t.Pending, t.Category)).ToListAsync(ct);
        if (transactions.Count == 0) return [];

        var from = transactions.Min(t => t.Date);
        var to = before.AddDays(-1);
        if (from > to) return [];

        var loans = (await db.Loans.AsNoTracking().ToListAsync(ct))
            .Select(l => new EstimateLoan(l.CurrentBalance, l.BalanceAsOf, l.Apr, l.MonthlyPayment + l.ExtraMonthlyPayment, l.DueDay)).ToList();
        var assets = (await db.ManualAssets.AsNoTracking().Include(m => m.History).ToListAsync(ct))
            .Select(m => new EstimateAsset(m.Value, m.AsOf, m.History.Select(h => (h.AsOf, h.Value)).ToList())).ToList();
        return NetWorthEstimator.Estimate(accounts, transactions, loans, assets, from, to);
    }

    public async Task RecordSnapshotAsync(CancellationToken ct)
    {
        var summary = await GetNetWorthAsync(ct);
        var today = Today;
        var snapshot = await db.NetWorthSnapshots.SingleOrDefaultAsync(s => s.Date == today, ct);
        if (snapshot is null)
        {
            snapshot = new NetWorthSnapshot { Date = today };
            db.NetWorthSnapshots.Add(snapshot);
        }

        snapshot.Assets = summary.Assets;
        snapshot.Liabilities = summary.Liabilities;
        snapshot.NetWorth = summary.NetWorth;
        await db.SaveChangesAsync(ct);
    }

    public static string BucketFor(AccountType type) => type switch
    {
        AccountType.Checking or AccountType.Savings => "Cash",
        AccountType.CreditCard => "Credit cards",
        AccountType.Brokerage => "Brokerage",
        AccountType.Retirement => "Retirement",
        AccountType.CryptoExchange or AccountType.CryptoWallet => "Crypto",
        AccountType.Loan => "Other loans",
        AccountType.Equity => "Company stock",
        _ => "Other",
    };
}
