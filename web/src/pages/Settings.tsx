import { useQueryClient } from "@tanstack/react-query";
import { CheckCircle2, Plus, Trash2, Upload } from "lucide-react";
import { useState, type FormEvent, type ReactNode } from "react";
import { api } from "../api/client";
import { keys, useAccounts, useAnswerTransfer, useMcpAccess, useSetMcpAccess, useCategories, useCategoryRules, useConnections, useDataMutation, useTransferReviews, useVaultStatus } from "../api/hooks";
import { CHAINS, type Chain, type ConnectionInfo, type SyncOutcome } from "../api/types";
import { SyncCryptoButton } from "../components/SyncCryptoButton";
import { Badge, Button, Card, ErrorNote, Field, Input, PageHeader, Select, Spinner, TextArea } from "../components/ui";
import { date, quantity, relativeTime } from "../lib/format";

export function SettingsPage() {
  return (
    <>
      <PageHeader title="Settings" description="Connections, wallets, imports, categories and security." />
      <div className="flex flex-col gap-4">
        <SimpleFinSection />
        <CoinbaseSection />
        <WalletsSection />
        <TransfersSection />
        <ClaudeAccessSection />
        <ImportSection />
        <RulesSection />
        <SecuritySection />
      </div>
    </>
  );
}

function Status({ info }: { info?: ConnectionInfo }) {
  if (!info?.connected) return <Badge>Not connected</Badge>;
  if (info.lastSyncError) return <Badge tone="warn">Needs attention</Badge>;
  return <Badge tone="good"><CheckCircle2 className="size-3" />Connected</Badge>;
}

function SyncSummary({ outcome }: { outcome?: SyncOutcome }) {
  if (!outcome) return null;
  return (
    <p className="text-sm text-muted">
      {outcome.success ? `Synced ${outcome.accounts} account(s), ${outcome.newTransactions} new transactions.` : "Sync had problems."}
      {outcome.messages.length > 0 && <span className="block text-warn">{outcome.messages.join(" ")}</span>}
    </p>
  );
}

function ConnectionMeta({ info }: { info?: ConnectionInfo }) {
  if (!info?.connected) return null;
  return (
    <div className="text-sm text-muted">
      <p>{info.label} · last synced {relativeTime(info.lastSyncAt)}</p>
      {info.lastSyncError && <p className="mt-1 text-warn">{info.lastSyncError}</p>}
    </div>
  );
}

function SimpleFinSection() {
  const { data } = useConnections();
  const [token, setToken] = useState("");
  const [outcome, setOutcome] = useState<SyncOutcome>();
  const connect = useDataMutation(() => api.post<SyncOutcome>("/api/connections/simplefin", { setupToken: token.trim() }));
  const sync = useDataMutation(() => api.post<SyncOutcome>("/api/sync/simplefin?force=true"));
  const disconnect = useDataMutation((removeAccounts: boolean) => api.del(`/api/connections/simplefin?removeAccounts=${removeAccounts}`));
  const info = data?.simpleFin;

  return (
    <Card title="Banks & brokerages (SimpleFIN)" action={<Status info={info} />}>
      <Explainer>
        Banks, credit cards and brokerages sync read-only through{" "}
        <a className="text-accent underline" href="https://beta-bridge.simplefin.org" target="_blank" rel="noreferrer noopener">SimpleFIN Bridge</a>.
        Link your institutions there, create a <strong>setup token</strong> and paste it here. The token is exchanged once for an access URL,
        which is encrypted before it's stored. SimpleFIN allows about 24 refreshes a day, so the app syncs every 6 hours.
      </Explainer>
      <ConnectionMeta info={info} />
      <form
        className="mt-3 flex flex-wrap items-end gap-2"
        onSubmit={(e) => { e.preventDefault(); connect.mutate(undefined, { onSuccess: (o) => { setOutcome(o); setToken(""); } }); }}
      >
        <div className="min-w-72 flex-1">
          <Field label={info?.connected ? "Replace with a new setup token" : "Setup token"}>
            {(id) => <Input id={id} type="password" autoComplete="off" spellCheck={false} value={token} onChange={(e) => setToken(e.target.value)} />}
          </Field>
        </div>
        <Button type="submit" variant="primary" disabled={!token.trim() || connect.isPending}>{connect.isPending ? "Connecting…" : "Connect"}</Button>
        {info?.connected && (
          <>
            <Button onClick={() => sync.mutate(undefined, { onSuccess: setOutcome })} disabled={sync.isPending}>{sync.isPending ? "Syncing…" : "Sync now"}</Button>
            <Button variant="danger" onClick={() => {
              if (confirm("Disconnect SimpleFIN? OK also removes its accounts and transactions. Cancel keeps everything.")) disconnect.mutate(true);
            }}>Disconnect</Button>
          </>
        )}
      </form>
      <div className="mt-3"><ErrorNote error={connect.error ?? sync.error ?? disconnect.error} /><SyncSummary outcome={outcome} /></div>
    </Card>
  );
}

function CoinbaseSection() {
  const { data } = useConnections();
  const [key, setKey] = useState("");
  const [outcome, setOutcome] = useState<SyncOutcome>();
  const connect = useDataMutation(() => api.post<SyncOutcome>("/api/connections/coinbase", { keyJson: key }));
  const disconnect = useDataMutation(() => api.del("/api/connections/coinbase?removeAccounts=true"));
  const info = data?.coinbase;

  return (
    <Card title="Coinbase" action={<div className="flex items-start gap-3"><Status info={info} />{info?.connected && <SyncCryptoButton />}</div>}>
      <Explainer>
        In the <a className="text-accent underline" href="https://portal.cdp.coinbase.com/access/api" target="_blank" rel="noreferrer noopener">Coinbase Developer Platform</a>,
        create a secret API key with the <strong>ECDSA</strong> signature algorithm and <strong>View</strong> permission only (no trade or transfer).
        Paste the downloaded JSON. The key is checked against Coinbase, then encrypted.
      </Explainer>
      <ConnectionMeta info={info} />
      <form className="mt-3 flex flex-col gap-2" onSubmit={(e) => { e.preventDefault(); connect.mutate(undefined, { onSuccess: (o) => { setOutcome(o); setKey(""); } }); }}>
        <Field label={info?.connected ? "Replace key" : "API key JSON"}>
          {(id) => <TextArea id={id} rows={4} autoComplete="off" spellCheck={false} placeholder='{"name": "organizations/…/apiKeys/…", "privateKey": "-----BEGIN EC PRIVATE KEY-----…"}'
            value={key} onChange={(e) => setKey(e.target.value)} />}
        </Field>
        <div className="flex gap-2">
          <Button type="submit" variant="primary" disabled={!key.trim() || connect.isPending}>{connect.isPending ? "Verifying…" : "Connect"}</Button>
          {info?.connected && <Button variant="danger" onClick={() => confirm("Disconnect Coinbase and remove its data?") && disconnect.mutate(undefined)}>Disconnect</Button>}
        </div>
      </form>
      <div className="mt-3"><ErrorNote error={connect.error ?? disconnect.error} /><SyncSummary outcome={outcome} /></div>
    </Card>
  );
}

function WalletsSection() {
  const { data, isPending } = useConnections();
  const [chain, setChain] = useState<Chain>("Ethereum");
  const [address, setAddress] = useState("");
  const [label, setLabel] = useState("");
  const [etherscan, setEtherscan] = useState("");
  const [outcome, setOutcome] = useState<SyncOutcome>();
  const add = useDataMutation(() => api.post<SyncOutcome>("/api/wallets", { chain, address: address.trim(), label: label.trim() || null }));
  const remove = useDataMutation((id: string) => api.del(`/api/wallets/${id}`));
  const saveKey = useDataMutation(() => api.post("/api/connections/etherscan", { apiKey: etherscan.trim() }));
  const removeKey = useDataMutation(() => api.del("/api/connections/etherscan"));

  return (
    <Card title="Coinbase Wallet (self-custody)" action={<SyncCryptoButton />}>
      <Explainer>
        Add your wallet's <strong>public</strong> receive addresses. Copy them from Coinbase Wallet → Receive. Never enter a recovery phrase or
        private key: this app never asks for one. Balances come from public blockchain APIs. Only well-known tokens are valued, so airdropped
        scam tokens can't inflate your totals.
      </Explainer>
      {isPending ? <Spinner /> : (
        <ul className="mb-4 divide-y divide-line">
          {data?.wallets.map((w) => (
            <li key={w.id} className="flex items-center justify-between gap-3 py-2.5">
              <div className="min-w-0">
                <p className="text-sm font-medium">{w.label ?? w.chain} <Badge>{w.chain}</Badge></p>
                <p className="truncate font-mono text-xs text-muted">{w.address}</p>
                {w.lastSyncError && <p className="text-xs text-warn">{w.lastSyncError}</p>}
              </div>
              <Button size="sm" variant="ghost" aria-label="Remove wallet" onClick={() => confirm("Remove this address?") && remove.mutate(w.id)}>
                <Trash2 className="size-3.5" />
              </Button>
            </li>
          ))}
        </ul>
      )}
      <form className="grid gap-2 sm:grid-cols-[9rem_1fr_10rem_auto] sm:items-end"
        onSubmit={(e) => { e.preventDefault(); add.mutate(undefined, { onSuccess: (o) => { setOutcome(o); setAddress(""); setLabel(""); } }); }}>
        <Field label="Chain">
          {(id) => <Select id={id} value={chain} onChange={(e) => setChain(e.target.value as Chain)}>{CHAINS.map((c) => <option key={c}>{c}</option>)}</Select>}
        </Field>
        <Field label="Public address">{(id) => <Input id={id} spellCheck={false} autoComplete="off" className="font-mono" value={address} onChange={(e) => setAddress(e.target.value)} />}</Field>
        <Field label="Label (optional)">{(id) => <Input id={id} maxLength={80} value={label} onChange={(e) => setLabel(e.target.value)} />}</Field>
        <Button type="submit" variant="primary" disabled={!address.trim() || add.isPending}><Plus className="size-4" />{add.isPending ? "Adding…" : "Add"}</Button>
      </form>
      <p className="mt-2 text-xs text-muted">Ethereum and Base share one address, so add it once for each chain you use.</p>
      <div className="mt-2"><ErrorNote error={add.error ?? remove.error} /><SyncSummary outcome={outcome} /></div>

      <div className="mt-5 border-t border-line pt-4">
        <p className="mb-2 text-sm font-medium">Ethereum/Base transaction history (optional)</p>
        <p className="mb-2 text-sm text-muted">
          Balances work without a key. For transaction history, add a free{" "}
          <a className="text-accent underline" href="https://etherscan.io/apis" target="_blank" rel="noreferrer noopener">Etherscan API key</a>.
          It's stored encrypted. {data?.etherscan.connected && <Badge tone="good">Key saved</Badge>}
        </p>
        <form className="flex flex-wrap gap-2" onSubmit={(e) => { e.preventDefault(); saveKey.mutate(undefined, { onSuccess: () => setEtherscan("") }); }}>
          <Input type="password" autoComplete="off" className="max-w-sm" placeholder="Etherscan API key" value={etherscan} onChange={(e) => setEtherscan(e.target.value)} />
          <Button type="submit" disabled={!etherscan.trim() || saveKey.isPending}>Save key</Button>
          {data?.etherscan.connected && <Button variant="danger" onClick={() => removeKey.mutate(undefined)}>Remove key</Button>}
        </form>
        <div className="mt-2"><ErrorNote error={saveKey.error ?? removeKey.error} /></div>
      </div>
    </Card>
  );
}

function TransfersSection() {
  const { data } = useTransferReviews();
  const answer = useAnswerTransfer();
  if (!data?.length) return null;
  return (
    <Card title="Bitcoin sent from Coinbase">
      <Explainer>
        Each time you send BTC out of Coinbase, the app asks whether it went to your wallet. Coinbase Wallet uses a new Bitcoin
        address for each deposit, so answering "yes" is how the app keeps your BTC balance complete. You can change an answer here.
      </Explainer>
      <ul className="divide-y divide-line">
        {data.map((r) => (
          <li key={r.id} className="flex flex-wrap items-center justify-between gap-3 py-2.5 text-sm">
            <div className="min-w-0">
              <p><span className="num font-medium">{quantity(r.amount)} {r.symbol}</span> <span className="text-muted">on {date(r.date)}</span></p>
              <p className="truncate font-mono text-xs text-muted">{r.address}</p>
            </div>
            <div className="flex items-center gap-2">
              {r.status === "Pending" ? <Badge tone="warn">Needs answer</Badge> : r.status === "Mine" ? <Badge tone="good">My wallet</Badge> : <Badge>Not mine</Badge>}
              <Button size="sm" disabled={answer.isPending || r.status === "Mine"} onClick={() => answer.mutate({ id: r.id, mine: true })}>Mine</Button>
              <Button size="sm" disabled={answer.isPending || r.status === "NotMine"} onClick={() => answer.mutate({ id: r.id, mine: false })}>Not mine</Button>
            </div>
          </li>
        ))}
      </ul>
      <p className="mt-3 text-xs text-muted">Changing to "Not mine" doesn't remove a wallet address that was already added; remove it in the wallet list above.</p>
      <ErrorNote error={answer.error} />
    </Card>
  );
}

type Preview = { format: "csv" | "ofx"; count: number; rows?: string[][] };

function ImportSection() {
  const accounts = useAccounts();
  const qc = useQueryClient();
  const [file, setFile] = useState<File>();
  const [accountId, setAccountId] = useState("");
  const [preview, setPreview] = useState<Preview>();
  const [map, setMap] = useState({ dateColumn: 0, descriptionColumn: 1, amountColumn: 2 as number | null, debitColumn: null as number | null, creditColumn: null as number | null, hasHeader: true, invertAmounts: false });
  const [split, setSplit] = useState(false);
  const [result, setResult] = useState<string>();
  const [error, setError] = useState<unknown>();
  const [busy, setBusy] = useState(false);

  async function choose(f?: File) {
    setFile(f); setPreview(undefined); setResult(undefined); setError(undefined);
    if (!f) return;
    const form = new FormData();
    form.append("file", f);
    try {
      setPreview(await api.upload<Preview>("/api/import/preview", form));
    } catch (e) { setError(e); }
  }

  async function submit(e: FormEvent) {
    e.preventDefault();
    if (!file || !accountId) return;
    setBusy(true); setError(undefined);
    const form = new FormData();
    form.append("file", file);
    form.append("accountId", accountId);
    if (preview?.format === "csv") {
      form.append("mapping", JSON.stringify(split ? { ...map, amountColumn: null } : { ...map, debitColumn: null, creditColumn: null }));
    }
    try {
      const r = await api.upload<{ imported: number; total: number }>("/api/import", form);
      setResult(`Imported ${r.imported} new of ${r.total} transactions (duplicates skipped).`);
      await qc.invalidateQueries({ queryKey: keys.data });
    } catch (err) { setError(err); } finally { setBusy(false); }
  }

  const columns = preview?.rows?.[0]?.map((h, i) => ({ i, label: map.hasHeader && h ? `${i + 1}: ${h}` : `Column ${i + 1}` })) ?? [];
  const ColumnSelect = ({ value, onChange, optional }: { value: number | null; onChange: (v: number | null) => void; optional?: boolean }) => (
    <Select value={value ?? ""} onChange={(e) => onChange(e.target.value === "" ? null : Number(e.target.value))}>
      {optional && <option value="">—</option>}
      {columns.map((c) => <option key={c.i} value={c.i}>{c.label}</option>)}
    </Select>
  );

  return (
    <Card title={<span className="flex items-center gap-2"><Upload className="size-4 text-muted" />Import statements (CSV / OFX / QFX)</span>}>
      <Explainer>For any account SimpleFIN can't reach. Download a statement export from the bank's website. Re-importing the same file never creates duplicates.</Explainer>
      <form onSubmit={submit} className="flex flex-col gap-3">
        <div className="grid gap-3 sm:grid-cols-2">
          <Field label="Import into account">
            {(id) => (
              <Select id={id} value={accountId} onChange={(e) => setAccountId(e.target.value)} required>
                <option value="">Choose…</option>
                {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.institution ? `${a.institution} · ` : ""}{a.name}</option>)}
              </Select>
            )}
          </Field>
          <Field label="File">{(id) => <Input id={id} type="file" accept=".csv,.ofx,.qfx,.txt" onChange={(e) => choose(e.target.files?.[0])} />}</Field>
        </div>
        {preview?.format === "ofx" && <p className="text-sm text-muted">OFX file with {preview.count} transactions found.</p>}
        {preview?.format === "csv" && preview.rows && (
          <>
            <div className="overflow-x-auto rounded-lg border border-line">
              <table className="w-full text-xs">
                <tbody className="divide-y divide-line">
                  {preview.rows.slice(0, 5).map((r, i) => (
                    <tr key={i} className={i === 0 && map.hasHeader ? "font-semibold" : ""}>{r.map((c, j) => <td key={j} className="whitespace-nowrap px-2 py-1">{c}</td>)}</tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="flex flex-wrap gap-4 text-sm">
              <label className="flex items-center gap-2"><input type="checkbox" checked={map.hasHeader} onChange={(e) => setMap({ ...map, hasHeader: e.target.checked })} />First row is a header</label>
              <label className="flex items-center gap-2"><input type="checkbox" checked={split} onChange={(e) => setSplit(e.target.checked)} />Separate debit/credit columns</label>
              <label className="flex items-center gap-2"><input type="checkbox" checked={map.invertAmounts} onChange={(e) => setMap({ ...map, invertAmounts: e.target.checked })} />Flip signs (charges show as positive)</label>
            </div>
            <div className="grid gap-3 sm:grid-cols-4">
              <Field label="Date">{() => <ColumnSelect value={map.dateColumn} onChange={(v) => setMap({ ...map, dateColumn: v ?? 0 })} />}</Field>
              <Field label="Description">{() => <ColumnSelect value={map.descriptionColumn} onChange={(v) => setMap({ ...map, descriptionColumn: v ?? 0 })} />}</Field>
              {split ? (
                <>
                  <Field label="Debit (money out)">{() => <ColumnSelect optional value={map.debitColumn} onChange={(v) => setMap({ ...map, debitColumn: v })} />}</Field>
                  <Field label="Credit (money in)">{() => <ColumnSelect optional value={map.creditColumn} onChange={(v) => setMap({ ...map, creditColumn: v })} />}</Field>
                </>
              ) : (
                <Field label="Amount">{() => <ColumnSelect value={map.amountColumn} onChange={(v) => setMap({ ...map, amountColumn: v })} />}</Field>
              )}
            </div>
          </>
        )}
        <ErrorNote error={error} />
        {result && <p className="text-sm text-positive">{result}</p>}
        <div><Button type="submit" variant="primary" disabled={!file || !accountId || !preview || busy}>{busy ? "Importing…" : "Import"}</Button></div>
      </form>
    </Card>
  );
}

function RulesSection() {
  const rules = useCategoryRules();
  const categories = useCategories();
  const [pattern, setPattern] = useState("");
  const [category, setCategory] = useState("");
  const add = useDataMutation(() => api.post("/api/category-rules", { pattern: pattern.trim(), category }));
  const remove = useDataMutation((id: string) => api.del(`/api/category-rules/${id}`));
  const apply = useDataMutation(() => api.post<{ changed: number }>("/api/category-rules/apply"));

  return (
    <Card title="Categorization rules" action={<Button size="sm" onClick={() => apply.mutate(undefined)} disabled={apply.isPending}>Re-apply to all</Button>}>
      <Explainer>When a transaction's description or payee contains the text, it gets the category. Categories you set by hand are never overwritten.</Explainer>
      {apply.data && <p className="mb-2 text-sm text-positive">Updated {apply.data.changed} transactions.</p>}
      <ul className="mb-3 divide-y divide-line">
        {rules.data?.map((r) => (
          <li key={r.id} className="flex items-center justify-between py-2 text-sm">
            <span><span className="font-mono">"{r.pattern}"</span> → {r.category}</span>
            <Button size="sm" variant="ghost" aria-label="Delete rule" onClick={() => remove.mutate(r.id)}><Trash2 className="size-3.5" /></Button>
          </li>
        ))}
        {rules.data?.length === 0 && <li className="py-2 text-sm text-muted">No rules yet. Tick "Apply to future matches" when categorizing a transaction to create one.</li>}
      </ul>
      <form className="flex flex-wrap gap-2" onSubmit={(e) => { e.preventDefault(); add.mutate(undefined, { onSuccess: () => setPattern("") }); }}>
        <Input className="max-w-xs" placeholder="Contains text, e.g. SHELL" value={pattern} onChange={(e) => setPattern(e.target.value)} />
        <Select className="max-w-xs" value={category} onChange={(e) => setCategory(e.target.value)}>
          <option value="">Category…</option>
          {categories.data?.map((c) => <option key={c}>{c}</option>)}
        </Select>
        <Button type="submit" disabled={pattern.trim().length < 2 || !category || add.isPending}>Add rule</Button>
      </form>
      <div className="mt-2"><ErrorNote error={add.error ?? apply.error} /></div>
    </Card>
  );
}

function SecuritySection() {
  const status = useVaultStatus();
  const qc = useQueryClient();
  const [idle, setIdle] = useState<number>();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [confirmNext, setConfirmNext] = useState("");
  const [done, setDone] = useState(false);
  const saveIdle = useDataMutation(() => api.put("/api/vault/settings", { idleLockMinutes: idle }));
  const change = useDataMutation(() => api.post("/api/vault/change-password", { currentPassword: current, newPassword: next }));
  const minLength = status.data?.minPasswordLength ?? 10;

  return (
    <Card title="Security">
      <div className="grid gap-6 lg:grid-cols-2">
        <div>
          <Field label="Auto-lock after inactivity (minutes)">
            {(id) => (
              <div className="flex gap-2">
                <Input id={id} type="number" min={1} max={240} className="max-w-28" value={idle ?? status.data?.idleLockMinutes ?? 15}
                  onChange={(e) => setIdle(Number(e.target.value))} />
                <Button disabled={idle == null || saveIdle.isPending}
                  onClick={() => saveIdle.mutate(undefined, { onSuccess: () => qc.invalidateQueries({ queryKey: keys.status }) })}>Save</Button>
              </div>
            )}
          </Field>
          <ErrorNote error={saveIdle.error} />
          <ul className="mt-4 list-disc space-y-1 pl-5 text-xs text-muted">
            <li>Your bank, Coinbase and Etherscan credentials are sealed with AES-256-GCM, using a key made from your password with Argon2id.</li>
            <li>Balances and transactions are stored in Postgres on Neon, which encrypts its storage. Connections use TLS.</li>
            <li>Keys live only in memory while unlocked and are wiped when the app locks. Syncing runs only while unlocked.</li>
          </ul>
        </div>
        <form className="flex flex-col gap-3" onSubmit={(e) => {
          e.preventDefault();
          setDone(false);
          change.mutate(undefined, { onSuccess: () => { setDone(true); setCurrent(""); setNext(""); setConfirmNext(""); } });
        }}>
          <p className="text-sm font-medium">Change master password</p>
          <Input type="password" autoComplete="current-password" placeholder="Current password" value={current} onChange={(e) => setCurrent(e.target.value)} />
          <Input type="password" autoComplete="new-password" placeholder={`New password (${minLength}+ characters)`} value={next} onChange={(e) => setNext(e.target.value)} />
          <Input type="password" autoComplete="new-password" placeholder="Confirm new password" value={confirmNext} onChange={(e) => setConfirmNext(e.target.value)} />
          {next && confirmNext && next !== confirmNext && <p className="text-xs text-negative">Passwords don't match.</p>}
          <ErrorNote error={change.error} />
          {done && <p className="text-sm text-positive">Password changed. The database was re-encrypted.</p>}
          <div><Button type="submit" variant="primary" disabled={!current || next.length < minLength || next !== confirmNext || change.isPending}>
            {change.isPending ? "Re-encrypting…" : "Change password"}
          </Button></div>
        </form>
      </div>
    </Card>
  );
}

function ClaudeAccessSection() {
  const { data } = useMcpAccess();
  const set = useSetMcpAccess();
  const [copied, setCopied] = useState(false);
  if (!data) return null;
  return (
    <Card title="Claude access (MCP)" action={data.enabled ? (data.tokenValid ? <Badge tone="good">On</Badge> : <Badge tone="warn">Needs fixing</Badge>) : <Badge>Off</Badge>}>
      <Explainer>
        Powers the <strong>Ask</strong> page and lets Claude Code answer questions like "how much did I spend on food last month?" through a
        read-only MCP server, using your Claude subscription. It can read balances,
        transactions, holdings and loans, but can't change anything or see your passwords and API keys, and it only works while the app is
        unlocked. Anything Claude reads is sent to Anthropic to answer you.
      </Explainer>
      {!data.supported ? (
        <p className="text-sm text-muted">Needs the macOS Keychain.</p>
      ) : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-center gap-2">
            <Button variant={data.enabled ? undefined : "primary"} disabled={set.isPending} onClick={() => set.mutate(true)}>
              {data.enabled ? (data.tokenValid ? "Replace access token" : "Fix access token") : "Turn on Claude access"}
            </Button>
            {data.enabled && (
              <Button disabled={set.isPending} onClick={() => set.mutate(false)}>Turn off</Button>
            )}
            {data.enabled && data.createdAt && <span className="text-xs text-muted">Token created {relativeTime(data.createdAt)}, stored in your Keychain</span>}
          </div>
          {data.enabled && data.registerCommand && (
            <div className="text-sm">
              <p className="text-muted">One-time setup: run <code className="font-mono text-ink">make mcp</code> in the repo, then register it with Claude Code:</p>
              <div className="mt-2 flex items-start gap-2">
                <code className="block flex-1 break-all rounded-lg bg-raised p-2 font-mono text-xs">{data.registerCommand}</code>
                <Button size="sm" onClick={() => void navigator.clipboard.writeText(data.registerCommand!).then(() => setCopied(true))}>{copied ? "Copied" : "Copy"}</Button>
              </div>
            </div>
          )}
          <ErrorNote error={set.error} />
        </div>
      )}
    </Card>
  );
}

function Explainer({ children }: { children: ReactNode }) {
  return <p className="mb-3 text-sm text-muted">{children}</p>;
}
