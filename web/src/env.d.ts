// Not in wrangler.jsonc, so `wrangler types` does not know them.
interface Env {
  /** Secret: `npx wrangler secret put GITHUB_TOKEN`. Never logged, never sent to the browser. */
  GITHUB_TOKEN?: string;
  /** Only for tests and local runs: another GitHub API root. */
  GITHUB_API?: string;
}
