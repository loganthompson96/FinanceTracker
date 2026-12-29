import { Eye, EyeOff, Plus } from "lucide-react";
import { useState, type FormEvent } from "react";
import { Link } from "react-router";
import { api } from "../api/client";
import { useAccounts, useDataMutation } from "../api/hooks";
import { ACCOUNT_TYPES, type Account, type AccountType } from "../api/types";
import { Badge, Button, Card, Empty, ErrorNote, Field, Input, Modal, PageHeader, Select, Spinner } from "../components/ui";
import { ACCOUNT_TYPE_LABEL, btc, money, quantity, relativeTime } from "../lib/format";
import { useScrollToHash } from "../lib/scroll";

/** `id` is the #hash the dashboard links to (see categoryLink in Dashboard.tsx). */
const GROUPS: { id: string; title: string; types: AccountType[] }[] = [
  { id: "cash", title: "Cash", types: ["Checking", "Savings"] },
  { id: "credit-cards", title: "Credit cards", types: ["CreditCard"] },
  { id: "investments", title: "Investments", types: ["Brokerage", "Retirement", "Equity"] },
  { id: "crypto", title: "Crypto", types: ["CryptoExchange", "CryptoWallet"] },
  { id: "other", title: "Other", types: ["Loan", "Other"] },
];

const SOURCE_LABEL: Record<string, string> = { SimpleFin: "SimpleFIN", Coinbase: "Coinbase API", OnChain: "On-chain", Manual: "Manual", Import: "Import" };

export function AccountsPage() {
  const { data, isPending, error } = useAccounts();
  const [adding, setAdding] = useState(false);
  const [showHidden, setShowHidden] = useState(false);
  useScrollToHash(!isPending);

  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;
  const visible = data.filter((a) => showHidden || !a.isHidden);
  const hiddenCount = data.filter((a) => a.isHidden).length;

  return (
    <>
      <PageHeader
        title="Accounts"
        description="Synced from SimpleFIN, Coinbase and your wallets. Credit cards and loans are also together on the Debts page."
        actions={
          <>
            {hiddenCount > 0 && (
              <Button variant="ghost" onClick={() => setShowHidden((s) => !s)}>
                {showHidden ? <EyeOff className="size-4" /> : <Eye className="size-4" />}
                {showHidden ? "Hide hidden" : `Show hidden (${hiddenCount})`}
              </Button>
            )}
            <Button variant="primary" onClick={() => setAdding(true)}><Plus className="size-4" />Add account</Button>
          </>
        }
      />
      {data.length === 0 && (
        <Empty title="No accounts yet">Connect SimpleFIN or Coinbase, or add a wallet, in <Link to="/settings" className="text-accent underline">Settings</Link>.</Empty>
      )}
      <div className="flex flex-col gap-10">
        {GROUPS.map((g) => {
          const accounts = visible.filter((a) => g.types.includes(a.type));
          // FBTC is held in a brokerage account but listed and counted here, as bitcoin.
          const fbtc = g.id === "crypto" ? visible.filter((a) => a.fbtcShares > 0) : [];
          if (accounts.length + fbtc.length === 0) return null;
          const counted = (rows: Account[]) => rows.filter((a) => !a.isHidden);
          const total = counted(accounts).reduce((s, a) => s + a.balance - a.fbtcValue, 0) + counted(fbtc).reduce((s, a) => s + a.fbtcValue, 0);
          const totalBtc = g.id === "crypto" ? counted([...accounts, ...fbtc]).reduce((s, a) => s + a.btcAmount, 0) : 0;
          return (
            <Card key={g.id} id={g.id} title={g.title} action={<span className="num text-sm font-semibold">{money(total)}</span>}>
              <ul className="flex flex-col divide-y divide-line">
                {accounts.map((a) => <AccountRow key={a.id} account={a} />)}
                {fbtc.map((a) => <FbtcRow key={`fbtc-${a.id}`} account={a} />)}
              </ul>
              {totalBtc > 0 && (
                <p className="flex items-center justify-between gap-4 border-t border-ink pt-3 text-sm font-semibold">
                  <span>Total bitcoin</span>
                  <span className="num">{btc(totalBtc)}</span>
                </p>
              )}
            </Card>
          );
        })}
      </div>
      <Modal open={adding} onClose={() => setAdding(false)} title="Add a manual account">
        <ManualAccountForm onDone={() => setAdding(false)} />
      </Modal>
    </>
  );
}

/** The FBTC in a brokerage or retirement account, shown as the bitcoin behind its shares. */
function FbtcRow({ account: a }: { account: Account }) {
  return (
    <li className={`flex items-center justify-between gap-4 py-3 ${a.isHidden ? "opacity-50" : ""}`}>
      <Link to={`/accounts/${a.id}`} className="min-w-0 flex-1 hover:underline">
        <p className="truncate text-sm font-medium">Bitcoin in {a.institution?.replace(/ Investments$/i, "") ?? a.name}</p>
        <p className="text-xs text-muted">
          {a.name} · ≈ {btc(a.btcAmount)} · {quantity(a.fbtcShares)} FBTC shares · updated {relativeTime(a.balanceAsOf)}
        </p>
      </Link>
      <div className="flex items-center gap-3">
        <Badge>FBTC</Badge>
        <span className="num w-32 text-right text-sm font-semibold">{money(a.fbtcValue)}</span>
      </div>
    </li>
  );
}

function AccountRow({ account: a }: { account: Account }) {
  return (
    <li className={`flex items-center justify-between gap-4 py-3 ${a.isHidden ? "opacity-50" : ""}`}>
      <Link to={`/accounts/${a.id}`} className="min-w-0 flex-1 hover:underline">
        <p className="truncate text-sm font-medium">
          {a.name} {a.mask && <span className="text-muted">··{a.mask}</span>}
        </p>
        <p className="text-xs text-muted">
          {a.institution ?? "—"} · {ACCOUNT_TYPE_LABEL[a.type]} · updated {relativeTime(a.balanceAsOf)}
          {a.balance !== a.postedBalance && <> · <span className="text-accent">incl. {money(a.balance - a.postedBalance)} pending</span></>}
          {a.fbtcValue > 0 ? <> · excl. {money(a.fbtcValue)} of FBTC, under Crypto</> : a.btcAmount > 0 && <> · {btc(a.btcAmount)}</>}
        </p>
      </Link>
      <div className="flex items-center gap-3">
        <Badge>{SOURCE_LABEL[a.source]}</Badge>
        <span className={`num w-32 text-right text-sm font-semibold ${a.balance < 0 ? "text-negative" : ""}`}>{money(a.balance - a.fbtcValue)}</span>
      </div>
    </li>
  );
}

function ManualAccountForm({ onDone }: { onDone: () => void }) {
  const [form, setForm] = useState({ name: "", institution: "", type: "Checking" as AccountType, balance: "0" });
  const create = useDataMutation(() => api.post("/api/accounts", { ...form, balance: Number(form.balance) }));
  const submit = (e: FormEvent) => {
    e.preventDefault();
    create.mutate(undefined, { onSuccess: onDone });
  };
  return (
    <form onSubmit={submit} className="flex flex-col gap-4">
      <p className="text-sm text-muted">Use this for accounts SimpleFIN can't reach. You can import CSV/OFX statements into it from Settings.</p>
      <Field label="Name">{(id) => <Input id={id} required maxLength={120} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />}</Field>
      <Field label="Institution">{(id) => <Input id={id} maxLength={120} value={form.institution} onChange={(e) => setForm({ ...form, institution: e.target.value })} />}</Field>
      <div className="grid grid-cols-2 gap-3">
        <Field label="Type">
          {(id) => (
            <Select id={id} value={form.type} onChange={(e) => setForm({ ...form, type: e.target.value as AccountType })}>
              {ACCOUNT_TYPES.map((t) => <option key={t} value={t}>{ACCOUNT_TYPE_LABEL[t]}</option>)}
            </Select>
          )}
        </Field>
        <Field label="Balance" hint="Negative for money owed">
          {(id) => <Input id={id} type="number" step="0.01" value={form.balance} onChange={(e) => setForm({ ...form, balance: e.target.value })} />}
        </Field>
      </div>
      <ErrorNote error={create.error} />
      <Button type="submit" variant="primary" disabled={create.isPending}>Add account</Button>
    </form>
  );
}
