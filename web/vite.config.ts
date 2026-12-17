import { defineConfig } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";

// Dev: Vite serves the UI on http://localhost:5173 and proxies /api to the .NET app.
// Prod: `npm run build` writes into the API's wwwroot so one `dotnet run` serves everything.
export default defineConfig({
  plugins: [react(), tailwindcss()],
  server: {
    host: "localhost",
    port: 5173,
    strictPort: true,
    proxy: {
      "/api": { target: "https://127.0.0.1:5443", secure: false, changeOrigin: false },
    },
  },
  build: {
    outDir: "../src/FinanceTracker.Api/wwwroot",
    emptyOutDir: true,
    sourcemap: false,
    chunkSizeWarningLimit: 1500, // one bundle is fine for a single-owner app
  },
});
