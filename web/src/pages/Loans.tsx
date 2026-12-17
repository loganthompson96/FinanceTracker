import { zodResolver } from "@hookform/resolvers/zod";
import { AlertTriangle, Pencil, Plus, Trash2 } from "lucide-react";
import { useState } from "react";
import { useForm } from "react-hook-form";
import { z } from "zod";
import { api } from "../api/client";
import { useDataMutation, useLoanSchedule, useLoans } from "../api/hooks";
import type { Loan } from "../api/types";
import { TrendChart } from "../components/charts";
import { Badge, Button, Card, Empty, ErrorNote, Field, Input, Modal, Select, Spinner, Stat, TextArea } from "../components/ui";
import { date, money, moneyWhole, percent, shortDate, today } from "../lib/format";

/** Loans on the Debts page. Enter the terms once; balances, due dates and payoff are calculated, assuming on-time payments. */
export function LoansSection() {
  const { data, isPending, error } = useLoans();
  const [editing, setEditing] = useState<Loan | "new" | null>(null);
  const [viewing, setViewing] = useState<Loan | null>(null);

  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;

  return (
    <section>
      <div className="mb-3 flex items-end justify-between gap-4">
        <div>
          <h2 className="text-base font-semibold">Loans</h2>
          <p className="text-sm text-muted">Balances are estimated from your terms, assuming each payment is made on time.</p>
        </div>
        <Button variant="primary" onClick={() => setEditing("new")}><Plus className="size-4" />Add loan</Button>
      </div>
      {data.length === 0 ? (
        <Empty title="No loans yet">Add your car loan and each student loan with the balance from your latest statement.</Empty>
      ) : (
        <div className="grid gap-4 lg:grid-cols-2">
          {data.map((l) => <LoanCard key={l.id} loan={l} onEdit={() => setEditing(l)} onView={() => setViewing(l)} />)}
        </div>
      )}
      <Modal open={editing !== null} onClose={() => setEditing(null)} title={editing === "new" ? "Add loan" : "Edit loan"}>
        {editing !== null && <LoanForm loan={editing === "new" ? undefined : editing} onDone={() => setEditing(null)} />}
      </Modal>
      <Modal open={viewing !== null} onClose={() => setViewing(null)} title={viewing?.name ?? ""} wide>
        {viewing && <LoanDetail loan={viewing} />}
      </Modal>
    </section>
  );
}

function LoanCard({ loan: l, onEdit, onView }: { loan: Loan; onEdit: () => void; onView: () => void }) {
  const remove = useDataMutation(() => api.del(`/api/loans/${l.id}`));
  return (
    <Card
      title={<span className="flex items-center gap-2">{l.name}<Badge tone="accent">{l.kind === "Auto" ? "Auto" : l.kind === "Student" ? "Student" : "Loan"}</Badge></span>}
      action={
        <div className="flex gap-1">
          <Button size="sm" variant="ghost" onClick={onEdit} aria-label="Edit"><Pencil className="size-3.5" /></Button>
          <Button size="sm" variant="ghost" aria-label="Delete"
            onClick={() => confirm(`Delete ${l.name}?`) && remove.mutate(undefined)}><Trash2 className="size-3.5" /></Button>
        </div>
      }
    >
      <div className="grid grid-cols-2 gap-4">
        <Stat label="Balance (est.)" value={money(l.estimatedBalance)} sub={`${money(l.currentBalance)} on ${date(l.balanceAsOf)}`} />
        <Stat label="Next payment" value={money(l.monthlyPayment + l.extraMonthlyPayment)}
          sub={`${date(l.nextDueDate)} · ${l.daysUntilDue === 0 ? "due today" : `in ${l.daysUntilDue} days`}`} />
      </div>
      {l.percentPaid != null && (
        <div className="mt-4">
          <div className="mb-1 flex justify-between text-xs text-muted"><span>Paid off</span><span className="num">{percent(l.percentPaid, 1)}</span></div>
          <div className="h-2 rounded-full bg-raised"><div className="h-2 rounded-full bg-[var(--series-3)]" style={{ width: `${l.percentPaid}%` }} /></div>
        </div>
      )}
      <dl className="mt-4 grid grid-cols-3 gap-3 text-sm">
        <div><dt className="text-xs text-muted">APR</dt><dd className="num font-medium">{percent(l.apr)}</dd></div>
        <div><dt className="text-xs text-muted">Payoff</dt><dd className="font-medium">{l.payoffDate ? date(l.payoffDate) : "—"}</dd></div>
        <div><dt className="text-xs text-muted">Interest left</dt><dd className="num font-medium">{moneyWhole(l.interestRemaining)}</dd></div>
        <div><dt className="text-xs text-muted">Payments left</dt><dd className="num font-medium">{l.paymentsRemaining}</dd></div>
        <div><dt className="text-xs text-muted">This month's interest</dt><dd className="num font-medium">{money(l.monthlyInterest)}</dd></div>
        <div><dt className="text-xs text-muted">Toward principal</dt><dd className="num font-medium">{l.nextPayment ? money(l.nextPayment.principal) : "—"}</dd></div>
      </dl>
      {l.warning && (
        <p className="mt-3 flex items-start gap-2 rounded-lg bg-warn/10 px-3 py-2 text-xs text-warn"><AlertTriangle className="size-4 shrink-0" />{l.warning}</p>
      )}
      <ErrorNote error={remove.error} />
      <Button className="mt-4 w-full" onClick={onView}>Payoff schedule & what-if</Button>
    </Card>
  );
}

function LoanDetail({ loan }: { loan: Loan }) {
  const [extra, setExtra] = useState(loan.extraMonthlyPayment);
  const { data, isPending, error } = useLoanSchedule(loan.id, extra);
  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;

  const chart = [{ date: today(), balance: loan.estimatedBalance }, ...data.schedule.map((r) => ({ date: r.dueDate, balance: r.remainingBalance }))];
  return (
    <div className="flex flex-col gap-5">
      <Field label={`Extra each month: ${money(extra)}`} hint="Drag to see how extra principal changes your payoff.">
        {(id) => (
          <input id={id} type="range" min={0} max={Math.max(1000, Math.ceil(loan.monthlyPayment * 2 / 50) * 50)} step={25}
            value={extra} onChange={(e) => setExtra(Number(e.target.value))} className="w-full accent-[var(--accent)]" />
        )}
      </Field>
      <div className="grid gap-4 sm:grid-cols-4">
        <Stat label="Payoff" value={data.withExtra.payoffDate ? date(data.withExtra.payoffDate) : "Never"} />
        <Stat label="Total interest" value={moneyWhole(data.withExtra.totalInterest)} />
        <Stat label="Interest saved" value={moneyWhole(data.interestSaved)} tone={data.interestSaved > 0 ? "good" : undefined} />
        <Stat label="Months saved" value={data.monthsSaved} tone={data.monthsSaved > 0 ? "good" : undefined} />
      </div>
      {data.withExtra.warning && <p className="rounded-lg bg-warn/10 px-3 py-2 text-sm text-warn">{data.withExtra.warning}</p>}
      {data.schedule.length > 0 && <TrendChart data={chart} x="date" y="balance" name="Remaining balance" xFormatter={shortDate} height={200} />}
      <div className="max-h-80 overflow-auto rounded-lg border border-line">
        <table className="w-full text-sm">
          <thead className="sticky top-0 bg-card">
            <tr className="border-b border-line text-left text-xs text-muted">
              <th className="px-3 py-2 font-medium">#</th>
              <th className="px-3 py-2 font-medium">Due</th>
              <th className="px-3 py-2 text-right font-medium">Payment</th>
              <th className="px-3 py-2 text-right font-medium">Interest</th>
              <th className="px-3 py-2 text-right font-medium">Principal</th>
              <th className="px-3 py-2 text-right font-medium">Balance</th>
            </tr>
          </thead>
          <tbody className="num divide-y divide-line">
            {data.schedule.map((r) => (
              <tr key={r.number}>
                <td className="px-3 py-1.5 text-muted">{r.number}</td>
                <td className="px-3 py-1.5">{date(r.dueDate)}</td>
                <td className="px-3 py-1.5 text-right">{money(r.payment)}</td>
                <td className="px-3 py-1.5 text-right">{money(r.interest)}</td>
                <td className="px-3 py-1.5 text-right">{money(r.principal)}</td>
                <td className="px-3 py-1.5 text-right font-medium">{money(r.remainingBalance)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}

const money0 = (max: number) => z.coerce.number<string>({ error: "Enter a number" }).min(0, "Can't be negative").max(max);

const loanSchema = z.object({
  name: z.string().trim().min(1, "Required").max(120),
  lender: z.string().trim().max(120).optional(),
  kind: z.enum(["Auto", "Student", "Other"]),
  currentBalance: money0(100_000_000),
  balanceAsOf: z.string().refine((v) => !v || v <= today(), "Can't be in the future"),
  originalAmount: z.string().optional().transform((v) => (v ? Number(v) : null)).refine((v) => v == null || (!Number.isNaN(v) && v >= 0), "Enter a number"),
  apr: money0(100),
  monthlyPayment: money0(10_000_000).refine((v) => v > 0, "Required"),
  extraMonthlyPayment: money0(10_000_000),
  dueDay: z.coerce.number<string>().int().min(1, "1–31").max(31, "1–31"),
  notes: z.string().max(2000).optional(),
});

function LoanForm({ loan, onDone }: { loan?: Loan; onDone: () => void }) {
  const { register, handleSubmit, formState: { errors } } = useForm<z.input<typeof loanSchema>, unknown, z.output<typeof loanSchema>>({
    resolver: zodResolver(loanSchema),
    defaultValues: {
      name: loan?.name ?? "",
      lender: loan?.lender ?? "",
      kind: loan?.kind ?? "Auto",
      currentBalance: String(loan?.estimatedBalance ?? ""),
      balanceAsOf: today(),
      originalAmount: loan?.originalAmount != null ? String(loan.originalAmount) : "",
      apr: String(loan?.apr ?? ""),
      monthlyPayment: String(loan?.monthlyPayment ?? ""),
      extraMonthlyPayment: String(loan?.extraMonthlyPayment ?? 0),
      dueDay: String(loan?.dueDay ?? 1),
      notes: loan?.notes ?? "",
    },
  });
  const save = useDataMutation((values: z.output<typeof loanSchema>) =>
    loan ? api.put(`/api/loans/${loan.id}`, values) : api.post("/api/loans", values));

  return (
    <form onSubmit={handleSubmit((v) => save.mutate(v, { onSuccess: onDone }))} className="flex flex-col gap-4" noValidate>
      <div className="grid grid-cols-2 gap-3">
        <Field label="Name" error={errors.name?.message}>{(id) => <Input id={id} placeholder="e.g. Car loan" {...register("name")} />}</Field>
        <Field label="Type">
          {(id) => (
            <Select id={id} {...register("kind")}>
              <option value="Auto">Auto loan</option>
              <option value="Student">Student loan</option>
              <option value="Other">Other</option>
            </Select>
          )}
        </Field>
        <Field label="Lender / servicer">{(id) => <Input id={id} {...register("lender")} />}</Field>
        <Field label="Original amount" hint="Optional, for progress" error={errors.originalAmount?.message}>
          {(id) => <Input id={id} type="number" step="0.01" inputMode="decimal" {...register("originalAmount")} />}
        </Field>
        <Field label="Current balance" error={errors.currentBalance?.message}>
          {(id) => <Input id={id} type="number" step="0.01" inputMode="decimal" {...register("currentBalance")} />}
        </Field>
        <Field label="Balance as of" hint="Statement date" error={errors.balanceAsOf?.message}>
          {(id) => <Input id={id} type="date" max={today()} {...register("balanceAsOf")} />}
        </Field>
        <Field label="APR %" error={errors.apr?.message}>{(id) => <Input id={id} type="number" step="0.001" inputMode="decimal" {...register("apr")} />}</Field>
        <Field label="Due day of month" error={errors.dueDay?.message}>{(id) => <Input id={id} type="number" min={1} max={31} {...register("dueDay")} />}</Field>
        <Field label="Monthly payment" error={errors.monthlyPayment?.message}>
          {(id) => <Input id={id} type="number" step="0.01" inputMode="decimal" {...register("monthlyPayment")} />}
        </Field>
        <Field label="Extra principal / month" error={errors.extraMonthlyPayment?.message}>
          {(id) => <Input id={id} type="number" step="0.01" inputMode="decimal" {...register("extraMonthlyPayment")} />}
        </Field>
      </div>
      <Field label="Notes">{(id) => <TextArea id={id} rows={2} className="font-sans text-sm" {...register("notes")} />}</Field>
      <ErrorNote error={save.error} />
      <Button type="submit" variant="primary" disabled={save.isPending}>{loan ? "Save" : "Add loan"}</Button>
    </form>
  );
}
