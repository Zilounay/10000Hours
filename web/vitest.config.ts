import { cloudflareTest } from "@cloudflare/vitest-plugin";
import { defineConfig } from "vitest/config";

export default defineConfig({
  plugins: [cloudflareTest({ wrangler: { configPath: "./wrangler.jsonc" } })],
  test: {
    include: ["test/**/*.test.ts"],
    // Lets tests read app.css as text with ?raw (by default Vitest gives an empty string for CSS files).
    css: { include: [/.+/] },
  },
});
