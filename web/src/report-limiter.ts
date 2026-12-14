import { DurableObject } from "cloudflare:workers";

// Abuse limits for POST /report. One small Durable Object (named "report"), separate from GameRoom.
// Why a Durable Object: the counts must survive a Worker isolate restart and be shared by every isolate;
// the Workers rate limiting binding is per location and approximate, and a global daily cap needs exact counting.
//
// Visitors: the Worker passes the IP address in memory (never stored). The visitor key is SHA-256(IP + a random
// pepper), where the pepper is made here, kept only for the current UTC day and then thrown away. So the stored keys
// cannot be turned back into addresses (not even by trying all of IPv4), and they are meaningless after the day ends.
export const MAX_PER_DAY = 40;
export const MAX_PER_VISITOR = 3;
export const VISITOR_WINDOW_MS = 10 * 60_000;

export type TakeResult = "ok" | "visitor" | "day";

interface Pepper {
  day: string;
  value: string;
}

interface Counter {
  day: string;
  count: number;
}

const hex = (bytes: ArrayBuffer): string => [...new Uint8Array(bytes)].map((b) => b.toString(16).padStart(2, "0")).join("");

export class ReportLimiter extends DurableObject<Env> {
  /** Replaced in tests. */
  now(): number {
    return Date.now();
  }

  /** Reserves one report for this visitor, or says which limit is reached. */
  async take(ip: string): Promise<TakeResult> {
    const now = this.now();
    const day = new Date(now).toISOString().slice(0, 10);
    const storage = this.ctx.storage;

    let pepper = await storage.get<Pepper>("pepper");
    if (pepper?.day !== day) {
      // New day: new pepper, and nothing of yesterday's visitors is kept.
      await storage.delete([...(await storage.list({ prefix: "v:" })).keys()]);
      pepper = { day, value: hex(crypto.getRandomValues(new Uint8Array(16)).buffer) };
      await storage.put("pepper", pepper);
    }

    const counter = await storage.get<Counter>("day");
    const count = counter?.day === day ? counter.count : 0;
    if (count >= MAX_PER_DAY) return "day";

    const key = "v:" + hex(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(`${pepper.value}|${ip}`))).slice(0, 32);
    const recent = ((await storage.get<number[]>(key)) ?? []).filter((t) => now - t < VISITOR_WINDOW_MS);
    if (recent.length >= MAX_PER_VISITOR) return "visitor";

    // Forget visitors whose last report is outside the window.
    const expired: string[] = [];
    for (const [k, times] of await storage.list<number[]>({ prefix: "v:" })) {
      if (k !== key && times.every((t) => now - t >= VISITOR_WINDOW_MS)) expired.push(k);
    }
    if (expired.length) await storage.delete(expired);

    await storage.put(key, [...recent, now]);
    await storage.put("day", { day, count: count + 1 } satisfies Counter);
    return "ok";
  }

  /** GitHub failed, so the report was not made: it does not use up the daily cap. */
  async refundDay(): Promise<void> {
    const day = new Date(this.now()).toISOString().slice(0, 10);
    const counter = await this.ctx.storage.get<Counter>("day");
    if (counter?.day === day && counter.count > 0) await this.ctx.storage.put("day", { day, count: counter.count - 1 });
  }
}
