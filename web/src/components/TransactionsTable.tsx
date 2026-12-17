import { useState } from "react";
import { api } from "../api/client";
import { useCategories, useDataMutation, useTransactions, type TransactionFilter, type TransactionSort } from "../api/hooks";
import type { Transaction } from "../api/types";
import { amount, date, money } from "../lib/format";
import { SortHeader, type Sort } from "./SortHeader";
import { Badge, Button, Empty, ErrorNote, Select, Spinner } from "./ui";

export function TransactionsTable({ filter, onPage, onSort, showAccount = true }: {
  filter: TransactionFilter;
  onPage: (page: number) => void;
  /** Sorting happens on the server (across all pages), so the parent stores it in the filter. */
  onSort: (sort: Sort<TransactionSort>) => void;
  showAccount?: boolean;
}) {
  const { data, isPending, error, isFetching } = useTransactions(filter);
  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;
  if (data.items.length === 0) return <Empty title="No transactions match" />;

  const pages = Math.max(1, Math.ceil(data.total / data.pageSize));
  const sort: Sort<TransactionSort> = { key: filter.sort ?? "date", dir: filter.dir ?? (filter.sort && filter.sort !== "date" ? "asc" : "desc") };
  return (
    <div className={isFetching ? "opacity-70 transition-opacity" : undefined}>
      <div className="overflow-x-auto">
        <table className="w-full text-sm">
          <thead>
            <tr className="border-b border-line text-left text-xs text-muted">
              <SortHeader label="Date" column="date" firstDir="desc" sort={sort} onSort={onSort} className="pr-3" />
              <SortHeader label="Description" column="description" sort={sort} onSort={onSort} className="pr-3" />
              {showAccount && <SortHeader label="Account" column="account" sort={sort} onSort={onSort} className="pr-3" />}
              <SortHeader label="Category" column="category" sort={sort} onSort={onSort} className="pr-3" />
              <SortHeader label="Amount" column="amount" align="right" sort={sort} onSort={onSort} />
            </tr>
          </thead>
          <tbody className="divide-y divide-line">
            {data.items.map((t) => <Row key={t.id} t={t} showAccount={showAccount} />)}
          </tbody>
        </table>
      </div>
      <div className="mt-4 flex items-center justify-between text-xs text-muted">
        <span className="num">
          {data.total.toLocaleString()} transactions
          {data.sum != null && <> · total <span className="font-medium text-ink">{money(Math.abs(data.sum))}</span></>}
        </span>
        <div className="flex items-center gap-2">
          <Button size="sm" disabled={data.page <= 1} onClick={() => onPage(data.page - 1)}>Previous</Button>
          <span className="num">Page {data.page} of {pages}</span>
          <Button size="sm" disabled={data.page >= pages} onClick={() => onPage(data.page + 1)}>Next</Button>
        </div>
      </div>
    </div>
  );
}

function Row({ t, showAccount }: { t: Transaction; showAccount: boolean }) {
  const categories = useCategories();
  const [rule, setRule] = useState(false);
  const update = useDataMutation((category: string) => api.patch(`/api/transactions/${t.id}`, { category: category || null, createRule: rule }));

  return (
    <tr className="align-top">
      <td className="num whitespace-nowrap py-2.5 pr-3 text-muted">{date(t.date)}</td>
      <td className="py-2.5 pr-3">
        <p className="max-w-md break-words">{t.description}</p>
        {t.pending && <Badge tone="warn">Pending</Badge>}
      </td>
      {showAccount && <td className="whitespace-nowrap py-2.5 pr-3 text-muted">{t.accountName}</td>}
      <td className="py-2 pr-3">
        <div className="flex min-w-44 flex-col gap-1">
          <Select
            aria-label="Category"
            className="py-1 text-xs"
            value={t.category ?? ""}
            disabled={update.isPending}
            onChange={(e) => update.mutate(e.target.value)}
          >
            <option value="">Uncategorized</option>
            {categories.data?.map((c) => <option key={c} value={c}>{c}</option>)}
          </Select>
          <label className="flex items-center gap-1.5 text-[11px] text-muted">
            <input type="checkbox" checked={rule} onChange={(e) => setRule(e.target.checked)} />
            Apply to future matches
          </label>
        </div>
      </td>
      <td className={`num whitespace-nowrap py-2.5 text-right font-medium ${t.amount > 0 ? "text-positive" : ""}`}>{amount(t.amount, t.currency)}</td>
    </tr>
  );
}
