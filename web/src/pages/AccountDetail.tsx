import { ArrowLeft } from "lucide-react";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { api } from "../api/client";
import { useAccount, useDataMutation, type TransactionFilter } from "../api/hooks";
import { ACCOUNT_TYPES, type AccountDetail, type AccountType } from "../api/types";
import { TrendChart } from "../components/charts";
import { HoldingsTable } from "../components/HoldingsTable";
import { TransactionsTable } from "../components/TransactionsTable";
import { Button, Card, ErrorNote, Field, Input, PageHeader, Select, Spinner, Stat, Success } from "../components/ui";
import { ACCOUNT_TYPE_LABEL, money, relativeTime, shortDate } from "../lib/format";

export function AccountDetailPage() {
  const { id = "" } = useParams();
  const { data, isPending, error } = useAccount(id);
  const [filter, setFilter] = useState<TransactionFilter>({ accountId: id, page: 1, pageSize: 25 });

  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;

  return (
    <>
      <Link to="/accounts" className="mb-3 inline-flex items-center gap-1 text-sm text-muted hover:text-ink"><ArrowLeft className="size-4" />Accounts</Link>
      <PageHeader title={data.name} description={`${data.institution ?? ""} · ${ACCOUNT_TYPE_LABEL[data.type]} · updated ${relativeTime(data.balanceAsOf)}`} />
      <div className="grid gap-x-10 gap-y-8 lg:grid-cols-3">
        <Card>
          <Stat label={data.includePending && pendingSupported(data.type) ? "Balance (incl. pending)" : "Balance"} value={money(data.balance)}
            tone={data.balance < 0 ? "bad" : undefined} />
          <PendingBreakdown account={data} />
        </Card>
        <Card title="Balance history" className="lg:col-span-2">
          {data.history.length > 1 ? (
            <TrendChart data={data.history} x="date" y="balance" name="Balance" xFormatter={shortDate} height={180} />
          ) : (
            <p className="py-10 text-center text-sm text-muted">History builds up with each daily sync.</p>
          )}
        </Card>
      </div>
      {data.holdings.length > 0 && (
        <Card title="Holdings" className="mt-10"><HoldingsTable holdings={data.holdings} /></Card>
      )}
      <Card title="Transactions" className="mt-10">
        <TransactionsTable filter={filter} onPage={(page) => setFilter((f) => ({ ...f, page }))} onSort={(s) => setFilter((f) => ({ ...f, sort: s.key, dir: s.dir, page: 1 }))} showAccount={false} />
      </Card>
      <AccountSettings account={data} />
    </>
  );
}

const pendingSupported = (type: AccountType) => type === "Checking" || type === "Savings";

function PendingBreakdown({ account: a }: { account: AccountDetail }) {
  const toggle = useDataMutation(() => api.patch(`/api/accounts/${a.id}`, { includePending: !a.includePending }));
  if (!pendingSupported(a.type)) {
    return a.availableBalance != null ? <p className="mt-2 text-xs text-muted">Available {money(a.availableBalance)}</p> : null;
  }
  const pending = a.availableBalance != null ? a.availableBalance - a.postedBalance : (a.pendingAmount ?? 0);
  return (
    <div className="mt-4 border-t border-line pt-3">
      <dl className="num grid grid-cols-2 gap-y-1 text-sm">
        <dt className="text-muted">Posted</dt><dd className="text-right">{money(a.postedBalance)}</dd>
        <dt className="text-muted">Pending</dt>
        <dd className={`text-right ${pending > 0 ? "text-positive" : pending < 0 ? "text-negative" : ""}`}>{pending > 0 ? "+" : ""}{money(pending)}</dd>
        {a.availableBalance != null && <><dt className="text-muted">Available</dt><dd className="text-right font-medium">{money(a.availableBalance)}</dd></>}
      </dl>
      <label className="mt-3 flex items-center gap-2 text-sm">
        <input type="checkbox" checked={a.includePending} disabled={toggle.isPending} onChange={() => toggle.mutate(undefined)} />
        Count pending deposits &amp; charges
        {toggle.isPending && <span className="text-xs text-muted">Saving…</span>}
        {toggle.isSuccess && <span className="text-xs font-medium text-positive">Saved</span>}
      </label>
      <p className="mt-1 text-xs text-muted">
        {a.includePending ? "Your balance includes pending activity." : "Showing the posted balance only."} Changes save automatically.
      </p>
      <ErrorNote error={toggle.error} />
    </div>
  );
}

function AccountSettings({ account }: { account: AccountDetail }) {
  const navigate = useNavigate();
  const [name, setName] = useState(account.name);
  const [type, setType] = useState<AccountType>(account.type);
  const [balance, setBalance] = useState(String(account.balance));
  const manual = account.source === "Manual" || account.source === "Import";
  const save = useDataMutation(() =>
    api.patch(`/api/accounts/${account.id}`, { name, type, ...(manual ? { balance: Number(balance) } : {}) }));
  const toggleHidden = useDataMutation(() => api.patch(`/api/accounts/${account.id}`, { isHidden: !account.isHidden }));
  const remove = useDataMutation(() => api.del(`/api/accounts/${account.id}`));

  return (
    <Card title="Account settings" className="mt-10">
      <div className="grid gap-3 sm:grid-cols-3">
        <Field label="Name">{(id) => <Input id={id} value={name} maxLength={120} onChange={(e) => setName(e.target.value)} />}</Field>
        <Field label="Type" hint="Fix this if the account was misdetected.">
          {(id) => (
            <Select id={id} value={type} onChange={(e) => setType(e.target.value as AccountType)}>
              {ACCOUNT_TYPES.map((t) => <option key={t} value={t}>{ACCOUNT_TYPE_LABEL[t]}</option>)}
            </Select>
          )}
        </Field>
        {manual && (
          <Field label="Balance">{(id) => <Input id={id} type="number" step="0.01" value={balance} onChange={(e) => setBalance(e.target.value)} />}</Field>
        )}
      </div>
      <div className="mt-4 flex flex-col gap-2">
        <ErrorNote error={save.error ?? toggleHidden.error ?? remove.error} />
        {save.isSuccess && <Success>Saved.</Success>}
      </div>
      <div className="mt-4 flex flex-wrap gap-2">
        <Button variant="primary" onClick={() => save.mutate(undefined)} disabled={save.isPending}>{save.isPending ? "Saving…" : "Save"}</Button>
        <Button onClick={() => toggleHidden.mutate(undefined)}>{account.isHidden ? "Show in totals" : "Hide from totals"}</Button>
        <Button variant="danger" onClick={() => {
          if (confirm(`Delete "${account.name}" and its transactions? Synced accounts come back on the next sync unless you disconnect the source.`)) {
            remove.mutate(undefined, { onSuccess: () => navigate("/accounts") });
          }
        }}>Delete</Button>
      </div>
    </Card>
  );
}
