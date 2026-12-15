// The optional one-line `detail` of an answer (T58). Only some answers carry one (for example only the right one in
// "Name this item"), so every answer must reserve the same space for it, or the size of an answer would give the right
// one away during the question. The space is the longest detail of the round, drawn invisibly in every answer.

/** What each of `answers` shows, plus the invisible text that sizes the detail line of every answer alike. */
export function planDetails(answers) {
  const list = Array.isArray(answers) ? answers : [];
  const texts = list.map((answer) => (typeof answer?.detail === "string" ? answer.detail.trim() : ""));
  const sizer = texts.reduce((longest, text) => (text.length > longest.length ? text : longest), "");
  return texts.map((text) => ({ text, sizer }));
}
