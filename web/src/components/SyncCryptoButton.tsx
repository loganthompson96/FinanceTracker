import { RefreshCw } from "lucide-react";
import { useState } from "react";
import { useSyncCrypto } from "../api/hooks";
import type { SyncOutcome } from "../api/types";
import { Button, ErrorNote } from "./ui";

/** Syncs Coinbase + wallet addresses only, leaving the SimpleFIN quota untouched. */
export function SyncCryptoButton() {
  const sync = useSyncCrypto();
  const [result, setResult] = useState<SyncOutcome[]>();
  const problems = result?.flatMap((r) => r.messages) ?? [];
  return (
    <div className="flex flex-col items-end gap-1">
      <Button size="sm" onClick={() => sync.mutate(undefined, { onSuccess: setResult })} disabled={sync.isPending}>
        <RefreshCw className={`size-3.5 ${sync.isPending ? "animate-spin" : ""}`} />{sync.isPending ? "Syncing…" : "Sync crypto"}
      </Button>
      {result && <span className={`text-xs ${problems.length ? "text-warn" : "text-positive"}`}>{problems.length ? problems.join(" ") : "✓ Up to date"}</span>}
      <ErrorNote error={sync.error} />
    </div>
  );
}
