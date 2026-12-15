import { describe, expect, it } from "vitest";
import game from "../public/game.html?raw";
import { planDetails } from "../public/detail.js";

import css from "../public/app.css?raw";

// T58: the right answer must not be recognisable by its size or position while the question runs.

const answers = [
  { label: "Altyn", detail: "" },
  { label: "Maska 1Sch", detail: "" },
  { label: "Vulkan-5", detail: "Heavy helmet, class 5, worn by Killa" },
  { label: "Kolpak", detail: undefined },
];

describe("answer detail line", () => {
  it("gives every answer the same invisible sizer, even when only one has a detail", () => {
    const plan = planDetails(answers);
    expect(plan).toHaveLength(4);
    expect(plan.map((p) => p.text)).toEqual(["", "", "Heavy helmet, class 5, worn by Killa", ""]);
    for (const p of plan) expect(p.sizer).toBe("Heavy helmet, class 5, worn by Killa");
  });

  it("sizes by the longest detail and leaves no space when nobody has one", () => {
    const plan = planDetails([{ detail: "short" }, { detail: "a much longer detail line" }, {}, { detail: "  " }]);
    for (const p of plan) expect(p.sizer).toBe("a much longer detail line");
    for (const p of planDetails([{ label: "a" }, { label: "b" }])) expect(p).toEqual({ text: "", sizer: "" });
    expect(planDetails(undefined)).toEqual([]);
  });

  it("has the same detail structure in all four answer buttons, never hidden", () => {
    const buttons = game.match(/<button class="answer-choice"[\s\S]*?<\/button>/g)!;
    expect(buttons).toHaveLength(4);
    const details = buttons.map((b) => /<span class="answer-detail"[^>]*>[\s\S]*?<\/span><\/span>/.exec(b)![0]);
    expect(new Set(details).size).toBe(1);
    expect(details[0]).toContain("data-sizer");
    expect(details[0]).not.toContain("hidden");
  });

  it("reserves the space with visibility, never with display none", () => {
    const rule = /\.answer-detail \{([^}]*)\}/.exec(css)![1];
    expect(rule).toContain("visibility: hidden");
    expect(rule).not.toMatch(/display:\s*none/);
    expect(css).toContain("content: attr(data-sizer)");
  });

  it("keeps the TOOL tag of a recipe tile off the top left corner", () => {
    for (const cls of [".recipe-tool", ".past-recipe-tool"]) {
      const rule = new RegExp(`\\${cls} \\{([^}]*)\\}`).exec(css)![1];
      expect(rule).not.toMatch(/top:/);
    }
  });
});
