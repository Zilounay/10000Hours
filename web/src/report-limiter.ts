import { DurableObject } from "cloudflare:workers";

// Abuse limits for POST /report. One small Durable Object (named "report"), separate from GameRoom.
// Why a Durable Object: the counts must survive a Worker isolate restart and be shared by every isolate;
// the Workers rate limiting binding is per location and approximate, and a global daily cap needs exact counting.
//
// Visitors: the Worker passes the IP address in memory (never stored). The visitor key is SHA-256(IP + a random
// pepper). The keys and the pepper are deleted 10 minutes after the last report (an alarm), and a new UTC day gets a new
// pepper in any case. Without the pepper the keys cannot be turned back into addresses, not even by trying all of IPv4.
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

/** The first 64 bits of an IPv6 address: one visitor has them all, so the rest would let them count as many visitors. */
export function visitorAddress(ip: string): string {
  if (!ip.includes(":")) return ip;
  const [head, tail] = ip.toLowerCase().split("::");
  const groups = (part: string | undefined): string[] => (part ? part.split(":") : []);
  const start = groups(head);
  const end = groups(tail);
  const all = tail === undefined ? start : [...start, ...Array<string>(Math.max(0, 8 - start.length - end.length)).fill("0"), ...end];
  return all.slice(0, 4).map((group) => group.replace(/^0+(?=.)/, "")).join(":");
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
      await this.forgetVisitors();
      pepper = { day, value: hex(crypto.getRandomValues(new Uint8Array(16)).buffer) };
      await storage.put("pepper", pepper);
    }

    // Before the counters are read: from there on only storage is awaited, which no other request can come between.
    const text = new TextEncoder().encode(`${pepper.value}|${visitorAddress(ip)}`);
    const key = "v:" + hex(await crypto.subtle.digest("SHA-256", text)).slice(0, 32);

    const counter = await storage.get<Counter>("day");
    const count = counter?.day === day ? counter.count : 0;
    if (count >= MAX_PER_DAY) return "day";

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
    await storage.setAlarm(now + VISITOR_WINDOW_MS);
    return "ok";
  }

  /** 10 minutes after the last report no visitor is limited any more, so nothing about them is kept. */
  async alarm(): Promise<void> {
    await this.forgetVisitors();
  }

  private async forgetVisitors(): Promise<void> {
    await this.ctx.storage.delete(["pepper", ...(await this.ctx.storage.list({ prefix: "v:" })).keys()]);
  }

  /** GitHub failed, so the report was not made: it does not use up the daily cap. */
  async refundDay(): Promise<void> {
    const day = new Date(this.now()).toISOString().slice(0, 10);
    const counter = await this.ctx.storage.get<Counter>("day");
    if (counter?.day === day && counter.count > 0) await this.ctx.storage.put("day", { day, count: counter.count - 1 });
  }
}
