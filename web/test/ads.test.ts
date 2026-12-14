import { describe, expect, it } from "vitest";
import { adOptions, isDemo, MEDIA_QUERY, NITRO_SITE_ID, PLACEMENTS, scriptUrl, setupAds, WIDE_QUERY } from "../public/ads.js";

/** Just enough of a page for setupAds. */
function fakePage(readyState = "complete", wide = true) {
  const appended: any[] = [];
  const slots = PLACEMENTS.map((p) => {
    const rail = { attrs: new Set<string>(), setAttribute(n: string) { this.attrs.add(n); } };
    return { id: p.element, parentElement: rail, classList: { add() {} }, innerHTML: "", querySelector: () => null };
  });
  const doc: any = {
    readyState,
    head: { appendChild: (s: unknown) => appended.push(s) },
    getElementById: (id: string) => slots.find((s) => s.id === id) ?? null,
    createElement: () => ({ attrs: {} as Record<string, string>, setAttribute(n: string, v: string) { this.attrs[n] = v; } }),
  };
  const created: [string, any][] = [];
  const win: any = {
    location: { search: "" },
    setTimeout: (fn: () => void) => fn(),
    requestAnimationFrame: (fn: () => void) => fn(),
    addEventListener() {},
    matchMedia: (query: string) => ({ matches: query === WIDE_QUERY && wide }),
  };
  return { doc, win, slots, appended, created };
}

describe("ads.js", () => {
  it("ships with ads off", () => {
    expect(NITRO_SITE_ID).toBe("");
  });

  it("with no site id loads and creates nothing", () => {
    const page = fakePage();
    expect(setupAds({ ...page, siteId: "", search: "" })).toBe("off");
    expect(page.appended).toHaveLength(0);
    expect(page.win.nitroAds).toBeUndefined();
  });

  it("demo mode shows boxes and loads nothing external, even with a site id", () => {
    const page = fakePage();
    expect(setupAds({ ...page, siteId: "abc", search: "?ads=demo" })).toBe("demo");
    expect(page.appended).toHaveLength(0);
    expect(page.win.nitroAds).toBeUndefined();
    for (const slot of page.slots) {
      expect(slot.innerHTML).toContain("160 x 600");
      expect(slot.innerHTML).toContain("300 x 600");
      expect(slot.parentElement.attrs.has("data-filled")).toBe(true);
    }
  });

  it("only ?ads=demo is demo", () => {
    expect(isDemo("?ads=demo")).toBe(true);
    expect(isDemo("?ads=1")).toBe(false);
    expect(isDemo("")).toBe(false);
  });

  it("with an id adds Nitro's script once and queues one placement per side", () => {
    const page = fakePage();
    expect(setupAds({ ...page, siteId: "site1", search: "" })).toBe("nitro");
    expect(page.appended).toHaveLength(1);
    const script = page.appended[0];
    expect(script.src).toBe("https://s.nitropay.com/ads-site1.js");
    expect(script.async).toBe(true);
    expect(script.attrs["data-cfasync"]).toBe("false");
    const queue = page.win.nitroAds.queue;
    expect(queue.map((q: any) => [q[0], q[1][0]])).toEqual([
      ["createAd", "ad-left"],
      ["createAd", "ad-right"],
    ]);
    expect(queue[0][1][1]).toEqual(adOptions(true));
  });

  it("asks only for 160 px ads while the rails are 160 px wide", () => {
    const page = fakePage("complete", false);
    setupAds({ ...page, siteId: "site1", search: "" });
    for (const [, args] of page.win.nitroAds.queue) expect(args[1].sizes).toEqual([[160, 600]]);
  });

  it("waits for the first paint", () => {
    const page = fakePage("loading");
    setupAds({ ...page, siteId: "site1", search: "" });
    expect(page.appended).toHaveLength(0);
  });

  it("loads the script on a page without rails, but creates no placement", () => {
    const page = fakePage();
    page.doc.getElementById = () => null;
    setupAds({ ...page, siteId: "site1", search: "" });
    expect(page.appended).toHaveLength(1);
    expect(page.win.nitroAds.queue).toHaveLength(0);
  });

  it("options never refresh faster than 30 s and match the CSS breakpoint", () => {
    const o = adOptions(true);
    expect(o.format).toBe("display");
    expect(o.refreshTime).toBeGreaterThanOrEqual(30);
    expect(o.refreshVisibleOnly).toBe(true);
    expect(o.refreshLimit).toBe(240);
    expect(o.report).toEqual({ enabled: true, icon: true, wording: "Report Ad", position: "top-right" });
    expect(o.sizes).toEqual([[300, 600], [160, 600]]);
    expect(o.mediaQuery).toBe(MEDIA_QUERY);
    expect(MEDIA_QUERY).toBe("(min-width: 1425px) and (min-height: 640px)");
  });

  it("a site id is escaped in the script address", () => {
    expect(scriptUrl("a/b")).toBe("https://s.nitropay.com/ads-a%2Fb.js");
  });
});
