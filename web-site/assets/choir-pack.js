/* The choir pack: everything a choir needs for Sunday in one message to the choir's WhatsApp group.
 *   - a practice track for every voice in the set (each voice loud, the rest soft), plus the all-parts mix
 *     (the rehearsal track, every part even), after a bar of count-in;
 *   - the parts PDF: all four voices in Tonic Solfa, stacked bar by bar.
 * The director shares it from the rehearsal kit (assets/rehearsal-kit.js) with the phone's share sheet, so it lands
 * in the choir group as one message; where the browser cannot share files it saves each one instead (assets/part-audio.js).
 * Exposes window.NfChoirPack.
 */
(function () {
  "use strict";

  /** The pack's files, in the order they are shared: the tracks, then the parts PDF. */
  function pack(trackFiles, pdfFile) {
    var files = (trackFiles || []).slice();
    if (pdfFile) files.push(pdfFile);
    return files;
  }

  function packTitle(title) { return title + " · choir pack"; }

  function packText(title, doh, trackCount) {
    return title + " · " + doh + " — choir pack from NoteFusion: " + trackCount + " rehearsal tracks and the parts PDF";
  }

  window.NfChoirPack = { pack: pack, packTitle: packTitle, packText: packText };
})();
