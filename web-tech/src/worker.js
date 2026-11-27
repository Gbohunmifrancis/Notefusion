import { index, FILES } from "./files.js";

const SECURITY = {
  "X-Content-Type-Options": "nosniff",
  "Referrer-Policy": "strict-origin-when-cross-origin",
  "Strict-Transport-Security": "max-age=31536000",
  "Content-Security-Policy": "default-src 'self'; img-src 'self'; media-src 'self'; font-src 'self'; style-src 'self' 'unsafe-inline'; script-src 'none'; frame-ancestors 'none'",
};

export default {
  async fetch(request) {
    const url = new URL(request.url);
    if (url.hostname === "www.notefusion.tech") {
      return Response.redirect(`https://notefusion.tech${url.pathname}${url.search}`, 301);
    }
    const path = url.pathname;
    if (path === "/" || path === "/index.html") {
      return new Response(index, { headers: { ...SECURITY, "Content-Type": "text/html; charset=utf-8", "Cache-Control": "public, max-age=300" } });
    }
    const file = FILES[path];
    if (!file) return Response.redirect(`https://notefusion.studio${path}${url.search}`, 301);
    const [body, type] = file;
    const size = body.byteLength;
    const range = request.headers.get("Range");
    const headers = { ...SECURITY, "Content-Type": type, "Cache-Control": "public, max-age=604800", "Accept-Ranges": "bytes" };
    const m = range && /^bytes=(\d*)-(\d*)$/.exec(range);
    if (m) {
      let start = m[1] === "" ? size - Number(m[2]) : Number(m[1]);
      let end = m[1] !== "" && m[2] !== "" ? Math.min(Number(m[2]), size - 1) : size - 1;
      if (start < 0) start = 0;
      if (start > end || start >= size) return new Response(null, { status: 416, headers: { "Content-Range": `bytes */${size}` } });
      return new Response(body.slice(start, end + 1), { status: 206, headers: { ...headers, "Content-Range": `bytes ${start}-${end}/${size}` } });
    }
    return new Response(body, { headers });
  },
};
