// Side ads (T31). Network: Nitro. Empty id = ads are off: nothing is loaded, requested or shown.
export const NITRO_SITE_ID = "";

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

/** Runs `fn` after the first paint, so ads can never delay the page. */
function afterFirstPaint(win, doc, fn) {
  const later = () => win.setTimeout(fn, 0);
  const paint = () => (win.requestAnimationFrame ? win.requestAnimationFrame(later) : later());
  if (doc.readyState === "complete") paint();
  else win.addEventListener("load", paint, { once: true });
}

function addScript(doc, siteId) {
  const script = doc.createElement("script");
  script.async = true;
  script.src = scriptUrl(siteId);
  script.setAttribute("data-cfasync", "false");
  script.onerror = () => {}; // blocked or failed: the page stays as it was
  doc.head.appendChild(script);
}

/** Shows the "Advertisement" label once the placement holds a real ad (an iframe or an image). */
function watchFilled(win, rail, slot) {
  if (!win.MutationObserver) return;
  const check = () => {
    if (slot.querySelector("iframe, img")) rail.setAttribute("data-filled", "");
    else rail.removeAttribute("data-filled");
  };
  new win.MutationObserver(check).observe(slot, { childList: true, subtree: true });
}

/**
 * Starts the ads of a page. Returns what it did: "off" (no id), "demo" or "nitro".
 * `env` is { siteId, search, win, doc }; the defaults are the real page.
 */
export function setupAds(env = {}) {
  const win = env.win ?? window;
  const doc = env.doc ?? document;
  const siteId = env.siteId ?? NITRO_SITE_ID;
  const search = env.search ?? win.location.search;
  const rails = PLACEMENTS.map((p) => ({ ...p, slot: doc.getElementById(p.element) })).filter((p) => p.slot);

  if (isDemo(search)) {
    // Plain labelled boxes. Nothing is loaded from anybody.
    for (const { slot } of rails) {
      const rail = slot.parentElement;
      slot.classList.add("ad-demo");
      slot.innerHTML = '<span class="ad-demo-small">Demo ad<br>160 x 600</span><span class="ad-demo-large">Demo ad<br>300 x 600</span>';
      rail.setAttribute("data-filled", "");
    }
    return "demo";
  }
  if (!siteId) return "off";

  try {
    installStub(win);
    afterFirstPaint(win, doc, () => {
      try {
        addScript(doc, siteId);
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
