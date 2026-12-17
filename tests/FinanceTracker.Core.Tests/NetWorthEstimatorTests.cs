using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Loans;

namespace FinanceTracker.Core.Tests;

public class NetWorthEstimatorTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly Guid Checking = Guid.NewGuid();
    private static readonly Guid Card = Guid.NewGuid();
    private static readonly Guid Crypto = Guid.NewGuid();

    private static List<NetWorthPoint> Run(IReadOnlyList<EstimateTransaction> txns, IReadOnlyList<EstimateLoan>? loans = null) =>
        NetWorthEstimator.Estimate(
        [
            new(Checking, AccountType.Checking, 1000m, IncludePending: true),
            new(Card, AccountType.CreditCard, -500m, IncludePending: false),
            new(Crypto, AccountType.CryptoExchange, 2000m, IncludePending: false),
        ], txns, loans ?? [], [], new DateOnly(2026, 12, 1), Today);

    [Fact]
    public void Undoes_later_bank_and_card_transactions()
    {
        var points = Run(
        [
            new(Checking, new DateOnly(2026, 12, 5), 2000m, false, "Income"),
            new(Card, new DateOnly(2026, 12, 6), -100m, false, "Dining"),
        ]);

        var before = points.Single(p => p.Date == new DateOnly(2026, 12, 4));
        Assert.Equal(2000m, before.Assets);             // only crypto: checking was -1000, a debt
        Assert.Equal(1000m + 400m, before.Liabilities); // checking overdraft + card before the $100 charge
        var today = points[^1];
        Assert.Equal(3000m, today.Assets);
        Assert.Equal(500m, today.Liabilities);
    }

    [Fact]
    public void Investments_exclude_money_put_in_later()
    {
        var points = Run([new(Checking, new DateOnly(2026, 12, 5), -300m, false, "Investing")]);

        // Before the deposit: checking had 300 more, crypto 300 less, so net worth is unchanged.
        var before = points.Single(p => p.Date == new DateOnly(2026, 12, 4));
        Assert.Equal(points[^1].NetWorth, before.NetWorth);
        Assert.Equal(1300m + 1700m, before.Assets);
    }

    [Fact]
    public void Pending_counts_only_where_the_balance_includes_it()
    {
        var points = Run(
        [
            new(Checking, new DateOnly(2026, 12, 9), 50m, true, null),
            new(Card, new DateOnly(2026, 12, 9), -70m, true, null),
        ]);

        var before = points.Single(p => p.Date == new DateOnly(2026, 12, 8));
        Assert.Equal(950m + 2000m, before.Assets);
        Assert.Equal(500m, before.Liabilities);
    }

    [Fact]
    public void Loan_balance_is_higher_before_each_payment()
    {
        var points = Run([], [new EstimateLoan(10_000m, Today, 6m, 500m, 5)]);

        Assert.Equal(10_000m + 500m, points[^1].Liabilities);
        var beforePayment = points.Single(p => p.Date == new DateOnly(2026, 12, 4)).Liabilities - 500m;
        Assert.Equal(10_000m, AmortizationCalculator.ProjectBalance(beforePayment, 6m, 500m, 5, new DateOnly(2026, 12, 4), Today));
    }
}
