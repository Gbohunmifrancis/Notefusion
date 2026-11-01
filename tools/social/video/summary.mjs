// The run's summary on GitHub: the plan, the caption and what to do next. A file of its own, so the words in it
// (apostrophes and all) never meet the shell. Usage: node summary.mjs <post.json> [tiktok|ready|kept]
import fs from "node:fs";

const [file, where = "kept"] = process.argv.slice(2);
const p = JSON.parse(fs.readFileSync(file, "utf8"));
const cell = (s) => String(s).replace(/\|/g, "/");
const lines = [
  "## Promo video", "",
  `**${p.seconds} s**, ${(p.bytes / 1e6).toFixed(1)} MB, ${p.theme || "dark"}, planned by ${p.model || "a plan file"}` +
    (p.usage ? ` (${p.usage.input_tokens} in, ${p.usage.output_tokens} out)` : "") + ".", "",
  ...(p.angle ? [`**Angle:** ${p.angle}`, ""] : []),
  "| Take | Seconds | On screen |", "|---|---|---|",
  ...p.plan.beats.map((b) => `| ${b.take} | ${b.seconds} | ${cell(b.caption)} |`),
  `| end card | 2.5 | ${cell(p.plan.endLine)} |`, "",
  "### Caption", "", "```", p.caption, "```", "", `**Alt text:** ${p.altText}`,
];
if (p.notes) lines.push("", `**Check before posting:** ${p.notes}`);
lines.push("", {
  tiktok: "Sent to the TikTok inbox as a draft: open TikTok, finish it (add a sound if you like) and post it.",
  ready: "TikTok already has its 5 drafts for today, so this one is Ready on the Social page: post it to Instagram or TikTok, or dismiss it.",
}[where] || "Download the artifact below, then upload video.mp4 on the Social page of the console.");
const out = process.env.GITHUB_STEP_SUMMARY;
if (out) fs.appendFileSync(out, lines.join("\n") + "\n");
else console.log(lines.join("\n"));
