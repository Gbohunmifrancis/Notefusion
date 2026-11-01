// The last 2.5 seconds: the NoteFusion mark, the plan's line, the address, on the Night canvas in the site's own font,
// with the piano's credit (CC BY 3.0) in small type at the foot.
export function endCardHtml(line) {
  const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);
  return `<!doctype html><html><head><meta charset="utf-8"><style>
    @font-face { font-family: "NF Geist"; src: url("/assets/fonts/geist-v5-latin.woff2") format("woff2"); font-weight: 100 900; }
    html, body { margin: 0; height: 100%; }
    body { background: radial-gradient(120% 70% at 50% 35%, #142347 0%, #0a0d14 62%); color: #f4f7fc; font-family: "NF Geist", system-ui, sans-serif;
      display: flex; flex-direction: column; align-items: center; justify-content: center; text-align: center; padding: 0 30px; box-sizing: border-box; }
    img { width: 96px; height: 96px; border-radius: 24px; margin-bottom: 26px; }
    .brand { font-weight: 750; font-size: 20px; letter-spacing: 0.01em; color: #9db7ff; margin-bottom: 14px; }
    .line { font-weight: 800; font-size: 36px; line-height: 1.12; letter-spacing: -0.02em; max-width: 330px; }
    .url { margin-top: 26px; font-weight: 650; font-size: 19px; color: #fff; background: #2563eb; padding: 10px 18px; border-radius: 999px; }
    .solfa { margin-top: 22px; font-family: ui-monospace, monospace; font-size: 15px; color: #7f8db0; letter-spacing: 0.3em; }
    .credit { position: absolute; bottom: 16px; left: 0; right: 0; font-size: 9px; color: #56617d; }
  </style></head><body>
    <img src="/assets/icon-512.png" alt="">
    <div class="brand">NoteFusion</div>
    <div class="line">${esc(line)}</div>
    <div class="url">notefusion.studio</div>
    <div class="solfa">d r m f s l t d'</div>
    <div class="credit">Piano: Salamander Grand Piano V3 by Alexander Holm, CC BY 3.0</div>
  </body></html>`;
}
