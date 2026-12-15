import { endedHours, hourKey } from "./archive";
import { absoluteUrl } from "./site";

// /sitemap.xml (T36): the public pages and the past-question hours of the last 7 days. The hours come from
// endedHours(), so a running or future hour is never listed.

export const STATIC_PAGES: readonly string[] = ["/", "/game", "/how-to-play", "/about", "/faq", "/privacy", "/weights", "/questions"];

export function sitemapXml(nowMs: number): string {
  const paths = [...STATIC_PAGES, ...endedHours(nowMs).map((start) => `/questions/${hourKey(start)}`)];
  const urls = paths.map((path) => `  <url><loc>${absoluteUrl(path)}</loc></url>`);
  return `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${urls.join("\n")}\n</urlset>\n`;
}

export function handleSitemap(request: Request, nowMs: number = Date.now()): Response {
  if (request.method !== "GET" && request.method !== "HEAD") {
    return new Response("Use GET", { status: 405, headers: { Allow: "GET, HEAD" } });
  }
  return new Response(request.method === "HEAD" ? null : sitemapXml(nowMs), {
    headers: { "Content-Type": "application/xml; charset=utf-8", "Cache-Control": "public, max-age=600" },
  });
}
