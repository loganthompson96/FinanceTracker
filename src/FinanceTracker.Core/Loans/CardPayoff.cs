namespace FinanceTracker.Core.Loans;

/// <summary>A card balance, optionally with part of it at a promotional rate (e.g. 0% intro APR) until a date.</summary>
public sealed record CardBalance(decimal Owed, decimal Apr, decimal PromoBalance = 0m, decimal PromoApr = 0m, DateOnly? PromoEndsOn = null)
{
    /// <summary>The promo part, never more than what's owed (it only applies while the offer lasts).</summary>
    public decimal PromoPart(DateOnly today) => PromoEndsOn is { } end && end >= today ? Math.Clamp(PromoBalance, 0m, Owed) : 0m;

    public decimal RegularPart(DateOnly today) => Owed - PromoPart(today);

    /// <summary>This month's interest: the regular part at the APR, the promo part at the promo rate.</summary>
    public decimal MonthlyInterest(DateOnly today) =>
        Math.Round(RegularPart(today) * Apr / 1200m + PromoPart(today) * PromoApr / 1200m, 2);

    /// <summary>The rate an extra dollar saves: the regular APR while any regular balance is left (payments go there first).</summary>
    public decimal MarginalApr(DateOnly today) => RegularPart(today) > 0m || PromoPart(today) == 0m ? Apr : PromoApr;
}

/// <param name="PromoLeftWhenItEnds">Promo balance still owed when the offer ends (it then costs the full APR).</param>
public sealed record CardPayoffResult(bool PaysOff, int Months, DateOnly? PayoffDate, decimal TotalInterest, decimal PromoLeftWhenItEnds, string? Warning);

/// <summary>
/// Month-by-month card payoff. Each month interest is added (promo part at the promo rate until it ends, then at the
/// APR), then the payment goes to the higher-rate part first, as US card issuers must do with anything above the minimum.
/// </summary>
public static class CardPayoff
{
    private const int MaxMonths = 600;

    public static CardPayoffResult Simulate(CardBalance card, decimal monthlyPayment, DateOnly today)
    {
        var regular = card.RegularPart(today);
        var promo = card.PromoPart(today);
        var end = card.PromoEndsOn;
        decimal totalInterest = 0m, promoLeft = 0m;
        var promoEnded = promo == 0m;

        for (var month = 1; month <= MaxMonths; month++)
        {
            var date = today.AddMonths(month);
            if (!promoEnded && end is { } e && date > e)
            {
                promoLeft = promo;
                regular += promo;
                promo = 0m;
                promoEnded = true;
            }

            var interest = Round(regular * card.Apr / 1200m) + Round(promo * card.PromoApr / 1200m);
            if (monthlyPayment <= interest && regular + promo > 0m)
            {
                return new CardPayoffResult(false, 0, null, totalInterest, promoLeft,
                    "That payment doesn't cover the interest, so the balance won't go down.");
            }

            regular += Round(regular * card.Apr / 1200m);
            promo += Round(promo * card.PromoApr / 1200m);
            totalInterest += interest;

            // Higher rate first: the regular part, unless the promo rate is somehow higher.
            if (card.PromoApr < card.Apr)
            {
                var toRegular = Math.Min(monthlyPayment, regular);
                regular -= toRegular;
                promo -= Math.Min(monthlyPayment - toRegular, promo);
            }
            else
            {
                var toPromo = Math.Min(monthlyPayment, promo);
                promo -= toPromo;
                regular -= Math.Min(monthlyPayment - toPromo, regular);
            }

            if (regular + promo <= 0m)
            {
                // Paid off while the offer still runs: nothing left when it ends.
                return new CardPayoffResult(true, month, date, totalInterest, promoEnded ? promoLeft : 0m, null);
            }
        }

        return new CardPayoffResult(false, MaxMonths, null, totalInterest, promoLeft, "At this payment it takes more than 50 years to pay off.");
    }

    /// <summary>
    /// The smallest monthly payment (to the next dollar) that pays off the whole card before the promo ends, so
    /// none of it ever costs the full APR. Null if there's no promo still running.
    /// </summary>
    public static decimal? PaymentToClearBeforePromoEnds(CardBalance card, DateOnly today)
    {
        if (card.PromoPart(today) == 0m || card.PromoEndsOn is not { } end) return null;
        var months = 0;
        while (today.AddMonths(months + 1) <= end) months++;
        if (months == 0) return card.Owed;

        bool ClearsInTime(decimal payment) => Simulate(card, payment, today) is { PaysOff: true } r && r.Months <= months;

        // Twice the balance always clears it in the first month; search down to the dollar.
        decimal low = 0m, high = Math.Ceiling(card.Owed * 2m) + 1m;
        while (high - low > 1m)
        {
            var mid = Math.Floor((low + high) / 2m);
            if (ClearsInTime(mid)) high = mid;
            else low = mid;
        }

        return high;
    }

    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
