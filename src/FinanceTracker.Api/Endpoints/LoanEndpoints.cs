using System.ComponentModel.DataAnnotations;
using FinanceTracker.Core.Domain;
using FinanceTracker.Core.Loans;
using FinanceTracker.Infrastructure.Data;
using FinanceTracker.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace FinanceTracker.Api.Endpoints;

public sealed record LoanRequest
{
    [Required, StringLength(120, MinimumLength = 1)] public required string Name { get; init; }
    [StringLength(120)] public string? Lender { get; init; }
    public LoanKind Kind { get; init; }
    [Range(0, 100_000_000)] public decimal CurrentBalance { get; init; }

    /// <summary>Date the balance was read off a statement. Defaults to today.</summary>
    public DateOnly? BalanceAsOf { get; init; }

    [Range(0, 100_000_000)] public decimal? OriginalAmount { get; init; }
    [Range(0, 100)] public decimal Apr { get; init; }
    [Range(0, 10_000_000)] public decimal MonthlyPayment { get; init; }
    [Range(0, 10_000_000)] public decimal ExtraMonthlyPayment { get; init; }
    [Range(1, 31)] public int DueDay { get; init; }
    [StringLength(2000)] public string? Notes { get; init; }
}

public static class LoanEndpoints
{
    public static void MapLoanEndpoints(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/loans");

        group.MapGet("/", ListAsync);

        group.MapGet("/{id:guid}/schedule", async (Guid id, decimal? extra, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
            await PayoffAsync(id, extra, includeSchedule: true, db, summary, ct) is { } result ? Results.Ok(result) : Results.NotFound());

        group.MapPost("/", async (LoanRequest body, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            var loan = new Loan { Name = body.Name };
            Apply(loan, body, summary.Today);
            db.Loans.Add(loan);
            await db.SaveChangesAsync(ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Created($"/api/loans/{loan.Id}", ToDto(summary.GetLoanStatus(loan)));
        });

        group.MapPut("/{id:guid}", async (Guid id, LoanRequest body, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            var loan = await db.Loans.FindAsync([id], ct);
            if (loan is null)
            {
                return Results.NotFound();
            }

            Apply(loan, body, summary.Today);
            await db.SaveChangesAsync(ct);
            await summary.RecordSnapshotAsync(ct);
            return Results.Ok(ToDto(summary.GetLoanStatus(loan)));
        });

        group.MapDelete("/{id:guid}", async (Guid id, FinanceDbContext db, SummaryService summary, CancellationToken ct) =>
        {
            if (await db.Loans.Where(l => l.Id == id).ExecuteDeleteAsync(ct) == 0)
            {
                return Results.NotFound();
            }

            await summary.RecordSnapshotAsync(ct);
            return Results.NoContent();
        });
    }

    private static void Apply(Loan loan, LoanRequest body, DateOnly today)
    {
        loan.Name = body.Name.Trim();
        loan.Lender = body.Lender?.Trim();
        loan.Kind = body.Kind;
        loan.CurrentBalance = body.CurrentBalance;
        loan.BalanceAsOf = body.BalanceAsOf is { } asOf && asOf <= today ? asOf : today;
        loan.OriginalAmount = body.OriginalAmount;
        loan.Apr = body.Apr;
        loan.MonthlyPayment = body.MonthlyPayment;
        loan.ExtraMonthlyPayment = body.ExtraMonthlyPayment;
        loan.DueDay = body.DueDay;
        loan.Notes = body.Notes;
    }

    private static object Summarize(AmortizationResult r) => new
    {
        r.PaysOff, r.Warning, r.PaymentsRemaining, r.PayoffDate, r.TotalInterest, r.TotalPaid,
    };

    private static object ToDto(LoanStatus s)
    {
        var l = s.Loan;
        var original = l.OriginalAmount ?? 0m;
        return new
        {
            l.Id, l.Name, l.Lender, l.Kind, l.CurrentBalance, l.BalanceAsOf, l.OriginalAmount, l.Apr, l.MonthlyPayment,
            l.ExtraMonthlyPayment, l.DueDay, l.Notes,
            s.EstimatedBalance,
            s.Schedule.NextDueDate,
            s.Schedule.DaysUntilDue,
            s.Schedule.PaymentsRemaining,
            s.Schedule.PayoffDate,
            InterestRemaining = s.Schedule.TotalInterest,
            s.Schedule.Warning,
            MonthlyInterest = Math.Round(s.EstimatedBalance * l.Apr / 1200m, 2),
            PercentPaid = original > 0m ? Math.Round(Math.Clamp((original - s.EstimatedBalance) / original * 100m, 0m, 100m), 1) : (decimal?)null,
            NextPayment = s.Schedule.Schedule.Count > 0 ? s.Schedule.Schedule[0] : null,
        };
    }

    internal static async Task<IEnumerable<object>> ListAsync(FinanceDbContext db, SummaryService summary, CancellationToken ct)
    {
        var loans = await db.Loans.AsNoTracking().OrderBy(l => l.Kind).ThenBy(l => l.Name).ToListAsync(ct);
        return loans.Select(l => ToDto(summary.GetLoanStatus(l))).ToList();
    }

    internal static async Task<object?> PayoffAsync(Guid id, decimal? extra, bool includeSchedule, FinanceDbContext db, SummaryService summary, CancellationToken ct)
    {
        var loan = await db.Loans.AsNoTracking().SingleOrDefaultAsync(l => l.Id == id, ct);
        if (loan is null)
        {
            return null;
        }

        var status = summary.GetLoanStatus(loan);
        var comparison = AmortizationCalculator.Compare(
            status.EstimatedBalance, loan.Apr, loan.MonthlyPayment, loan.DueDay, summary.Today, Math.Clamp(extra ?? loan.ExtraMonthlyPayment, 0m, 10_000_000m));
        return new
        {
            Loan = ToDto(status),
            comparison.InterestSaved,
            comparison.MonthsSaved,
            Baseline = Summarize(comparison.Baseline),
            WithExtra = Summarize(comparison.WithExtra),
            Schedule = includeSchedule ? comparison.WithExtra.Schedule : null,
        };
    }
}
