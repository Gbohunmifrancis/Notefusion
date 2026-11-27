# notefusion.tech

The product page at notefusion.tech: one static page (`public/index.html`) and its assets, served by a Worker with
the files bundled in (`src/files.js`, `src/worker.js`). `www.` and any other path go to notefusion.studio.

Deploy (Cloudflare account token): `npx wrangler@4 deploy` from this folder. After adding or renaming a file in
`public/assets`, add it to `src/files.js` (an import and a `FILES` entry).
