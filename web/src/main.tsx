import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { createBrowserRouter, Navigate, RouterProvider } from "react-router";
import { ApiError } from "./api/client";
import { Layout } from "./components/Layout";
import { VaultGate } from "./components/VaultGate";
import "./index.css";
import { AccountDetailPage } from "./pages/AccountDetail";
import { AccountsPage } from "./pages/Accounts";
import { BudgetPage } from "./pages/Budget";
import { DashboardPage } from "./pages/Dashboard";
import { InvestmentsPage } from "./pages/Investments";
import { DebtsPage } from "./pages/Debts";
import { SettingsPage } from "./pages/Settings";
import { AskPage } from "./pages/Ask";
import { TransactionsPage } from "./pages/Transactions";

const stored = localStorage.getItem("theme");
document.documentElement.classList.toggle("dark", stored ? stored === "dark" : matchMedia("(prefers-color-scheme: dark)").matches);

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      staleTime: 30_000,
      retry: (count, error) => !(error instanceof ApiError && error.status < 500) && count < 2,
    },
  },
});

const router = createBrowserRouter([
  {
    element: <Layout />,
    children: [
      { path: "/", element: <DashboardPage /> },
      { path: "/accounts", element: <AccountsPage /> },
      { path: "/accounts/:id", element: <AccountDetailPage /> },
      { path: "/transactions", element: <TransactionsPage /> },
      { path: "/investments", element: <InvestmentsPage /> },
      { path: "/budget", element: <BudgetPage /> },
      { path: "/debts", element: <DebtsPage /> },
      { path: "/loans", element: <Navigate to="/debts" replace /> },
      { path: "/ask", element: <AskPage /> },
      { path: "/settings", element: <SettingsPage /> },
      { path: "*", element: <DashboardPage /> },
    ],
  },
]);

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <VaultGate>
        <RouterProvider router={router} />
      </VaultGate>
    </QueryClientProvider>
  </StrictMode>,
);
