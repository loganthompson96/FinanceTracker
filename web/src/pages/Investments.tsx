import { Link } from "react-router";
import { useInvestments, useManualAssets } from "../api/hooks";
import { HoldingsTable } from "../components/HoldingsTable";
import { SyncCryptoButton } from "../components/SyncCryptoButton";
import { RankedBars } from "../components/charts";
import { Badge, Card, Empty, ErrorNote, PageHeader, Spinner, Stat } from "../components/ui";
import { ACCOUNT_TYPE_LABEL, date, money, relativeTime } from "../lib/format";
import { useScrollToHash } from "../lib/scroll";

export function InvestmentsPage() {
  const investments = useInvestments();
  const assets = useManualAssets();
  useScrollToHash(!investments.isPending && !assets.isPending);
  if (investments.isPending || assets.isPending) return <Spinner />;
  if (investments.error || assets.error) return <ErrorNote error={investments.error ?? assets.error} />;

  const accounts = investments.data;
  const equity = assets.data.reduce((s, a) => s + a.value, 0);
  const total = accounts.reduce((s, a) => s + a.balance, 0) + equity;
  const byAccount = [
    ...accounts.map((a) => ({ label: a.name, value: a.balance })),
    ...assets.data.map((a) => ({ label: a.name, value: a.value })),
  ].filter((r) => r.value > 0).sort((a, b) => b.value - a.value);

  return (
    <>
      <PageHeader title="Investments" description="Brokerage and retirement accounts, Coinbase and your wallets."
        actions={<SyncCryptoButton />} />
      <div className="grid gap-4 lg:grid-cols-3">
        <Card><Stat label="Total invested value" value={money(total)} sub={`${accounts.length + assets.data.length} holdings sources`} /></Card>
        <Card title="By account" className="lg:col-span-2">
          {byAccount.length ? <RankedBars rows={byAccount} /> : <p className="text-sm text-muted">Nothing yet.</p>}
        </Card>
      </div>

      {accounts.length === 0 && assets.data.length === 0 && (
        <div className="mt-4">
          <Empty title="No investment accounts yet">
            Brokerage and retirement accounts come in through SimpleFIN. Add Coinbase and wallet addresses in <Link to="/settings" className="text-accent underline">Settings</Link>.
          </Empty>
        </div>
      )}

      <div className="mt-4 flex flex-col gap-4">
        {accounts.map((a) => (
          <Card
            key={a.id}
            title={<Link to={`/accounts/${a.id}`} className="hover:underline">{a.name}</Link>}
            action={
              <div className="flex items-center gap-3">
                <Badge>{a.institution ?? ACCOUNT_TYPE_LABEL[a.type]}</Badge>
                <span className="num text-sm font-semibold">{money(a.balance)}</span>
              </div>
            }
          >
            {a.holdings.length ? <HoldingsTable holdings={a.holdings} limit={5} /> : <p className="text-sm text-muted">No position detail from this source.</p>}
            <p className="mt-3 text-xs text-muted">Updated {relativeTime(a.balanceAsOf)}</p>
          </Card>
        ))}
        {assets.data.length > 0 && (
          <Card id="manual-assets" title="Vested stock & manual assets" action={<span className="num text-sm font-semibold">{money(equity)}</span>}>
            <ul className="divide-y divide-line">
              {assets.data.map((a) => (
                <li key={a.id} className="flex justify-between py-2.5 text-sm">
                  <span>{a.name} <span className="text-xs text-muted">as of {date(a.asOf)}</span></span>
                  <span className="num font-medium">{money(a.value)}</span>
                </li>
              ))}
            </ul>
          </Card>
        )}
      </div>
    </>
  );
}
