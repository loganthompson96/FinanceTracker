export type VaultState = "NotInitialized" | "Locked" | "Unlocked";

export type VaultStatus = {
  state: VaultState;
  authenticated: boolean;
  idleLockMinutes: number;
  minPasswordLength: number;
  /** Public demo: fictional data, already unlocked, changes refused. */
  demo?: boolean;
};

export type AccountType =
  | "Checking" | "Savings" | "CreditCard" | "Brokerage" | "Retirement"
  | "CryptoExchange" | "CryptoWallet" | "Loan" | "Equity" | "Other";

export const ACCOUNT_TYPES: AccountType[] = [
  "Checking", "Savings", "CreditCard", "Brokerage", "Retirement", "CryptoExchange", "CryptoWallet", "Loan", "Equity", "Other",
];

export type AccountSource = "SimpleFin" | "Coinbase" | "OnChain" | "Manual" | "Import";
export type LoanKind = "Auto" | "Student" | "Other";
export type Chain = "Ethereum" | "Base" | "Bitcoin" | "Solana" | "Dogecoin";
export const CHAINS: Chain[] = ["Ethereum", "Base", "Bitcoin", "Solana", "Dogecoin"];

export type Account = {
  id: string;
  name: string;
  institution?: string;
  type: AccountType;
  source: AccountSource;
  mask?: string;
  currency: string;
  balance: number;
  postedBalance: number;
  availableBalance?: number;
  pendingAmount?: number;
  includePending: boolean;
  balanceAsOf?: string;
  isHidden: boolean;
  holdingCount: number;
  transactionCount: number;
};

export type Holding = {
  symbol: string;
  name?: string;
  quantity: number;
  price?: number;
  value?: number;
  costBasis?: number;
  /** Set for staking tokens: the asset they represent (e.g. "ETH") and how much of it. */
  underlyingSymbol?: string;
  underlyingQuantity?: number;
};

export type AccountDetail = Omit<Account, "holdingCount" | "transactionCount"> & {
  holdings: Holding[];
  history: { date: string; balance: number }[];
};

export type Transaction = {
  id: string;
  date: string;
  amount: number;
  currency: string;
  description: string;
  payee?: string;
  category?: string;
  pending: boolean;
  accountId: string;
  accountName: string;
  institution?: string;
};

/** `sum` is included when filtering by money in/out. */
export type Paged<T> = { total: number; page: number; pageSize: number; sum?: number; items: T[] };

export type CategoryTotal = { category: string; assets: number; liabilities: number };

/** A bill or subscription that recurs monthly, estimated from past charges. */
export type RecurringPayment = {
  name: string;
  category: string;
  amount: number;
  averageAmount: number;
  lastDate: string;
  nextDate: string;
  daysUntilDue: number;
  occurrences: number;
};

export type Dashboard = {
  netWorth: { assets: number; liabilities: number; netWorth: number; breakdown: CategoryTotal[] };
  /** `estimated` points come before daily snapshots began and are worked out from transactions. */
  history: { date: string; assets: number; liabilities: number; netWorth: number; estimated: boolean }[];
  upcoming: { id: string; name: string; kind: LoanKind; amount: number; dueDate: string; daysUntilDue: number; estimatedBalance: number }[];
  upcomingBills: RecurringPayment[];
  utilities: RecurringPayment[];
  subscriptions: RecurringPayment[];
  recent: { id: string; date: string; amount: number; currency: string; description: string; category?: string; pending: boolean; account: string }[];
  cashFlow: { month: string; income: number; spending: number }[];
  topCategories: { category: string; amount: number }[];
  lastSync: { kind: string; lastSyncAt?: string; lastSyncError?: string }[];
};

export type AmortizationRow = {
  number: number;
  dueDate: string;
  payment: number;
  interest: number;
  principal: number;
  remainingBalance: number;
};

export type Loan = {
  id: string;
  name: string;
  lender?: string;
  kind: LoanKind;
  currentBalance: number;
  balanceAsOf: string;
  originalAmount?: number;
  apr: number;
  monthlyPayment: number;
  extraMonthlyPayment: number;
  dueDay: number;
  notes?: string;
  estimatedBalance: number;
  nextDueDate: string;
  daysUntilDue: number;
  paymentsRemaining: number;
  payoffDate?: string;
  interestRemaining: number;
  warning?: string;
  monthlyInterest: number;
  percentPaid?: number;
  nextPayment?: AmortizationRow;
};

export type ScheduleSummary = {
  paysOff: boolean;
  warning?: string;
  paymentsRemaining: number;
  payoffDate?: string;
  totalInterest: number;
  totalPaid: number;
};

export type LoanSchedule = {
  loan: Loan;
  interestSaved: number;
  monthsSaved: number;
  baseline: ScheduleSummary;
  withExtra: ScheduleSummary;
  schedule: AmortizationRow[];
};

export type ManualAsset = {
  id: string;
  name: string;
  category: string;
  value: number;
  asOf: string;
  notes?: string;
  history: { id: string; value: number; asOf: string; note?: string }[];
};

export type InvestmentAccount = {
  id: string;
  name: string;
  institution?: string;
  type: AccountType;
  source: AccountSource;
  balance: number;
  balanceAsOf?: string;
  holdings: Holding[];
};

export type ConnectionInfo = {
  connected: boolean;
  label?: string;
  createdAt?: string;
  lastSyncAt?: string;
  lastSyncError?: string;
};

export type Connections = {
  simpleFin: ConnectionInfo;
  coinbase: ConnectionInfo;
  etherscan: ConnectionInfo;
  wallets: { id: string; chain: Chain; address: string; label?: string; lastSyncAt?: string; lastSyncError?: string }[];
};

export type SyncOutcome = { source: string; success: boolean; accounts: number; newTransactions: number; messages: string[] };

export type CategoryRule = { id: string; pattern: string; category: string; priority: number };

export type TransferReview = {
  id: string;
  chain: Chain;
  address: string;
  amount: number;
  symbol: string;
  usdAmount?: number;
  date: string;
  networkTxHash?: string;
  status: "Pending" | "Mine" | "NotMine";
  resolvedAt?: string;
};

export type BudgetKind = "Income" | "Expense";
export type BudgetDueRule = "None" | "DayOfMonth" | "EndOfMonth" | "DayAfterPayday";

/** A budget line with what actually happened. `actual` and `average` are missing when it isn't linked to transactions. */
export type BudgetLine = {
  id: string;
  name: string;
  kind: BudgetKind;
  amount: number;
  group?: string;
  category?: string;
  match?: string;
  dueRule: BudgetDueRule;
  dueDay?: number;
  note?: string;
  sortOrder: number;
  actual?: number;
  average?: number;
  dueDate?: string;
  nextDue?: string;
  daysUntilDue?: number;
  paid: boolean;
};

export type UpcomingBudgetBill = { id: string; name: string; group?: string; amount: number; dueDate: string; daysUntilDue: number; paid: boolean };
export type SafeToSpend = { checkingBalance: number; nextPayday: string; bills: UpcomingBudgetBill[]; amount: number };
export type PaySchedule = { last: string; next: string; intervalDays: number; cadence: string };

export type Budget = {
  month: string;
  items: BudgetLine[];
  unbudgeted: { category: string; actual: number; average?: number }[];
  averageMonths: string[];
  pay?: PaySchedule;
  safeToSpend?: SafeToSpend;
};

export type ParsedBudgetItem = Pick<BudgetLine, "name" | "kind" | "amount" | "group" | "category" | "match" | "dueRule" | "dueDay" | "note">;
export type BudgetParseResult = { items: ParsedBudgetItem[]; warnings: string[] };

export type DebtCard = {
  id: string;
  name: string;
  institution?: string;
  owed: number;
  apr?: number;
  /** A promotional rate on part of the balance. `applies` is how much of today's balance it covers (0 once ended). */
  promo?: { balance: number; apr: number; endsOn: string; active: boolean; applies: number };
  monthlyInterest?: number;
  /** The rate an extra dollar saves: the regular APR while any regular balance is left. */
  marginalApr?: number;
  monthlyPayment?: number;
  /** Payments and credits on the card, averaged over the last 90 days. */
  paidPerMonthRecently: number;
  payoff?: { paysOff: boolean; warning?: string; paymentsRemaining: number; payoffDate?: string; totalInterest: number; promoLeftWhenItEnds: number };
  /** Monthly payment that clears the whole card before the promo ends. */
  paymentToClearBeforePromoEnds?: number;
  balanceAsOf?: string;
};

export type Debts = {
  totals: { owed: number; monthlyInterest: number; monthlyPayments: number; cardsMissingApr: number };
  /** Highest APR first (unknown APR last). */
  ranking: { kind: "Card" | "Loan"; id: string; name: string; balance: number; apr?: number; monthlyInterest?: number }[];
  cards: DebtCard[];
};
