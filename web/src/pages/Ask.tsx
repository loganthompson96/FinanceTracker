import { useMutation } from "@tanstack/react-query";
import { ArrowUp, CheckCircle2, Circle, Eraser, Sparkles } from "lucide-react";
import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from "react";
import Markdown from "react-markdown";
import remarkGfm from "remark-gfm";
import { api } from "../api/client";
import { Button, ErrorNote, PageHeader, Spinner } from "../components/ui";
import { useSetMcpAccess, useVaultStatus } from "../api/hooks";
import { loadConversation, saveConversation, useChatStatus, type ChatReply, type ChatStatus, type Turn } from "../lib/chat";
import { DEMO_EXAMPLES, demoAnswer } from "../lib/demoChat";

/** The same questions the demo answers, so a real install and the demo suggest the same things. */
const SUGGESTIONS = DEMO_EXAMPLES.map((e) => e.question);

const TOOL_LABELS: Record<string, string> = {
  get_overview: "overview",
  get_net_worth_history: "net worth history",
  list_accounts: "accounts",
  search_transactions: "transactions",
  get_spending: "spending",
  list_categories: "categories",
  get_investments: "investments",
  list_loans: "loans",
  get_loan_payoff: "loan payoff",
};

export function AskPage() {
  const demo = useVaultStatus().data?.demo ?? false;
  const { data: status, isPending: statusPending } = useChatStatus();
  const [turns, setTurns] = useState<Turn[]>(loadConversation);
  const [draft, setDraft] = useState("");
  const endRef = useRef<HTMLDivElement>(null);

  const ask = useMutation({
    mutationFn: (history: Turn[]) =>
      demo
        ? demoAnswer(history.at(-1)!.content)
        : api.post<ChatReply>("/api/chat", { messages: history.slice(-40).map(({ role, content }) => ({ role, content })) }),
    onSuccess: (reply, history) => update([...history, { role: "assistant", content: reply.answer, tools: reply.toolsUsed }]),
  });

  function update(next: Turn[]) {
    saveConversation(next);
    setTurns(next);
  }

  // Braces matter: newer browsers return a Promise from scrollIntoView, and React would call it as a cleanup.
  useEffect(() => {
    endRef.current?.scrollIntoView({ behavior: "smooth", block: "end" });
  }, [turns.length, ask.isPending]);

  function send(text: string) {
    const question = text.trim();
    if (!question || ask.isPending) return;
    const history = [...turns, { role: "user" as const, content: question.slice(0, 8000) }];
    update(history);
    setDraft("");
    ask.mutate(history);
  }

  function onSubmit(e: FormEvent) {
    e.preventDefault();
    send(draft);
  }

  function onKeyDown(e: KeyboardEvent<HTMLTextAreaElement>) {
    if (e.key === "Enter" && !e.shiftKey && !e.nativeEvent.isComposing) {
      e.preventDefault();
      send(draft);
    }
  }

  if (statusPending && !demo) return <Spinner />;

  return (
    <div className="flex min-h-[calc(100vh-6rem)] flex-col">
      <PageHeader
        title="Ask"
        description={demo
          ? "Example answers, worked out from this demo's data. In your own copy, Ask runs Claude Code on your Mac and answers any question."
          : "Ask Claude about your accounts, spending, investments and loans. Uses your Claude subscription through Claude Code."}
        actions={turns.length > 0 && (
          <Button onClick={() => { update([]); ask.reset(); }} disabled={ask.isPending}><Eraser className="size-4" />New conversation</Button>
        )}
      />

      {!status?.ready && !demo ? (
        <SetupChecklist status={status} />
      ) : (
        <>
          <div className="flex-1 space-y-5 pb-4" aria-live="polite">
            {turns.length === 0 && (
              <div className="border-2 border-ink/15 bg-card p-6">
                <div className="flex items-center gap-2 text-sm font-medium"><Sparkles className="size-4 text-accent" />Try asking</div>
                <Suggestions questions={SUGGESTIONS} onPick={send} disabled={ask.isPending} />
                <p className="mt-4 text-xs text-muted">
                  {demo
                    ? "Each answer is computed from the demo's fictional data with the same read-only lookups Claude uses, so you can see what Ask does."
                    : <>Claude reads your data through read-only lookups; it can't change anything, open files or run commands. Questions and the
                      figures it looks up are sent to Anthropic and count toward your Claude plan's usage. Answers take 10-30 seconds.</>}
                </p>
              </div>
            )}

            {turns.map((t, i) =>
              t.role === "user" ? (
                <div key={i} className="flex justify-end">
                  <div className="max-w-[80%] whitespace-pre-wrap bg-ink px-4 py-2.5 text-sm text-surface">{t.content}</div>
                </div>
              ) : (
                <div key={i} className="max-w-[90%]">
                  <div className="prose-chat border-2 border-ink/15 bg-card px-4 py-3 text-sm">
                    <Markdown remarkPlugins={[remarkGfm]}>{t.content}</Markdown>
                  </div>
                  {t.tools && t.tools.length > 0 && (
                    <p className="mt-1 px-1 text-xs text-muted">Looked at: {[...new Set(t.tools.map((n) => TOOL_LABELS[n] ?? n))].join(", ")}</p>
                  )}
                </div>
              ),
            )}

            {ask.isPending && (
              <div className="max-w-[90%] border-2 border-ink/15 bg-card px-4 py-3">
                <Spinner label="Looking through your finances…" />
              </div>
            )}
            {ask.isError && (
              <div className="flex items-center gap-3">
                <ErrorNote error={ask.error} />
                <Button size="sm" onClick={() => ask.mutate(turns)}>Retry</Button>
              </div>
            )}
            <div ref={endRef} />
          </div>

          {demo ? (
            turns.length > 0 && (
              <div className="sticky bottom-0 -mx-1 border-t-2 border-ink/15 bg-surface px-1 pb-2 pt-3">
                <p className="text-sm font-semibold">Ask another example</p>
                <Suggestions questions={SUGGESTIONS.filter((q) => !turns.some((t) => t.role === "user" && t.content === q))} onPick={send} disabled={ask.isPending} />
              </div>
            )
          ) : (
          <form onSubmit={onSubmit} className="sticky bottom-0 -mx-1 bg-surface px-1 pb-2 pt-2">
            <div className="flex items-end gap-2 border-2 border-ink/25 bg-card p-2 focus-within:border-accent">
              <label htmlFor="ask-input" className="sr-only">Question</label>
              <textarea
                id="ask-input"
                rows={1}
                value={draft}
                onChange={(e) => setDraft(e.target.value)}
                onKeyDown={onKeyDown}
                maxLength={8000}
                placeholder="Ask about your finances…"
                className="max-h-40 min-h-10 flex-1 resize-none bg-transparent px-2 py-2 text-sm outline-none field-sizing-content"
              />
              <Button type="submit" variant="primary" aria-label="Send" disabled={!draft.trim() || ask.isPending}><ArrowUp className="size-4" /></Button>
            </div>
            <p className="mt-1 px-2 text-xs text-muted">Enter to send, Shift+Enter for a new line. Answers can be wrong; check important numbers.</p>
          </form>
          )}
        </>
      )}
    </div>
  );
}

function Suggestions({ questions, onPick, disabled }: { questions: string[]; onPick: (q: string) => void; disabled?: boolean }) {
  if (questions.length === 0) return <p className="mt-2 text-sm text-muted">That's every example. Start a new conversation to see them again.</p>;
  return (
    <div className="mt-3 flex flex-wrap gap-2">
      {questions.map((q) => (
        <button key={q} type="button" onClick={() => onPick(q)} disabled={disabled}
          className="border-2 border-ink/25 bg-surface px-3 py-1.5 text-left text-sm font-medium hover:border-ink hover:bg-highlight hover:text-on-highlight disabled:opacity-50">
          {q}
        </button>
      ))}
    </div>
  );
}

function SetupChecklist({ status }: { status?: ChatStatus }) {
  const enable = useSetMcpAccess();
  const steps = [
    {
      done: !!status?.claudeFound,
      title: "Claude Code is installed",
      help: <>Install Claude Code, then run <code className="font-mono">claude</code> in Terminal once and sign in with your Claude account.</>,
    },
    {
      done: !!status?.mcpServerBuilt,
      title: "The FinanceTracker MCP server is built",
      help: <>Run <code className="font-mono">make mcp</code> in the FinanceTracker folder (or restart with <code className="font-mono">make run</code>).</>,
    },
    {
      done: !!status?.mcpTokenValid,
      title: status?.mcpAccessEnabled && !status.mcpTokenValid ? "Claude access needs attention" : "Claude access is on",
      help: status?.mcpAccessSupported === false ? <>Needs the macOS Keychain, so it's only available when the app runs on your Mac.</> : (
        <>
          {status?.mcpAccessEnabled && <p>The access token saved in your Keychain doesn't match. Fixing it creates a new one.</p>}
          <Button size="sm" variant="primary" className="mt-1" disabled={enable.isPending} onClick={() => enable.mutate(true)}>
            {status?.mcpAccessEnabled ? "Fix access token" : "Turn on Claude access"}
          </Button>
        </>
      ),
    },
  ];
  return (
    <div className="border-2 border-ink/15 bg-card p-6 text-sm">
      <p className="font-medium">A few things to set up first</p>
      <ul className="mt-3 space-y-3">
        {steps.map((s) => (
          <li key={s.title} className="flex gap-3">
            {s.done ? <CheckCircle2 className="mt-0.5 size-4 shrink-0 text-positive" aria-label="Done" /> : <Circle className="mt-0.5 size-4 shrink-0 text-muted" aria-label="Not done" />}
            <div>
              <p className={s.done ? "text-muted" : "font-medium"}>{s.title}</p>
              {!s.done && <div className="mt-0.5 text-muted">{s.help}</div>}
            </div>
          </li>
        ))}
      </ul>
      {status?.claudeVersion && <p className="mt-4 text-xs text-muted">Found Claude Code {status.claudeVersion}. If it isn't signed in, the first question will tell you.</p>}
      <ErrorNote error={enable.error} />
    </div>
  );
}
