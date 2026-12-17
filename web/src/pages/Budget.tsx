import { zodResolver } from "@hookform/resolvers/zod";
import { clsx } from "clsx";
import { ChevronLeft, ChevronRight, ClipboardPaste, Pencil, Plus, Trash2 } from "lucide-react";
import { useState } from "react";
import { useForm, useWatch } from "react-hook-form";
import { z } from "zod";
import { api } from "../api/client";
import { useBudget, useCategories, useDataMutation } from "../api/hooks";
import type { Budget, BudgetDueRule, BudgetLine, BudgetParseResult, SafeToSpend } from "../api/types";
import { Badge, Button, Card, Empty, ErrorNote, Field, Input, Modal, PageHeader, Select, Spinner, Stat, TextArea } from "../components/ui";
import { date, money, monthLabel, shortDate, today } from "../lib/format";

const shiftMonth = (month: string, by: number) => {
  const [y, m] = month.split("-").map(Number);
  const d = new Date(y!, m! - 1 + by, 1);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}`;
};

const monthName = (month: string) => new Date(`${month}-01T00:00:00`).toLocaleDateString("en-US", { month: "long", year: "numeric" });

export function BudgetPage() {
  const [month, setMonth] = useState(() => today().slice(0, 7));
  const { data, isPending, error } = useBudget(month);
  const [editing, setEditing] = useState<BudgetLine | "new" | null>(null);
  const [importing, setImporting] = useState(false);

  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;

  const income = data.items.filter((i) => i.kind === "Income");
  const expenses = data.items.filter((i) => i.kind === "Expense");
  const isCurrent = month === today().slice(0, 7);

  return (
    <>
      <PageHeader
        title="Budget"
        description="What you plan to spend each month, next to what your accounts show."
        actions={
          <>
            <div className="flex items-center gap-1">
              <Button size="sm" variant="ghost" aria-label="Previous month" onClick={() => setMonth(shiftMonth(month, -1))}><ChevronLeft className="size-4" /></Button>
              <span className="w-32 text-center text-sm font-medium">{monthName(month)}</span>
              <Button size="sm" variant="ghost" aria-label="Next month" onClick={() => setMonth(shiftMonth(month, 1))}><ChevronRight className="size-4" /></Button>
            </div>
            <Button onClick={() => setImporting(true)}><ClipboardPaste className="size-4" />Paste budget</Button>
            <Button variant="primary" onClick={() => setEditing("new")}><Plus className="size-4" />Add line</Button>
          </>
        }
      />

      {data.items.length === 0 ? (
        <Empty title="No budget yet">
          Paste the budget you keep in your notes (lines like <code>Rent = 2100</code> and <code>Rent due end of month</code>), or add lines one at a time.
          <div className="mt-4"><Button variant="primary" onClick={() => setImporting(true)}><ClipboardPaste className="size-4" />Paste budget</Button></div>
        </Empty>
      ) : (
        <>
          <Totals data={data} income={income} expenses={expenses} />
          <div className="mt-4 grid gap-4 lg:grid-cols-3">
            <div className="flex flex-col gap-4 lg:col-span-2">
              <LinesCard title="Income" lines={income} averageMonths={data.averageMonths} onEdit={setEditing} isCurrent={isCurrent} />
              <LinesCard title="Expenses" lines={expenses} averageMonths={data.averageMonths} onEdit={setEditing} isCurrent={isCurrent} />
            </div>
            <div className="flex flex-col gap-4">
              {data.safeToSpend && <SafeToSpendCard safe={data.safeToSpend} cadence={data.pay?.cadence} />}
              <Unbudgeted data={data} />
            </div>
          </div>
        </>
      )}

      <Modal open={editing !== null} onClose={() => setEditing(null)} title={editing === "new" ? "Add budget line" : "Edit budget line"}>
        {editing !== null && <LineForm line={editing === "new" ? undefined : editing} onDone={() => setEditing(null)} />}
      </Modal>
      <Modal open={importing} onClose={() => setImporting(false)} title="Paste your budget" wide>
        {importing && <ImportForm hasBudget={data.items.length > 0} onDone={() => setImporting(false)} />}
      </Modal>
    </>
  );
}

function Totals({ data, income, expenses }: { data: Budget; income: BudgetLine[]; expenses: BudgetLine[] }) {
  const sum = (lines: BudgetLine[], f: (l: BudgetLine) => number | undefined) => lines.reduce((s, l) => s + (f(l) ?? 0), 0);
  const plannedIn = sum(income, (l) => l.amount);
  const plannedOut = sum(expenses, (l) => l.amount);
  const actualIn = sum(income, (l) => l.actual);
  const actualOut = sum(expenses, (l) => l.actual) + data.unbudgeted.reduce((s, u) => s + u.actual, 0);
  return (
    <div className="grid gap-4 md:grid-cols-3">
      <Card><Stat label="Planned left over" value={money(plannedIn - plannedOut)} tone={plannedIn - plannedOut < 0 ? "bad" : "good"} sub={`${money(plannedIn)} in − ${money(plannedOut)} out`} /></Card>
      <Card><Stat label="Money in this month" value={money(actualIn)} sub={`of ${money(plannedIn)} planned`} /></Card>
      <Card><Stat label="Money out this month" value={money(actualOut)} tone={actualOut > plannedOut ? "bad" : undefined} sub={`of ${money(plannedOut)} planned, including spending outside the budget`} /></Card>
    </div>
  );
}

type Row = { type: "group"; group: string; lines: BudgetLine[] } | { type: "line"; line: BudgetLine };

/** Lines in budget order, with grouped lines (e.g. Utilities) gathered under a subtotal row where the group first appears. */
function LinesCard({ title, lines, averageMonths, onEdit, isCurrent }: { title: string; lines: BudgetLine[]; averageMonths: string[]; onEdit: (l: BudgetLine) => void; isCurrent: boolean }) {
  if (lines.length === 0) return null;
  const rows: Row[] = [];
  for (const line of lines) {
    const existing = line.group ? rows.find((r) => r.type === "group" && r.group === line.group) : undefined;
    if (existing?.type === "group") existing.lines.push(line);
    else rows.push(line.group ? { type: "group", group: line.group, lines: [line] } : { type: "line", line });
  }
  const avgLabel = averageMonths.length ? `Avg (${averageMonths.map(monthLabel).join(", ")})` : "Avg";

  return (
    <Card title={title}>
      <div className="overflow-x-auto">
        <table className="w-full text-sm">
          <thead>
            <tr className="border-b border-line text-left text-xs text-muted">
              <th className="py-2 pr-3 font-medium">Line</th>
              <th className="py-2 pr-3 font-medium">Due</th>
              <th className="py-2 pr-3 text-right font-medium">Planned</th>
              <th className="py-2 pr-3 text-right font-medium">Actual</th>
              <th className="py-2 pr-3 text-right font-medium" title={averageMonths.length ? undefined : "Needs a full month of data"}>{avgLabel}</th>
              <th className="py-2"><span className="sr-only">Actions</span></th>
            </tr>
          </thead>
          <tbody className="divide-y divide-line">
            {rows.map((r) =>
              r.type === "group" ? (
                <GroupRows key={`g-${r.group}`} group={r.group} lines={r.lines} onEdit={onEdit} isCurrent={isCurrent} />
              ) : (
                <LineRow key={r.line.id} line={r.line} onEdit={onEdit} isCurrent={isCurrent} />
              ),
            )}
          </tbody>
        </table>
      </div>
    </Card>
  );
}

function GroupRows({ group, lines, onEdit, isCurrent }: { group: string; lines: BudgetLine[]; onEdit: (l: BudgetLine) => void; isCurrent: boolean }) {
  const planned = lines.reduce((s, l) => s + l.amount, 0);
  const linked = lines.filter((l) => l.actual != null);
  const actual = linked.length ? linked.reduce((s, l) => s + (l.actual ?? 0), 0) : undefined;
  const withAvg = lines.filter((l) => l.average != null);
  const average = withAvg.length ? withAvg.reduce((s, l) => s + (l.average ?? 0), 0) : undefined;
  return (
    <>
      <tr className="bg-raised/50">
        <td className="py-2 pr-3 font-semibold" colSpan={2}>{group}</td>
        <td className="num py-2 pr-3 text-right font-semibold">{money(planned)}</td>
        <td className="py-2 pr-3 text-right font-semibold"><Actual kind={lines[0]!.kind} actual={actual} planned={planned} /></td>
        <td className="num py-2 pr-3 text-right font-semibold text-muted">{average != null ? money(average) : "—"}</td>
        <td />
      </tr>
      {lines.map((l) => <LineRow key={l.id} line={l} onEdit={onEdit} isCurrent={isCurrent} indent />)}
    </>
  );
}

const dueText = (l: Pick<BudgetLine, "dueRule" | "dueDay">) =>
  l.dueRule === "EndOfMonth" ? "End of month" : l.dueRule === "DayAfterPayday" ? "Day after payday" : l.dueRule === "DayOfMonth" ? `The ${ordinal(l.dueDay ?? 1)}` : "";

const ordinal = (n: number) => `${n}${n % 10 === 1 && n !== 11 ? "st" : n % 10 === 2 && n !== 12 ? "nd" : n % 10 === 3 && n !== 13 ? "rd" : "th"}`;

const linkText = (l: { category?: string; match?: string }) =>
  l.category && l.match ? `${l.category} · “${l.match}”` : l.category ? l.category : l.match ? `“${l.match}”` : "Not linked to transactions";

function LineRow({ line: l, onEdit, isCurrent, indent }: { line: BudgetLine; onEdit: (l: BudgetLine) => void; isCurrent: boolean; indent?: boolean }) {
  const remove = useDataMutation(() => api.del(`/api/budget/items/${l.id}`));
  const showPaid = isCurrent && l.nextDue && l.dueDate === l.nextDue;
  return (
    <tr>
      <td className={clsx("py-2.5 pr-3", indent && "pl-4")}>
        <p className="font-medium">{l.name}</p>
        <p className="text-xs text-muted">{linkText(l)}{l.note && <> · {l.note}</>}</p>
      </td>
      <td className="py-2.5 pr-3 text-xs">
        {l.dueRule !== "None" && (
          <>
            <p>{l.dueDate ? shortDate(l.dueDate) : dueText(l)}</p>
            {showPaid && (l.paid ? <Badge tone="good">Paid</Badge> : <span className="text-muted">{dueText(l)}</span>)}
          </>
        )}
      </td>
      <td className="num py-2.5 pr-3 text-right">{money(l.amount)}</td>
      <td className="py-2.5 pr-3 text-right"><Actual kind={l.kind} actual={l.actual} planned={l.amount} /></td>
      <td className="num py-2.5 pr-3 text-right text-muted">{l.average != null ? money(l.average) : "—"}</td>
      <td className="py-2.5 text-right whitespace-nowrap">
        <Button size="sm" variant="ghost" aria-label={`Edit ${l.name}`} onClick={() => onEdit(l)}><Pencil className="size-3.5" /></Button>
        <Button size="sm" variant="ghost" aria-label={`Delete ${l.name}`} onClick={() => confirm(`Delete ${l.name}?`) && remove.mutate(undefined)}><Trash2 className="size-3.5" /></Button>
      </td>
    </tr>
  );
}

/** Actual amount with a bar against the plan: red when spending goes over, amber when income falls short. */
function Actual({ kind, actual, planned }: { kind: BudgetLine["kind"]; actual?: number; planned: number }) {
  if (actual == null) return <span className="text-muted">—</span>;
  const over = kind === "Expense" ? actual > planned + 0.005 : false;
  const short = kind === "Income" && actual < planned - 0.005;
  const pct = planned > 0 ? Math.min(100, (actual / planned) * 100) : actual > 0 ? 100 : 0;
  return (
    <div className="ml-auto flex w-28 flex-col items-end gap-1">
      <span className={clsx("num", over && "font-medium text-negative")}>{money(actual)}</span>
      <div className="h-1 w-full rounded-full bg-raised">
        <div className={clsx("h-1 rounded-full", over ? "bg-negative" : short ? "bg-warn" : "bg-[var(--series-3)]")} style={{ width: `${pct}%` }} />
      </div>
    </div>
  );
}

function SafeToSpendCard({ safe, cadence }: { safe: SafeToSpend; cadence?: string }) {
  const due = safe.bills.filter((b) => !b.paid).reduce((s, b) => s + b.amount, 0);
  return (
    <Card title="Safe to spend until payday">
      <Stat label={`Until ${date(safe.nextPayday)}${cadence ? ` · paid ${cadence.toLowerCase()}` : ""}`} value={money(safe.amount)} tone={safe.amount < 0 ? "bad" : "good"} />
      <dl className="mt-4 flex flex-col gap-1.5 text-sm">
        <div className="flex justify-between"><dt className="text-muted">Checking balance</dt><dd className="num">{money(safe.checkingBalance)}</dd></div>
        <div className="flex justify-between"><dt className="text-muted">Bills due before payday</dt><dd className="num">−{money(due)}</dd></div>
      </dl>
      {safe.bills.length > 0 && (
        <ul className="mt-3 flex flex-col divide-y divide-line border-t border-line">
          {safe.bills.map((b) => (
            <li key={b.id} className="flex items-center justify-between gap-3 py-2 text-sm">
              <span className={clsx(b.paid && "text-muted line-through")}>{b.name}<span className="ml-2 text-xs text-muted">{shortDate(b.dueDate)}</span></span>
              <span className="flex items-center gap-2">{b.paid && <Badge tone="good">Paid</Badge>}<span className="num">{money(b.amount)}</span></span>
            </li>
          ))}
        </ul>
      )}
      <p className="mt-3 text-xs text-muted">Doesn't count credit card balances or spending without a due date. A bill counts as paid when a matching payment shows up in the 10 days before it's due.</p>
    </Card>
  );
}

function Unbudgeted({ data }: { data: Budget }) {
  if (data.unbudgeted.length === 0) return null;
  return (
    <Card title="Spending outside your budget">
      <ul className="flex flex-col divide-y divide-line">
        {data.unbudgeted.map((u) => (
          <li key={u.category} className="flex items-center justify-between gap-3 py-2 text-sm">
            <span>{u.category}</span>
            <span className="text-right">
              <span className="num block">{money(u.actual)}</span>
              {u.average != null && <span className="num block text-xs text-muted">avg {money(u.average)}</span>}
            </span>
          </li>
        ))}
      </ul>
      <p className="mt-3 text-xs text-muted">Bank and card spending that no budget line covers. Link a line to a category to move it into the budget.</p>
    </Card>
  );
}

const lineSchema = z.object({
  name: z.string().trim().min(1, "Required").max(120),
  kind: z.enum(["Income", "Expense"]),
  amount: z.coerce.number<string>({ error: "Enter a number" }).min(0, "Can't be negative").max(10_000_000),
  group: z.string().trim().max(60),
  category: z.string().max(60),
  match: z.string().trim().max(120),
  dueRule: z.enum(["None", "DayOfMonth", "EndOfMonth", "DayAfterPayday"]),
  dueDay: z.string(),
  note: z.string().trim().max(500),
}).refine((v) => v.dueRule !== "DayOfMonth" || (Number(v.dueDay) >= 1 && Number(v.dueDay) <= 31), { path: ["dueDay"], message: "1–31" });

function LineForm({ line, onDone }: { line?: BudgetLine; onDone: () => void }) {
  const categories = useCategories();
  const { register, handleSubmit, control, formState: { errors } } = useForm<z.input<typeof lineSchema>, unknown, z.output<typeof lineSchema>>({
    resolver: zodResolver(lineSchema),
    defaultValues: {
      name: line?.name ?? "",
      kind: line?.kind ?? "Expense",
      amount: line ? String(line.amount) : "",
      group: line?.group ?? "",
      category: line?.category ?? "",
      match: line?.match ?? "",
      dueRule: line?.dueRule ?? "None",
      dueDay: line?.dueDay != null ? String(line.dueDay) : "",
      note: line?.note ?? "",
    },
  });
  const save = useDataMutation((v: z.output<typeof lineSchema>) => {
    const body = {
      ...v,
      group: v.group || null, category: v.category || null, match: v.match || null, note: v.note || null,
      dueDay: v.dueRule === "DayOfMonth" ? Number(v.dueDay) : null,
    };
    return line ? api.put(`/api/budget/items/${line.id}`, body) : api.post("/api/budget/items", body);
  });
  const kind = useWatch({ control, name: "kind" });
  const dueRule: BudgetDueRule = useWatch({ control, name: "dueRule" });

  return (
    <form onSubmit={handleSubmit((v) => save.mutate(v, { onSuccess: onDone }))} className="flex flex-col gap-4" noValidate>
      <div className="grid grid-cols-2 gap-3">
        <Field label="Name" error={errors.name?.message}>{(id) => <Input id={id} placeholder="e.g. Rent" {...register("name")} />}</Field>
        <Field label="Type">
          {(id) => (
            <Select id={id} {...register("kind")}>
              <option value="Expense">Expense</option>
              <option value="Income">Income</option>
            </Select>
          )}
        </Field>
        <Field label="Planned per month" error={errors.amount?.message}>
          {(id) => <Input id={id} type="number" step="0.01" inputMode="decimal" {...register("amount")} />}
        </Field>
        <Field label="Group" hint="Optional, e.g. Utilities">{(id) => <Input id={id} {...register("group")} />}</Field>
        <Field label="Category" hint="Counts transactions in it">
          {(id) => (
            <Select id={id} {...register("category")}>
              <option value="">None</option>
              {categories.data?.map((c) => <option key={c} value={c}>{c}</option>)}
            </Select>
          )}
        </Field>
        <Field label="Description contains" hint="e.g. ZELLE TO SAM">{(id) => <Input id={id} {...register("match")} />}</Field>
        {kind === "Expense" && (
          <Field label="Due">
            {(id) => (
              <Select id={id} {...register("dueRule")}>
                <option value="None">No set date</option>
                <option value="DayOfMonth">Day of the month</option>
                <option value="EndOfMonth">End of month</option>
                <option value="DayAfterPayday">Day after payday</option>
              </Select>
            )}
          </Field>
        )}
        {kind === "Expense" && dueRule === "DayOfMonth" && (
          <Field label="Day" error={errors.dueDay?.message}>{(id) => <Input id={id} type="number" min={1} max={31} {...register("dueDay")} />}</Field>
        )}
      </div>
      <p className="text-xs text-muted">Actuals add up bank and card transactions that match the category and the text (whichever you fill in). Leave both empty to plan without tracking.</p>
      <Field label="Note">{(id) => <Input id={id} {...register("note")} />}</Field>
      <ErrorNote error={save.error} />
      <Button type="submit" variant="primary" disabled={save.isPending}>{line ? "Save" : "Add line"}</Button>
    </form>
  );
}

const PLACEHOLDER = `Income:
Salary = 3800 [Income: PAYROLL]

Bills:
Rent = 1850 [Housing]
Utilities = 200
Phone = 45

Utilities:
WiFi $40 [Utilities: Netcom]
Water $60

Due dates:
Rent due end of month
Phone due the 17th`;

function ImportForm({ hasBudget, onDone }: { hasBudget: boolean; onDone: () => void }) {
  const [text, setText] = useState("");
  const [replace, setReplace] = useState(true);
  const [preview, setPreview] = useState<BudgetParseResult>();
  const parse = useDataMutation((t: string) => api.post<BudgetParseResult>("/api/budget/parse", { text: t }));
  const save = useDataMutation(() => api.post<{ imported: number; warnings: string[] }>("/api/budget/import", { text, replace }));

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted">
        Write it the way you would in your notes. Sections ending in <code>:</code> say what follows (Income, Bills, Due dates); a section named after a bill
        breaks it into a group. Add <code>[Category]</code>, <code>[Category: text]</code>, <code>[match: text]</code> or <code>[group: name]</code> at the end
        of a line to link it to transactions.
      </p>
      <TextArea rows={14} value={text} placeholder={PLACEHOLDER} onChange={(e) => { setText(e.target.value); setPreview(undefined); }} aria-label="Budget text" />
      {preview && (
        <div className="max-h-64 overflow-y-auto rounded-lg border border-line">
          <table className="w-full text-sm">
            <tbody className="divide-y divide-line">
              {preview.items.map((i, n) => (
                <tr key={n}>
                  <td className="px-3 py-1.5">{i.group && <span className="text-muted">{i.group} › </span>}{i.name}</td>
                  <td className="px-3 py-1.5 text-xs text-muted">{i.kind === "Income" ? "Income" : linkText(i)}</td>
                  <td className="px-3 py-1.5 text-xs">{i.dueRule !== "None" && dueText(i)}</td>
                  <td className="num px-3 py-1.5 text-right">{money(i.amount)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {preview && preview.warnings.length > 0 && (
        <ul className="list-disc pl-5 text-sm text-warn">{preview.warnings.map((w) => <li key={w}>{w}</li>)}</ul>
      )}
      {hasBudget && (
        <label className="flex items-center gap-2 text-sm">
          <input type="checkbox" checked={replace} onChange={(e) => setReplace(e.target.checked)} />
          Replace my current budget (otherwise these lines are added to it)
        </label>
      )}
      <ErrorNote error={parse.error ?? save.error} />
      <div className="flex justify-end gap-2">
        <Button disabled={!text.trim() || parse.isPending} onClick={() => parse.mutate(text, { onSuccess: setPreview })}>Preview</Button>
        <Button variant="primary" disabled={!preview || preview.items.length === 0 || save.isPending} onClick={() => save.mutate(undefined, { onSuccess: onDone })}>
          Save {preview ? `${preview.items.length} lines` : ""}
        </Button>
      </div>
    </div>
  );
}
