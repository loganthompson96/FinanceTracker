import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { api } from "./client";
import type {
  Account, AccountDetail, Budget, CategoryRule, Debts, Connections, Dashboard, InvestmentAccount, Loan, LoanSchedule, ManualAsset,
  Paged, SyncOutcome, Transaction, TransferReview, VaultStatus,
} from "./types";

export const keys = {
  status: ["vault-status"] as const,
  data: ["data"] as const, // prefix for everything inside the vault
};

export const useVaultStatus = () =>
  useQuery({ queryKey: keys.status, queryFn: () => api.get<VaultStatus>("/api/vault/status"), staleTime: 0 });

export const useDashboard = () => useQuery({ queryKey: [...keys.data, "dashboard"], queryFn: () => api.get<Dashboard>("/api/dashboard") });
export const useAccounts = () => useQuery({ queryKey: [...keys.data, "accounts"], queryFn: () => api.get<Account[]>("/api/accounts") });
export const useAccount = (id: string) =>
  useQuery({ queryKey: [...keys.data, "accounts", id], queryFn: () => api.get<AccountDetail>(`/api/accounts/${id}`) });
export const useInvestments = () =>
  useQuery({ queryKey: [...keys.data, "investments"], queryFn: () => api.get<InvestmentAccount[]>("/api/investments") });
export const useDebts = () => useQuery({ queryKey: [...keys.data, "debts"], queryFn: () => api.get<Debts>("/api/debts") });
export const useLoans = () => useQuery({ queryKey: [...keys.data, "loans"], queryFn: () => api.get<Loan[]>("/api/loans") });
export const useLoanSchedule = (id: string, extra: number) =>
  useQuery({
    queryKey: [...keys.data, "loans", id, "schedule", extra],
    queryFn: () => api.get<LoanSchedule>(`/api/loans/${id}/schedule?extra=${extra}`),
    placeholderData: (prev) => prev,
  });
export const useBudget = (month: string) =>
  useQuery({
    queryKey: [...keys.data, "budget", month],
    queryFn: () => api.get<Budget>(`/api/budget?month=${month}`),
    placeholderData: (prev) => prev,
  });
export const useManualAssets = () =>
  useQuery({ queryKey: [...keys.data, "manual-assets"], queryFn: () => api.get<ManualAsset[]>("/api/manual-assets") });
export const useConnections = () =>
  useQuery({ queryKey: [...keys.data, "connections"], queryFn: () => api.get<Connections>("/api/connections") });
export const useCategories = () =>
  useQuery({ queryKey: [...keys.data, "categories"], queryFn: () => api.get<string[]>("/api/categories"), staleTime: 60_000 });
export const useCategoryRules = () =>
  useQuery({ queryKey: [...keys.data, "category-rules"], queryFn: () => api.get<CategoryRule[]>("/api/category-rules") });

export type TransactionSort = "date" | "description" | "account" | "category" | "amount";

export type TransactionFilter = {
  accountId?: string;
  search?: string;
  category?: string;
  from?: string;
  to?: string;
  /** Money in or out as the dashboard's cash flow counts it (bank and card, no transfers or card payments). */
  flow?: "in" | "out";
  sort?: TransactionSort;
  dir?: "asc" | "desc";
  page: number;
  pageSize: number;
};

export const useTransactions = (f: TransactionFilter) => {
  const params = new URLSearchParams();
  Object.entries(f).forEach(([k, v]) => {
    if (v !== undefined && v !== "") params.set(k, String(v));
  });
  return useQuery({
    queryKey: [...keys.data, "transactions", params.toString()],
    queryFn: () => api.get<Paged<Transaction>>(`/api/transactions?${params}`),
    placeholderData: (prev) => prev,
  });
};

/** Mutation that refreshes all vault data on success. */
export function useDataMutation<TVars, TResult = unknown>(fn: (vars: TVars) => Promise<TResult>) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: fn,
    onSuccess: () => qc.invalidateQueries({ queryKey: keys.data }),
  });
}

export const useSyncAll = () => useDataMutation(() => api.post<SyncOutcome[]>("/api/sync"));

export const useTransferReviews = (status?: TransferReview["status"]) =>
  useQuery({
    queryKey: [...keys.data, "transfer-reviews", status ?? "all"],
    queryFn: () => api.get<TransferReview[]>(`/api/transfer-reviews${status ? `?status=${status}` : ""}`),
  });

export const useAnswerTransfer = () =>
  useDataMutation(({ id, mine }: { id: string; mine: boolean }) =>
    api.post<{ walletAdded: boolean; alsoResolved: number }>(`/api/transfer-reviews/${id}`, { mine }));

/** Refreshes Coinbase and wallet addresses only (no SimpleFIN request). */
export const useSyncCrypto = () => useDataMutation(() => api.post<SyncOutcome[]>("/api/sync/crypto"));

export type McpAccessStatus = { supported: boolean; enabled: boolean; createdAt?: string; tokenValid: boolean; registerCommand?: string };
export const useMcpAccess = () =>
  useQuery({ queryKey: [...keys.data, "mcp-access"], queryFn: () => api.get<McpAccessStatus>("/api/mcp-access") });
export const useSetMcpAccess = () =>
  useDataMutation((enabled: boolean) => (enabled ? api.post<void>("/api/mcp-access") : api.del<void>("/api/mcp-access")));
