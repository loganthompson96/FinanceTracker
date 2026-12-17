import { Bitcoin } from "lucide-react";
import { useAnswerTransfer, useTransferReviews } from "../api/hooks";
import { date, money, quantity } from "../lib/format";
import { Button, ErrorNote } from "./ui";

/** Asks, one at a time, whether each BTC send out of Coinbase went to the user's own wallet. */
export function TransferPrompt() {
  const { data } = useTransferReviews("Pending");
  const answer = useAnswerTransfer();
  const next = data?.[0];
  if (!next) return null;

  return (
    <div className="mb-6 rounded-xl border border-accent/40 bg-accent/8 p-4" role="region" aria-label="Transfer question">
      <div className="flex flex-wrap items-start gap-4">
        <div className="rounded-full bg-accent/15 p-2 text-accent"><Bitcoin className="size-5" /></div>
        <div className="min-w-0 flex-1">
          <p className="text-sm font-semibold">Was this sent to your wallet?</p>
          <p className="mt-1 text-sm text-muted">
            On <span className="text-ink">{date(next.date)}</span> you sent{" "}
            <span className="num font-medium text-ink">{quantity(next.amount)} {next.symbol}</span>
            {next.usdAmount != null && <> ({money(next.usdAmount)})</>} from Coinbase to
          </p>
          <p className="mt-1 break-all font-mono text-xs text-ink">{next.address}</p>
          <p className="mt-2 text-xs text-muted">
            If yes, the app tracks this address as part of your Coinbase Wallet.
            {data.length > 1 && <> {data.length - 1} more to review after this.</>}
          </p>
          <ErrorNote error={answer.error} />
        </div>
        <div className="flex gap-2">
          <Button variant="primary" disabled={answer.isPending} onClick={() => answer.mutate({ id: next.id, mine: true })}>Yes, my wallet</Button>
          <Button disabled={answer.isPending} onClick={() => answer.mutate({ id: next.id, mine: false })}>No</Button>
        </div>
      </div>
    </div>
  );
}
