// Side ads (T31, T32). While the id of the chosen network is empty, ads are off: nothing is loaded, requested or shown.
export const AD_NETWORK = "adsense"; // "adsense" or "nitro"
export const ADSENSE_CLIENT = "ca-pub-3560915501153590";
export const ADSENSE_SLOT = ""; // the data-ad-slot number of the display unit
export const NITRO_SITE_ID = "";

/** AdSense allows one sticky ad at a time: the right rail only. */
export const ADSENSE_ELEMENT = "ad-right";

/** The two side placements. Each rail is reserved by app.css with the same breakpoints as the media query. */
export const PLACEMENTS = [
  { element: "ad-left", side: "left" },
  { element: "ad-right", side: "right" },
];

/** Same window as the CSS: at least 1425 px wide and 640 px high. Smaller windows get no ad. */
export const MEDIA_QUERY = "(min-width: 1425px) and (min-height: 640px)";

/** From here the CSS makes the rails 300 px wide. */
export const WIDE_QUERY = "(min-width: 1705px)";

/** Options for one placement; `wide` says whether the rail is 300 px (https://api-docs.nitropay.com/interfaces/options.NitroAdOptions.html). */
export function adOptions(wide) {
  return {
    format: "display",
    // Never ask for an ad that is wider than the rail: it would be cut off.
    sizes: wide
      ? [
          [300, 600],
          [160, 600],
        ]
      : [[160, 600]],
    mediaQuery: MEDIA_QUERY,
    refreshTime: 30, // never faster than 30 s, and not tied to the rounds
    refreshVisibleOnly: true,
    refreshLimit: 240, // two hours
    report: { enabled: true, icon: true, wording: "Report Ad", position: "top-right" },
  };
}

export function isDemo(search) {
  return new URLSearchParams(search).get("ads") === "demo";
}

export function scriptUrl(siteId) {
  return `https://s.nitropay.com/ads-${encodeURIComponent(siteId)}.js`;
}

/** Nitro's queue stub: calls made before its script has loaded wait in the queue. */
export function installStub(win) {
  win.nitroAds =
    win.nitroAds ||
    {
      createAd: function () {
        return new Promise((resolve) => {
          win.nitroAds.queue.push(["createAd", arguments, resolve]);
        });
      },
      addUserToken: function () {
        win.nitroAds.queue.push(["addUserToken", arguments]);
      },
      queue: [],
    };
}

export function adsenseUrl(client) {
  return `https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js?client=${encodeURIComponent(client)}`;
}

/** Runs `fn` after the first paint, so ads can never delay the page. */
function afterFirstPaint(win, doc, fn) {
  const later = () => win.setTimeout(fn, 0);
  const paint = () => (win.requestAnimationFrame ? win.requestAnimationFrame(later) : later());
  if (doc.readyState === "complete") paint();
  else win.addEventListener("load", paint, { once: true });
}

function addScript(doc, src, attribute, value) {
  const script = doc.createElement("script");
  script.async = true;
  script.src = src;
  script.setAttribute(attribute, value);
  script.onerror = () => {}; // blocked or failed: the page stays as it was
  doc.head.appendChild(script);
}

/** Shows the "Advertisements" label once the placement holds a real ad (an iframe or an image). */
function watchFilled(win, rail, slot) {
  if (!win.MutationObserver) return;
  const check = () => {
    if (slot.querySelector("iframe, img")) rail.setAttribute("data-filled", "");
    else rail.removeAttribute("data-filled");
  };
  new win.MutationObserver(check).observe(slot, { childList: true, subtree: true });
}

/**
 * One AdSense ad of a fixed size in the rail: once per page load, never refreshed. A page without the rail, or a window
 * too small to show it, gets no script at all: an ad unit must never be hidden.
 */
function startAdsense(win, doc, slot, adSlot) {
  if (!slot || !win.matchMedia(MEDIA_QUERY).matches) return;
  const wide = win.matchMedia(WIDE_QUERY).matches;
  const rail = slot.parentElement;
  const ins = doc.createElement("ins");
  ins.className = "adsbygoogle";
  ins.style.cssText = `display:inline-block;width:${wide ? 300 : 160}px;height:600px`;
  ins.setAttribute("data-ad-client", ADSENSE_CLIENT);
  ins.setAttribute("data-ad-slot", adSlot);
  // A 300 px ad would be cut off in a narrowed window: app.css hides the whole rail then.
  if (wide) rail.setAttribute("data-wide", "");
  slot.appendChild(ins);

  // AdSense marks the unit "filled" or "unfilled"; an unfilled one gets no label.
  if (win.MutationObserver) {
    new win.MutationObserver(() => {
      if (ins.getAttribute("data-ad-status") === "filled") rail.setAttribute("data-filled", "");
      else rail.removeAttribute("data-filled");
    }).observe(ins, { attributes: true, attributeFilter: ["data-ad-status"] });
  }

  addScript(doc, adsenseUrl(ADSENSE_CLIENT), "crossorigin", "anonymous");
  (win.adsbygoogle = win.adsbygoogle || []).push({});
}

/**
 * Starts the ads of a page. Returns what it did: "off" (no id), "demo", "adsense" or "nitro".
 * `env` is { network, adSlot, siteId, search, win, doc }; the defaults are the real page.
 */
export function setupAds(env = {}) {
  const win = env.win ?? window;
  const doc = env.doc ?? document;
  const adsense = (env.network ?? AD_NETWORK) === "adsense";
  const siteId = env.siteId ?? NITRO_SITE_ID;
  const adSlot = env.adSlot ?? ADSENSE_SLOT;
  const search = env.search ?? win.location.search;
  const rails = PLACEMENTS.map((p) => ({ ...p, slot: doc.getElementById(p.element) })).filter((p) => p.slot);

  if (isDemo(search)) {
    // Plain labelled boxes. Nothing is loaded from anybody.
    for (const { element, slot } of rails) {
      if (adsense && element !== ADSENSE_ELEMENT) continue;
      const rail = slot.parentElement;
      slot.classList.add("ad-demo");
      slot.innerHTML = '<span class="ad-demo-small">Demo ad<br>160 x 600</span><span class="ad-demo-large">Demo ad<br>300 x 600</span>';
      rail.setAttribute("data-filled", "");
    }
    return "demo";
  }
  if (adsense) {
    if (!adSlot) return "off";
    afterFirstPaint(win, doc, () => {
      try {
        startAdsense(win, doc, rails.find((r) => r.element === ADSENSE_ELEMENT)?.slot, adSlot);
      } catch {
        // Ads must never break the page.
      }
    });
    return "adsense";
  }
  if (!siteId) return "off";

  try {
    installStub(win);
    afterFirstPaint(win, doc, () => {
      try {
        addScript(doc, scriptUrl(siteId), "data-cfasync", "false");
        const wide = win.matchMedia(WIDE_QUERY).matches;
        for (const { element, slot } of rails) {
          watchFilled(win, slot.parentElement, slot);
          win.nitroAds.createAd(element, adOptions(wide)).catch(() => {});
        }
      } catch {
        // Ads must never break the page.
      }
    });
  } catch {
    return "off";
  }
  return "nitro";
}

if (typeof document !== "undefined" && typeof window !== "undefined") setupAds();
