namespace FinanceTracker.Core.Tests;

public class RecurringPaymentsTests
{
    private static readonly DateOnly Today = new(2026, 12, 10);

    private static SpendingItem Item(string date, decimal amount, string merchant, string category) =>
        new(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), amount, merchant, category);

    [Fact]
    public void Monthly_rent_with_changing_payee_reference_is_one_bill()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-10-02", -1850m, "Rentpay Ip Z Wywr Jane Doe", "Housing"),
            Item("2026-11-02", -1850m, "Rentpay I Arx X Jane Doe", "Housing"),
            Item("2026-11-30", -1850m, "Rentpay Irjwgbnel Jane Doe", "Housing"),
        ], Today);

        var rent = Assert.Single(result);
        Assert.Equal("Rentpay", rent.Name);
        Assert.Equal(1850m, rent.Amount);
        Assert.Equal(new DateOnly(2026, 12, 30), rent.NextDate);
        Assert.Equal(20, rent.DaysUntilDue);
        Assert.Equal(3, rent.Occurrences);
    }

    [Fact]
    public void Uses_latest_amount_when_it_varies()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-10-22", -142.10m, "Acme Insurance", "Insurance"),
            Item("2026-11-24", -128.45m, "Acme Insurance", "Insurance"),
        ], Today);

        Assert.Equal(128.45m, Assert.Single(result).Amount);
    }

    [Fact]
    public void Frequent_purchases_are_not_bills()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-11-04", -6.96m, "Corner Market", "Groceries"),
            Item("2026-11-11", -21.14m, "Corner Market", "Groceries"),
            Item("2026-11-25", -66.40m, "Corner Market", "Groceries"),
        ], Today);

        Assert.Empty(result);
    }

    [Fact]
    public void Single_charge_is_enough_for_a_subscription_but_not_a_bill()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-11-28", -11.99m, "Apple", "Subscriptions"),
            Item("2026-11-27", -500m, "Some Store", "Shopping"),
        ], Today);

        var sub = Assert.Single(result);
        Assert.Equal("Apple", sub.Name);
        Assert.Equal(new DateOnly(2026, 12, 28), sub.NextDate);
    }

    [Fact]
    public void Subscription_that_missed_a_month_is_dropped()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-09-28", -13.99m, "Paramount+", "Subscriptions"),
            Item("2026-10-27", -13.99m, "Paramount+", "Subscriptions"),
        ], Today);

        Assert.Empty(result);
    }

    [Fact]
    public void Charge_a_few_days_late_is_still_upcoming()
    {
        var result = RecurringPayments.Detect([Item("2026-11-05", -20m, "Cursor", "Subscriptions")], Today);
        Assert.Equal(-5, Assert.Single(result).DaysUntilDue);
    }

    [Fact]
    public void Loans_transfers_and_card_payments_are_ignored()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-10-17", -425.00m, "Example Auto Loan", "Loan Payment"),
            Item("2026-11-17", -425.00m, "Example Auto Loan", "Loan Payment"),
            Item("2026-10-29", -1000m, "Example Card", "Credit Card Payment"),
            Item("2026-11-23", -450m, "Example Card", "Credit Card Payment"),
            Item("2026-10-30", -150m, "Coinbase", "Investing"),
            Item("2026-11-30", -100m, "Coinbase", "Investing"),
        ], Today);

        Assert.Empty(result);
    }

    [Fact]
    public void Amazon_prime_name_variants_group_together()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-10-26", -15.89m, "Amazon Prime Membership", "Subscriptions"),
            Item("2026-11-26", -15.89m, "Amazon Prime", "Subscriptions"),
        ], Today);

        Assert.Equal(2, Assert.Single(result).Occurrences);
    }

    [Fact]
    public void Utility_with_drifting_bill_date_and_cut_off_name_is_one_bill_with_average()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-09-29", -35.81m, "Northwind Gas Company", "Utilities"),
            Item("2026-11-04", -30.84m, "Northwind Gas Company", "Utilities"),
            Item("2026-12-08", -55.56m, "Northwin", "Utilities"),
        ], Today);

        var gas = Assert.Single(result);
        Assert.Equal("Northwind Gas Company", gas.Name);
        Assert.Equal(55.56m, gas.Amount);
        Assert.Equal(40.74m, gas.AverageAmount);
        Assert.Equal(new DateOnly(2027, 1, 8), gas.NextDate);
    }

    [Fact]
    public void Bill_paid_a_few_days_off_schedule_still_counts()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-09-29", -150m, "Some Insurer", "Insurance"),
            Item("2026-11-04", -150m, "Some Insurer", "Insurance"),
        ], Today);

        Assert.Single(result);
    }

    [Fact]
    public void Short_merchant_words_do_not_merge()
    {
        var result = RecurringPayments.Detect(
        [
            Item("2026-11-20", -10m, "Max", "Subscriptions"),
            Item("2026-11-21", -12m, "Maxim", "Subscriptions"),
        ], Today);

        Assert.Equal(2, result.Count);
    }
}
