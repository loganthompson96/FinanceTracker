const usd = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });
const usdCompact = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", notation: "compact", maximumFractionDigits: 1 });
const usdWhole = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD", maximumFractionDigits: 0 });

export const money = (n: number | undefined | null) => (n == null ? "—" : usd.format(n));
export const moneyWhole = (n: number | undefined | null) => (n == null ? "—" : usdWhole.format(n));
export const moneyCompact = (n: number) => usdCompact.format(n);

/** Formats an amount in its own currency; crypto amounts show the symbol after the number. */
export function amount(n: number, currency: string) {
  if (currency === "USD") return usd.format(n);
  const digits = Math.abs(n) >= 1 ? 4 : 8;
  return `${n.toLocaleString("en-US", { maximumFractionDigits: digits })} ${currency}`;
}

export const quantity = (n: number) => n.toLocaleString("en-US", { maximumFractionDigits: n >= 1 ? 4 : 8 });

/** A bitcoin amount to the satoshi. */
export const btc = (n: number) => `${n.toLocaleString("en-US", { maximumFractionDigits: 8 })} BTC`;

export const percent = (n: number | undefined | null, digits = 2) => (n == null ? "—" : `${n.toFixed(digits)}%`);

/** Parses a yyyy-MM-dd date as a local calendar date (avoids the UTC off-by-one). */
export function parseDate(value: string) {
  const [y, m, d] = value.slice(0, 10).split("-").map(Number);
  return new Date(y ?? 1970, (m ?? 1) - 1, d ?? 1);
}

export const date = (value?: string) =>
  value ? parseDate(value).toLocaleDateString("en-US", { month: "short", day: "numeric", year: "numeric" }) : "—";

export const shortDate = (value: string) => parseDate(value).toLocaleDateString("en-US", { month: "short", day: "numeric" });

export const monthLabel = (value: string) => parseDate(`${value}-01`).toLocaleDateString("en-US", { month: "short", year: "2-digit" });

export function relativeTime(value?: string) {
  if (!value) return "never";
  const diff = Date.now() - new Date(value).getTime();
  const minutes = Math.round(diff / 60_000);
  if (minutes < 1) return "just now";
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.round(minutes / 60);
  if (hours < 48) return `${hours} h ago`;
  return `${Math.round(hours / 24)} days ago`;
}

/** "1 account", "3 accounts"; pass the plural when it isn't just an added "s". */
export const plural = (n: number, word: string, many = `${word}s`) => `${n} ${n === 1 ? word : many}`;

/** When a payment is due, in words: "Due today", "in 3 days". Past dates are estimates running late: "Any day now". */
export const dueIn = (days: number) => (days < 0 ? "Any day now" : days === 0 ? "Due today" : `in ${plural(days, "day")}`);

export const today = () => {
  const d = new Date();
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, "0")}-${String(d.getDate()).padStart(2, "0")}`;
};

export const ACCOUNT_TYPE_LABEL: Record<string, string> = {
  Checking: "Checking",
  Savings: "Savings",
  CreditCard: "Credit card",
  Brokerage: "Brokerage",
  Retirement: "Retirement",
  CryptoExchange: "Crypto exchange",
  CryptoWallet: "Crypto wallet",
  Loan: "Loan",
  Equity: "Equity",
  Other: "Other",
};
