using FinanceTracker.Core.Domain;
using FinanceTracker.Infrastructure.Import;
using FinanceTracker.Infrastructure.Providers.Chains;
using FinanceTracker.Infrastructure.Providers.SimpleFin;

namespace FinanceTracker.Core.Tests;

public class ParsingTests
{
    [Fact]
    public void Categorizer_prefers_priority_then_longest_match()
    {
        CategoryRule[] rules =
        [
            new() { Pattern = "AMAZON", Category = "Shopping" },
            new() { Pattern = "AMAZON PRIME", Category = "Subscriptions" },
            new() { Pattern = "SHELL", Category = "Gas", Priority = 5 },
        ];

        Assert.Equal("Subscriptions", Categorizer.Categorize("AMAZON PRIME*123", null, rules));
        Assert.Equal("Shopping", Categorizer.Categorize("amazon.com purchase", null, rules));
        Assert.Equal("Gas", Categorizer.Categorize("SHELL OIL 5744", "Shell", rules));
        Assert.Null(Categorizer.Categorize("Coffee", null, rules));
    }

    [Fact]
    public void Csv_with_quotes_and_debit_credit_columns_parses()
    {
        const string csv = "Date,Description,Debit,Credit\n01/05/2026,\"Coffee, Inc\",4.50,\n01/06/2026,Paycheck,,\"2,000.00\"\n";
        var tx = StatementImporter.ParseCsv(csv, new CsvMapping(0, 1, null, 2, 3, true, false, null));

        Assert.Equal(2, tx.Count);
        Assert.Equal("Coffee, Inc", tx[0].Description);
        Assert.Equal(-4.50m, tx[0].Amount);
        Assert.Equal(2000m, tx[1].Amount);
        Assert.Equal(new DateOnly(2026, 1, 6), tx[1].Date);
    }

    [Fact]
    public void Csv_ids_are_stable_and_distinguish_identical_rows()
    {
        const string csv = "2026-01-05,Coffee,-4.50\n2026-01-05,Coffee,-4.50\n";
        var map = new CsvMapping(0, 1, 2, null, null, false, false, null);
        var first = StatementImporter.ParseCsv(csv, map);
        var second = StatementImporter.ParseCsv(csv, map);

        Assert.NotEqual(first[0].ExternalId, first[1].ExternalId);
        Assert.Equal(first.Select(t => t.ExternalId), second.Select(t => t.ExternalId));
    }

    [Fact]
    public void Sgml_ofx_without_closing_tags_parses()
    {
        const string ofx = """
            OFXHEADER:100
            <OFX><BANKMSGSRSV1><STMTTRNRS><STMTRS><BANKTRANLIST>
            <STMTTRN><TRNTYPE>DEBIT<DTPOSTED>20260105120000[-5:EST]<TRNAMT>-12.34<FITID>ABC1<NAME>GROCERY STORE
            <STMTTRN><TRNTYPE>CREDIT<DTPOSTED>20260107<TRNAMT>100.00<FITID>ABC2<NAME>REFUND<MEMO>Return
            </BANKTRANLIST></STMTRS></STMTTRNRS></BANKMSGSRSV1></OFX>
            """;
        var tx = StatementImporter.ParseOfx(ofx);

        Assert.Equal(2, tx.Count);
        Assert.Equal("ofx:ABC1", tx[0].ExternalId);
        Assert.Equal(-12.34m, tx[0].Amount);
        Assert.Equal("GROCERY STORE", tx[0].Description);
        Assert.Equal("REFUND Return", tx[1].Description);
    }

    [Theory]
    [InlineData("Freedom Unlimited ...1234", "Example Bank", -100, AccountType.CreditCard)]
    [InlineData("Total Checking ...9876", "Example Bank", 1500, AccountType.Checking)]
    [InlineData("Individual", "Example Brokerage", 2500, AccountType.Brokerage)]
    [InlineData("Roth IRA", "Example Investments", 9000, AccountType.Retirement)]
    [InlineData("Robinhood Crypto", "Robinhood", 500, AccountType.CryptoExchange)]
    [InlineData("Robinhood individual", "Robinhood", 500, AccountType.Brokerage)]
    [InlineData("Venture", "Example Bank", -40, AccountType.CreditCard)]
    public void SimpleFin_account_type_inference(string name, string institution, decimal balance, AccountType expected)
    {
        Assert.Equal(expected, SimpleFinClient.InferType(name, institution, balance, hasHoldings: false));
    }

    [Fact]
    public void SimpleFin_payload_maps_accounts_transactions_and_holdings()
    {
        var payload = new SimpleFinClient.AccountSet
        {
            Errors = ["Connection to Example Bank may need attention"],
            Accounts =
            [
                new()
                {
                    Id = "ACT-1", Name = "Savor Rewards (1234)", Org = new() { Name = "Example Bank" }, Currency = "USD",
                    Balance = "-523.10", BalanceDate = 1767225600,
                    Transactions = [new() { Id = "T1", Posted = 1767225600, Amount = "-23.10", Description = "UBER EATS" }],
                },
                new()
                {
                    Id = "ACT-2", Name = "Individual", Org = new() { Name = "Example Brokerage" }, Balance = "1000",
                    Holdings = [new() { Symbol = "VOO", Shares = "2", MarketValue = "1000", CostBasis = "900" }],
                },
            ],
        };
        var result = SimpleFinClient.Map(payload);

        Assert.Single(result.Warnings);
        Assert.Equal(AccountType.CreditCard, result.Accounts[0].Type);
        Assert.Equal("1234", result.Accounts[0].Mask);
        Assert.Equal(-23.10m, result.Accounts[0].Transactions[0].Amount);
        Assert.Equal(AccountType.Brokerage, result.Accounts[1].Type);
        Assert.Equal(500m, result.Accounts[1].Holdings[0].Price);
    }

    [Theory]
    [InlineData(Chain.Ethereum, "0x742d35Cc6634C0532925a3b844Bc454e4438f44e", true)]
    [InlineData(Chain.Ethereum, "0x742d35Cc6634C0532925a3b844Bc454e4438f44", false)]
    [InlineData(Chain.Bitcoin, "bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", true)]
    [InlineData(Chain.Bitcoin, "1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", true)]
    [InlineData(Chain.Dogecoin, "DH5yaieqoZN36fDVciNyRueRGvGLR3mr7L", true)]
    [InlineData(Chain.Solana, "9WzDXwBbmkg8ZTbNMqUxvQRAyrZzDsGYdLVL9zYtAWWM", true)]
    [InlineData(Chain.Solana, "0xnotsolana", false)]
    public void Wallet_address_validation(Chain chain, string address, bool valid)
    {
        Assert.Equal(valid, AddressValidator.IsValid(chain, address));
    }

    [Fact]
    public void SimpleFin_numbers_sent_as_numbers_are_accepted()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"errors":[],"accounts":[
              {"id":"rh1","name":"Brokerage Individual","org":{"name":"Example Brokerage"},"currency":"USD","balance":1234.56,
               "available-balance":"100.00","balance-date":"1765400000",
               "transactions":[{"id":"t1","posted":1765300000,"amount":-12.5,"description":"Buy","pending":false}],
               "holdings":[{"symbol":"VOO","description":"Vanguard S&P 500","shares":2.5,"market_value":1100.25,"cost_basis":900}]}
            ]}
            """);
        var result = SimpleFinClient.Map(SimpleFinClient.Parse(doc.RootElement));

        var account = Assert.Single(result.Accounts);
        Assert.Equal(1234.56m, account.Balance);
        Assert.Equal(-12.5m, Assert.Single(account.Transactions).Amount);
        var holding = Assert.Single(account.Holdings);
        Assert.Equal(2.5m, holding.Quantity);
        Assert.Equal(1100.25m, holding.Value);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void SimpleFin_unreadable_account_is_skipped_not_fatal()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"accounts":[
              {"id":"ok","name":"Checking","balance":"10.00","balance-date":1765400000},
              {"id":"bad","name":"Weird Brokerage","balance":"5","balance-date":1765400000,"holdings":{"not":"a list"}}
            ]}
            """);
        var result = SimpleFinClient.Map(SimpleFinClient.Parse(doc.RootElement));

        Assert.Equal("ok", Assert.Single(result.Accounts).ExternalId);
        Assert.Contains(result.Warnings, w => w.Contains("Weird Brokerage", StringComparison.Ordinal));
    }
}
