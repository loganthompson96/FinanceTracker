import { api } from "../api/client";
import type { Dashboard, InvestmentAccount, Loan, LoanSchedule, Paged, Transaction } from "../api/types";
import type { ChatReply } from "./chat";
import { date, money, moneyWhole, parseDate, percent, plural, today } from "./format";

/**
 * The demo can't run Claude Code (it lives on the owner's Mac), so Ask answers its example questions
 * itself. Each answer is worked out from the demo's live data through the same read-only endpoints
 * the MCP tools call, and lists those tools, so it shows what a real answer looks like.
 */
type Example = { question: string; tools: string[]; answer: () => Promise<string> };

const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
function share(part: number, whole: number) {
  if (whole <= 0) return "—";
  const pct = (part / whole) * 100;
  return pct > 0 && pct < 0.5 ? "under 1%" : percent(pct, 0);
}

type Spending = { from: string; to: string; totalSpending: number; totalIncome: number; groups: { name: string; spending: number; transactions: number }[] };

async function spendingLastMonth() {
  const now = parseDate(today());
  const first = new Date(now.getFullYear(), now.getMonth() - 1, 1);
  const last = new Date(now.getFullYear(), now.getMonth(), 0);
  const month = first.toLocaleDateString("en-US", { month: "long", year: "numeric" });
  const s = await api.get<Spending>(`/api/insights/spending?from=${iso(first)}&to=${iso(last)}&groupBy=category`);
  const rows = s.groups.filter((g) => g.spending > 0);
  const top = rows.slice(0, 3).reduce((sum, g) => sum + g.spending, 0);
  return [
    `You spent **${money(s.totalSpending)}** in ${month}, and **${money(s.totalIncome)}** came in.`,
    "",
    "| Category | Spent | Share | Transactions |",
    "|---|---:|---:|---:|",
    ...rows.map((g) => `| ${g.name} | ${money(g.spending)} | ${share(g.spending, s.totalSpending)} | ${g.transactions} |`),
    "",
    `Your top three categories (${rows.slice(0, 3).map((g) => g.name).join(", ")}) make up ${share(top, s.totalSpending)} of the total.`,
    "This counts bank and card accounts only, and leaves out transfers and credit card payments.",
  ].join("\n");
}

async function netWorthThisYear() {
  const d = await api.get<Dashboard>("/api/dashboard");
  const { netWorth: nw, history } = d;
  const jan1 = `${today().slice(0, 4)}-01-01`;
  const start = history.find((h) => h.date >= jan1) ?? history[0];
  const lines = [`Your net worth is **${money(nw.netWorth)}**: ${money(nw.assets)} that you own, minus ${money(nw.liabilities)} that you owe.`];
  if (start) {
    const change = nw.netWorth - start.netWorth;
    lines.push(
      "",
      `Since ${date(start.date)} it's ${change >= 0 ? "up" : "down"} **${moneyWhole(Math.abs(change))}** (${change >= 0 ? "+" : "−"}${share(Math.abs(change), Math.abs(start.netWorth))}), from ${moneyWhole(start.netWorth)}.`,
    );
  }
  const assets = nw.breakdown.filter((b) => b.assets > 0).sort((a, b) => b.assets - a.assets);
  const debts = nw.breakdown.filter((b) => b.liabilities > 0).sort((a, b) => b.liabilities - a.liabilities);
  lines.push("", "**What you own**", ...assets.map((b) => `- ${b.category}: ${money(b.assets)}`));
  if (debts.length) lines.push("", "**What you owe**", ...debts.map((b) => `- ${b.category}: ${money(b.liabilities)}`));
  return lines.join("\n");
}

async function biggestPurchases() {
  const to = parseDate(today());
  const from = new Date(to.getFullYear(), to.getMonth(), to.getDate() - 30);
  const page = await api.get<Paged<Transaction>>(`/api/transactions?flow=out&from=${iso(from)}&to=${iso(to)}&sort=amount&dir=asc&page=1&pageSize=10`);
  const total = page.items.reduce((s, t) => s - t.amount, 0);
  return [
    `Your ${page.items.length} biggest purchases since ${date(iso(from))} add up to **${money(total)}**.`,
    "",
    "| # | Date | Description | Category | Amount |",
    "|---:|---|---|---|---:|",
    ...page.items.map((t, i) => `| ${i + 1} | ${date(t.date)} | ${t.payee ?? t.description} | ${t.category ?? "Uncategorized"} | ${money(-t.amount)} |`),
    "",
    page.sum != null ? `Altogether you spent ${money(-page.sum)} in that time, so these ten are ${share(total, -page.sum)} of it.` : "",
  ].join("\n").trim();
}

async function carPayoff() {
  const loans = await api.get<Loan[]>("/api/loans");
  const car = loans.find((l) => l.kind === "Auto");
  if (!car) return "I don't see a car loan. Add one on the Debts page and ask again.";
  const extra = car.extraMonthlyPayment + 100;
  const s = await api.get<LoanSchedule>(`/api/loans/${car.id}/schedule?extra=${extra}`);
  const { baseline, withExtra } = s;
  return [
    `Your **${car.name}** has about ${money(car.estimatedBalance)} left at ${percent(car.apr)} APR, with a payment of ${money(car.monthlyPayment)} a month.`,
    "",
    "| | Payoff | Payments left | Interest left |",
    "|---|---|---:|---:|",
    `| As you pay now | ${baseline.payoffDate ? date(baseline.payoffDate) : "—"} | ${baseline.paymentsRemaining} | ${money(baseline.totalInterest)} |`,
    `| With $100 extra a month | ${withExtra.payoffDate ? date(withExtra.payoffDate) : "—"} | ${withExtra.paymentsRemaining} | ${money(withExtra.totalInterest)} |`,
    "",
    `Paying $100 more each month pays it off **${plural(s.monthsSaved, "month")} sooner** and saves **${money(s.interestSaved)}** in interest.`,
    "This assumes every payment is on time and the extra goes to principal.",
  ].join("\n");
}

async function cryptoShare() {
  const [d, investments] = await Promise.all([api.get<Dashboard>("/api/dashboard"), api.get<InvestmentAccount[]>("/api/investments")]);
  const crypto = d.netWorth.breakdown.find((b) => b.category === "Crypto")?.assets ?? 0;
  const accounts = investments.filter((a) => a.type === "CryptoExchange" || a.type === "CryptoWallet");
  // FBTC sits in a brokerage account but counts as crypto, so the breakdown's total includes it.
  const fbtc = investments.filter((a) => a.type === "Brokerage" || a.type === "Retirement")
    .flatMap((a) => a.holdings.filter((h) => h.underlyingSymbol === "BTC").map((h) => ({ ...h, account: a.name })));
  const holdings = accounts.flatMap((a) => a.holdings.map((h) => ({ ...h, account: a.name }))).concat(fbtc)
    .filter((h) => (h.value ?? 0) > 0).sort((a, b) => (b.value ?? 0) - (a.value ?? 0)).slice(0, 5);
  return [
    `You hold **${money(crypto)}** in crypto: ${share(crypto, d.netWorth.netWorth)} of your net worth, or ${share(crypto, d.netWorth.assets)} of everything you own.`,
    "",
    ...accounts.map((a) => `- ${a.name}: ${money(a.balance)}`),
    ...fbtc.map((h) => `- FBTC in ${h.account}: ${money(h.value)}`),
    ...(holdings.length ? ["", "**Largest positions**", "", "| Asset | Account | Value |", "|---|---|---:|",
      ...holdings.map((h) => `| ${h.symbol} | ${h.account} | ${money(h.value)} |`)] : []),
    "",
    "Values use market prices from the last sync.",
  ].join("\n");
}

export const DEMO_EXAMPLES: Example[] = [
  { question: "How much did I spend last month, by category?", tools: ["get_spending"], answer: spendingLastMonth },
  { question: "What's my net worth, and how has it changed this year?", tools: ["get_overview", "get_net_worth_history"], answer: netWorthThisYear },
  { question: "What were my 10 biggest purchases in the last 30 days?", tools: ["search_transactions"], answer: biggestPurchases },
  { question: "When will my car be paid off if I pay $100 extra a month?", tools: ["list_loans", "get_loan_payoff"], answer: carPayoff },
  { question: "How much of my net worth is in crypto?", tools: ["get_overview", "get_investments"], answer: cryptoShare },
];

export async function demoAnswer(question: string): Promise<ChatReply> {
  const example = DEMO_EXAMPLES.find((e) => e.question === question);
  // A short pause so it reads like an answer arriving, not a page swap.
  await new Promise((r) => setTimeout(r, 700));
  if (!example) {
    return {
      answer: "This demo only answers the example questions, since live answers come from Claude Code running on the owner's Mac. Pick one of the questions below.",
      toolsUsed: [],
    };
  }
  return { answer: await example.answer(), toolsUsed: example.tools };
}
