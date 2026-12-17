import { Area, AreaChart, Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis, type TooltipContentProps } from "recharts";
import { money, moneyCompact } from "../lib/format";

const axis = { stroke: "var(--text-secondary)", fontSize: 11, tickLine: false, axisLine: false } as const;

type Row = Record<string, string | number | null>;

function TooltipBox({ active, payload, label, formatLabel }: Partial<TooltipContentProps<number, string>> & { formatLabel?: (l: string) => string }) {
  if (!active || !payload?.length) return null;
  return (
    <div className="border-2 border-ink bg-card px-3 py-2 text-xs">
      <p className="mb-1 font-bold text-ink">{formatLabel ? formatLabel(String(label)) : String(label)}</p>
      {payload.filter((p) => p.value != null).map((p) => (
        <p key={String(p.dataKey)} className="flex items-center gap-2 text-muted">
          <span className="inline-block size-2.5" style={{ background: p.color }} />
          <span>{p.name}</span>
          <span className="num ml-auto pl-3 font-medium text-ink">{money(Number(p.value))}</span>
        </p>
      ))}
    </div>
  );
}

/**
 * Single-series trend (net worth, loan balance): 2px line with soft fill, crosshair tooltip, no legend.
 * `dashed` draws a second, dashed key in the same color for estimated values (null where there are none).
 */
export function TrendChart({ data, x, y, name, xFormatter, height = 240, dashed }: {
  data: Row[]; x: string; y: string; name: string; xFormatter: (v: string) => string; height?: number;
  dashed?: { key: string; name: string };
}) {
  const solidPoints = data.filter((r) => r[y] != null).length;
  return (
    <div style={{ height }} role="img" aria-label={`${name} over time`}>
      <ResponsiveContainer>
        <AreaChart data={data} margin={{ top: 8, right: 8, bottom: 0, left: 0 }}>
          <CartesianGrid vertical={false} stroke="var(--grid)" />
          <XAxis dataKey={x} {...axis} tickFormatter={xFormatter} minTickGap={32} />
          <YAxis {...axis} tickFormatter={(v: number) => moneyCompact(v)} width={64} />
          <Tooltip content={<TooltipBox formatLabel={xFormatter} />} cursor={{ stroke: "var(--text-secondary)", strokeDasharray: "3 3" }} />
          <Area type="monotone" dataKey={y} name={name} stroke="var(--series-1)" strokeWidth={2.5} fill="var(--series-1)" fillOpacity={0.08}
            dot={solidPoints === 1 ? { r: 4, fill: "var(--series-1)" } : false}
            activeDot={{ r: 5, stroke: "var(--surface-1)", strokeWidth: 2 }} />
          {dashed && (
            <Area type="monotone" dataKey={dashed.key} name={dashed.name} stroke="var(--series-1)" strokeWidth={2} strokeDasharray="5 4"
              fill="none" dot={false} activeDot={{ r: 5, stroke: "var(--surface-1)", strokeWidth: 2 }} />
          )}
        </AreaChart>
      </ResponsiveContainer>
    </div>
  );
}

/** Two-series grouped bars (income vs spending) with legend. With `onBarClick`, each bar opens something. */
export function PairedBars({ data, x, series, xFormatter, height = 240, onBarClick }: {
  data: Row[]; x: string; series: { key: string; name: string; color: string }[]; xFormatter: (v: string) => string; height?: number;
  onBarClick?: (row: Row, seriesKey: string) => void;
}) {
  return (
    <div>
      <div className="mb-2 flex gap-4 text-sm text-ink">
        {series.map((s) => (
          <span key={s.key} className="flex items-center gap-1.5">
            <span className="inline-block size-3" style={{ background: s.color }} />
            {s.name}
          </span>
        ))}
      </div>
      <div style={{ height }} role="img" aria-label={series.map((s) => s.name).join(" vs ")}>
        <ResponsiveContainer>
          <BarChart data={data} margin={{ top: 8, right: 8, bottom: 0, left: 0 }} barGap={2} barCategoryGap="28%">
            <CartesianGrid vertical={false} stroke="var(--grid)" />
            <XAxis dataKey={x} {...axis} tickFormatter={xFormatter} />
            <YAxis {...axis} tickFormatter={(v: number) => moneyCompact(v)} width={64} />
            <Tooltip content={<TooltipBox formatLabel={xFormatter} />} cursor={{ fill: "var(--surface-2)" }} />
            {series.map((s) => (
              <Bar key={s.key} dataKey={s.key} name={s.name} fill={s.color} maxBarSize={32}
                cursor={onBarClick ? "pointer" : undefined}
                onClick={onBarClick ? (_, index) => { const row = data[index]; if (row) onBarClick(row, s.key); } : undefined} />
            ))}
          </BarChart>
        </ResponsiveContainer>
      </div>
    </div>
  );
}

/** Ranked magnitudes as plain HTML bars: label, bar, value. Readable without hover. With `onSelect`, rows are buttons. */
export function RankedBars({ rows, color = "var(--series-1)", onSelect }: {
  rows: { label: string; value: number }[]; color?: string; onSelect?: (label: string) => void;
}) {
  const max = Math.max(...rows.map((r) => r.value), 1);
  const grid = "grid w-full grid-cols-[7.5rem_1fr_auto] items-center gap-3 text-sm";
  const content = (r: { label: string; value: number }) => (
    <>
      <span className="truncate text-left">{r.label}</span>
      <span className="h-6">
        <span className="block h-6" style={{ width: `${(r.value / max) * 100}%`, background: color }} />
      </span>
      <span className="num text-right font-bold">{money(r.value)}</span>
    </>
  );
  return (
    <ul className="flex flex-col gap-1.5">
      {rows.map((r) => (
        <li key={r.label} title={`${r.label}: ${money(r.value)}`}>
          {onSelect ? (
            <button type="button" onClick={() => onSelect(r.label)} className={`${grid} px-1.5 py-1 hover:bg-raised focus-visible:outline-2 focus-visible:outline-accent`}>
              {content(r)}
            </button>
          ) : (
            <div className={`${grid} px-1.5 py-1`}>{content(r)}</div>
          )}
        </li>
      ))}
    </ul>
  );
}
