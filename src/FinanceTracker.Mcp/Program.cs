using FinanceTracker.Mcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// stdio MCP server: stdout carries the protocol, so all logging goes to stderr.
var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton<TrackerClient>();
builder.Services
    .AddMcpServer(o =>
    {
        o.ServerInfo = new() { Name = "financetracker", Version = "1.0.0" };
        o.ServerInstructions =
            "Access to the user's personal finances from their local FinanceTracker app. Everything is read-only except " +
            "categorize_transactions, which only sets categories on bank and credit card transactions. " +
            "Amounts are USD unless stated. In transactions, negative amounts are money out and positive are money in. " +
            "Credit card and loan balances are debts. Values for crypto and stocks are market values at the last sync. " +
            "Use get_spending for totals by category, merchant or month; search_transactions for individual items. " +
            "If a tool reports the app is locked, ask the user to unlock FinanceTracker in their browser.";
    })
    .WithStdioServerTransport()
    .WithTools<FinanceTools>();

await builder.Build().RunAsync();
