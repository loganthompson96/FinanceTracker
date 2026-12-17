import { clsx } from "clsx";
import { Lock, Moon, RefreshCw, Sun } from "lucide-react";
import { useState } from "react";
import { NavLink, Outlet } from "react-router";
import { useTheme } from "../lib/theme";
import { api, VAULT_LOCKED_EVENT } from "../api/client";
import { useSyncAll, useVaultStatus } from "../api/hooks";
import type { SyncOutcome } from "../api/types";
import { TransferPrompt } from "./TransferPrompt";
import { Button } from "./ui";

const iconButton =
  "inline-flex size-11 items-center justify-center text-white hover:bg-white/15 focus-visible:outline-2 focus-visible:outline-highlight";

const nav = [
  { to: "/", label: "Dashboard" },
  { to: "/accounts", label: "Accounts" },
  { to: "/transactions", label: "Transactions" },
  { to: "/budget", label: "Budget" },
  { to: "/investments", label: "Investments" },
  { to: "/debts", label: "Debts" },
  { to: "/ask", label: "Ask" },
  { to: "/settings", label: "Settings" },
];

export function Layout() {
  const sync = useSyncAll();
  const demo = useVaultStatus().data?.demo ?? false;
  const { dark, toggle } = useTheme();
  const [syncResult, setSyncResult] = useState<SyncOutcome[]>();

  // VaultGate handles the rest: it shows the unlock screen and drops the loaded data. (Clearing the whole query
  // cache here used to remove the vault status too, so the gate never noticed and the button seemed to do nothing.)
  async function lock() {
    await api.post("/api/vault/lock").catch(() => undefined);
    window.dispatchEvent(new Event(VAULT_LOCKED_EVENT));
  }

  const problems = syncResult?.flatMap((r) => r.messages.map((m) => `${r.source}: ${m}`)) ?? [];

  return (
    <div className="min-h-dvh">
      <header className="z-20 bg-black md:sticky md:top-0 text-white dark:border-b dark:border-line">
        <div className="mx-auto flex max-w-7xl flex-wrap items-center gap-x-8 gap-y-1 px-6 py-2 lg:px-10">
          <span className="display bg-highlight px-2.5 py-1 text-2xl text-on-highlight">Finance</span>
          <nav aria-label="Main" className="flex flex-1 flex-wrap gap-x-6 gap-y-0">
            {nav.map(({ to, label }) => (
              <NavLink
                key={to}
                to={to}
                end={to === "/"}
                className={({ isActive }) =>
                  clsx(
                    "border-b-[3px] py-3 text-sm font-semibold transition-colors focus-visible:outline-2 focus-visible:outline-highlight",
                    isActive ? "border-highlight text-highlight" : "border-transparent text-white hover:text-highlight",
                  )
                }
              >
                {label}
              </NavLink>
            ))}
          </nav>
          <div className="flex items-center gap-1">
            {!demo && <button
              type="button"
              onClick={() => sync.mutate(undefined, { onSuccess: setSyncResult })}
              disabled={sync.isPending}
              className="inline-flex min-h-11 items-center gap-2 bg-white px-4 text-sm font-bold text-black hover:bg-highlight disabled:opacity-60 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-highlight"
            >
              <RefreshCw className={clsx("size-4", sync.isPending && "animate-spin")} />
              {sync.isPending ? "Syncing…" : "Sync now"}
            </button>}
            <button type="button" onClick={toggle} aria-label={dark ? "Switch to light mode" : "Switch to dark mode"} className={iconButton}>
              {dark ? <Sun className="size-4" /> : <Moon className="size-4" />}
            </button>
            {!demo && (
              <button type="button" onClick={lock} aria-label="Lock" title="Lock" className={iconButton}>
                <Lock className="size-4" />
              </button>
            )}
          </div>
        </div>
      </header>
      {demo && (
        <div className="bg-highlight px-6 py-2 text-center text-sm font-semibold text-on-highlight lg:px-10">
          Demo with a fictional household's data. It's read-only, so edits are turned off.{" "}
          <a className="underline" href="https://github.com/loganthompson96/FinanceTracker">View the code on GitHub</a>
        </div>
      )}
      <main className="px-6 py-10 lg:px-10">
        <div className="mx-auto max-w-7xl">
          {(problems.length > 0 || sync.isError) && (
            <div className="mb-6 border-l-4 border-highlight bg-highlight/15 px-4 py-3 text-sm">
              <div className="flex items-start justify-between gap-4">
                <ul className="list-disc pl-4 text-ink">
                  {sync.isError && <li>{sync.error.message}</li>}
                  {problems.map((p) => <li key={p}>{p}</li>)}
                </ul>
                <Button size="sm" variant="ghost" onClick={() => { setSyncResult(undefined); sync.reset(); }}>Dismiss</Button>
              </div>
            </div>
          )}
          <TransferPrompt />
          <Outlet />
        </div>
      </main>
    </div>
  );
}
