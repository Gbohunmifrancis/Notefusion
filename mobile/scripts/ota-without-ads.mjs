#!/usr/bin/env node
/**
 * Makes this checkout's native side what it was before AdMob went in (#357), so an over-the-air update published from
 * it has the runtime of the store build made before the ads (the fingerprint policy: an update reaches only builds with
 * the same native code). Run by mobile-ota.yml's "without_ads" input, in CI only; never commit what it leaves behind.
 *
 * It undoes exactly the three native changes of #357 and nothing else: the AdMob config plugin in app.json goes back to
 * ./plugins/withRemoveAdId (restored byte for byte from scripts/before-ads), and the react-native-google-mobile-ads
 * package is left to the caller to uninstall (`npm uninstall react-native-google-mobile-ads`). lib/ads then finds no
 * module, as on any build without it, so no ad code runs: its require is taken out so the bundler needs no package.
 */
import { copyFileSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");

// A build before ads is a build before mediation too: that comes out first (it rewrites app.json).
await import("./ota-without-mediation.mjs");

const appJsonPath = join(root, "app.json");
const app = JSON.parse(readFileSync(appJsonPath, "utf8"));
const plugins = app.expo.plugins;
const at = plugins.findIndex((p) => Array.isArray(p) && p[0] === "react-native-google-mobile-ads");
if (at < 0) throw new Error("app.json has no react-native-google-mobile-ads plugin: is this already the build before ads?");
plugins[at] = "./plugins/withRemoveAdId";
// app.json is kept with two-space indentation and a trailing newline; its parsed value is what the fingerprint reads.
writeFileSync(appJsonPath, JSON.stringify(app, null, 2) + "\n");

copyFileSync(join(root, "scripts", "before-ads", "withRemoveAdId.js"), join(root, "plugins", "withRemoveAdId.js"));

const adsPath = join(root, "src", "lib", "ads.ts");
const ads = readFileSync(adsPath, "utf8");
const required = 'sdk = require("react-native-google-mobile-ads") as Sdk;';
if (!ads.includes(required)) throw new Error("src/lib/ads.ts no longer loads AdMob the way this script expects.");
writeFileSync(adsPath, ads.replace(required, "sdk = null;"));

console.log("Native side set back to before ads: app.json plugin, plugins/withRemoveAdId.js, lib/ads without AdMob.");
