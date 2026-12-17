import { useSearchParams } from "react-router";
import { useAccounts, useCategories, type TransactionFilter } from "../api/hooks";
import { TransactionsTable } from "../components/TransactionsTable";
import { Card, Field, Input, PageHeader, Select } from "../components/ui";

export function TransactionsPage() {
  const accounts = useAccounts();
  const categories = useCategories();
  // Filters live in the URL, so links (e.g. a cash flow bar on the dashboard) open the page already filtered.
  const [params, setParams] = useSearchParams();
  const get = (k: keyof TransactionFilter) => params.get(k) || undefined;
  const flow = get("flow");
  const filter: TransactionFilter = {
    search: get("search"), accountId: get("accountId"), category: get("category"), from: get("from"), to: get("to"),
    flow: flow === "in" || flow === "out" ? flow : undefined,
    sort: get("sort") as TransactionFilter["sort"], dir: get("dir") as TransactionFilter["dir"],
    page: Number(params.get("page")) || 1,
    pageSize: 50,
  };
  const update = (patch: Partial<TransactionFilter>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(patch)) {
      if (v === undefined || v === "" || (k === "page" && v === 1)) next.delete(k);
      else next.set(k, String(v));
    }
    setParams(next, { replace: true });
  };
  const set = (patch: Partial<TransactionFilter>) => update({ ...patch, page: 1 });

  return (
    <>
      <PageHeader title="Transactions" description="Everything from your banks, cards, Coinbase, wallets and imports." />
      <Card>
        <div className="mb-5 grid gap-3 sm:grid-cols-3 lg:grid-cols-6">
          <Field label="Search">
            {(id) => <Input id={id} type="search" placeholder="Description or payee" value={filter.search ?? ""} onChange={(e) => set({ search: e.target.value })} />}
          </Field>
          <Field label="Account">
            {(id) => (
              <Select id={id} value={filter.accountId ?? ""} onChange={(e) => set({ accountId: e.target.value || undefined })}>
                <option value="">All accounts</option>
                {accounts.data?.map((a) => <option key={a.id} value={a.id}>{a.institution ? `${a.institution} · ` : ""}{a.name}</option>)}
              </Select>
            )}
          </Field>
          <Field label="Category">
            {(id) => (
              <Select id={id} value={filter.category ?? ""} onChange={(e) => set({ category: e.target.value || undefined })}>
                <option value="">All categories</option>
                <option value="Uncategorized">Uncategorized</option>
                {categories.data?.map((c) => <option key={c} value={c}>{c}</option>)}
              </Select>
            )}
          </Field>
          <Field label="Money" hint={filter.flow ? "Bank & cards, no transfers" : undefined}>
            {(id) => (
              <Select id={id} value={filter.flow ?? ""} onChange={(e) => set({ flow: (e.target.value || undefined) as TransactionFilter["flow"] })}>
                <option value="">In and out</option>
                <option value="in">Money in</option>
                <option value="out">Money out</option>
              </Select>
            )}
          </Field>
          <Field label="From">{(id) => <Input id={id} type="date" value={filter.from ?? ""} onChange={(e) => set({ from: e.target.value || undefined })} />}</Field>
          <Field label="To">{(id) => <Input id={id} type="date" value={filter.to ?? ""} onChange={(e) => set({ to: e.target.value || undefined })} />}</Field>
        </div>
        <TransactionsTable filter={filter} onPage={(page) => update({ page })} onSort={(s) => set({ sort: s.key, dir: s.dir })} />
      </Card>
    </>
  );
}
