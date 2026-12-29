import { ChevronDown, ChevronUp } from "lucide-react";
import { useState } from "react";
import type { Holding } from "../api/types";
import { money, quantity } from "../lib/format";
import { sortRows } from "../lib/sort";
import { SortHeader, type Sort } from "./SortHeader";

/** Largest value first until a column header is clicked. With `limit`, only that many show until the user expands the table. */
type HoldingColumn = "asset" | "quantity" | "price" | "value" | "gain";
const gainOf = (h: Holding) => (h.value != null && h.costBasis != null && h.costBasis > 0 ? h.value - h.costBasis : null);
const valueOf = (h: Holding, key: HoldingColumn) =>
  key === "asset" ? h.symbol : key === "quantity" ? h.quantity : key === "price" ? h.price : key === "gain" ? gainOf(h) : h.value;

export function HoldingsTable({ holdings, limit }: { holdings: Holding[]; limit?: number }) {
  const [expanded, setExpanded] = useState(false);
  const [sort, setSort] = useState<Sort<HoldingColumn>>({ key: "value", dir: "desc" });
  const total = holdings.reduce((s, h) => s + (h.value ?? 0), 0);
  const collapsible = limit != null && holdings.length > limit;
  const sorted = sortRows(holdings, sort, valueOf);
  const shown = collapsible && !expanded ? sorted.slice(0, limit) : sorted;
  return (
    <div>
      <div className="overflow-x-auto">
        <table className="w-full text-sm">
          <thead>
            <tr className="border-b border-line text-left text-xs text-muted">
              <SortHeader label="Asset" column="asset" sort={sort} onSort={setSort} className="pr-3" />
              <SortHeader label="Quantity" column="quantity" firstDir="desc" align="right" sort={sort} onSort={setSort} className="pr-3" />
              <SortHeader label="Price" column="price" firstDir="desc" align="right" sort={sort} onSort={setSort} className="pr-3" />
              <SortHeader label="Value" column="value" firstDir="desc" align="right" sort={sort} onSort={setSort} className="pr-3" />
              <SortHeader label="Gain/loss" column="gain" firstDir="desc" align="right" sort={sort} onSort={setSort} className="pr-3" />
              <th className="py-2 text-right font-medium">Share</th>
            </tr>
          </thead>
          <tbody className="divide-y divide-line">
            {shown.map((h, i) => {
              const gain = gainOf(h);
              return (
                <tr key={`${h.symbol}-${i}`}>
                  <td className="py-2.5 pr-3">
                    <p className="font-medium">{h.symbol}</p>
                    {h.name && h.name !== h.symbol && <p className="text-xs text-muted">{h.name}</p>}
                    {h.underlyingQuantity != null && (
                      <p className="num text-xs font-medium text-accent">≈ {quantity(h.underlyingQuantity)} {h.underlyingSymbol}{h.underlyingSymbol !== "BTC" && " staked"}</p>
                    )}
                  </td>
                  <td className="num py-2.5 pr-3 text-right">{quantity(h.quantity)}</td>
                  <td className="num py-2.5 pr-3 text-right">{h.price != null ? money(h.price) : "—"}</td>
                  <td className="num py-2.5 pr-3 text-right font-medium">{h.value != null ? money(h.value) : <span className="text-muted">no price</span>}</td>
                  <td className={`num py-2.5 pr-3 text-right ${gain == null ? "text-muted" : gain >= 0 ? "text-positive" : "text-negative"}`}>
                    {gain == null ? "—" : `${gain >= 0 ? "+" : ""}${money(gain)}`}
                  </td>
                  <td className="num py-2.5 text-right text-muted">{total > 0 && h.value != null ? `${((h.value / total) * 100).toFixed(1)}%` : "—"}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
      {collapsible && (
        <button
          type="button"
          onClick={() => setExpanded((e) => !e)}
          aria-expanded={expanded}
          className="mt-2 inline-flex items-center gap-1 text-xs font-medium text-accent hover:underline"
        >
          {expanded ? (
            <>Show {limit} <ChevronUp className="size-3.5" /></>
          ) : (
            <>Show all {holdings.length} <ChevronDown className="size-3.5" /></>
          )}
        </button>
      )}
    </div>
  );
}
