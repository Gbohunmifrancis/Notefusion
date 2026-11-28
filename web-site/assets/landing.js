/* The home page's key example (#solfa): pick a key and doh, and the notes under the solfa, move with it while
 * the solfa stays as it is. The header menu is a <details> (site-theme.js closes it after use, with the theme toggle). */

/* The Christmas hero: assets/season.js says when Christmas is on (the admin console's christmas flag), and only then is
 * assets/season-hero.js fetched, so the rest of the year the home page loads nothing more. This runs before season.js
 * (both deferred, in page order), so the word is never missed. */
function loadSeasonHero() {
  if (document.getElementById("season-hero-js")) return;
  var s = document.createElement("script");
  s.id = "season-hero-js"; s.src = "/assets/season-hero.js?v=3"; s.async = true;
  document.head.appendChild(s);
}
document.addEventListener("nf-season", function (e) {
  if (e.detail && e.detail.season === "christmas") loadSeasonHero();
});
// Christmas remembered from the last visit (theme-boot.js holds the hero): fetch it now, beside season.js's question,
// rather than after the answer; it dresses the hero only once season.js says Christmas is on.
if (document.documentElement.getAttribute("data-season-wait") === "christmas") loadSeasonHero();

(function () {
  "use strict";
  var NOTES = {
    "D": ["D", "D", "E", "F♯", "G", "F♯", "E"],
    "G": ["G", "G", "A", "B", "C", "B", "A"],
    "C": ["C", "C", "D", "E", "F", "E", "D"],
    "F": ["F", "F", "G", "A", "B♭", "A", "G"],
    "B♭": ["B♭", "B♭", "C", "D", "E♭", "D", "C"]
  };
  var buttons = document.querySelectorAll(".rekey .segmented button");
  var doh = document.getElementById("rekey-doh");
  var row = document.getElementById("rekey-notes");
  if (!buttons.length || !doh || !row) return;
  var cells = row.querySelectorAll("td");
  buttons.forEach(function (btn) {
    btn.addEventListener("click", function () {
      var key = btn.getAttribute("data-key");
      var notes = NOTES[key];
      if (!notes) return;
      buttons.forEach(function (b) { b.setAttribute("aria-pressed", b === btn ? "true" : "false"); });
      doh.textContent = "Doh is " + key;
      notes.forEach(function (n, i) { if (cells[i]) cells[i].textContent = n; });
    });
  });
})();
