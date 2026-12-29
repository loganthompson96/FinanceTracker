using FinanceTracker.Core;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Providers;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Providers;
using FinanceTracker.Infrastructure.Providers.Chains;
using FinanceTracker.Infrastructure.Providers.Coinbase;
using FinanceTracker.Infrastructure.Providers.Pricing;
using FinanceTracker.Infrastructure.Providers.SimpleFin;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FinanceTracker.Infrastructure.Sync;

public sealed record SyncOutcome(string Source, bool Success, int Accounts, int NewTransactions, IReadOnlyList<string> Messages);

public sealed class SyncService(
    FinanceDbContext db,
    CredentialStore credentials,
    SimpleFinClient simpleFin,
    CoinbaseClient coinbase,
    IEnumerable<IChainProvider> chainProviders,
    IPriceService prices,
    Providers.Staking.StakingRateService staking,
    SummaryService summary,
    TimeProvider time,
    ILogger<SyncService> logger)
{
    /// <summary>SimpleFIN allows roughly 24 requests/day; never call it more often than this.</summary>
    public static readonly TimeSpan SimpleFinMinInterval = TimeSpan.FromMinutes(15);

    public async Task<IReadOnlyList<SyncOutcome>> SyncAllAsync(CancellationToken ct)
    {
        var results = new List<SyncOutcome>
        {
            await SyncSimpleFinAsync(force: false, ct),
            await SyncCoinbaseAsync(ct),
            await SyncWalletsAsync(ct),
        };
        await summary.RecordSnapshotAsync(ct);
        return results.Where(r => r.Accounts > 0 || r.Messages.Count > 0 || r.Success).ToList();
    }

    public async Task<SyncOutcome> SyncSimpleFinAsync(bool force, CancellationToken ct)
    {
        const string source = "SimpleFIN";
        if (await credentials.GetAsync(CredentialKind.SimpleFinAccessUrl, ct) is not { } found)
        {
            return new SyncOutcome(source, false, 0, 0, ["Not connected."]);
        }

        var (credential, accessUrl) = found;

        var now = time.GetUtcNow();
        if (!force && credential.LastSyncAt is { } last && now - last < SimpleFinMinInterval)
        {
            return new SyncOutcome(source, true, 0, 0, [$"Skipped: last synced {(int)(now - last).TotalMinutes} min ago (SimpleFIN rate limit)."]);
        }

        // First sync pulls 90 days; later syncs re-pull two weeks to catch pending -> posted changes.
        var start = credential.LastSyncAt is { } prev ? prev.AddDays(-14) : now.AddDays(-90);
        return await RunAsync(source, credential, async () => await WithRobinhoodBitcoinAsync(await simpleFin.FetchAsync(accessUrl, start, ct), ct), ct);
    }

    private async Task<ProviderResult> WithRobinhoodBitcoinAsync(ProviderResult result, CancellationToken ct)
    {
        if (!result.Accounts.Any(a => RobinhoodCrypto.Matches(a.Name, a.Institution)))
        {
            return result;
        }

        decimal? btcPrice;
        try
        {
            btcPrice = (await prices.GetUsdPricesAsync(ct)).TryGetValue(BitcoinHoldings.Symbol, out var p) ? p : null;
        }
        catch (Exception ex) when (ProviderErrors.IsRecoverable(ex))
        {
            // Without a live price, use the one from the last sync so the bitcoin doesn't drop out of the total.
            logger.LogWarning("Price lookup failed: {Error}", ex.GetType().Name);
            btcPrice = await db.Holdings.AsNoTracking().Where(h => h.Symbol == BitcoinHoldings.Symbol && h.Price != null
                    && (h.Account!.Type == AccountType.CryptoExchange || h.Account.Type == AccountType.CryptoWallet))
                .OrderByDescending(h => h.AsOf).Select(h => h.Price).FirstOrDefaultAsync(ct);
        }

        return result with { Accounts = result.Accounts.Select(a => RobinhoodCrypto.WithBitcoin(a, btcPrice)).ToList() };
    }

    public async Task<SyncOutcome> SyncCoinbaseAsync(CancellationToken ct)
    {
        const string source = "Coinbase";
        if (await credentials.GetAsync(CredentialKind.CoinbaseApiKey, ct) is not { } found)
        {
            return new SyncOutcome(source, false, 0, 0, ["Not connected."]);
        }

        var (credential, keyJson) = found;

        return await RunAsync(source, credential, () => coinbase.FetchAsync(CoinbaseApiKey.Parse(keyJson), ct), ct);
    }

    /// <summary>All self-custody addresses are one wallet, shown as a single account.</summary>
    public const string CombinedWalletId = "coinbase-wallet";

    public async Task<SyncOutcome> SyncWalletsAsync(CancellationToken ct)
    {
        const string source = "Wallets";
        var wallets = await db.WalletAddresses.ToListAsync(ct);
        if (wallets.Count == 0)
        {
            // No addresses left: remove the wallet account entirely.
            await db.Accounts.Where(a => a.Source == AccountSource.OnChain).ExecuteDeleteAsync(ct);
            return new SyncOutcome(source, false, 0, 0, []);
        }

        await MergeLegacyWalletAccountsAsync(ct);

        IReadOnlyDictionary<string, decimal> usd;
        try
        {
            usd = await prices.GetUsdPricesAsync(ct);
        }
        catch (Exception ex) when (ProviderErrors.IsRecoverable(ex))
        {
            // Without prices every value would read $0; keep the last known balance instead.
            logger.LogWarning("Price lookup failed: {Error}", ex.GetType().Name);
            return new SyncOutcome(source, false, 0, 0, ["Couldn't get crypto prices right now; balances were left unchanged."]);
        }

        var etherscanKey = (await credentials.GetAsync(CredentialKind.EtherscanApiKey, ct))?.Secret;
        var stakingRates = await staking.GetAsync(usd, ct);
        var messages = new List<string>();
        var fetched = new List<(WalletAddress Wallet, ProviderAccount Account)>();
        var failed = false;

        foreach (var wallet in wallets)
        {
            var provider = chainProviders.First(p => p.Chains.Contains(wallet.Chain));
            try
            {
                var (account, warnings) = await provider.FetchAsync(new ChainFetchContext(wallet, usd, etherscanKey, stakingRates), ct);
                fetched.Add((wallet, account));
                messages.AddRange(warnings.Select(w => $"{wallet.Chain}: {w}"));
                wallet.LastSyncError = warnings.Count > 0 ? string.Join("; ", warnings) : null;
            }
            catch (Exception ex) when (ProviderErrors.IsRecoverable(ex))
            {
                logger.LogWarning("Wallet sync failed for {Chain}: {Error}", wallet.Chain, ex.GetType().Name);
                wallet.LastSyncError = SafeMessage(ex);
                messages.Add($"{wallet.Chain} {ChainMathShort(wallet.Address)}: {wallet.LastSyncError}");
                failed = true;
            }

            wallet.LastSyncAt = time.GetUtcNow();
        }

        await db.SaveChangesAsync(ct);

        // A transaction can touch several of the user's own addresses (e.g. spend from one, change to another).
        // For the wallet as a whole, its effect is the sum of those per-address amounts.
        var transactions = fetched.SelectMany(f => f.Account.Transactions)
            .GroupBy(t => (t.ExternalId, t.Currency))
            .Select(g =>
            {
                var first = g.First();
                var total = g.Sum(t => t.Amount);
                var description = g.Count() == 1 ? first.Description
                    : total == 0m ? "Moved between your addresses"
                    : total > 0m ? $"Received {first.Currency}" : $"Sent {first.Currency}";
                return first with { Amount = total, Description = description, Pending = g.Any(t => t.Pending) };
            })
            .DistinctBy(t => t.ExternalId)
            .ToList();
        ProviderAccount combined;
        if (failed)
        {
            // Some address couldn't be read: keep the last known balance and holdings rather than
            // under-reporting, but still store any new transactions from the addresses that worked.
            var existing = await db.Accounts.AsNoTracking().Include(a => a.Holdings)
                .SingleOrDefaultAsync(a => a.Source == AccountSource.OnChain && a.ExternalId == CombinedWalletId, ct);
            combined = CombinedAccount(
                existing?.Balance ?? 0m,
                existing?.Holdings.Select(h => new ProviderHolding(h.Symbol, h.Name, h.Quantity, h.Price, h.Value, h.CostBasis, h.UnderlyingSymbol, h.UnderlyingQuantity)).ToList() ?? [],
                existing?.BalanceAsOf ?? time.GetUtcNow(),
                transactions);
        }
        else
        {
            var holdings = MergeHoldings(fetched.SelectMany(f => f.Account.Holdings.Select(h => (f.Wallet.Chain, Holding: h))));
            combined = CombinedAccount(holdings.Sum(h => h.Value ?? 0m), holdings, time.GetUtcNow(), transactions);
        }

        var newTx = await ApplyAsync(new ProviderResult(AccountSource.OnChain, [combined], []), ct);
        return new SyncOutcome(source, messages.Count == 0, 1, newTx, messages);
    }

    private static ProviderAccount CombinedAccount(decimal balance, IReadOnlyList<ProviderHolding> holdings, DateTimeOffset asOf, IReadOnlyList<ProviderTransaction> transactions) =>
        new(CombinedWalletId, "Coinbase Wallet", "Coinbase Wallet", AccountType.CryptoWallet, "USD", balance, null, asOf, null, transactions, holdings);

    /// <summary>Combines the same asset held on several addresses/networks into one line (e.g. ETH on Ethereum + Base).</summary>
    public static List<ProviderHolding> MergeHoldings(IEnumerable<(Chain Chain, ProviderHolding Holding)> items) =>
        items.GroupBy(i => i.Holding.Symbol, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First().Holding;
                var chains = g.Select(i => i.Chain).Distinct().ToList();
                var values = g.Where(i => i.Holding.Value is not null).Select(i => i.Holding.Value!.Value).ToList();
                var underlying = g.Where(i => i.Holding.UnderlyingQuantity is not null).Select(i => i.Holding.UnderlyingQuantity!.Value).ToList();
                var baseName = first.Name ?? first.Symbol;
                return new ProviderHolding(
                    first.Symbol,
                    chains.Count > 1 || chains[0] is Chain.Base ? $"{baseName} · {string.Join(" + ", chains)}" : baseName,
                    g.Sum(i => i.Holding.Quantity),
                    g.Select(i => i.Holding.Price).FirstOrDefault(p => p is not null),
                    values.Count > 0 ? values.Sum() : null,
                    null,
                    first.UnderlyingSymbol,
                    underlying.Count > 0 ? underlying.Sum() : null);
            })
            .OrderByDescending(h => h.Value ?? 0m)
            .ToList();

    /// <summary>
    /// One-time move from the old one-account-per-address layout: transactions and balance history are
    /// moved into the combined wallet account, then the per-address accounts are removed.
    /// </summary>
    private async Task MergeLegacyWalletAccountsAsync(CancellationToken ct)
    {
        var legacy = await db.Accounts.Where(a => a.Source == AccountSource.OnChain && a.ExternalId != CombinedWalletId).ToListAsync(ct);
        if (legacy.Count == 0)
        {
            return;
        }

        var combined = await db.Accounts.SingleOrDefaultAsync(a => a.Source == AccountSource.OnChain && a.ExternalId == CombinedWalletId, ct);
        if (combined is null)
        {
            combined = new Account
            {
                Name = "Coinbase Wallet",
                Institution = "Coinbase Wallet",
                Type = AccountType.CryptoWallet,
                Source = AccountSource.OnChain,
                ExternalId = CombinedWalletId,
                Balance = legacy.Sum(a => a.Balance),
                PostedBalance = legacy.Sum(a => a.Balance),
                BalanceAsOf = legacy.Max(a => a.BalanceAsOf),
            };
            db.Accounts.Add(combined);
            await db.SaveChangesAsync(ct);
        }

        var legacyIds = legacy.Select(a => a.Id).ToList();
        var taken = (await db.Transactions.Where(t => t.AccountId == combined.Id).Select(t => t.ExternalId).ToListAsync(ct)).ToHashSet();
        foreach (var tx in await db.Transactions.Where(t => legacyIds.Contains(t.AccountId)).ToListAsync(ct))
        {
            if (taken.Add(tx.ExternalId))
            {
                tx.AccountId = combined.Id;
            }
        }

        var history = await db.BalanceSnapshots.Where(s => legacyIds.Contains(s.AccountId)).ToListAsync(ct);
        var existingSnapshots = await db.BalanceSnapshots.Where(s => s.AccountId == combined.Id).ToDictionaryAsync(s => s.Date, ct);
        foreach (var day in history.GroupBy(s => s.Date))
        {
            if (!existingSnapshots.TryGetValue(day.Key, out var snap))
            {
                snap = new BalanceSnapshot { AccountId = combined.Id, Date = day.Key };
                db.BalanceSnapshots.Add(snap);
            }

            snap.Balance += day.Sum(s => s.Balance);
        }

        await db.SaveChangesAsync(ct);
        await db.Accounts.Where(a => legacyIds.Contains(a.Id)).ExecuteDeleteAsync(ct);
        logger.LogInformation("Merged {Count} wallet accounts into one", legacy.Count);
    }

    private async Task<SyncOutcome> RunAsync(string source, Credential credential, Func<Task<ProviderResult>> fetch, CancellationToken ct)
    {
        try
        {
            var result = await fetch();
            var newTx = await ApplyAsync(result, ct);
            credential.LastSyncAt = time.GetUtcNow();
            credential.LastSyncError = result.Warnings.Count > 0 ? string.Join("; ", result.Warnings) : null;
            await db.SaveChangesAsync(ct);
            return new SyncOutcome(source, true, result.Accounts.Count, newTx, result.Warnings);
        }
        catch (Exception ex) when (ProviderErrors.IsRecoverable(ex))
        {
            // Exception messages from HttpClient can include URLs; only log the type to avoid leaking secrets.
            logger.LogWarning("{Source} sync failed: {Error}", source, ex.GetType().Name);
            credential.LastSyncError = SafeMessage(ex);
            await db.SaveChangesAsync(ct);
            return new SyncOutcome(source, false, 0, 0, [credential.LastSyncError]);
        }
    }

    /// <summary>Upserts accounts, transactions and holdings. Returns the number of new transactions.</summary>
    public async Task<int> ApplyAsync(ProviderResult result, CancellationToken ct)
    {
        var rules = await db.CategoryRules.AsNoTracking().ToListAsync(ct);
        var trackedWallets = (await db.WalletAddresses.AsNoTracking().Select(w => new { w.Chain, w.Address }).ToListAsync(ct))
            .Select(w => $"{w.Chain}:{w.Address}".ToUpperInvariant()).ToHashSet();
        var today = summary.Today;
        var newTransactions = 0;

        foreach (var pa in result.Accounts)
        {
            var account = await db.Accounts.SingleOrDefaultAsync(a => a.Source == result.Source && a.ExternalId == pa.ExternalId, ct);
            if (account is null)
            {
                account = new Account
                {
                    Name = pa.Name,
                    Source = result.Source,
                    ExternalId = pa.ExternalId,
                    Type = pa.Type,
                    IncludePending = Account.SupportsPending(pa.Type),
                };
                db.Accounts.Add(account);
            }

            // Robinhood's crypto account used to be detected as a brokerage; move it to crypto.
            if (account.Type == AccountType.Brokerage && RobinhoodCrypto.Matches(pa.Name, pa.Institution))
            {
                account.Type = pa.Type;
            }

            account.Institution = pa.Institution ?? account.Institution;
            account.Currency = pa.Currency;
            account.PostedBalance = pa.Balance;
            account.AvailableBalance = pa.AvailableBalance;
            account.PendingAmount = pa.Transactions.Where(t => t.Pending && t.Currency == pa.Currency).Sum(t => t.Amount);
            account.RecomputeBalance();
            account.BalanceAsOf = pa.BalanceAsOf;
            account.Mask = pa.Mask is { Length: > 4 } m ? m[^4..] : pa.Mask;

            var ids = pa.Transactions.Select(t => t.ExternalId).ToList();
            var existing = await db.Transactions.Where(t => t.AccountId == account.Id && ids.Contains(t.ExternalId))
                .ToDictionaryAsync(t => t.ExternalId, ct);
            foreach (var pt in pa.Transactions.DistinctBy(t => t.ExternalId))
            {
                if (!existing.TryGetValue(pt.ExternalId, out var tx))
                {
                    tx = new Transaction { AccountId = account.Id, ExternalId = pt.ExternalId, Description = pt.Description };
                    db.Transactions.Add(tx);
                    newTransactions++;
                }

                tx.Date = pt.Date;
                tx.Amount = pt.Amount;
                tx.Currency = pt.Currency;
                tx.Description = Truncate(pt.Description, 1024);
                tx.Payee = pt.Payee is null ? null : Truncate(pt.Payee, 512);
                tx.Pending = pt.Pending;
                if (!tx.CategoryIsManual)
                {
                    tx.Category = Categorizer.Categorize(tx.Description, tx.Payee, rules) ?? tx.Category;
                }

                // Only Bitcoin: the wallet rotates BTC receive addresses, while ETH/Base/SOL/DOGE reuse the one
                // address that's already tracked, so there is nothing to ask about.
                if (pt.Transfer is { Chain: Chain.Bitcoin } transfer && !await db.TransferReviews.AnyAsync(r => r.TransactionId == tx.Id, ct)
                    && !db.TransferReviews.Local.Any(r => r.TransactionId == tx.Id))
                {
                    var alreadyTracked = trackedWallets.Contains($"{transfer.Chain}:{transfer.Address}".ToUpperInvariant());
                    db.TransferReviews.Add(new TransferReview
                    {
                        TransactionId = tx.Id,
                        Chain = transfer.Chain,
                        Address = transfer.Address,
                        Amount = transfer.Amount,
                        Symbol = transfer.Symbol,
                        UsdAmount = pt.Currency == "USD" ? Math.Abs(pt.Amount) : null,
                        Date = pt.Date,
                        NetworkTxHash = transfer.NetworkTxHash,
                        Status = alreadyTracked ? TransferReviewStatus.Mine : TransferReviewStatus.Pending,
                        ResolvedAt = alreadyTracked ? DateTimeOffset.UtcNow : null,
                    });
                }
            }

            // Holdings are a point-in-time view: replace them wholesale.
            await db.Holdings.Where(h => h.AccountId == account.Id).ExecuteDeleteAsync(ct);
            db.Holdings.AddRange(pa.Holdings.Select(h => new Holding
            {
                AccountId = account.Id,
                Symbol = Truncate(h.Symbol, 64),
                Name = h.Name is null ? null : Truncate(h.Name, 256),
                Quantity = h.Quantity,
                Price = h.Price,
                Value = h.Value,
                CostBasis = h.CostBasis,
                UnderlyingSymbol = h.UnderlyingSymbol,
                UnderlyingQuantity = h.UnderlyingQuantity,
            }));

            var snapshot = await db.BalanceSnapshots.SingleOrDefaultAsync(s => s.AccountId == account.Id && s.Date == today, ct);
            if (snapshot is null)
            {
                db.BalanceSnapshots.Add(new BalanceSnapshot { AccountId = account.Id, Date = today, Balance = account.Balance });
            }
            else
            {
                snapshot.Balance = account.Balance;
            }
        }

        await db.SaveChangesAsync(ct);
        return newTransactions;
    }

    private static string SafeMessage(Exception ex) => ex switch
    {
        ProviderException pe => pe.Message,
        HttpRequestException hre => hre.StatusCode is { } code ? $"Network error ({(int)code})." : "Network error.",
        TaskCanceledException or Polly.Timeout.TimeoutRejectedException => "Request timed out. It will retry on the next sync.",
        Polly.CircuitBreaker.BrokenCircuitException => "Service temporarily unavailable. It will retry on the next sync.",
        _ => "Unexpected response from provider.",
    };

    private static string ChainMathShort(string address) => address.Length > 12 ? $"{address[..6]}…{address[^4..]}" : address;

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
