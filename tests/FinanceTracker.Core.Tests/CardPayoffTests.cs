using FinanceTracker.Core.Loans;

namespace FinanceTracker.Core.Tests;

public class CardPayoffTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    [Fact]
    public void Only_the_regular_part_costs_interest_during_the_promo()
    {
        var card = new CardBalance(12_000m, 24m, PromoBalance: 9_000m, PromoEndsOn: new DateOnly(2027, 9, 1));

        Assert.Equal(3_000m, card.RegularPart(Today));
        Assert.Equal(60m, card.MonthlyInterest(Today)); // 3,000 × 24% / 12
        Assert.Equal(24m, card.MarginalApr(Today));
    }

    [Fact]
    public void Expired_or_missing_promo_counts_as_regular()
    {
        var expired = new CardBalance(1_000m, 24m, PromoBalance: 1_000m, PromoEndsOn: new DateOnly(2026, 1, 1));
        Assert.Equal(20m, expired.MonthlyInterest(Today));
        Assert.Equal(0m, expired.PromoPart(Today));
    }

    [Fact]
    public void Payments_clear_the_regular_part_first_and_report_promo_left_at_the_end()
    {
        var card = new CardBalance(12_000m, 24m, PromoBalance: 9_000m, PromoEndsOn: new DateOnly(2027, 6, 10));
        var result = CardPayoff.Simulate(card, 500m, Today);

        Assert.True(result.PaysOff);
        // ~6 months of $500 mostly clears the $3,000 regular part; nearly all the $9,000 promo is left when it ends.
        Assert.InRange(result.PromoLeftWhenItEnds, 8_000m, 9_000m);
    }

    [Fact]
    public void Payment_to_clear_before_the_promo_ends_actually_does()
    {
        var card = new CardBalance(12_000m, 24m, PromoBalance: 9_000m, PromoEndsOn: new DateOnly(2027, 12, 10));
        var needed = CardPayoff.PaymentToClearBeforePromoEnds(card, Today);

        Assert.NotNull(needed);
        var withIt = CardPayoff.Simulate(card, needed.Value, Today);
        Assert.True(withIt.PaysOff);
        Assert.Equal(0m, withIt.PromoLeftWhenItEnds);
        Assert.True(CardPayoff.Simulate(card, needed.Value - 1m, Today).Months > 12);
    }

    [Fact]
    public void Payment_below_interest_never_pays_off()
    {
        var result = CardPayoff.Simulate(new CardBalance(12_000m, 24m), 200m, Today);
        Assert.False(result.PaysOff);
        Assert.NotNull(result.Warning);
    }
}
