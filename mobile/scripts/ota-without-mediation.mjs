#!/usr/bin/env node
/**
 * For an OTA to a store build made before AdMob mediation (build 74 and earlier): takes this checkout's mediation back
 * out, so the update's fingerprint runtime is that build's and it reaches its phones. Run by mobile-ota.yml when
 * `without_mediation` (or `without_ads`) is ticked, never committed.
 *
 * It undoes exactly what plugins/withAdMediation.js brought and nothing else: the plugin's entry in app.json, and the
 * Mintegral repository and keep rules it needed in expo-build-properties' Android settings.
 */
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const appJsonPath = join(root, "app.json");
const app = JSON.parse(readFileSync(appJsonPath, "utf8"));
const plugins = app.expo.plugins;

const at = plugins.indexOf("./plugins/withAdMediation");
if (at < 0) {
  console.log("No mediation in app.json: nothing to take out.");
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
console.log("Mediation taken out: the withAdMediation plugin, Mintegral's repository and keep rules.");
