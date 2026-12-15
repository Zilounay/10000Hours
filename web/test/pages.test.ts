import { describe, expect, it } from "vitest";
import about from "../public/about.html?raw";
import faq from "../public/faq.html?raw";
import game from "../public/game.html?raw";
import howToPlay from "../public/how-to-play.html?raw";
import home from "../public/index.html?raw";
import privacy from "../public/privacy.html?raw";
import weights from "../public/weights.html?raw";
import settings from "../../src/TenThousandHours.Generator/appsettings.json?raw";

const textPages = { "how-to-play": howToPlay, about, faq };
const allPages = { ...textPages, home, game, privacy, weights };

describe("text pages", () => {
  it.each(Object.entries(textPages))("%s has 300+ words, needs no JavaScript and links home", (_, html) => {
    const main = /<main[^>]*>([\s\S]*)<\/main>/.exec(html)![1];
    const words = main.replace(/<[^>]*>/g, " ").split(/\s+/).filter((w) => /\w/.test(w));
    expect(words.length).toBeGreaterThanOrEqual(300);
    expect(html).not.toContain("<script");
    expect(main).toContain('href="/"');
  });

  it.each(Object.entries(allPages))("%s has the AdSense meta tag and the footer links", (name, html) => {
    expect(html).toContain('<meta name="google-adsense-account" content="ca-pub-3560915501153590">');
    const footer = /<footer[\s\S]*<\/footer>/.exec(html)![0];
    // The game page leaves out "how to play" so streams show the game, not the manual.
    const paths = ["/how-to-play", "/questions", "/about", "/faq", "/privacy", "/weights"].filter((p) => !(name === "game" && p === "/how-to-play"));
    for (const path of paths) expect(footer).toContain(`href="${path}"`);
  });

  it.each(Object.entries(allPages))("%s has the tip link as a plain link in the footer, and no PayPal script", (_, html) => {
    const footer = /<footer[\s\S]*<\/footer>/.exec(html)![0];
    expect(footer).toMatch(/<a href="https:\/\/www\.paypal\.com\/ncp\/payment\/WZ79TNCZDBWEY" target="_blank" rel="noopener">Toss the dev a few roubles ☕<\/a>/);
    expect(html).not.toMatch(/paypal(objects)?\.com\/sdk|paypalobjects|paypal-button|<script[^>]*paypal/i);
  });
});

describe("Questions Weights page", () => {
  const configured = Object.entries((JSON.parse(settings) as { Questions: { Weights: Record<string, number> } }).Questions.Weights);
  const active = configured.filter(([, weight]) => weight > 0);
  const rows = [.../<tbody>([\s\S]*?)<\/tbody>/.exec(weights)![1].matchAll(/<tr><th scope="row">([^<]+)<\/th><td>[^<]+<\/td><td>([^<]+)<\/td><td>([\d.]+)%<\/td><td>([\d.]+)<\/td><\/tr>/g)].map((m) => ({
    name: m[1], weight: Number(m[2]), share: Number(m[3]), perHour: Number(m[4]),
  }));

  it("lists exactly the categories and weights of appsettings.json (weight 0 is left out)", () => {
    expect(rows.map((r) => [r.name, r.weight])).toEqual(active);
    expect(weights).toContain("<h1>Questions Weights</h1>");
    for (const [name] of configured.filter(([, weight]) => weight === 0)) expect(rows.map((r) => r.name)).not.toContain(name);
  });

  it("shows shares that add up to 100% and rounds per hour that add up to 180, each matching its weight", () => {
    const total = active.reduce((sum, [, weight]) => sum + weight, 0);
    for (const row of rows) {
      expect(row.share).toBeCloseTo((row.weight / total) * 100, 2);
      expect(row.perHour).toBeCloseTo((row.weight / total) * 180, 2);
    }
    expect(rows.reduce((sum, r) => sum + r.share, 0)).toBeCloseTo(100, 1);
    expect(rows.reduce((sum, r) => sum + r.perHour, 0)).toBeCloseTo(180, 1);
    expect(weights).toContain(`<td>${total}</td><td>100%</td><td>180</td>`);
  });

  it("needs no JavaScript and carries the page tags", () => {
    expect(weights).not.toContain("<script");
    expect(weights).toContain('<link rel="canonical" href="https://10000hours.meme/weights">');
  });
});
