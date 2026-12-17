import { ArrowDown, ArrowUp, ArrowUpDown } from "lucide-react";
import type { ReactNode } from "react";

export type SortDir = "asc" | "desc";
export type Sort<K extends string> = { key: K; dir: SortDir };

/**
 * A clickable column header. Clicking a new column sorts it (`firstDir`, e.g. biggest first for money);
 * clicking the sorted column again flips the direction.
 */
export function SortHeader<K extends string>({ label, column, sort, onSort, firstDir = "asc", align = "left", className = "" }: {
  label: ReactNode;
  column: K;
  sort: Sort<K>;
  onSort: (next: Sort<K>) => void;
  firstDir?: SortDir;
  align?: "left" | "right";
  className?: string;
}) {
  const active = sort.key === column;
  const Icon = !active ? ArrowUpDown : sort.dir === "asc" ? ArrowUp : ArrowDown;
  return (
    <th className={`py-2 font-medium ${align === "right" ? "text-right" : ""} ${className}`} aria-sort={active ? (sort.dir === "asc" ? "ascending" : "descending") : "none"}>
      <button
        type="button"
        onClick={() => onSort({ key: column, dir: active ? (sort.dir === "asc" ? "desc" : "asc") : firstDir })}
        className={`group inline-flex items-center gap-1 hover:text-ink ${active ? "text-ink" : ""} ${align === "right" ? "flex-row-reverse" : ""}`}
      >
        {label}
        <Icon className={`size-3 ${active ? "" : "opacity-0 group-hover:opacity-60"}`} />
      </button>
    </th>
  );
}
