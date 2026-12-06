// One free Learn my part session a week, on the weekly free sheet (FreeLearnMyPart in the API).
//
// The server counts the session (a graded sing-back this week, PracticeKind.Part) and says whether one is
// left (subscription.freeLearnMyPartAvailable); this decides what the sheet's own gates do with that answer.
// A session is the marking: singing a part back and having it marked. The practice player (my part loud,
// the others soft, looped, half speed) goes with it, on the same sheet. Anything else stays Pro, and no
// other sheet is opened: the taste only ever applies to a sheet whose job said proFeatures false, the weekly
// free sheet. Plain script, no build step. Exposes window.NfLearnMyPart.
(function () {
  "use strict";

  /** True when a free account still has its Learn my part session this week. */
  function freeLeft(sub, isPro) { return !isPro && !!(sub && sub.freeLearnMyPartAvailable); }
  /** True when the free session may be spent on this sheet: a signed-in free account, on its weekly free sheet. */
  function taste(guest, isPro, proFeatures, sub) {
    return !guest && !isPro && proFeatures === false && freeLeft(sub, isPro);
  }
  /** True when Learn my part is locked on this sheet: Pro's, or the week's free session is spent. */
  function locked(guest, isPro, proFeatures, sub) {
    return !guest && !isPro && proFeatures === false && !freeLeft(sub, isPro);
  }

  window.NfLearnMyPart = { freeLeft: freeLeft, taste: taste, locked: locked };
})();
