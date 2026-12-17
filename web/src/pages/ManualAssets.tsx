import { Pencil, Plus, Trash2 } from "lucide-react";
import { useState, type FormEvent } from "react";
import { api } from "../api/client";
import { useDataMutation, useManualAssets } from "../api/hooks";
import type { ManualAsset } from "../api/types";
import { TrendChart } from "../components/charts";
import { Button, Card, Empty, ErrorNote, Field, Input, Modal, SectionHeader, Spinner, Stat, TextArea } from "../components/ui";
import { date, money, shortDate, today } from "../lib/format";

/** Vested stock and other assets with no feed, on the Investments page. Each update is kept as history. */
export function ManualAssetsSection() {
  const { data, isPending, error } = useManualAssets();
  const [editing, setEditing] = useState<ManualAsset | "new" | null>(null);
  if (isPending) return <Spinner />;
  if (error) return <ErrorNote error={error} />;
  const total = data.reduce((s, a) => s + a.value, 0);

  return (
    <section>
      <SectionHeader
        title="Vested stock & other assets"
        description={<>
          For assets with no feed, like vested company stock. Update the value when it vests or the price moves.
          {data.length > 0 && <> Total <span className="num font-semibold text-ink">{money(total)}</span>.</>}
        </>}
        actions={<Button variant="primary" onClick={() => setEditing("new")}><Plus className="size-4" />Add asset</Button>}
      />
      {data.length === 0 ? (
        <Empty title="No assets yet">Add your vested stock with its current dollar value.</Empty>
      ) : (
        <div className="grid gap-x-10 gap-y-8 lg:grid-cols-2">
          {data.map((a) => <AssetCard key={a.id} asset={a} onEdit={() => setEditing(a)} />)}
        </div>
      )}
      <Modal open={editing !== null} onClose={() => setEditing(null)} title={editing === "new" ? "Add asset" : "Update value"}>
        {editing !== null && <AssetForm asset={editing === "new" ? undefined : editing} onDone={() => setEditing(null)} />}
      </Modal>
    </section>
  );
}

function AssetCard({ asset: a, onEdit }: { asset: ManualAsset; onEdit: () => void }) {
  const remove = useDataMutation(() => api.del(`/api/manual-assets/${a.id}`));
  return (
    <Card
      title={a.name}
      action={
        <div className="flex gap-1">
          <Button size="sm" variant="ghost" onClick={onEdit} aria-label={`Update ${a.name}`}><Pencil className="size-3.5" /></Button>
          <Button size="sm" variant="ghost" aria-label={`Delete ${a.name}`} onClick={() => confirm(`Delete "${a.name}" and its value history?`) && remove.mutate(undefined)}>
            <Trash2 className="size-3.5" />
          </Button>
        </div>
      }
    >
      <Stat label={`Value as of ${date(a.asOf)}`} value={money(a.value)} sub={a.notes} />
      <ErrorNote error={remove.error} />
      {a.history.length > 1 && (
        <div className="mt-4">
          <TrendChart data={a.history} x="asOf" y="value" name="Value" xFormatter={shortDate} height={150} />
        </div>
      )}
    </Card>
  );
}

function AssetForm({ asset, onDone }: { asset?: ManualAsset; onDone: () => void }) {
  const [form, setForm] = useState({
    name: asset?.name ?? "Vested company stock",
    category: asset?.category ?? "Equity",
    value: asset ? String(asset.value) : "",
    asOf: today(),
    notes: asset?.notes ?? "",
  });
  const save = useDataMutation(() => {
    const body = { ...form, value: Number(form.value) };
    return asset ? api.put(`/api/manual-assets/${asset.id}`, body) : api.post("/api/manual-assets", body);
  });
  const submit = (e: FormEvent) => {
    e.preventDefault();
    save.mutate(undefined, { onSuccess: onDone });
  };

  return (
    <form onSubmit={submit} className="flex flex-col gap-4">
      <Field label="Name">{(id) => <Input id={id} required maxLength={120} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} />}</Field>
      <div className="grid grid-cols-2 gap-3">
        <Field label="Current value (USD)">
          {(id) => <Input id={id} type="number" min={0} step="0.01" required value={form.value} onChange={(e) => setForm({ ...form, value: e.target.value })} />}
        </Field>
        <Field label="As of">{(id) => <Input id={id} type="date" max={today()} value={form.asOf} onChange={(e) => setForm({ ...form, asOf: e.target.value })} />}</Field>
      </div>
      <Field label="Notes" hint="e.g. shares vested, grant ID, next vest date">
        {(id) => <TextArea id={id} rows={2} maxLength={2000} className="font-sans text-sm" value={form.notes} onChange={(e) => setForm({ ...form, notes: e.target.value })} />}
      </Field>
      <ErrorNote error={save.error} />
      <Button type="submit" variant="primary" disabled={save.isPending}>{asset ? "Save" : "Add asset"}</Button>
    </form>
  );
}
