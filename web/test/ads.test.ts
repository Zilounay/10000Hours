import { describe, expect, it } from "vitest";
import {
  AD_NETWORK,
  ADSENSE_CLIENT,
  ADSENSE_SLOT,
  adOptions,
  isDemo,
  MEDIA_QUERY,
  NITRO_SITE_ID,
  PLACEMENTS,
  scriptUrl,
  setupAds,
  WIDE_QUERY,
} from "../public/ads.js";

/** Just enough of a page for setupAds. */
function fakePage(readyState = "complete", wide = true, fits = true) {
  const appended: any[] = [];
  const slots = PLACEMENTS.map((p) => {
    const rail = {
      attrs: new Set<string>(),
      setAttribute(n: string) { this.attrs.add(n); },
      removeAttribute(n: string) { this.attrs.delete(n); },
    };
    const children: any[] = [];
    return {
      id: p.element, parentElement: rail, classList: { add() {} }, innerHTML: "", querySelector: () => null,
      children, appendChild: (c: unknown) => children.push(c),
    };
  });
  const doc: any = {
    readyState,
    head: { appendChild: (s: unknown) => appended.push(s) },
    getElementById: (id: string) => slots.find((s) => s.id === id) ?? null,
    createElement: (tag: string) => ({
      tag,
      style: { cssText: "" },
      attrs: {} as Record<string, string>,
      setAttribute(n: string, v: string) { this.attrs[n] = v; },
      getAttribute(n: string) { return this.attrs[n] ?? null; },
    }),
  };
  const observers: (() => void)[] = [];
  const win: any = {
    location: { search: "" },
    setTimeout: (fn: () => void) => fn(),
    requestAnimationFrame: (fn: () => void) => fn(),
    addEventListener() {},
    matchMedia: (query: string) => ({ matches: query === WIDE_QUERY ? wide && fits : query === MEDIA_QUERY && fits }),
    MutationObserver: class {
      fn: () => void;
      constructor(fn: () => void) { this.fn = fn; }
      observe() { observers.push(this.fn); }
    },
  };
  return { doc, win, slots, appended, observers };
}

const nitro = { network: "nitro" };
const adsense = { network: "adsense", adSlot: "1234567890", search: "" };

describe("ads.js", () => {
  it("ships with AdSense chosen and ads off", () => {
    expect(AD_NETWORK).toBe("adsense");
    expect(ADSENSE_CLIENT).toBe("ca-pub-3560915501153590");
    expect(ADSENSE_SLOT).toBe("");
    expect(NITRO_SITE_ID).toBe("");
    const page = fakePage();
    expect(setupAds({ ...page, search: "" })).toBe("off");
    expect(page.appended).toHaveLength(0);
  });

  it("AdSense without a slot loads and creates nothing, even with a Nitro id", () => {
    const page = fakePage();
    expect(setupAds({ ...page, ...adsense, adSlot: "", siteId: "site1" })).toBe("off");
    expect(page.appended).toHaveLength(0);
    expect(page.win.adsbygoogle).toBeUndefined();
    expect(page.win.nitroAds).toBeUndefined();
    for (const slot of page.slots) expect(slot.children).toHaveLength(0);
  });

  it("AdSense adds its script once and one fixed-size unit in the right rail only", () => {
    const page = fakePage();
    expect(setupAds({ ...page, ...adsense })).toBe("adsense");
    const [left, right] = page.slots;
    expect(left.children).toHaveLength(0);
    expect(right.children).toHaveLength(1);
    const ins = right.children[0];
    expect(ins.tag).toBe("ins");
    expect(ins.className).toBe("adsbygoogle");
    expect(ins.style.cssText).toBe("display:inline-block;width:300px;height:600px");
    expect(ins.attrs).toEqual({ "data-ad-client": ADSENSE_CLIENT, "data-ad-slot": "1234567890" });
    expect(page.win.adsbygoogle).toEqual([{}]);
    expect(page.appended).toHaveLength(1);
    const script = page.appended[0];
    expect(script.src).toBe(`https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js?client=${ADSENSE_CLIENT}`);
    expect(script.async).toBe(true);
    expect(script.attrs.crossorigin).toBe("anonymous");
    expect(page.win.nitroAds).toBeUndefined();
    expect(right.parentElement.attrs.has("data-wide")).toBe(true);
  });

  it("AdSense asks for 160 px while the rail is 160 px wide", () => {
    const page = fakePage("complete", false);
    setupAds({ ...page, ...adsense });
    expect(page.slots[1].children[0].style.cssText).toContain("width:160px");
    expect(page.slots[1].parentElement.attrs.has("data-wide")).toBe(false);
  });

  it("AdSense loads nothing in a window without rails, or on a page without them", () => {
    const small = fakePage("complete", false, false);
    setupAds({ ...small, ...adsense });
    const bare = fakePage();
    bare.doc.getElementById = () => null;
    setupAds({ ...bare, ...adsense });
    for (const page of [small, bare]) {
      expect(page.appended).toHaveLength(0);
      expect(page.win.adsbygoogle).toBeUndefined();
    }
  });

  it("AdSense waits for the first paint", () => {
    const page = fakePage("loading");
    setupAds({ ...page, ...adsense });
    expect(page.appended).toHaveLength(0);
  });

  it("the label shows only while AdSense says the unit is filled", () => {
    const page = fakePage();
    setupAds({ ...page, ...adsense });
    const { parentElement: rail, children } = page.slots[1];
    expect(rail.attrs.has("data-filled")).toBe(false);
    for (const [status, shown] of [["filled", true], ["unfilled", false]] as const) {
      children[0].attrs["data-ad-status"] = status;
      page.observers[0]();
      expect(rail.attrs.has("data-filled")).toBe(shown);
    }
  });

  it("AdSense demo shows one box, on the right, and loads nothing external", () => {
    const page = fakePage();
    expect(setupAds({ ...page, ...adsense, search: "?ads=demo" })).toBe("demo");
    expect(page.appended).toHaveLength(0);
    expect(page.win.adsbygoogle).toBeUndefined();
    const [left, right] = page.slots;
    expect(left.innerHTML).toBe("");
    expect(left.parentElement.attrs.has("data-filled")).toBe(false);
    expect(right.innerHTML).toContain("300 x 600");
    expect(right.parentElement.attrs.has("data-filled")).toBe(true);
  });

  it("with no site id loads and creates nothing", () => {
    const page = fakePage();
    expect(setupAds({ ...page, ...nitro, siteId: "", search: "" })).toBe("off");
    expect(page.appended).toHaveLength(0);
    expect(page.win.nitroAds).toBeUndefined();
  });

  it("demo mode shows boxes and loads nothing external, even with a site id", () => {
    const page = fakePage();
    expect(setupAds({ ...page, ...nitro, siteId: "abc", search: "?ads=demo" })).toBe("demo");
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
    expect(setupAds({ ...page, ...nitro, siteId: "site1", search: "" })).toBe("nitro");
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
    setupAds({ ...page, ...nitro, siteId: "site1", search: "" });
    for (const [, args] of page.win.nitroAds.queue) expect(args[1].sizes).toEqual([[160, 600]]);
  });

  it("waits for the first paint", () => {
    const page = fakePage("loading");
    setupAds({ ...page, ...nitro, siteId: "site1", search: "" });
    expect(page.appended).toHaveLength(0);
  });

  it("loads the script on a page without rails, but creates no placement", () => {
    const page = fakePage();
    page.doc.getElementById = () => null;
    setupAds({ ...page, ...nitro, siteId: "site1", search: "" });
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
