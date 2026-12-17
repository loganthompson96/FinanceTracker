using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Loans;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record CardTermsRequest
{
    /// <summary>APR % from the statement; null clears it.</summary>
    [Range(0, 100)] public decimal? Apr { get; init; }

    /// <summary>What you plan to pay each month; null clears it.</summary>
    [Range(0, 10_000_000)] public decimal? MonthlyPayment { get; init; }

    /// <summary>Part of the balance on a promotional rate; null clears the promo.</summary>
    [Range(0, 100_000_000)] public decimal? PromoBalance { get; init; }

    [Range(0, 100)] public decimal? PromoApr { get; init; }
    public DateOnly? PromoEndsOn { get; init; }
}

/// <summary>Everything owed in one place: synced credit cards (with the APR you enter) and your loans.</summary>
public static class DebtEndpoints
{
    /// <summary>Days of card-side payments averaged into "paid per month".</summary>
    private const int RecentDays = 90;

    public static void MapDebtEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/debts");

        group.MapGet("/", GetAsync);

        group.MapPut("/cards/{id:guid}", async (Guid id, CardTermsRequest body, FinanceDbContext db, CancellationToken ct) =>
        {
            var account = await db.Accounts.FindAsync([id], ct);
            if (account is null || account.Type != AccountType.CreditCard) return Results.NotFound();
            if (body.PromoBalance is > 0 && body.PromoEndsOn is null)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["promoEndsOn"] = ["When does the promotional rate end?"] });
            }

            account.Apr = body.Apr;
            account.PlannedPayment = body.MonthlyPayment;
            var hasPromo = body.PromoBalance is > 0;
            account.PromoBalance = hasPromo ? body.PromoBalance : null;
            account.PromoApr = hasPromo ? body.PromoApr ?? 0m : null;
            account.PromoEndsOn = hasPromo ? body.PromoEndsOn : null;
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    internal static async Task<object> GetAsync(FinanceDbContext db, SummaryService summary, CancellationToken ct)
    {
        var today = summary.Today;
        var cardAccounts = await db.Accounts.AsNoTracking()
            .Where(a => a.Type == AccountType.CreditCard && !a.IsHidden)
            .OrderBy(a => a.Institution).ThenBy(a => a.Name).ToListAsync(ct);

        // Payments and credits on the card's own statement (bank-side payments may come from accounts not connected).
        var since = today.AddDays(-RecentDays);
        var ids = cardAccounts.Select(a => a.Id).ToList();
        var credits = (await db.Transactions.AsNoTracking()
                .Where(t => ids.Contains(t.AccountId) && t.Date >= since && t.Amount > 0 && !t.Pending)
                .Select(t => new { t.AccountId, t.Amount }).ToListAsync(ct))
            .GroupBy(t => t.AccountId).ToDictionary(g => g.Key, g => g.Sum(t => t.Amount));

        var cards = cardAccounts.Select(a =>
        {
            var owed = Math.Max(0m, -a.Balance);
            var balance = a.Apr is { } apr ? new CardBalance(owed, apr, a.PromoBalance ?? 0m, a.PromoApr ?? 0m, a.PromoEndsOn) : null;
            var payoff = balance is not null && a.PlannedPayment is { } pay && pay > 0 && owed > 0 ? CardPayoff.Simulate(balance, pay, today) : null;
            return new
            {
                a.Id, a.Name, a.Institution, Owed = owed, a.Apr,
                // The promo as entered, and how much of today's balance it covers (none once it has ended).
                Promo = a.PromoBalance is { } pb && a.PromoEndsOn is { } ends
                    ? new { Balance = pb, Apr = a.PromoApr ?? 0m, EndsOn = ends, Active = ends >= today, Applies = Math.Clamp(ends >= today ? pb : 0m, 0m, owed) }
                    : null,
                MonthlyInterest = balance?.MonthlyInterest(today),
                MarginalApr = balance?.MarginalApr(today),
                MonthlyPayment = a.PlannedPayment,
                PaidPerMonthRecently = credits.TryGetValue(a.Id, out var paid) ? Math.Round(paid / (RecentDays / 30m), 2) : 0m,
                Payoff = payoff is null ? null : new { payoff.PaysOff, payoff.Warning, PaymentsRemaining = payoff.Months, payoff.PayoffDate, payoff.TotalInterest, payoff.PromoLeftWhenItEnds },
                PaymentToClearBeforePromoEnds = balance is null ? null : CardPayoff.PaymentToClearBeforePromoEnds(balance, today),
                a.BalanceAsOf,
            };
        }).ToList();

        var loans = (await db.Loans.AsNoTracking().ToListAsync(ct)).Select(l => summary.GetLoanStatus(l)).ToList();
        var loanInterest = loans.Sum(s => Math.Round(s.EstimatedBalance * s.Loan.Apr / 1200m, 2));

        // Highest rate first: where an extra dollar saves the most interest.
        // A card ranks by the rate an extra dollar saves: its regular APR while any regular balance is left.
        var ranking = cards.Where(c => c.Owed > 0).Select(c => new { Kind = "Card", c.Id, c.Name, Balance = c.Owed, Apr = c.MarginalApr, c.MonthlyInterest })
            .Concat(loans.Where(s => s.EstimatedBalance > 0).Select(s => new
            {
                Kind = "Loan", s.Loan.Id, s.Loan.Name, Balance = s.EstimatedBalance, Apr = (decimal?)s.Loan.Apr,
                MonthlyInterest = (decimal?)Math.Round(s.EstimatedBalance * s.Loan.Apr / 1200m, 2),
            }))
            .OrderByDescending(d => d.Apr ?? -1m).ThenByDescending(d => d.Balance).ToList();

        return new
        {
            Totals = new
            {
                Owed = cards.Sum(c => c.Owed) + loans.Sum(s => s.EstimatedBalance),
                MonthlyInterest = cards.Sum(c => c.MonthlyInterest ?? 0m) + loanInterest,
                MonthlyPayments = cards.Sum(c => c.MonthlyPayment ?? 0m) + loans.Sum(s => s.Loan.MonthlyPayment + s.Loan.ExtraMonthlyPayment),
                CardsMissingApr = cards.Count(c => c.Owed > 0 && c.Apr is null),
            },
            Ranking = ranking,
            Cards = cards,
        };
    }
}
