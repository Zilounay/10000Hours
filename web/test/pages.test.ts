import { describe, expect, it } from "vitest";
import about from "../public/about.html?raw";
import faq from "../public/faq.html?raw";
import game from "../public/game.html?raw";
import howToPlay from "../public/how-to-play.html?raw";
import home from "../public/index.html?raw";
import privacy from "../public/privacy.html?raw";

const textPages = { "how-to-play": howToPlay, about, faq };
const allPages = { ...textPages, home, game, privacy };

describe("text pages", () => {
  it.each(Object.entries(textPages))("%s has 300+ words, needs no JavaScript and links home", (_, html) => {
    const main = /<main[^>]*>([\s\S]*)<\/main>/.exec(html)![1];
    const words = main.replace(/<[^>]*>/g, " ").split(/\s+/).filter((w) => /\w/.test(w));
    expect(words.length).toBeGreaterThanOrEqual(300);
    expect(html).not.toContain("<script");
    expect(main).toContain('href="/"');
  });

  it.each(Object.entries(allPages))("%s has the AdSense meta tag and the footer links", (_, html) => {
    expect(html).toContain('<meta name="google-adsense-account" content="ca-pub-3560915501153590">');
    const footer = /<footer[\s\S]*<\/footer>/.exec(html)![0];
    for (const path of ["/how-to-play", "/questions", "/about", "/faq", "/privacy"]) expect(footer).toContain(`href="${path}"`);
  });
});
