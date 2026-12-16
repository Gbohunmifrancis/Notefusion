// Intercom's Messenger without Intercom's push. The app's notifications are expo-notifications over FCM, and Intercom's
// Expo plugin (@intercom/intercom-react-native 11.2.0) always adds push with no switch to turn it off: it writes an
// IntercomFirebaseMessagingService.kt, registers it for MESSAGING_EVENT at priority 10 (above expo-notifications' -1, so
// every push would go through it first) and adds firebase-messaging to the app module. The Intercom SDK's own
// intercom-sdk-fcm library also declares io.intercom.android.sdk.fcm.IntercomFcmMessengerService (priority -400).
// This plugin takes all of that back out, so expo-notifications stays the app's only FCM service and Intercom is never
// handed a push token.
//
// It must be listed in app.json BEFORE "@intercom/intercom-react-native": a plugin listed earlier has its mods run later,
// after Intercom's have written what this removes.
const fs = require('fs');
const path = require('path');
const { AndroidConfig, withAndroidManifest, withDangerousMod } = require('@expo/config-plugins');

const PLUGIN_SERVICE = '.IntercomFirebaseMessagingService';
const SDK_SERVICE = 'io.intercom.android.sdk.fcm.IntercomFcmMessengerService';
const GRADLE_LINE = /\n\s*implementation\("com\.google\.firebase:firebase-messaging:[\d.]+"\)/;

/** @param {import('@expo/config-plugins').ExpoConfig} config */
function withoutPluginService(config) {
  return withDangerousMod(config, [
    'android',
    (mod) => {
      const root = mod.modRequest.projectRoot;
      const pkg = mod.android?.package;
      if (pkg) {
        const file = path.join(root, 'android', 'app', 'src', 'main', 'java', ...pkg.split('.'), 'IntercomFirebaseMessagingService.kt');
        if (fs.existsSync(file)) fs.rmSync(file);
      }
      // Intercom's plugin puts this as the first line of the app's dependencies; expo-notifications brings its own.
      const gradle = path.join(root, 'android', 'app', 'build.gradle');
      if (fs.existsSync(gradle)) {
        const text = fs.readFileSync(gradle, 'utf-8');
        const next = text.replace(GRADLE_LINE, '');
        if (next !== text) fs.writeFileSync(gradle, next, 'utf-8');
      }
      return mod;
    },
  ]);
}

/** @param {import('@expo/config-plugins').ExpoConfig} config */
function withoutServices(config) {
  return withAndroidManifest(config, (mod) => {
    const manifest = mod.modResults.manifest;
    manifest.$ = { ...manifest.$, 'xmlns:tools': 'http://schemas.android.com/tools' };
    const app = AndroidConfig.Manifest.getMainApplicationOrThrow(mod.modResults);
    const services = (app.service ?? []).filter(
      (s) => s.$?.['android:name'] !== PLUGIN_SERVICE && s.$?.['android:name'] !== SDK_SERVICE,
    );
    // The SDK's own service is merged in from its library at build time: removed there by the manifest merger.
    services.push({ $: { 'android:name': SDK_SERVICE, 'tools:node': 'remove' } });
    app.service = services;
    return mod;
  });
}

/** @param {import('@expo/config-plugins').ExpoConfig} config */
module.exports = function withoutIntercomPush(config) {
  return withoutServices(withoutPluginService(config));
};
