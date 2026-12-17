using System.Security.Cryptography;
using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Security;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Infrastructure.Demo;

public sealed class DemoOptions
{
    public const string SectionName = "Demo";

    /// <summary>
    /// Public demo: on start the database is wiped and filled with fictional data, the app unlocks itself, and
    /// every change is refused. Only for a database of its own; it refuses to touch one that holds a real vault.
    /// </summary>
    public bool Enabled { get; set; }
}

/// <summary>A fictional household's finances, dated relative to today so the demo never looks stale.</summary>
public static class DemoData
{
    private const string MarkerKey = "demo.seededAt";

    /// <summary>Wipes the demo database, seeds it, and returns a random master key to unlock it with.</summary>
    public static async Task<byte[]> ResetAsync(FinanceDbContext db, TimeProvider time, CancellationToken ct)
    {
        var isDemo = await db.Settings.AnyAsync(s => s.Key == MarkerKey, ct);
        if (!isDemo && (await db.Vault.AnyAsync(ct) || await db.Accounts.AnyAsync(ct)))
        {
            throw new InvalidOperationException(
                "Demo mode is on, but this database holds real data. Point the demo at a database of its own.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.TransferReviews.ExecuteDeleteAsync(ct);
        await db.Transactions.ExecuteDeleteAsync(ct);
        await db.Holdings.ExecuteDeleteAsync(ct);
        await db.BalanceSnapshots.ExecuteDeleteAsync(ct);
        await db.Accounts.ExecuteDeleteAsync(ct);
        await db.NetWorthSnapshots.ExecuteDeleteAsync(ct);
        await db.Loans.ExecuteDeleteAsync(ct);
        await db.ManualAssetValues.ExecuteDeleteAsync(ct);
        await db.ManualAssets.ExecuteDeleteAsync(ct);
        await db.Credentials.ExecuteDeleteAsync(ct);
        await db.WalletAddresses.ExecuteDeleteAsync(ct);
        await db.CategoryRules.ExecuteDeleteAsync(ct);
        await db.BudgetItems.ExecuteDeleteAsync(ct);
        await db.Settings.ExecuteDeleteAsync(ct);
        await db.Vault.ExecuteDeleteAsync(ct);

        // Nobody knows this key: the demo unlocks itself with it and seals nothing.
        var key = GC.AllocateArray<byte>(KeyDerivation.KeyLength, pinned: true);
        RandomNumberGenerator.Fill(key);
        var parameters = VaultFile.CreateNew();
        var vault = new VaultRecord { Salt = parameters.Salt, Check = VaultService.SealCheck(key) };
        vault.SetParameters(parameters);
        db.Vault.Add(vault);
        // Connections that look recently synced. Their secrets are placeholders, and the demo never syncs.
        var secretsKey = KeyDerivation.DeriveSubkey(key, VaultKeyHolder.SecretsPurpose);
        foreach (var (kind, label) in new[] { (CredentialKind.SimpleFinAccessUrl, "Demo connection"), (CredentialKind.CoinbaseApiKey, "Key …demo0001") })
        {
            db.Credentials.Add(new Credential
            {
                Kind = kind, Label = label, Ciphertext = SecretProtector.Seal(secretsKey, "demo", kind.ToString()),
                LastSyncAt = time.GetUtcNow().AddMinutes(-42),
            });
        }

        CryptographicOperations.ZeroMemory(secretsKey);
        db.Settings.Add(new AppSetting { Key = MarkerKey, Value = time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture) });

        var today = DateOnly.FromDateTime(time.GetLocalNow().DateTime);
        Seed(db, today, time.GetUtcNow());
        await db.SaveChangesAsync(ct);

        var summary = new SummaryService(db, time);
        AddNetWorthHistory(db, today, await summary.GetNetWorthAsync(ct));
        await db.SaveChangesAsync(ct);
        await summary.RecordSnapshotAsync(ct);
        await tx.CommitAsync(ct);
        return key;
    }

    private static void Seed(FinanceDbContext db, DateOnly today, DateTimeOffset now)
    {
        var random = new Random(20261216);
        decimal Between(decimal min, decimal max) => Math.Round(min + (max - min) * (decimal)random.NextDouble(), 2);

        Account Bank(string name, string institution, AccountType type, decimal balance, string mask) => new()
        {
            Name = name, Institution = institution, Type = type, Source = AccountSource.SimpleFin, ExternalId = "demo-" + mask,
            Mask = mask, PostedBalance = balance, Balance = balance, BalanceAsOf = now,
        };

        var checking = Bank("Everyday Checking", "Northwind Bank", AccountType.Checking, 4_820.55m, "4417");
        var savings = Bank("High-Yield Savings", "Northwind Bank", AccountType.Savings, 18_400.00m, "9021");
        var visa = Bank("Rewards Visa", "Northwind Bank", AccountType.CreditCard, -1_240.18m, "3308");
        visa.Apr = 24.99m;
        visa.PlannedPayment = 600m;
        var cashBack = Bank("Cash Back Mastercard", "Harbor Credit Union", AccountType.CreditCard, -3_850.00m, "7715");
        cashBack.Apr = 27.24m;
        cashBack.PlannedPayment = 400m;
        cashBack.PromoBalance = 3_000m;
        cashBack.PromoApr = 0m;
        cashBack.PromoEndsOn = today.AddMonths(7);

        var brokerage = Bank("Individual", "Summit Brokerage", AccountType.Brokerage, 0m, "6620");
        AddHoldings(brokerage, now,
            ("VOO", "Vanguard S&P 500 ETF", 18m, 545.20m, 7_900m), ("VTI", "Vanguard Total Stock Market ETF", 25m, 290.10m, 6_100m),
            ("AAPL", "Apple Inc.", 15m, 232.40m, 2_600m), ("MSFT", "Microsoft Corp.", 8m, 445.75m, 3_000m), ("NVDA", "NVIDIA Corp.", 20m, 138.30m, 1_200m));
        var roth = Bank("Roth IRA", "Summit Brokerage", AccountType.Retirement, 0m, "6688");
        AddHoldings(roth, now,
            ("VTI", "Vanguard Total Stock Market ETF", 40m, 290.10m, 9_800m), ("VXUS", "Vanguard Total International Stock ETF", 60m, 63.05m, 3_500m),
            ("BND", "Vanguard Total Bond Market ETF", 30m, 73.10m, 2_250m));

        var coinbase = new Account
        {
            Name = "Coinbase", Institution = "Coinbase", Type = AccountType.CryptoExchange, Source = AccountSource.Coinbase, ExternalId = "coinbase", BalanceAsOf = now,
        };
        AddHoldings(coinbase, now, ("BTC", "Bitcoin", 0.085m, 97_000m, 5_100m), ("ETH", "Ethereum", 1.2m, 3_400m, 2_900m), ("SOL", "Solana", 12m, 190m, 1_500m));

        var wallet = new Account
        {
            Name = "Ethereum 0x742d…f44e", Institution = "Self-custody", Type = AccountType.CryptoWallet, Source = AccountSource.OnChain,
            ExternalId = "Ethereum:0x742d35cc6634c0532925a3b844bc454e4438f44e", BalanceAsOf = now,
        };
        AddHoldings(wallet, now, ("ETH", "Ether", 0.75m, 3_400m, null), ("USDC", "USD Coin", 500m, 1m, null));
        wallet.Holdings.Add(new Holding
        {
            Symbol = "WSTETH", Name = "Lido wrapped staked ETH", Quantity = 0.4m, UnderlyingSymbol = "ETH", UnderlyingQuantity = 0.484m,
            Price = 4_114m, Value = 1_645.60m, AsOf = now,
        });
        wallet.PostedBalance = wallet.Balance = wallet.Holdings.Sum(h => h.Value ?? 0m);

        db.Accounts.AddRange(checking, savings, visa, cashBack, brokerage, roth, coinbase, wallet);

        // Investment balance history for the account pages: a gentle climb with some wobble.
        foreach (var account in new[] { brokerage, roth, coinbase })
        {
            for (var week = 26; week >= 1; week--)
            {
                var drift = 1m - week * 0.006m + (decimal)Math.Sin(week * 1.3) * 0.025m;
                db.BalanceSnapshots.Add(new BalanceSnapshot { AccountId = account.Id, Date = today.AddDays(-7 * week), Balance = Math.Round(account.Balance * drift, 2) });
            }
        }

        var transactions = new List<Transaction>();
        void Add(Account account, DateOnly date, decimal amount, string description, string? category, string? payee = null)
        {
            if (date > today) return;
            transactions.Add(new Transaction
            {
                AccountId = account.Id, ExternalId = $"demo-{transactions.Count}", Date = date, Amount = amount, Description = description,
                Payee = payee, Category = category, Pending = date >= today.AddDays(-1) && amount < 0,
                ImportedAt = now.AddMinutes(-transactions.Count),
            });
        }

        DateOnly Day(DateOnly month, int day) => new(month.Year, month.Month, Math.Min(day, DateTime.DaysInMonth(month.Year, month.Month)));

        var start = today.AddMonths(-6);
        // Paid every other Friday.
        var payday = today.AddDays(-(((int)today.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7));
        for (var d = payday; d >= start; d = d.AddDays(-14))
        {
            Add(checking, d, 2_400m, "ACME CORP PAYROLL", "Income", "Acme Corp");
        }

        string[] rentRefs = ["Q7RT", "M2XC", "Z9KD", "B4LW", "H6PN", "T3VY", "J8FE"];
        for (var i = 0; i <= 6; i++)
        {
            var month = new DateOnly(start.Year, start.Month, 1).AddMonths(i);
            Add(checking, Day(month, 1), -1_850m, $"RENTPAY PROPERTY MGMT REF {rentRefs[i]}", "Housing");
            Add(checking, Day(month, 2), -500m, "TRANSFER TO SAVINGS", "Transfer");
            Add(savings, Day(month, 2), 500m, "TRANSFER FROM CHECKING", "Transfer");
            Add(savings, Day(month, 28), Between(58m, 64m), "INTEREST PAYMENT", "Income");
            Add(checking, Day(month, 5), -260m, "EXAMPLE LOAN SERVICING", "Loan Payment");
            Add(checking, Day(month, 8), -Between(32m, 84m), "NORTHWIND GAS CO", "Utilities");
            Add(checking, Day(month, 12), -60m, "NETCOM INTERNET", "Utilities");
            Add(checking, Day(month, 16), -300m, "SUMMIT BROKERAGE ACH", "Investing");
            Add(checking, Day(month, 17), -425m, "NORTHWIND AUTO FINANCE", "Loan Payment");
            Add(checking, Day(month, 17), -45m, "CLEARWAVE WIRELESS", "Utilities");
            Add(checking, Day(month, 20), -Between(68m, 118m), "CITY POWER & LIGHT", "Utilities");
            Add(checking, Day(month, 22), -128.45m, "ACME INSURANCE", "Insurance");

            var visaPayment = Between(450m, 900m);
            Add(checking, Day(month, 25), -visaPayment, "PAYMENT TO REWARDS VISA", "Credit Card Payment");
            Add(visa, Day(month, 25), visaPayment, "PAYMENT THANK YOU", "Credit Card Payment");
            Add(checking, Day(month, 26), -400m, "HARBOR CU CARD PAYMENT", "Credit Card Payment");
            Add(cashBack, Day(month, 26), 400m, "PAYMENT RECEIVED", "Credit Card Payment");

            Add(visa, Day(month, 3), -11.99m, "SPOTIFY USA", "Subscriptions", "Spotify");
            Add(visa, Day(month, 10), -2.99m, "APPLE.COM/BILL", "Subscriptions", "Apple");
            Add(visa, Day(month, 22), -15.49m, "NETFLIX.COM", "Subscriptions", "Netflix");
            Add(visa, Day(month, 26), -14.99m, "AMAZON PRIME MEMBERSHIP", "Subscriptions", "Amazon Prime");
            Add(visa, Day(month, 1), -30m, "IRONWORKS GYM", "Health");
        }

        (string Name, string Category, decimal Min, decimal Max, double PerWeek)[] everyday =
        [
            ("CORNER MARKET #212", "Groceries", 38m, 152m, 1.5), ("FRESHWAY GROCERY", "Groceries", 25m, 95m, 0.7),
            ("BLUE DOOR CAFE", "Dining", 9m, 24m, 1.2), ("TACO CORNER", "Dining", 12m, 31m, 0.8), ("LUCKY NOODLE", "Dining", 18m, 46m, 0.6),
            ("SUNRISE DINER", "Dining", 22m, 58m, 0.4), ("QUIKFUEL 0331", "Gas", 34m, 58m, 1.0), ("AMAZON.COM*MK3", "Shopping", 14m, 89m, 0.7),
            ("TARGET 00123", "Shopping", 21m, 115m, 0.4), ("CVS PHARMACY", "Health", 8m, 42m, 0.25), ("CINEMA 8", "Entertainment", 24m, 38m, 0.2),
            ("RIDESHARE TRIP", "Transportation", 11m, 29m, 0.3),
        ];
        for (var d = start; d <= today; d = d.AddDays(1))
        {
            foreach (var (name, category, min, max, perWeek) in everyday)
            {
                if (random.NextDouble() < perWeek / 7)
                {
                    var card = category is "Shopping" && random.NextDouble() < 0.5 ? cashBack : visa;
                    // A few charges are left for the categorizer to sort out.
                    Add(card, d, -Between(min, max), name, random.NextDouble() < 0.04 ? null : category);
                }
            }
        }

        Add(cashBack, today.AddDays(-74), -418.60m, "SKYWAY AIRLINES", "Travel");
        Add(cashBack, today.AddDays(-73), -312.40m, "HARBORVIEW HOTEL", "Travel");
        Add(checking, today.AddDays(-40), 250m, "ZELLE FROM SAM", "Gifts");
        db.Transactions.AddRange(transactions);

        db.Loans.AddRange(
            new Loan
            {
                Name = "Car loan", Lender = "Northwind Auto Finance", Kind = LoanKind.Auto, CurrentBalance = 14_200m, BalanceAsOf = today.AddDays(-20),
                OriginalAmount = 24_000m, Apr = 6.49m, MonthlyPayment = 425m, DueDay = 17,
            },
            new Loan
            {
                Name = "Student loan", Lender = "Example Loan Servicing", Kind = LoanKind.Student, CurrentBalance = 22_800m, BalanceAsOf = today.AddDays(-30),
                OriginalAmount = 32_000m, Apr = 4.99m, MonthlyPayment = 260m, DueDay = 5,
            });

        var rsus = new ManualAsset { Name = "Acme Corp RSUs (vested)", Value = 12_500m, AsOf = today.AddDays(-15) };
        decimal[] rsuValues = [8_200m, 9_100m, 9_800m, 10_900m, 11_600m, 12_500m];
        for (var i = 0; i < rsuValues.Length; i++)
        {
            rsus.History.Add(new ManualAssetValue { Value = rsuValues[i], AsOf = today.AddDays(-15).AddMonths(i - rsuValues.Length + 1), Note = i == rsuValues.Length - 1 ? "Quarterly vest" : null });
        }

        db.ManualAssets.Add(rsus);

        db.CategoryRules.AddRange(
            new CategoryRule { Pattern = "ACME CORP PAYROLL", Category = "Income" },
            new CategoryRule { Pattern = "CORNER MARKET", Category = "Groceries" },
            new CategoryRule { Pattern = "QUIKFUEL", Category = "Gas" },
            new CategoryRule { Pattern = "NETFLIX", Category = "Subscriptions" });

        var order = 0;
        BudgetItem Line(string name, BudgetKind kind, decimal amount, string? category, string? match = null, string? group = null,
            BudgetDueRule due = BudgetDueRule.None, int? dueDay = null) =>
            new() { Name = name, Kind = kind, Amount = amount, Category = category, Match = match, Group = group, DueRule = due, DueDay = dueDay, SortOrder = order++ };

        db.BudgetItems.AddRange(
            Line("Salary", BudgetKind.Income, 5_200m, "Income", "ACME CORP PAYROLL"),
            Line("Rent", BudgetKind.Expense, 1_850m, "Housing", due: BudgetDueRule.DayOfMonth, dueDay: 1),
            Line("Car payment", BudgetKind.Expense, 425m, "Loan Payment", "NORTHWIND AUTO", due: BudgetDueRule.DayOfMonth, dueDay: 17),
            Line("Student loan", BudgetKind.Expense, 260m, "Loan Payment", "EXAMPLE LOAN", due: BudgetDueRule.DayOfMonth, dueDay: 5),
            Line("Power", BudgetKind.Expense, 100m, "Utilities", "CITY POWER", "Utilities", BudgetDueRule.DayOfMonth, 20),
            Line("Gas & heat", BudgetKind.Expense, 60m, "Utilities", "NORTHWIND GAS", "Utilities", BudgetDueRule.DayOfMonth, 8),
            Line("Internet", BudgetKind.Expense, 60m, "Utilities", "NETCOM", "Utilities", BudgetDueRule.DayOfMonth, 12),
            Line("Phone", BudgetKind.Expense, 45m, "Utilities", "CLEARWAVE", "Utilities", BudgetDueRule.DayOfMonth, 17),
            Line("Insurance", BudgetKind.Expense, 130m, "Insurance", due: BudgetDueRule.DayOfMonth, dueDay: 22),
            Line("Groceries", BudgetKind.Expense, 550m, "Groceries"),
            Line("Eating out", BudgetKind.Expense, 250m, "Dining"),
            Line("Fuel", BudgetKind.Expense, 180m, "Gas"),
            Line("Subscriptions", BudgetKind.Expense, 50m, "Subscriptions"),
            Line("Savings", BudgetKind.Expense, 500m, "Transfer", "TRANSFER TO SAVINGS", due: BudgetDueRule.DayOfMonth, dueDay: 2),
            Line("Investing", BudgetKind.Expense, 300m, "Investing", due: BudgetDueRule.DayOfMonth, dueDay: 16));
    }

    private static void AddHoldings(Account account, DateTimeOffset now, params (string Symbol, string Name, decimal Quantity, decimal Price, decimal? CostBasis)[] holdings)
    {
        foreach (var (symbol, name, quantity, price, cost) in holdings)
        {
            account.Holdings.Add(new Holding { Symbol = symbol, Name = name, Quantity = quantity, Price = price, Value = Math.Round(quantity * price, 2), CostBasis = cost, AsOf = now });
        }

        account.PostedBalance = account.Balance = account.Holdings.Sum(h => h.Value ?? 0m);
    }

    /// <summary>A year of daily net worth leading up to today's figure: steady saving, markets wobbling, debts shrinking.</summary>
    private static void AddNetWorthHistory(FinanceDbContext db, DateOnly today, NetWorthSummary current)
    {
        for (var daysAgo = 365; daysAgo >= 1; daysAgo--)
        {
            var t = daysAgo / 365.0;
            var liabilities = Math.Round(current.Liabilities + (decimal)(t * 6_200), 2);
            var assets = Math.Round(current.Assets * (decimal)(1 - t * 0.16 + Math.Sin(daysAgo / 23.0) * 0.018 * t + Math.Sin(daysAgo / 6.0) * 0.004), 2);
            db.NetWorthSnapshots.Add(new NetWorthSnapshot
            {
                Date = today.AddDays(-daysAgo), Assets = assets, Liabilities = liabilities, NetWorth = assets - liabilities,
            });
        }
    }
}
