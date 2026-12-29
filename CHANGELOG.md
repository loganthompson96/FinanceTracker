# Changelog

## 2026-12-29

### Added
- **Total bitcoin** in the Crypto section of Accounts: BTC, wrapped BTC and the bitcoin behind FBTC shares.

### Changed
- FBTC held in a brokerage or retirement account is shown as BTC in the Crypto section and counts as Crypto, not Brokerage or Retirement, in the dashboard's breakdown. Net worth is unchanged.
- Robinhood's crypto account is under Crypto instead of Investments, from the next SimpleFIN sync. When only a dollar balance comes through, it counts as bitcoin at the current price.

## 2026-12-17

### Added
- **Ask in the demo**: five example questions (spending by category, net worth this year, biggest purchases, car payoff with extra payments, crypto share), each answered from the demo's live data and listing the tools Claude would use.

### Fixed
- The Ask page crashed in newer Chrome after the first answer: `scrollIntoView` now returns a Promise, which React tried to run as an effect cleanup.

## 2026-12-16

### Added
- **Demo mode** (`Demo__Enabled=true`): seeds a fictional household on every start, unlocks itself and refuses all changes. It runs as a second Render service at https://logan-finance-demo.onrender.com, and locally with `make demo`.
- Screenshots in the README, an MIT license and a public-facing README.
- Vested stock and other manual assets can be added and updated from a section on **Investments**. Before this, the page that did it had no route.
- Settings shows the exact `claude mcp add` command for the machine the app runs on.

### Changed
- **Settings** uses one layout for every connection: status and **Sync now** in the card header, then the explanation, last sync, the form, and what the last sync did. Buttons read Connect, Replace and Disconnect for every source, every field has a label, and saves confirm when they work.
- Card spacing, section headings and square corners are the same on every page. Due dates and counts use the same wording everywhere ("in 1 day", "3 new transactions").
- Unlock backoff is tracked per client address, so someone else's wrong guesses can't lock the owner out.
- When hosted, the API refuses requests whose `Origin` header isn't the app's own public address, localhost included.

### Removed
- **Budget**: the page, API, plain-text budget parser, the `get_budget` MCP tool and the `BudgetItems` table (migration `RemoveBudget`).
- The separate **Sync crypto** button on Investments. **Sync now** in the header covers it.

### Fixed
- Disconnecting SimpleFIN asked a question whose Cancel button was supposed to keep the data but did nothing. Disconnect now asks the same clear question for every source.
