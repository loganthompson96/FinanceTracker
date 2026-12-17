import { clsx } from "clsx";
import type { ReactNode } from "react";
import { Link, useNavigate } from "react-router";
import { useDashboard } from "../api/hooks";
import type { RecurringPayment } from "../api/types";
import { PairedBars, RankedBars, TrendChart } from "../components/charts";
import { Card, Empty, ErrorNote, Spinner } from "../components/ui";
import { amount, date, money, moneyWhole, monthLabel, relativeTime, shortDate, today } from "../lib/format";

export function DashboardPage() {
  const { data, isPending, error } = useDashboard();
  const navigate = useNavigate();
  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;

  const { netWorth, history, upcoming, upcomingBills, utilities, subscriptions, recent, cashFlow, topCategories, lastSync } = data;
  const payments: UpcomingPayment[] = [
    ...upcoming.map((u) => ({ key: `loan-${u.id}`, name: u.name, detail: "Loan", amount: u.amount, dueDate: u.dueDate, daysUntilDue: u.daysUntilDue, estimated: false })),
    ...upcomingBills.map((b) => ({ key: `bill-${b.category}-${b.name}`, name: b.name, detail: b.category, amount: b.amount, dueDate: b.nextDate, daysUntilDue: b.daysUntilDue, estimated: true })),
  ].sort((a, b) => a.daysUntilDue - b.daysUntilDue);
  // Estimated days draw dashed; the first real snapshot also gets an estimate value so the two lines join.
  const firstReal = history.findIndex((h) => !h.estimated);
  const chartRows = history.map((h, i) => ({
    date: h.date,
    netWorth: h.estimated ? null : h.netWorth,
    estimate: h.estimated || (i === firstReal && i > 0) ? h.netWorth : null,
  }));
  const hasEstimate = firstReal !== 0;
  const first = history[0];

  // Clicking a cash flow bar or a category opens Transactions filtered to exactly what it adds up.
  const todayStr = today();
  const monthRange = (month: string) => {
    const [y, m] = month.split("-").map(Number);
    const last = new Date(y!, m!, 0).getDate();
    const end = `${month}-${String(last).padStart(2, "0")}`;
    return { from: `${month}-01`, to: end < todayStr ? end : todayStr };
  };
  const openTransactions = (params: Record<string, string>) => navigate(`/transactions?${new URLSearchParams(params)}`);
  const change = first ? netWorth.netWorth - first.netWorth : null;
  const assets = netWorth.breakdown.filter((b) => b.assets > 0).map((b) => ({ label: b.category, value: b.assets }));
  const liabilities = netWorth.breakdown.filter((b) => b.liabilities > 0).map((b) => ({ label: b.category, value: b.liabilities }));
  const latestSync = lastSync.map((s) => s.lastSyncAt).filter(Boolean).sort().at(-1);
  const isEmpty = netWorth.assets === 0 && netWorth.liabilities === 0;

  return (
    <>
      <section aria-labelledby="net-worth" className="mb-12 flex flex-wrap items-end gap-x-14 gap-y-6">
        <div className="min-w-0">
          <h1 id="net-worth" className="text-lg font-bold">Net worth</h1>
          <p className={clsx("num display mt-1 text-7xl sm:text-8xl lg:text-9xl", netWorth.netWorth < 0 && "text-negative")}>{moneyWhole(netWorth.netWorth)}</p>
          <p className="mt-3 text-sm text-muted">Last synced {relativeTime(latestSync)}</p>
        </div>
        <dl className="flex flex-wrap gap-x-10 gap-y-4 lg:pb-9">
          {change != null && first && (
            <HeroStat label={`Since ${date(first.date)}${first.estimated ? " (estimated)" : ""}`} tone={change < 0 ? "bad" : "good"}>
              {change > 0 && "+"}{moneyWhole(change)}
            </HeroStat>
          )}
          <HeroStat label="You own">{moneyWhole(netWorth.assets)}</HeroStat>
          <HeroStat label="You owe" tone={netWorth.liabilities > 0 ? "bad" : undefined}>{moneyWhole(netWorth.liabilities)}</HeroStat>
        </dl>
      </section>

      {isEmpty && (
        <div className="mb-10">
          <Empty title="Nothing here yet">
            Connect your banks in <Link className="text-accent underline" to="/settings">Settings</Link> or add your{" "}
            <Link className="text-accent underline" to="/debts">loans</Link>.
          </Empty>
        </div>
      )}

      {!isEmpty && <MoneyMap assets={assets} liabilities={liabilities} />}

      <div className="grid gap-x-10 gap-y-10 lg:grid-cols-3">
        <Card
          title="Net worth over time"
          className="lg:col-span-2"
          action={hasEstimate && history.length > 0 ? <span className="text-xs text-muted">Dashed: estimated from transactions</span> : undefined}
        >
          {history.length > 0 ? (
            <TrendChart data={chartRows} x="date" y="netWorth" name="Net worth" xFormatter={shortDate} dashed={{ key: "estimate", name: "Estimated" }} />
          ) : (
            <p className="py-16 text-center text-sm text-muted">A point is recorded each day you sync.</p>
          )}
        </Card>
        <Card title="Upcoming payments">
          {payments.length === 0 ? (
            <p className="text-sm text-muted">Add a car or student loan, or sync your bank, to see what's coming up.</p>
          ) : (
            <ul className="flex flex-col divide-y divide-ink/15">
              {payments.map((p) => (
                <li key={p.key} className="flex items-center gap-4 py-3">
                  <span className={clsx("display w-16 shrink-0 py-1 text-center text-xl", p.daysUntilDue <= 3 ? "bg-highlight text-on-highlight" : "bg-raised")}>
                    {shortDate(p.dueDate)}
                  </span>
                  <div className="min-w-0 flex-1">
                    <p className="truncate text-sm font-semibold">{p.name}</p>
                    <p className="text-xs text-muted">{p.estimated ? `${p.detail}, estimated` : p.detail}</p>
                  </div>
                  <div className="text-right">
                    <p className="num text-base font-bold">{money(p.amount)}</p>
                    <DueText days={p.daysUntilDue} />
                  </div>
                </li>
              ))}
            </ul>
          )}
        </Card>
      </div>

      <div className="mt-10 grid gap-x-10 gap-y-10 lg:grid-cols-2">
        <RecurringCard
          title="Utilities"
          items={utilities}
          averaged
          empty="Transactions in the Utilities category show up here."
        />
        <RecurringCard
          title="Subscriptions"
          items={subscriptions}
          empty="Transactions in the Subscriptions category show up here."
        />
      </div>

      <div className="mt-10 grid gap-x-10 gap-y-10 lg:grid-cols-3">
        <Card title="Cash flow (bank & cards)" className="lg:col-span-2" action={<span className="text-xs text-muted">Click a bar to see its transactions</span>}>
          <PairedBars
            onBarClick={(row, key) => openTransactions({ ...monthRange(String(row.month)), flow: key === "income" ? "in" : "out" })}
            data={cashFlow}
            x="month"
            xFormatter={monthLabel}
            series={[
              { key: "income", name: "Money in", color: "var(--series-3)" },
              { key: "spending", name: "Money out", color: "var(--series-2)" },
            ]}
          />
        </Card>
        <Card title="Top spending this month">
          {topCategories.length ? (
            <RankedBars
              rows={topCategories.map((c) => ({ label: c.category, value: c.amount }))}
              color="var(--series-2)"
              onSelect={(category) => openTransactions({ ...monthRange(todayStr.slice(0, 7)), flow: "out", category })}
            />
          ) : (
            <p className="text-sm text-muted">No spending recorded this month.</p>
          )}
        </Card>
      </div>

      <Card title="Recent transactions" className="mt-10" action={<Link to="/transactions" className="text-xs font-medium text-accent">View all</Link>}>
        {recent.length === 0 ? (
          <p className="text-sm text-muted">No transactions yet.</p>
        ) : (
          <ul className="flex flex-col divide-y divide-ink/15">
            {recent.map((t) => (
              <li key={t.id} className="flex items-center justify-between gap-4 py-2.5">
                <div className="min-w-0">
                  <p className="truncate text-sm">{t.description}</p>
                  <p className="text-xs text-muted">
                    {date(t.date)} · {t.account}
                    {t.category && <> · {t.category}</>}
                    {t.pending && <> · <span className="text-warn">pending</span></>}
                  </p>
                </div>
                <span className={`num shrink-0 text-sm font-medium ${t.amount > 0 ? "text-positive" : ""}`}>{amount(t.amount, t.currency)}</span>
              </li>
            ))}
          </ul>
        )}
      </Card>
    </>
  );
}

type UpcomingPayment = { key: string; name: string; detail: string; amount: number; dueDate: string; daysUntilDue: number; estimated: boolean };

/** When a payment is due, as plain text: bold when it's within 3 days (or late), muted otherwise. */
function DueText({ days }: { days: number }) {
  const text = days < 0 ? "Any day now" : days === 0 ? "Due today" : `in ${days} day${days === 1 ? "" : "s"}`;
  return <p className={`text-xs ${days <= 3 ? "font-bold text-ink" : "text-muted"}`}>{text}</p>;
}

/** Bills that recur monthly. Utilities vary, so they show the average of recent bills instead of the last one. */
function RecurringCard({ title, items, averaged = false, empty }: { title: string; items: RecurringPayment[]; averaged?: boolean; empty: string }) {
  const value = (p: RecurringPayment) => (averaged ? p.averageAmount : p.amount);
  const total = items.reduce((sum, p) => sum + value(p), 0);
  return (
    <Card
      title={title}
      action={items.length > 0 ? <span className="num text-xs text-muted">{averaged && "avg "}{money(total)}/mo</span> : undefined}
    >
      {items.length === 0 ? (
        <p className="text-sm text-muted">{empty}</p>
      ) : (
        <ul className="flex flex-col divide-y divide-ink/15">
          {items.map((p) => (
            <li key={p.name} className="flex items-center justify-between gap-3 py-2.5">
              <div className="min-w-0">
                <p className="truncate text-sm font-medium">{p.name}</p>
                <p className="text-xs text-muted">
                  Next about {date(p.nextDate)}
                  {averaged && <> · last {money(p.amount)}</>}
                </p>
              </div>
              <div className="shrink-0 text-right">
                <p className="num text-sm font-medium">{money(value(p))}</p>
                {averaged ? <p className="text-xs text-muted">{p.occurrences === 1 ? "1 bill" : `avg of ${p.occurrences} bills`}</p> : <DueText days={p.daysUntilDue} />}
              </div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

function HeroStat({ label, tone, children }: { label: string; tone?: "good" | "bad"; children: ReactNode }) {
  return (
    <div>
      <dt className="text-sm">{label}</dt>
      <dd className={clsx("num display mt-1 text-4xl", tone === "good" && "text-positive", tone === "bad" && "text-negative")}>{children}</dd>
    </div>
  );
}

type Slice = { label: string; value: number };

const blockLink =
  "group flex h-40 w-full flex-col justify-between p-4 outline-offset-2 hover:outline-[3px] hover:-outline-offset-[3px] hover:outline-ink focus-visible:outline-[3px] focus-visible:outline-ink";

/**
 * Where a net worth category lives in the app. The names are SummaryService's buckets: account types
 * (BucketFor), loan kinds, and manual asset categories, which all show on the Investments page.
 */
function categoryLink(category: string) {
  switch (category) {
    case "Cash": return "/accounts#cash";
    case "Brokerage":
    case "Retirement": return "/accounts#investments";
    case "Crypto": return "/accounts#crypto";
    case "Other": return "/accounts#other";
    case "Credit cards": return "/debts#credit-cards";
    case "Auto loans":
    case "Student loans":
    case "Other loans": return "/debts#loans";
    default: return "/investments#manual-assets";
  }
}

/**
 * What you own as solid blocks sized by value, and what you owe as striped red blocks underneath.
 * Colors cycle through five block tokens; a big share gets a bigger figure. Each block links to its category.
 */
function MoneyMap({ assets, liabilities }: { assets: Slice[]; liabilities: Slice[] }) {
  const sorted = (rows: Slice[]) => [...rows].sort((a, b) => b.value - a.value);
  const total = assets.reduce((sum, a) => sum + a.value, 0) || 1;
  return (
    <Card title="Where your money sits" className="mb-12">
      <ul className="flex flex-wrap gap-1">
        {sorted(assets).map((a, i) => {
          const big = a.value / total >= 0.3;
          const n = (i % 5) + 1;
          return (
            <li key={a.label} className="flex min-w-36" style={{ flex: `${a.value} 1 0` }}>
              <Link
                to={categoryLink(a.label)}
                title={`${a.label}: ${money(a.value)}`}
                className={blockLink}
                style={{ background: `var(--block-${n})`, color: `var(--block-${n}-ink)` }}
              >
                <span className="truncate text-sm font-semibold group-hover:underline">{a.label}</span>
                <span className={clsx("num display", big ? "text-6xl" : "text-4xl")}>{moneyWhole(a.value)}</span>
              </Link>
            </li>
          );
        })}
      </ul>
      {liabilities.length > 0 && (
        <ul className="mt-1 flex flex-wrap gap-1" aria-label="What you owe">
          {sorted(liabilities).map((l) => (
            <li key={l.label} className="flex min-w-36" style={{ flex: `${l.value} 1 0` }}>
              <Link
                to={categoryLink(l.label)}
                title={`${l.label}: ${money(l.value)}`}
                className="group flex w-full flex-wrap items-baseline justify-between gap-x-3 border-[3px] border-negative px-4 py-3 text-ink focus-visible:outline-[3px] focus-visible:outline-offset-2 focus-visible:outline-ink"
                style={{ background: "repeating-linear-gradient(135deg, var(--debt-stripe) 0 10px, var(--surface-1) 10px 20px)" }}
              >
                <span className="truncate text-sm font-semibold group-hover:underline">{l.label}</span>
                <span className="num display text-3xl text-negative">{moneyWhole(l.value)}</span>
              </Link>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
