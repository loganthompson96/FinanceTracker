import { useQuery } from "@tanstack/react-query";
import { api, VAULT_LOCKED_EVENT } from "../api/client";
import { keys } from "../api/hooks";

export type Turn = { role: "user" | "assistant"; content: string; tools?: string[] };
export type ChatReply = { answer: string; toolsUsed: string[] };
export type ChatStatus = {
  claudeFound: boolean;
  claudeVersion?: string;
  mcpServerBuilt: boolean;
  mcpAccessEnabled: boolean;
  mcpTokenValid: boolean;
  mcpAccessSupported: boolean;
  ready: boolean;
};

// The conversation lives in memory only (never written to disk): it survives switching pages,
// but not a reload or the vault locking.
const store: { turns: Turn[] } = { turns: [] };
window.addEventListener(VAULT_LOCKED_EVENT, () => {
  store.turns = [];
});

export const loadConversation = () => store.turns;
export const saveConversation = (turns: Turn[]) => {
  store.turns = turns;
};

export const useChatStatus = () =>
  useQuery({ queryKey: [...keys.data, "chat-status"], queryFn: () => api.get<ChatStatus>("/api/chat/status") });
