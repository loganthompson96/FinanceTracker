# Render builds this image from render.yaml. Three stages: the React UI, the .NET app, then a small runtime image.

FROM node:24-bookworm-slim AS web
WORKDIR /repo/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
# Vite writes into ../src/FinanceTracker.Api/wwwroot (see web/vite.config.ts).
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ src/
RUN dotnet publish src/FinanceTracker.Api -c Release -o /app --nologo
COPY --from=web /repo/src/FinanceTracker.Api/wwwroot /app/wwwroot

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
USER $APP_UID
ENTRYPOINT ["dotnet", "FinanceTracker.Api.dll"]
