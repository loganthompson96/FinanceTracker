import { Link } from "react-router";
import { useState } from "react";
import { api } from "../api/client";
import { useDataMutation, useDebts } from "../api/hooks";
import type { DebtCard } from "../api/types";
import { Badge, Button, Card, Empty, ErrorNote, Field, Input, PageHeader, Spinner, Stat } from "../components/ui";
import { date, money, percent } from "../lib/format";
import { useScrollToHash } from "../lib/scroll";
import { LoansSection } from "./Loans";

export function DebtsPage() {
  const { data, isPending, error } = useDebts();
  useScrollToHash(!isPending);
  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;

  const { totals, ranking, cards } = data;
  const missing = totals.cardsMissingApr;
  const owing = cards.filter((c) => c.owed > 0);
  const paidOff = cards.filter((c) => c.owed === 0);

  return (
    <>
      <PageHeader title="Debts" description="Your credit cards and loans together: what you owe, what it costs each month, and what to pay down first." />

      <div className="grid gap-4 md:grid-cols-3">
        <Card><Stat label="Total owed" value={money(totals.owed)} /></Card>
        <Card>
          <Stat
            label="Interest per month"
            value={money(totals.monthlyInterest)}
            tone={totals.monthlyInterest > 0 ? "bad" : undefined}
            sub={missing > 0 ? `Not counting ${missing} card${missing === 1 ? "" : "s"} without a rate yet` : `About ${money(totals.monthlyInterest * 12)} a year`}
          />
        </Card>
        <Card><Stat label="Monthly payments" value={money(totals.monthlyPayments)} sub="Loan payments plus what you plan to pay on cards" /></Card>
      </div>

      {ranking.length > 0 && (
        <Card title="Where an extra dollar saves the most" className="mt-4">
          <ol className="flex flex-col divide-y divide-line">
            {ranking.map((d, i) => (
              <li key={d.id} className="flex items-center justify-between gap-3 py-2.5 text-sm">
                <div className="flex min-w-0 items-center gap-2">
                  <span className="num w-5 text-muted">{i + 1}</span>
                  <span className="truncate font-medium">{d.name}</span>
                  <Badge tone={d.kind === "Card" ? "accent" : "neutral"}>{d.kind === "Card" ? "Card" : "Loan"}</Badge>
                  {i === 0 && d.apr != null && <span className="text-xs font-medium text-warn">Pay extra here first</span>}
                </div>
                <div className="flex shrink-0 items-center gap-5 text-right">
                  <span className="num w-16">{d.apr != null ? percent(d.apr) : <span className="text-muted">rate?</span>}</span>
                  <span className="num w-24 text-muted">{money(d.balance)}</span>
                  <span className="num w-28">{d.monthlyInterest != null ? `${money(d.monthlyInterest)}/mo` : "—"}</span>
                </div>
              </li>
            ))}
          </ol>
          <p className="mt-3 text-xs text-muted">
            Ranked by interest rate. After the minimum payments, extra money on the highest rate saves the most interest.
            {missing > 0 && " Cards without a rate are listed last until you add one."}
          </p>
        </Card>
      )}

      <section id="credit-cards" className="mt-8">
        <div className="mb-3">
          <h2 className="text-base font-semibold">Credit cards</h2>
          <p className="text-sm text-muted">Balances sync from your bank. Banks don't share the interest rate, so add it from your statement.</p>
        </div>
        {cards.length === 0 ? (
          <Empty title="No credit cards">Connect your cards in <Link to="/settings" className="text-accent underline">Settings</Link>.</Empty>
        ) : (
          <>
            <div className="grid gap-4 lg:grid-cols-2">
              {owing.map((c) => <CardDebt key={c.id} card={c} />)}
            </div>
            {paidOff.length > 0 && (
              <p className="mt-3 text-sm text-muted">Paid off: {paidOff.map((c) => c.name).join(", ")}</p>
            )}
          </>
        )}
      </section>

      <div id="loans" className="mt-8">
        <LoansSection />
      </div>
    </>
  );
}

const str = (n?: number) => (n != null ? String(n) : "");
const num = (v: string) => (v.trim() === "" ? null : Number(v));

function CardDebt({ card: c }: { card: DebtCard }) {
  const saved = { apr: str(c.apr), payment: str(c.monthlyPayment), promoBalance: str(c.promo?.balance), promoApr: str(c.promo?.apr ?? 0), promoEndsOn: c.promo?.endsOn ?? "" };
  const [form, setForm] = useState(saved);
  const [showPromo, setShowPromo] = useState(c.promo != null);
  const set = (patch: Partial<typeof form>) => setForm((f) => ({ ...f, ...patch }));
  const save = useDataMutation(() => api.put(`/api/debts/cards/${c.id}`, {
    apr: num(form.apr),
    monthlyPayment: num(form.payment),
    promoBalance: showPromo ? num(form.promoBalance) : null,
    promoApr: showPromo ? num(form.promoApr) ?? 0 : null,
    promoEndsOn: showPromo && form.promoEndsOn ? form.promoEndsOn : null,
  }));
  const changed = JSON.stringify(form) !== JSON.stringify(saved) || showPromo !== (c.promo != null);
  const promo = c.promo;
  const regular = c.owed - (promo?.applies ?? 0);

  return (
    <Card
      title={<span className="flex items-center gap-2">{c.name}{c.institution && <Badge>{c.institution}</Badge>}</span>}
      action={<span className="text-xs text-muted">{c.balanceAsOf ? `Synced ${date(c.balanceAsOf)}` : ""}</span>}
    >
      <div className="grid grid-cols-2 gap-4">
        <Stat
          label="Owed"
          value={money(c.owed)}
          sub={promo?.active ? `${money(promo.applies)} at ${percent(promo.apr, 0)} until ${date(promo.endsOn)}` : promo ? `Promo ended ${date(promo.endsOn)}` : undefined}
        />
        <Stat
          label="Interest per month"
          value={c.monthlyInterest != null ? money(c.monthlyInterest) : "—"}
          tone={c.monthlyInterest ? "bad" : undefined}
          sub={c.apr == null ? "Add the rate below" : promo?.active ? `on the ${money(regular)} at ${percent(c.apr)}` : `at ${percent(c.apr)} APR`}
        />
      </div>

      <form className="mt-4 flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); save.mutate(undefined); }}>
        <div className="grid grid-cols-2 gap-3">
          <Field label="APR %" hint="Regular rate, from your statement">
            {(id) => <Input id={id} type="number" step="0.01" min={0} max={100} inputMode="decimal" value={form.apr} onChange={(e) => set({ apr: e.target.value })} />}
          </Field>
          <Field label="You pay per month" hint={c.paidPerMonthRecently > 0 ? `Lately about ${money(c.paidPerMonthRecently)}` : undefined}>
            {(id) => <Input id={id} type="number" step="0.01" min={0} inputMode="decimal" value={form.payment} onChange={(e) => set({ payment: e.target.value })} />}
          </Field>
        </div>
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={showPromo} onChange={(e) => setShowPromo(e.target.checked)} />
          Part of the balance is on a 0% (or other promo) rate
        </label>
        {showPromo && (
          <div className="grid grid-cols-3 gap-3">
            <Field label="Promo balance" hint="From your statement">
              {(id) => <Input id={id} type="number" step="0.01" min={0} inputMode="decimal" value={form.promoBalance} onChange={(e) => set({ promoBalance: e.target.value })} />}
            </Field>
            <Field label="Promo APR %">
              {(id) => <Input id={id} type="number" step="0.01" min={0} max={100} inputMode="decimal" value={form.promoApr} onChange={(e) => set({ promoApr: e.target.value })} />}
            </Field>
            <Field label="Ends on">
              {(id) => <Input id={id} type="date" value={form.promoEndsOn} onChange={(e) => set({ promoEndsOn: e.target.value })} />}
            </Field>
          </div>
        )}
        <div className="flex justify-end">
          <Button type="submit" variant={changed ? "primary" : "secondary"} disabled={!changed || save.isPending}>Save</Button>
        </div>
      </form>
      <ErrorNote error={save.error} />

      <div className="mt-4 flex flex-col gap-2 rounded-lg bg-raised px-3 py-2.5 text-sm">
        {c.payoff ? (
          c.payoff.paysOff && c.payoff.payoffDate ? (
            <p>
              At {money(c.monthlyPayment)}/month it's paid off by <span className="font-medium">{date(c.payoff.payoffDate)}</span>
              {" "}({c.payoff.paymentsRemaining} payments), costing <span className="font-medium text-negative">{money(c.payoff.totalInterest)}</span> in interest.
            </p>
          ) : (
            <p className="text-negative">{c.payoff.warning ?? "That payment doesn't cover the interest, so the balance won't go down."}</p>
          )
        ) : (
          <p className="text-muted">Add the APR and what you pay each month to see when it's paid off.</p>
        )}
        {promo?.active && c.payoff && c.payoff.promoLeftWhenItEnds > 0 && c.apr != null && (
          <p className="text-warn">
            {money(c.payoff.promoLeftWhenItEnds)} of the {percent(promo.apr, 0)} balance will still be owed when the offer ends on {date(promo.endsOn)}, and then costs {percent(c.apr)}.
          </p>
        )}
        {promo?.active && c.paymentToClearBeforePromoEnds != null && (
          <p>To pay off the whole card before the {percent(promo.apr, 0)} rate ends: about <span className="font-medium">{money(c.paymentToClearBeforePromoEnds)}/month</span>.</p>
        )}
        {promo?.active && (
          <p className="text-xs text-muted">
            Payments above the minimum go to the higher-rate part first, so the promo balance shrinks last. Update it from your statement now and then.
          </p>
        )}
      </div>
    </Card>
  );
}
