export DOTNET_ROOT := $(HOME)/.dotnet
export PATH := $(HOME)/.dotnet:$(HOME)/.local/node/bin:$(PATH)
export DOTNET_CLI_TELEMETRY_OPTOUT := 1
SHELL := /bin/bash
DOTNET := $(shell command -v dotnet 2>/dev/null || echo $(HOME)/.dotnet/dotnet)

.PHONY: install db run run-prod demo dev-api dev-web build test check audit migration import-local mcp

install:            ## restore .NET tools/packages and npm deps
	$(DOTNET) tool restore
	$(DOTNET) restore
	cd web && PATH="$(HOME)/.local/node/bin:$$PATH" npm ci
	cd db && PATH="$(HOME)/.local/node/bin:$$PATH" npm ci

db:                 ## local Postgres on port 54330 (keep it running in its own terminal)
	PATH="$(HOME)/.local/node/bin:$$PATH" node db/dev.js

run: build          ## build the UI and serve everything at https://localhost:5443 (needs `make db`)
	$(DOTNET) run --project src/FinanceTracker.Api --launch-profile https

run-prod: build     ## serve https://localhost:5443 on your Mac, using the Neon database (for the Ask page)
	@test -f .env.production.local || { echo "Create .env.production.local with DATABASE_URL first (see README)."; exit 1; }
	set -a && . ./.env.production.local && set +a && \
	  ConnectionStrings__Finance="$$DATABASE_URL" $(DOTNET) run --project src/FinanceTracker.Api --launch-profile https

demo: build         ## the read-only demo with fictional data at http://127.0.0.1:5099, on a throwaway Postgres
	PATH="$(HOME)/.local/node/bin:$$PATH" node db/with-test-db.js env ASPNETCORE_ENVIRONMENT=Production \
	  ASPNETCORE_URLS=http://127.0.0.1:5099 Demo__Enabled=true \
	  "ConnectionStrings__Finance=Host=localhost;Port=54331;Database=finance_demo;Username=postgres;Password=postgres" \
	  $(DOTNET) run --project src/FinanceTracker.Api --no-launch-profile -c Release

dev-api:            ## API only (pair with `make dev-web`, open http://localhost:5173 in Chrome)
	$(DOTNET) watch --project src/FinanceTracker.Api --launch-profile https

dev-web:
	cd web && PATH="$(HOME)/.local/node/bin:$$PATH" npm run dev

build:
	cd web && PATH="$(HOME)/.local/node/bin:$$PATH" npm run build
	$(DOTNET) build -c Release
	$(DOTNET) publish src/FinanceTracker.Mcp -c Release -o artifacts/mcp --nologo -v quiet

test:               ## all .NET tests, on a throwaway Postgres
	PATH="$(HOME)/.local/node/bin:$$PATH" node db/with-test-db.js $(DOTNET) test

check: test audit   ## tests, lint, typecheck, vulnerability audit
	cd web && PATH="$(HOME)/.local/node/bin:$$PATH" npm run lint && npm run typecheck

audit:
	$(DOTNET) list package --vulnerable --include-transitive
	cd web && PATH="$(HOME)/.local/node/bin:$$PATH" npm audit --omit=dev

migration:          ## make migration name=AddSomething
	$(DOTNET) ef migrations add $(name) --context FinanceDbContext -p src/FinanceTracker.Infrastructure -s src/FinanceTracker.Api -o Data/Migrations

import-local:       ## one time: copy the old local vault into the database in .env.production.local
	@test -f .env.production.local || { echo "Create .env.production.local with DATABASE_URL first (see README)."; exit 1; }
	set -a && . ./.env.production.local && set +a && \
	  ASPNETCORE_ENVIRONMENT=Production $(DOTNET) run --project src/FinanceTracker.Api --no-launch-profile -- import-local

mcp:                ## build the read-only MCP server for Claude into artifacts/mcp
	$(DOTNET) publish src/FinanceTracker.Mcp -c Release -o artifacts/mcp --nologo
	@echo
	@echo "Register with Claude Code:"
	@echo "  claude mcp add financetracker --scope user -- $(DOTNET) $(CURDIR)/artifacts/mcp/financetracker-mcp.dll"
