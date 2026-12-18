# Finance Tracker

A self-hosted personal finance dashboard: bank and card accounts, brokerages, crypto exchanges and self-custody wallets in one place, with net worth history, debt and loan payoff projections and spending insights. It's built for a single owner and is locked behind a master password that never leaves their head.

**Live demo: https://logan-finance-demo.onrender.com.** It shows a fictional household's data and is read-only. It runs on Render's free plan, so the first visit can take about a minute to wake it up.

![Dashboard: net worth, where the money sits, net worth over time and upcoming payments](docs/screenshots/dashboard.png)

- **Banks, cards and brokerages** through [SimpleFIN Bridge](https://www.simplefin.org) (read-only), including brokerage holdings; CSV, OFX and QFX statement import as a fallback
- **Coinbase** through the Coinbase App API with a *view-only* key
- **Self-custody wallets**: public addresses on Ethereum, Base, Bitcoin, Solana and Dogecoin, with liquid-staking tokens valued at their redemption rate. No keys are ever involved.
- **Loans** calculated from the terms you enter: balance projection, due dates, payoff date, amortization schedule and an extra-payment what-if
- **Insights**: net worth over time, cash flow, spending by category and merchant, recurring-bill detection, auto-categorization rules
- **Ask Claude** about your finances through a read-only MCP server (runs locally; see below)

## Screenshots

| | |
|---|---|
| ![Investments by account with holdings and gains](docs/screenshots/investments.png) | ![Debts ranked by interest rate, with card promo balances](docs/screenshots/debts.png) |
| ![Transactions with categories and pending charges](docs/screenshots/transactions.png) | ![The dashboard in the dark theme](docs/screenshots/dashboard-dark.png) |

## Stack

| Layer | Tech |
|---|---|
| API | .NET 10, ASP.NET Core minimal APIs, EF Core 10, Npgsql |
| Database | Postgres (Neon in production; an embedded Postgres for development and tests) |
| UI | React 19, TypeScript, Vite, Tailwind CSS v4, TanStack Query, React Hook Form + Zod, Recharts |
| Crypto | Argon2id (Konscious), HKDF, AES-256-GCM |
| Hosting | Render (Docker) + Neon, CI on GitHub Actions |
| Tests | xUnit v3: 110+ tests covering loan math, parsers, the vault, API security, demo mode and endpoints against a real Postgres |

```
src/FinanceTracker.Core            domain model, amortization and payoff math, statement parsers, categorizer (no I/O)
src/FinanceTracker.Infrastructure  vault and crypto, EF Core and migrations, SimpleFIN/Coinbase/chain clients, sync, import, demo data
src/FinanceTracker.Api             minimal API endpoints and security middleware; serves the built UI from wwwroot
src/FinanceTracker.Mcp             read-only MCP server so Claude can answer questions about your data
tests/                             unit and integration tests
web/                               React UI
db/                                embedded Postgres for `make db` and `make test` (nothing to install)
Dockerfile, render.yaml            the Render deployment
```

## Run it locally

Needs the .NET 10 SDK and Node 24.

```bash
make install
dotnet dev-certs https --trust   # one time: trust the localhost HTTPS certificate
make db                          # terminal 1: a local Postgres on port 54330, kept in db/.pgdata
make run                         # terminal 2: builds the UI, then serves https://localhost:5443
```

The app applies database migrations when it starts. On first launch you create a **master password** (at least 10 characters). It can't be recovered: without it the saved bank and Coinbase credentials can't be opened. That's by design.

| Command | What it does |
|---|---|
| `make dev-api` + `make dev-web` | API with hot reload on https://127.0.0.1:5443, and Vite on http://localhost:5173 (proxies `/api`) |
| `make test` | .NET tests on a throwaway Postgres |
| `make check` | tests, lint, typecheck and vulnerability audit |
| `make migration name=AddSomething` | a new EF Core migration (add `ENABLE ROW LEVEL SECURITY` for any new table; a test checks) |

Use Chrome or Firefox with the Vite dev server: the session cookie is `Secure`, and Safari won't store it over plain `http://localhost`. `make run` (HTTPS) works in every browser.

## Deploy your own

The app runs on Render's free plan (Docker, from `render.yaml`) with the database on Neon's free plan.

1. Create a Neon project and copy its **direct** connection string (connection pooling off).
2. In Render, create a **Blueprint** from your fork and enter that string as `DATABASE_URL`. Change the service `name` in `render.yaml` first, since it becomes your `*.onrender.com` address.
3. As soon as Render shows the app as live, open it and **create your vault**. Until a vault exists, the first visitor sets the master password.

Render redeploys on every push to `main`, and the app migrates the database as it starts. To run a local copy against the hosted database (for the Ask page), put `DATABASE_URL='postgresql://…'` in `.env.production.local` (git ignores it) and run `make run-prod`. That copy migrates the shared database too, so only run it from code that's already pushed.

### Demo mode

Set `Demo__Enabled=true` (the second service in `render.yaml`) and give the app **a database of its own**. On every start it wipes that database, seeds a fictional household's accounts, six months of transactions, investments, loans and a year of net worth history (all dated relative to today), and unlocks itself. Every change is refused with a 403, and lock and sync are turned off. The **Ask** page answers five example questions, worked out in the browser from the demo's own data with the same read-only endpoints Claude's tools use, since live answers need Claude Code on the owner's Mac. As a guard, it won't start against a database that holds a real vault.

`make demo` runs the same thing locally on a throwaway Postgres at http://127.0.0.1:5099.

How it behaves on free plans:

- **Render** puts the app to sleep after 15 idle minutes. The first visit after that waits about a minute, and the app starts **locked**.
- **Neon** pauses the database after 5 idle minutes and wakes it in about a second.
- **Syncing** only happens while the app is unlocked, because the bank and Coinbase credentials are sealed with a key derived from the password. After you unlock, anything more than 6 hours stale syncs within a minute.

## Connecting accounts

| Source | How |
|---|---|
| Banks, cards, brokerages | Create a SimpleFIN Bridge account (about $15/yr) and link each institution there. Then *Create setup token* and paste it into **Settings → SimpleFIN**. Syncs every 6 hours (SimpleFIN allows about 24 requests a day). |
| Coinbase | [CDP portal](https://portal.cdp.coinbase.com/access/api) → create a **Secret API key** with signature algorithm **ECDSA** and **View** permission only. Paste the JSON into **Settings → Coinbase**. |
| Wallets | **Settings → Wallets (self-custody)** → add each public address. Ethereum and Base use the same address, so add it once per chain. An optional free Etherscan key enables ETH/Base transaction history. |
| Loans | **Debts → Loans**: enter the balance from a statement, APR, monthly payment and due day. The app projects the balance forward, assuming on-time payments. |
| Vested stock | **Investments → Vested stock & other assets**: enter the dollar value and update it when it changes. Each update is kept as history. |
| Anything else | Create a manual account, then import CSV/OFX/QFX statements in Settings. Re-imports are de-duplicated. |

### Syncing

- **Sync now** in the header refreshes everything. It skips SimpleFIN if it synced in the last 15 minutes, to stay inside its daily quota.
- Each connection in **Settings** (SimpleFIN, Coinbase, wallets) has its own **Sync now** in its card header. SimpleFIN's runs even inside the 15-minute window; Coinbase and wallets refresh together.
- In the background, while the app is unlocked, it syncs SimpleFIN every 6 hours and Coinbase and wallets every hour.
- **Disconnect** removes that source's accounts and transactions as well.

## Security model

- **The password is the key**: the master password goes through **Argon2id** (64 MiB, 3 iterations, 4 lanes, random 16-byte salt) and HKDF to make the key that seals credentials. The database stores only the salt, the parameters and a sealed check value; opening the check is what proves the password. Wrong attempts back off exponentially per client address (so a stranger can't lock the owner out), and `/unlock` is also rate-limited per address.
- **Credentials are sealed**: the SimpleFIN access URL, the Coinbase private key and the Etherscan key are sealed with **AES-256-GCM** (purpose-bound associated data) before they reach the database. Someone with only the database can't use them.
- **What isn't sealed**: balances, transactions, holdings and loans are plain rows in Postgres (Neon encrypts storage at rest, and every connection uses TLS with certificate verification). Treat `DATABASE_URL` like a password.
- **Keys in memory only**: key material lives in pinned buffers that are wiped on lock. The app auto-locks after 15 minutes of inactivity (configurable), on the Lock button, and on shutdown or restart.
- **Sessions and CSRF**: a random in-memory session token in a `__Host-` cookie that is `HttpOnly`, `Secure` and `SameSite=Strict`. Every state-changing request must also carry a custom `X-Requested-With` header, and requests whose `Origin` isn't the app's own address are rejected.
- **Row-level security**: every table has RLS turned on with no policies, so if Neon's Data API is ever enabled it serves nothing.
- **Headers**: strict CSP (`default-src 'self'`, no inline script), HSTS, `frame-ancestors 'none'`, `nosniff`, `no-referrer`, and `Cache-Control: no-store` on all API responses.
- **Least privilege upstream**: SimpleFIN is read-only, the Coinbase key is view-only, and wallets use public addresses only. Outbound HTTP clients don't follow redirects, and error messages are scrubbed so credentials never reach logs.
- **Supply chain**: central package versions, NuGet audit on every restore, `npm audit` in `make check`, analyzers with warnings treated as errors, and CI on every push.

Neon keeps a restore window for the database. A restored database needs the master password that was active at that point in time.

## Ask page and MCP server

The **Ask** page answers questions in plain English ("how much did I spend on food last month?") by running [Claude Code](https://claude.com/claude-code) headless on the owner's Claude subscription. It only works when the app runs on a Mac (`make run` or `make run-prod`), not on Render.

Each question runs `claude -p` in an empty temp folder with no built-in tools (no files, no shell), only the read-only FinanceTracker MCP server (`--strict-mcp-config`), none of the user's own settings, hooks or skills (`--setting-sources ""`), no saved session, and any API key removed from its environment. The conversation stays in the browser's memory.

The same MCP server (`src/FinanceTracker.Mcp`) can be registered with Claude Code directly:

1. In the app: **Settings → Claude access → Turn on**. This creates a random token, saves it in the macOS Keychain and stores only its SHA-256 hash in the database.
2. `make mcp` builds the server into `artifacts/mcp/`.
3. Settings shows the `claude mcp add …` command for your machine. Run it once.

The token can make GET requests for balances, transactions, holdings, loans and insights, and set categories on bank and card transactions (only to known categories, never overwriting one you set yourself). It can't change anything else, sync, lock or unlock, or read connections, credentials or settings. It only works while the vault is unlocked, and **Turn off** revokes it immediately. Data a tool returns is sent to Anthropic as part of the conversation.

## Known limitations

- Single owner: there are no user accounts, just one vault per database.
- Loan balances are *projections* that assume on-time payments. Variable rates, deferment and income-driven plans aren't modeled; re-enter the balance from a statement to correct drift.
- Bitcoin is tracked per address (no xpub).
- Wallets value only well-known tokens (USDC, USDT, DAI, WETH, WBTC/cbBTC, staked ETH, LINK, UNI, SHIB, PEPE, JUP, BONK). Others are listed without a value.
- Solana history shows SOL movements only. Token balances are always current.

## Changes

See [CHANGELOG.md](CHANGELOG.md).

## License

[MIT](LICENSE)
