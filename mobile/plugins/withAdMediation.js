// AdMob mediation: the adapters that let other ad networks bid for NoteFusion's ad units through AdMob (Meta Audience
// Network, AppLovin, Unity Ads, Mintegral). Each is pinned to the newest version Google built against the Google Mobile
// Ads SDK that react-native-google-mobile-ads 17.0.0 ships (25.4.0, its package.json `sdkVersions.android`): a newer one
// asks for a newer play-services-ads, which Gradle would quietly take in under the library. Raise them together with the
// library. Mintegral's SDK comes from its own repository (app.json, expo-build-properties `extraMavenRepos`), and its
// keep rules are there too. Nothing here shows an ad: AdMob calls a network only once it is in a mediation group in the
// AdMob console. Native code, so a store build.
const { withAppBuildGradle } = require('@expo/config-plugins');

const MARK = '// NoteFusion: AdMob mediation adapters (plugins/withAdMediation.js)';

/** Each adapter at the newest version built against play-services-ads 25.4.0. */
const ADAPTERS = [
  'com.google.ads.mediation:facebook:6.22.0.1', // Meta Audience Network 6.22.0
  'com.google.ads.mediation:applovin:13.6.4.2', // AppLovin 13.6.4
  'com.google.ads.mediation:unity:4.20.1.0', // Unity Ads 4.20.1 (its SDK below: the adapter does not bring it)
  'com.unity3d.ads:unity-ads:4.20.1',
  'com.google.ads.mediation:mintegral:17.1.81.1', // Mintegral 17.1.81
];

/** @param {import('@expo/config-plugins').ExpoConfig} config */
module.exports = function withAdMediation(config) {
  return withAppBuildGradle(config, (mod) => {
    if (mod.modResults.language !== 'groovy') {
      throw new Error('withAdMediation: app/build.gradle is not Groovy; add the mediation adapters by hand.');
    }
    const gradle = mod.modResults.contents;
    if (gradle.includes(MARK)) return mod;
    // The app's own dependencies block (the first at the start of a line, never one nested in buildscript).
    const at = gradle.search(/^dependencies\s*\{/m);
    if (at < 0) throw new Error('withAdMediation: no dependencies block in app/build.gradle.');
    const open = gradle.indexOf('{', at) + 1;
    // runtimeOnly: AdMob finds the adapters by reflection, and the app's own code never names them. As `implementation`
    // they put play-services-ads on :app's Kotlin compile path, whose classes carry Kotlin 2.3 metadata the app's 2.1
    // compiler refuses ("Module was compiled with an incompatible version of Kotlin"); in the library's module only, it
    // never reached :app's compiler.
    const lines = ['', `    ${MARK}`, ...ADAPTERS.map((a) => `    runtimeOnly("${a}")`)].join('\n');
    mod.modResults.contents = gradle.slice(0, open) + lines + gradle.slice(open);
    return mod;
  });
};

module.exports.ADAPTERS = ADAPTERS;
