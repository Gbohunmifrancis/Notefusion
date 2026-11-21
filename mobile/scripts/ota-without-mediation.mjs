#!/usr/bin/env node
/**
 * For an OTA to a store build made before AdMob mediation and Google's in-app update (build 74 and earlier): takes this
 * checkout's native additions of that release back out, so the update's fingerprint runtime is that build's and it
 * reaches its phones. Run by mobile-ota.yml when `without_mediation` (or `without_ads`) is ticked, never committed; the
 * workflow then uninstalls expo-in-app-updates.
 *
 * It undoes exactly those additions and nothing else: plugins/withAdMediation.js's entry in app.json, the Mintegral
 * repository and keep rules it needed in expo-build-properties' Android settings, and lib/appUpdate's require of
 * expo-in-app-updates (so the update opens the store listing, as that build always did).
 */
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const appJsonPath = join(root, "app.json");
const app = JSON.parse(readFileSync(appJsonPath, "utf8"));
const plugins = app.expo.plugins;

// Google's in-app update: lib/appUpdate loads it lazily, so a build without it opens the listing instead.
const updatePath = join(root, "src", "lib", "appUpdate.ts");
if (existsSync(updatePath)) {
  const update = readFileSync(updatePath, "utf8");
  const required = "inApp = require('expo-in-app-updates') as InAppUpdates;";
  if (update.includes(required)) writeFileSync(updatePath, update.replace(required, "inApp = null;"));
}

const at = plugins.indexOf("./plugins/withAdMediation");
if (at < 0) {
  console.log("No mediation in app.json: nothing more to take out.");
  process.exit(0);
}
plugins.splice(at, 1);

const props = plugins.find((p) => Array.isArray(p) && p[0] === "expo-build-properties");
const android = props?.[1]?.android;
if (!android) throw new Error("app.json's expo-build-properties has no Android settings: mediation was not added as expected.");
const MINTEGRAL = "https://dl-maven-android.mintegral.com/repository/mbridge_android_sdk_oversea";
if (Array.isArray(android.extraMavenRepos)) {
  android.extraMavenRepos = android.extraMavenRepos.filter((r) => (typeof r === "string" ? r : r?.url) !== MINTEGRAL);
  if (android.extraMavenRepos.length === 0) delete android.extraMavenRepos;
}
if (typeof android.extraProguardRules === "string") {
  android.extraProguardRules = android.extraProguardRules
    .split("\n")
    .filter((line) => !line.includes("com.mbridge.") && !line.includes("mbridge*"))
    .join("\n");
}
// app.json is kept with two-space indentation and a trailing newline; its parsed value is what the fingerprint reads.
writeFileSync(appJsonPath, JSON.stringify(app, null, 2) + "\n");
console.log("Taken out: the withAdMediation plugin, Mintegral's repository and keep rules, and the in-app update's require.");
