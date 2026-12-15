// The optional `recipe` of a round (see "Data contracts" in docs/rework-plan.md and 3.2 in docs/plan-hideout-barters.md):
// up to 7 parts, in feed order. Shared by the game (app.js) and the archive page (src/archive.ts).

export const MAX_RECIPE_PARTS = 7;

/** The usable parts of `raw`, or [] when there is no recipe. Anything malformed is skipped, never thrown. */
export function normalizeRecipe(raw) {
  if (!Array.isArray(raw)) return [];
  const parts = [];
  for (const value of raw) {
    if (parts.length === MAX_RECIPE_PARTS) break;
    if (typeof value !== "object" || value === null) continue;
    const label = typeof value.label === "string" ? value.label.trim() : "";
    if (!label) continue;
    const count = Number.isInteger(value.count) && value.count > 0 ? value.count : 1;
    const image = typeof value.image === "string" && value.image.trim() ? value.image.trim() : null;
    parts.push({ label, count, image, tool: value.tool === true });
  }
  return parts;
}
