import { handleArchive, isArchivePath } from "./archive";
import { handleReport } from "./report";
import { handleSitemap } from "./sitemap";

export { GameRoom } from "./game-room";
export { ReportLimiter } from "./report-limiter";

export const ALLOWED_GAMES: ReadonlySet<string> = new Set(["escape-from-tarkov"]);

// Pages on the Worker's own origin are always allowed (this covers wrangler dev);
// these are allowed in addition.
export const ALLOWED_ORIGINS: ReadonlySet<string> = new Set(["https://10000hours.meme"]);

const WS_PATH = /^\/ws\/([^/]+)\/?$/;

export function isAllowedOrigin(origin: string | null, requestUrl: URL): boolean {
  if (origin === null) return false;
  return origin === requestUrl.origin || ALLOWED_ORIGINS.has(origin);
}

export default {
  async fetch(request, env, ctx): Promise<Response> {
    const url = new URL(request.url);
    if (url.pathname === "/report") {
      return handleReport(request, env, (origin) => isAllowedOrigin(origin, url));
    }
    if (url.pathname === "/sitemap.xml") return handleSitemap(request);
    if (isArchivePath(url.pathname)) return handleArchive(request, env, ctx);
    const match = WS_PATH.exec(url.pathname);
    if (match === null) return env.ASSETS.fetch(request);

    const game = match[1];
    if (!ALLOWED_GAMES.has(game)) return new Response("Unknown game", { status: 404 });
    if (request.method !== "GET" || request.headers.get("Upgrade")?.toLowerCase() !== "websocket") {
      return new Response("Expected a WebSocket upgrade", { status: 426, headers: { Upgrade: "websocket" } });
    }
    if (!isAllowedOrigin(request.headers.get("Origin"), url)) {
      return new Response("Origin not allowed", { status: 403 });
    }

    const room = env.GAME_ROOM.get(env.GAME_ROOM.idFromName(game));
    return room.fetch(request);
  },
} satisfies ExportedHandler<Env>;
