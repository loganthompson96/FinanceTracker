import { useQueryClient } from "@tanstack/react-query";
import { Lock, ShieldCheck } from "lucide-react";
import { useEffect, useRef, useState, type FormEvent, type ReactNode } from "react";
import { api, ApiError, VAULT_LOCKED_EVENT } from "../api/client";
import type { VaultStatus } from "../api/types";
import { keys, useVaultStatus } from "../api/hooks";
import { Button, ErrorNote, Field, Input, Spinner } from "./ui";

/** Shows setup/unlock until the vault is open, and locks again on server signal or user inactivity. */
export function VaultGate({ children }: { children: ReactNode }) {
  const qc = useQueryClient();
  const status = useVaultStatus();

  useEffect(() => {
    const onLocked = () => {
      // Show the unlock screen right away, then confirm with the server.
      qc.setQueryData<VaultStatus>(keys.status, (s) => (s ? { ...s, authenticated: false } : s));
      qc.removeQueries({ queryKey: keys.data });
      void qc.invalidateQueries({ queryKey: keys.status });
    };
    window.addEventListener(VAULT_LOCKED_EVENT, onLocked);
    return () => window.removeEventListener(VAULT_LOCKED_EVENT, onLocked);
  }, [qc]);

  const authenticated = status.data?.state === "Unlocked" && status.data.authenticated;
  useActivityHeartbeat(authenticated && !status.data?.demo, status.data?.idleLockMinutes ?? 15);

  if (status.isPending) return <FullScreen><Spinner /></FullScreen>;
  if (status.isError) return <FullScreen><ErrorNote error={status.error} /></FullScreen>;
  if (authenticated) return <>{children}</>;
  return <FullScreen><UnlockForm setup={status.data.state === "NotInitialized"} minLength={status.data.minPasswordLength} /></FullScreen>;
}

/**
 * Tells the server the user is active (mouse/keyboard), at most once a minute, so the server-side
 * idle timer reflects real use. Locks locally too once the idle window passes.
 */
function useActivityHeartbeat(enabled: boolean, idleMinutes: number) {
  const lastActivity = useRef(0);
  const lastBeat = useRef(0);
  useEffect(() => {
    if (!enabled) return;
    lastActivity.current = Date.now();
    lastBeat.current = Date.now();
    const onActivity = () => {
      lastActivity.current = Date.now();
      if (Date.now() - lastBeat.current > 60_000) {
        lastBeat.current = Date.now();
        api.post("/api/vault/heartbeat").catch(() => undefined);
      }
    };
    const events = ["pointerdown", "keydown", "wheel", "pointermove"] as const;
    events.forEach((e) => window.addEventListener(e, onActivity, { passive: true }));
    const timer = window.setInterval(() => {
      if (Date.now() - lastActivity.current > idleMinutes * 60_000) {
        api.post("/api/vault/lock").catch(() => undefined).finally(() => window.dispatchEvent(new Event(VAULT_LOCKED_EVENT)));
      }
    }, 15_000);
    return () => {
      events.forEach((e) => window.removeEventListener(e, onActivity));
      window.clearInterval(timer);
    };
  }, [enabled, idleMinutes]);
}

function FullScreen({ children }: { children: ReactNode }) {
  return <div className="dark flex min-h-dvh items-center justify-center bg-black p-6 text-ink">{children}</div>;
}

function UnlockForm({ setup, minLength }: { setup: boolean; minLength: number }) {
  const qc = useQueryClient();
  const [password, setPassword] = useState("");
  const [confirm, setConfirm] = useState("");
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  async function submit(e: FormEvent) {
    e.preventDefault();
    setError(undefined);
    if (setup && password.length < minLength) return setError(`Use at least ${minLength} characters.`);
    if (setup && password !== confirm) return setError("Passwords don't match.");
    setBusy(true);
    try {
      await api.post(setup ? "/api/vault/setup" : "/api/vault/unlock", { password });
      setPassword("");
      setConfirm("");
      await qc.invalidateQueries({ queryKey: keys.status });
    } catch (err) {
      setError(err instanceof ApiError ? err.message : "Something went wrong.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <form onSubmit={submit} className="w-full max-w-md border-t-8 border-highlight bg-card p-8">
      <div className="mb-8">
        <div className="mb-4 inline-flex bg-highlight p-2.5 text-on-highlight">{setup ? <ShieldCheck className="size-6" /> : <Lock className="size-6" />}</div>
        <h1 className="display text-5xl">{setup ? "Create your vault" : "Unlock Finance Tracker"}</h1>
        <p className="mt-3 text-sm text-muted">
          {setup
            ? "Your master password seals your bank and Coinbase credentials. It's the only key and can't be recovered."
            : "Enter your master password to decrypt your data."}
        </p>
      </div>
      <div className="flex flex-col gap-4">
        <Field label="Master password" hint={setup ? `At least ${minLength} characters. A passphrase works well.` : undefined}>
          {(id) => (
            <Input id={id} type="password" autoComplete={setup ? "new-password" : "current-password"} autoFocus value={password}
              onChange={(e) => setPassword(e.target.value)} required />
          )}
        </Field>
        {setup && (
          <Field label="Confirm password">
            {(id) => <Input id={id} type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required />}
          </Field>
        )}
        <ErrorNote error={error} />
        <Button type="submit" variant="primary" disabled={busy || !password}>
          {busy ? "Deriving key…" : setup ? "Create vault" : "Unlock"}
        </Button>
      </div>
    </form>
  );
}
