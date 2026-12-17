import { useQueryClient } from "@tanstack/react-query";
import { CheckCircle2, Plus, RefreshCw, Trash2 } from "lucide-react";
import { useState, type FormEvent, type ReactNode } from "react";
import { api } from "../api/client";
import { keys, useAccounts, useAnswerTransfer, useMcpAccess, useSetMcpAccess, useCategories, useCategoryRules, useConnections, useDataMutation, useTransferReviews, useVaultStatus } from "../api/hooks";
import { CHAINS, type Chain, type ConnectionInfo, type SyncOutcome } from "../api/types";
import { Badge, Button, Card, ErrorNote, Field, Input, PageHeader, Select, Spinner, Success, TextArea } from "../components/ui";
import { date, plural, quantity, relativeTime } from "../lib/format";

export function SettingsPage() {
  return (
    <>
      <PageHeader title="Settings" description="Connections, wallets, imports, categories and security." />
      <div className="flex flex-col gap-10">
        <SimpleFinSection />
        <CoinbaseSection />
        <WalletsSection />
        <TransfersSection />
        <ImportSection />
        <RulesSection />
        <ClaudeAccessSection />
        <SecuritySection />
      </div>
    </>
  );
}

/* ---------- Connections: one layout for every source ---------- */

type Report = (outcome: SyncOutcome | SyncOutcome[]) => void;

/**
 * Every connection card looks the same: status and "Sync now" in the header, then the explainer,
 * when it last synced, the card's own form, and finally what the last connect or sync did.
 */
function ConnectionCard({ title, status, syncPath, explainer, info, children }: {
  title: string;
  status: ReactNode;
  /** Shown when there's something to sync. */
  syncPath?: string;
  explainer: ReactNode;
  info?: ConnectionInfo;
  children: (report: Report) => ReactNode;
}) {
  const [outcomes, setOutcomes] = useState<SyncOutcome[]>();
  const report: Report = (o) => setOutcomes(Array.isArray(o) ? o : [o]);
  const sync = useDataMutation(() => api.post<SyncOutcome | SyncOutcome[]>(syncPath!));
  const demo = useVaultStatus().data?.demo ?? false;

  return (
    <Card
      title={title}
      action={
        <div className="flex items-center gap-2">
          {status}
          {syncPath && !demo && (
            <Button size="sm" onClick={() => sync.mutate(undefined, { onSuccess: report })} disabled={sync.isPending}>
              <RefreshCw className={`size-3.5 ${sync.isPending ? "animate-spin" : ""}`} />{sync.isPending ? "Syncing…" : "Sync now"}
            </Button>
          )}
        </div>
      }
    >
      <Explainer>{explainer}</Explainer>
      {info?.connected && (
        <div className="mb-4 text-sm text-muted">
          <p>{info.label} · last synced {relativeTime(info.lastSyncAt)}</p>
          {info.lastSyncError && <p className="mt-1 text-warn">{info.lastSyncError}</p>}
        </div>
      )}
      {children(report)}
      <div className="mt-3 flex flex-col gap-2">
        <ErrorNote error={sync.error} />
        <SyncSummary outcomes={outcomes} />
      </div>
    </Card>
  );
}

function Status({ info }: { info?: ConnectionInfo }) {
  if (!info?.connected) return <Badge>Not connected</Badge>;
  if (info.lastSyncError) return <Badge tone="warn">Needs attention</Badge>;
  return <Badge tone="good"><CheckCircle2 className="size-3" />Connected</Badge>;
}

function SyncSummary({ outcomes }: { outcomes?: SyncOutcome[] }) {
  if (!outcomes?.length) return null;
  return (
    <ul className="flex flex-col gap-1 text-sm">
      {outcomes.map((o) => (
        <li key={o.source}>
          {o.success
            ? <span className="font-medium text-positive">{o.source}: synced {plural(o.accounts, "account")}, {plural(o.newTransactions, "new transaction")}.</span>
            : <span className="font-medium text-warn">{o.source}: sync had problems.</span>}
          {o.messages.length > 0 && <span className="block text-muted">{o.messages.join(" ")}</span>}
        </li>
      ))}
    </ul>
  );
}

/** Same wording and behavior for every source: disconnecting removes what it synced. */
function DisconnectButton({ name, onConfirm, disabled }: { name: string; onConfirm: () => void; disabled?: boolean }) {
  return (
    <Button variant="danger" disabled={disabled}
      onClick={() => confirm(`Disconnect ${name}? Its accounts and transactions are removed too.`) && onConfirm()}>
      Disconnect
    </Button>
  );
}

const REPLACE_HINT = "Connected. Paste a new one to replace it.";

function SimpleFinSection() {
  const { data } = useConnections();
  const [token, setToken] = useState("");
  const connect = useDataMutation(() => api.post<SyncOutcome>("/api/connections/simplefin", { setupToken: token.trim() }));
  const disconnect = useDataMutation(() => api.del("/api/connections/simplefin?removeAccounts=true"));
  const info = data?.simpleFin;

  return (
    <ConnectionCard
      title="Banks & brokerages (SimpleFIN)"
      status={<Status info={info} />}
      syncPath={info?.connected ? "/api/sync/simplefin?force=true" : undefined}
      info={info}
      explainer={<>
        Banks, credit cards and brokerages sync read-only through{" "}
        <a className="text-accent underline" href="https://beta-bridge.simplefin.org" target="_blank" rel="noreferrer noopener">SimpleFIN Bridge</a>.
        Link your institutions there, create a <strong>setup token</strong> and paste it here. The token is exchanged once for an access URL,
        which is encrypted before it's stored. SimpleFIN allows about 24 refreshes a day, so the app syncs every 6 hours.
      </>}
    >
      {(report) => (
        <form className="flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); connect.mutate(undefined, { onSuccess: (o) => { report(o); setToken(""); } }); }}>
          <Field label="Setup token" hint={info?.connected ? REPLACE_HINT : undefined}>
            {(id) => <Input id={id} type="password" autoComplete="off" spellCheck={false} value={token} onChange={(e) => setToken(e.target.value)} />}
          </Field>
          <FormActions>
            <Button type="submit" variant="primary" disabled={!token.trim() || connect.isPending}>
              {connect.isPending ? "Connecting…" : info?.connected ? "Replace" : "Connect"}
            </Button>
            {info?.connected && <DisconnectButton name="SimpleFIN" disabled={disconnect.isPending} onConfirm={() => disconnect.mutate(undefined)} />}
          </FormActions>
          <ErrorNote error={connect.error ?? disconnect.error} />
        </form>
      )}
    </ConnectionCard>
  );
}

function CoinbaseSection() {
  const { data } = useConnections();
  const [key, setKey] = useState("");
  const connect = useDataMutation(() => api.post<SyncOutcome>("/api/connections/coinbase", { keyJson: key }));
  const disconnect = useDataMutation(() => api.del("/api/connections/coinbase?removeAccounts=true"));
  const info = data?.coinbase;

  return (
    <ConnectionCard
      title="Coinbase"
      status={<Status info={info} />}
      syncPath={info?.connected ? "/api/sync/crypto" : undefined}
      info={info}
      explainer={<>
        In the <a className="text-accent underline" href="https://portal.cdp.coinbase.com/access/api" target="_blank" rel="noreferrer noopener">Coinbase Developer Platform</a>,
        create a secret API key with the <strong>ECDSA</strong> signature algorithm and <strong>View</strong> permission only (no trade or transfer).
        Paste the downloaded JSON. The key is checked against Coinbase, then encrypted. Syncing Coinbase also refreshes your wallets.
      </>}
    >
      {(report) => (
        <form className="flex flex-col gap-3" onSubmit={(e) => { e.preventDefault(); connect.mutate(undefined, { onSuccess: (o) => { report(o); setKey(""); } }); }}>
          <Field label="API key JSON" hint={info?.connected ? REPLACE_HINT : undefined}>
            {(id) => <TextArea id={id} rows={4} autoComplete="off" spellCheck={false} placeholder='{"name": "organizations/…/apiKeys/…", "privateKey": "-----BEGIN EC PRIVATE KEY-----…"}'
              value={key} onChange={(e) => setKey(e.target.value)} />}
          </Field>
          <FormActions>
            <Button type="submit" variant="primary" disabled={!key.trim() || connect.isPending}>
              {connect.isPending ? "Connecting…" : info?.connected ? "Replace" : "Connect"}
            </Button>
            {info?.connected && <DisconnectButton name="Coinbase" disabled={disconnect.isPending} onConfirm={() => disconnect.mutate(undefined)} />}
          </FormActions>
          <ErrorNote error={connect.error ?? disconnect.error} />
        </form>
      )}
    </ConnectionCard>
  );
}

function WalletsSection() {
  const { data, isPending } = useConnections();
  const [chain, setChain] = useState<Chain>("Ethereum");
  const [address, setAddress] = useState("");
  const [label, setLabel] = useState("");
  const add = useDataMutation(() => api.post<SyncOutcome>("/api/wallets", { chain, address: address.trim(), label: label.trim() || null }));
  const remove = useDataMutation((id: string) => api.del(`/api/wallets/${id}`));
  const wallets = data?.wallets ?? [];
  const problems = wallets.some((w) => w.lastSyncError);

  return (
    <ConnectionCard
      title="Wallets (self-custody)"
      status={wallets.length === 0 ? <Badge>None added</Badge>
        : problems ? <Badge tone="warn">Needs attention</Badge>
        : <Badge tone="good"><CheckCircle2 className="size-3" />{plural(wallets.length, "address", "addresses")}</Badge>}
      syncPath={wallets.length > 0 ? "/api/sync/crypto" : undefined}
      explainer={<>
        Add your wallets' <strong>public</strong> receive addresses, from the Receive screen of your wallet app. Never enter a recovery phrase or
        private key: this app never asks for one. Balances come from public blockchain APIs. Only well-known tokens are valued, so airdropped
        scam tokens can't inflate your totals.
      </>}
    >
      {(report) => (
        <>
          {isPending ? <Spinner /> : wallets.length > 0 && (
            <ul className="mb-4 divide-y divide-line">
              {wallets.map((w) => (
                <li key={w.id} className="flex items-center justify-between gap-3 py-2.5">
                  <div className="min-w-0">
                    <p className="text-sm font-medium">{w.label ?? w.chain} <Badge>{w.chain}</Badge></p>
                    <p className="truncate font-mono text-xs text-muted">{w.address}</p>
                    {w.lastSyncError && <p className="text-xs text-warn">{w.lastSyncError}</p>}
                  </div>
                  <Button size="sm" variant="ghost" aria-label={`Remove ${w.label ?? w.chain} address`}
                    onClick={() => confirm(`Remove the ${w.label ?? w.chain} address? Its balance is removed too.`) && remove.mutate(w.id)}>
                    <Trash2 className="size-3.5" />
                  </Button>
                </li>
              ))}
            </ul>
          )}
          <form className="grid gap-3 sm:grid-cols-[9rem_1fr_10rem_auto] sm:items-end"
            onSubmit={(e) => { e.preventDefault(); add.mutate(undefined, { onSuccess: (o) => { report(o); setAddress(""); setLabel(""); } }); }}>
            <Field label="Chain">
              {(id) => <Select id={id} value={chain} onChange={(e) => setChain(e.target.value as Chain)}>{CHAINS.map((c) => <option key={c}>{c}</option>)}</Select>}
            </Field>
            <Field label="Public address">{(id) => <Input id={id} spellCheck={false} autoComplete="off" className="font-mono" value={address} onChange={(e) => setAddress(e.target.value)} />}</Field>
            <Field label="Label (optional)">{(id) => <Input id={id} maxLength={80} value={label} onChange={(e) => setLabel(e.target.value)} />}</Field>
            <Button type="submit" variant="primary" disabled={!address.trim() || add.isPending}><Plus className="size-4" />{add.isPending ? "Adding…" : "Add wallet"}</Button>
          </form>
          <p className="mt-2 text-xs text-muted">Ethereum and Base share one address, so add it once for each chain you use.</p>
          <div className="mt-2"><ErrorNote error={add.error ?? remove.error} /></div>
          <EtherscanKey info={data?.etherscan} />
        </>
      )}
    </ConnectionCard>
  );
}

function EtherscanKey({ info }: { info?: ConnectionInfo }) {
  const [key, setKey] = useState("");
  const save = useDataMutation(() => api.post("/api/connections/etherscan", { apiKey: key.trim() }));
  const remove = useDataMutation(() => api.del("/api/connections/etherscan"));
  return (
    <form className="mt-6 flex flex-col gap-3 border-t border-line pt-4" onSubmit={(e) => { e.preventDefault(); save.mutate(undefined, { onSuccess: () => setKey("") }); }}>
      <div className="flex items-center justify-between gap-3">
        <h3 className="text-sm font-semibold">Ethereum and Base transaction history (optional)</h3>
        {info?.connected ? <Badge tone="good"><CheckCircle2 className="size-3" />Key saved</Badge> : <Badge>No key</Badge>}
      </div>
      <p className="text-sm text-muted">
        Balances work without a key. For transaction history, add a free{" "}
        <a className="text-accent underline" href="https://etherscan.io/apis" target="_blank" rel="noreferrer noopener">Etherscan API key</a>. It's stored encrypted.
      </p>
      <Field label="Etherscan API key" hint={info?.connected ? "Saved. Paste a new one to replace it." : undefined}>
        {(id) => <Input id={id} type="password" autoComplete="off" className="max-w-sm" value={key} onChange={(e) => setKey(e.target.value)} />}
      </Field>
      <FormActions>
        <Button type="submit" variant="primary" disabled={!key.trim() || save.isPending}>{save.isPending ? "Saving…" : info?.connected ? "Replace" : "Save"}</Button>
        {info?.connected && (
          <Button variant="danger" disabled={remove.isPending} onClick={() => confirm("Remove the Etherscan key? Wallet balances keep working.") && remove.mutate(undefined)}>
            Remove
          </Button>
        )}
      </FormActions>
      <ErrorNote error={save.error ?? remove.error} />
    </form>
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
              <Button size="sm" disabled={answer.isPending || r.status === "Mine"} onClick={() => answer.mutate({ id: r.id, mine: true })}>My wallet</Button>
              <Button size="sm" disabled={answer.isPending || r.status === "NotMine"} onClick={() => answer.mutate({ id: r.id, mine: false })}>Not mine</Button>
            </div>
          </li>
        ))}
      </ul>
      <p className="mt-3 text-xs text-muted">Changing to "Not mine" doesn't remove a wallet address that was already added; remove it in Wallets above.</p>
      <ErrorNote error={answer.error} />
    </Card>
  );
}

/* ---------- Data ---------- */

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
      setResult(`Imported ${r.imported} new of ${plural(r.total, "transaction")}. Duplicates were skipped.`);
      await qc.invalidateQueries({ queryKey: keys.data });
    } catch (err) { setError(err); } finally { setBusy(false); }
  }

  const columns = preview?.rows?.[0]?.map((h, i) => ({ i, label: map.hasHeader && h ? `${i + 1}: ${h}` : `Column ${i + 1}` })) ?? [];
  const ColumnSelect = ({ id, value, onChange, optional }: { id: string; value: number | null; onChange: (v: number | null) => void; optional?: boolean }) => (
    <Select id={id} value={value ?? ""} onChange={(e) => onChange(e.target.value === "" ? null : Number(e.target.value))}>
      {optional && <option value="">—</option>}
      {columns.map((c) => <option key={c.i} value={c.i}>{c.label}</option>)}
    </Select>
  );

  return (
    <Card title="Import statements (CSV, OFX, QFX)">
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
        {preview?.format === "ofx" && <p className="text-sm text-muted">OFX file with {plural(preview.count, "transaction")}.</p>}
        {preview?.format === "csv" && preview.rows && (
          <>
            <div className="overflow-x-auto border border-line">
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
              <label className="flex items-center gap-2"><input type="checkbox" checked={split} onChange={(e) => setSplit(e.target.checked)} />Separate debit and credit columns</label>
              <label className="flex items-center gap-2"><input type="checkbox" checked={map.invertAmounts} onChange={(e) => setMap({ ...map, invertAmounts: e.target.checked })} />Flip signs (charges show as positive)</label>
            </div>
            <div className="grid gap-3 sm:grid-cols-4">
              <Field label="Date">{(id) => <ColumnSelect id={id} value={map.dateColumn} onChange={(v) => setMap({ ...map, dateColumn: v ?? 0 })} />}</Field>
              <Field label="Description">{(id) => <ColumnSelect id={id} value={map.descriptionColumn} onChange={(v) => setMap({ ...map, descriptionColumn: v ?? 0 })} />}</Field>
              {split ? (
                <>
                  <Field label="Debit (money out)">{(id) => <ColumnSelect id={id} optional value={map.debitColumn} onChange={(v) => setMap({ ...map, debitColumn: v })} />}</Field>
                  <Field label="Credit (money in)">{(id) => <ColumnSelect id={id} optional value={map.creditColumn} onChange={(v) => setMap({ ...map, creditColumn: v })} />}</Field>
                </>
              ) : (
                <Field label="Amount">{(id) => <ColumnSelect id={id} value={map.amountColumn} onChange={(v) => setMap({ ...map, amountColumn: v })} />}</Field>
              )}
            </div>
          </>
        )}
        <FormActions>
          <Button type="submit" variant="primary" disabled={!file || !accountId || !preview || busy}>{busy ? "Importing…" : "Import"}</Button>
        </FormActions>
        <ErrorNote error={error} />
        {result && <Success>{result}</Success>}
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
    <Card
      title="Categorization rules"
      action={rules.data?.length ? (
        <Button size="sm" onClick={() => apply.mutate(undefined)} disabled={apply.isPending}>
          <RefreshCw className={`size-3.5 ${apply.isPending ? "animate-spin" : ""}`} />{apply.isPending ? "Applying…" : "Re-apply rules"}
        </Button>
      ) : undefined}
    >
      <Explainer>When a transaction's description or payee contains the text, it gets the category. Categories you set by hand are never overwritten.</Explainer>
      <ul className="mb-4 divide-y divide-line">
        {rules.data?.map((r) => (
          <li key={r.id} className="flex items-center justify-between py-2 text-sm">
            <span><span className="font-mono">"{r.pattern}"</span> → {r.category}</span>
            <Button size="sm" variant="ghost" aria-label={`Delete the "${r.pattern}" rule`}
              onClick={() => confirm(`Delete the "${r.pattern}" rule? Categories it already set stay as they are.`) && remove.mutate(r.id)}>
              <Trash2 className="size-3.5" />
            </Button>
          </li>
        ))}
        {rules.data?.length === 0 && <li className="py-2 text-sm text-muted">No rules yet. Tick "Apply to future matches" when categorizing a transaction to create one.</li>}
      </ul>
      <form className="grid gap-3 sm:grid-cols-[1fr_1fr_auto] sm:items-end" onSubmit={(e) => { e.preventDefault(); add.mutate(undefined, { onSuccess: () => setPattern("") }); }}>
        <Field label="Contains text">{(id) => <Input id={id} placeholder="e.g. SHELL" value={pattern} onChange={(e) => setPattern(e.target.value)} />}</Field>
        <Field label="Category">
          {(id) => (
            <Select id={id} value={category} onChange={(e) => setCategory(e.target.value)}>
              <option value="">Choose…</option>
              {categories.data?.map((c) => <option key={c}>{c}</option>)}
            </Select>
          )}
        </Field>
        <Button type="submit" variant="primary" disabled={pattern.trim().length < 2 || !category || add.isPending}><Plus className="size-4" />Add rule</Button>
      </form>
      <div className="mt-3 flex flex-col gap-2">
        <ErrorNote error={add.error ?? remove.error ?? apply.error} />
        {apply.data && <Success>Re-applied rules: {plural(apply.data.changed, "transaction")} changed.</Success>}
      </div>
    </Card>
  );
}

/* ---------- Claude and security ---------- */

function ClaudeAccessSection() {
  const { data } = useMcpAccess();
  const set = useSetMcpAccess();
  const [copied, setCopied] = useState(false);
  if (!data) return null;
  return (
    <Card title="Claude access (MCP)" action={data.enabled ? (data.tokenValid ? <Badge tone="good"><CheckCircle2 className="size-3" />On</Badge> : <Badge tone="warn">Needs attention</Badge>) : <Badge>Off</Badge>}>
      <Explainer>
        Powers the <strong>Ask</strong> page and lets Claude Code answer questions like "how much did I spend on food last month?" through a
        read-only MCP server, using your Claude subscription. It can read balances, transactions, holdings and loans, but can't change
        anything or see your passwords and API keys, and it only works while the app is unlocked. Anything Claude reads is sent to Anthropic to answer you.
      </Explainer>
      {!data.supported ? (
        <p className="text-sm text-muted">Needs the macOS Keychain, so it's only available when the app runs on your Mac.</p>
      ) : (
        <div className="flex flex-col gap-3">
          <FormActions>
            <Button variant={data.enabled ? "secondary" : "primary"} disabled={set.isPending} onClick={() => set.mutate(true)}>
              {data.enabled ? (data.tokenValid ? "Replace access token" : "Fix access token") : "Turn on Claude access"}
            </Button>
            {data.enabled && <Button variant="danger" disabled={set.isPending} onClick={() => set.mutate(false)}>Turn off</Button>}
            {data.enabled && data.createdAt && <span className="text-xs text-muted">Token created {relativeTime(data.createdAt)}, stored in your Keychain</span>}
          </FormActions>
          {data.enabled && data.registerCommand && (
            <div className="text-sm">
              <p className="text-muted">One-time setup: run <code className="font-mono text-ink">make mcp</code> in the repo, then register it with Claude Code:</p>
              <div className="mt-2 flex items-start gap-2">
                <code className="block flex-1 break-all bg-raised p-2 font-mono text-xs">{data.registerCommand}</code>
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

function SecuritySection() {
  const status = useVaultStatus();
  const qc = useQueryClient();
  const [idle, setIdle] = useState<number>();
  const [current, setCurrent] = useState("");
  const [next, setNext] = useState("");
  const [confirmNext, setConfirmNext] = useState("");
  const saveIdle = useDataMutation(() => api.put("/api/vault/settings", { idleLockMinutes: idle }));
  const change = useDataMutation(() => api.post("/api/vault/change-password", { currentPassword: current, newPassword: next }));
  const minLength = status.data?.minPasswordLength ?? 10;
  const saved = status.data?.idleLockMinutes ?? 15;

  return (
    <Card title="Security">
      <div className="grid gap-8 lg:grid-cols-2">
        <form className="flex flex-col gap-3" onSubmit={(e) => {
          e.preventDefault();
          saveIdle.mutate(undefined, { onSuccess: () => { setIdle(undefined); void qc.invalidateQueries({ queryKey: keys.status }); } });
        }}>
          <h3 className="text-sm font-semibold">Auto-lock</h3>
          <Field label="Lock after this many idle minutes" hint="1 to 240 minutes.">
            {(id) => <Input id={id} type="number" min={1} max={240} required className="max-w-28" value={idle ?? saved} onChange={(e) => { setIdle(Number(e.target.value)); saveIdle.reset(); }} />}
          </Field>
          <FormActions>
            <Button type="submit" variant="primary" disabled={idle == null || idle === saved || saveIdle.isPending}>{saveIdle.isPending ? "Saving…" : "Save"}</Button>
          </FormActions>
          <ErrorNote error={saveIdle.error} />
          {saveIdle.isSuccess && <Success>Saved.</Success>}
          <ul className="mt-2 list-disc space-y-1 pl-5 text-xs text-muted">
            <li>Your bank, Coinbase and Etherscan credentials are sealed with AES-256-GCM, using a key made from your password with Argon2id.</li>
            <li>Balances and transactions are stored in Postgres on Neon, which encrypts its storage. Connections use TLS.</li>
            <li>Keys live only in memory while unlocked and are wiped when the app locks. Syncing runs only while unlocked.</li>
          </ul>
        </form>
        <form className="flex flex-col gap-3" onSubmit={(e) => {
          e.preventDefault();
          change.mutate(undefined, { onSuccess: () => { setCurrent(""); setNext(""); setConfirmNext(""); } });
        }}>
          <h3 className="text-sm font-semibold">Change master password</h3>
          <Field label="Current password">
            {(id) => <Input id={id} type="password" autoComplete="current-password" value={current} onChange={(e) => { setCurrent(e.target.value); change.reset(); }} />}
          </Field>
          <Field label="New password" hint={`At least ${minLength} characters.`}>
            {(id) => <Input id={id} type="password" autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} />}
          </Field>
          <Field label="Confirm new password" error={next && confirmNext && next !== confirmNext ? "Passwords don't match." : undefined}>
            {(id) => <Input id={id} type="password" autoComplete="new-password" value={confirmNext} onChange={(e) => setConfirmNext(e.target.value)} />}
          </Field>
          <FormActions>
            <Button type="submit" variant="primary" disabled={!current || next.length < minLength || next !== confirmNext || change.isPending}>
              {change.isPending ? "Re-encrypting…" : "Change password"}
            </Button>
          </FormActions>
          <ErrorNote error={change.error} />
          {change.isSuccess && <Success>Password changed, and your credentials were re-encrypted.</Success>}
        </form>
      </div>
    </Card>
  );
}

function Explainer({ children }: { children: ReactNode }) {
  return <p className="mb-4 max-w-3xl text-sm text-muted">{children}</p>;
}

function FormActions({ children }: { children: ReactNode }) {
  return <div className="flex flex-wrap items-center gap-2">{children}</div>;
}
