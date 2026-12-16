package expo.modules.notefusionlisten

import java.io.File
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.floor
import kotlin.math.pow
import kotlin.math.sin
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * KeyDetector.kt against the vectors keyDetect.ts wrote (mobile/src/lib/__fixtures__/keyDetect.json): each case's clips
 * are built from its recipe exactly as keyDetect.vectors.ts builds them (float32 sums, 250 ms pushes), and the status
 * after every step must match, key names included. Plain JVM, no Android: `./gradlew testDebugUnitTest` in a prebuilt
 * project, or kotlinc alone (KeyDetector.kt has no Android import).
 */
class KeyDetectorTest {
  @Test
  fun matchesTheSharedVectors() {
    @Suppress("UNCHECKED_CAST")
    val root = Json(fixture().readText()).parse() as Map<String, Any?>
    val sampleRate = (root["sampleRate"] as Double).toInt()
    val chunk = (root["chunk"] as Double).toInt()
    @Suppress("UNCHECKED_CAST")
    val cases = root["cases"] as List<Map<String, Any?>>
    assertTrue("no cases in the fixture", cases.isNotEmpty())
    for (case in cases) {
      val name = case["name"] as String
      @Suppress("UNCHECKED_CAST")
      val options = case["options"] as Map<String, Any?>
      val detector = KeyDetector(
        sampleRate,
        halfLifeSec = (options["halfLifeSec"] as Double?) ?: 8.0,
        winsNeeded = (options["winsNeeded"] as Double?)?.toInt() ?: 3,
        minMargin = (options["minMargin"] as Double?) ?: 0.03,
      )
      @Suppress("UNCHECKED_CAST")
      val steps = case["steps"] as List<Map<String, Any?>>
      @Suppress("UNCHECKED_CAST")
      val after = case["after"] as List<Map<String, Any?>>
      assertEquals(name, steps.size, after.size)
      steps.forEachIndexed { j, step ->
        var s = detector.status()
        for (clip in clipsOf(step, sampleRate, chunk)) {
          var i = 0
          while (i < clip.size) {
            s = detector.push(clip.copyOfRange(i, minOf(i + chunk, clip.size)))
            i += chunk
          }
        }
        val where = "$name, step ${j + 1}"
        val want = after[j]
        assertEquals("$where: hearing", want["hearing"] as Boolean, s.hearing)
        @Suppress("UNCHECKED_CAST")
        assertKey("$where: stable", want["stable"] as Map<String, Any?>?, s.stable)
        @Suppress("UNCHECKED_CAST")
        assertKey("$where: candidate", want["candidate"] as Map<String, Any?>?, s.candidate)
        @Suppress("UNCHECKED_CAST")
        val chord = want["chord"] as Map<String, Any?>?
        if (chord == null) assertNull("$where: chord", s.chord)
        else {
          assertEquals("$where: chord root", (chord["root"] as Double).toInt(), s.chord?.root)
          assertEquals("$where: chord quality", chord["quality"], s.chord?.let { if (it.minor) "min" else "maj" })
        }
      }
    }
  }

  @Test
  fun chordOfDeclinesFlatNoise() {
    val dMinor = DoubleArray(12) { 0.02 }.also { it[2] = 1.0; it[5] = 0.8; it[9] = 0.9 }
    assertEquals(ChordEstimate(2, minor = true), KeyDetector.chordOf(dMinor))
    assertNull(KeyDetector.chordOf(DoubleArray(12) { 1.0 }))
  }

  private fun assertKey(where: String, want: Map<String, Any?>?, got: KeyEstimate?) {
    if (want == null) {
      assertNull(where, got)
      return
    }
    requireNotNull(got) { "$where: expected ${want["key"]}, got none" }
    assertEquals("$where: tonic", (want["tonic"] as Double).toInt(), got.tonic)
    assertEquals("$where: mode", want["mode"], got.mode.wire)
    assertTrue("$where: confidence ${got.confidence} vs ${want["confidence"]}", abs((want["confidence"] as Double) - got.confidence) < 1e-9)
    assertEquals("$where: key name", want["key"], KeyNames.keyName(got))
    assertEquals("$where: doh", want["doh"], KeyNames.doh(got))
  }

  // ── keyDetect.vectors.ts, ported ────────────────────────────────────────────

  private fun jsRound(x: Double) = floor(x + 0.5).toInt()

  private fun synthChord(midis: List<Int>, seconds: Double, cents: Double, sampleRate: Int): FloatArray {
    val out = FloatArray(jsRound(seconds * sampleRate))
    for (m in midis) {
      val f0 = 440 * 2.0.pow((m - 69 + cents / 100) / 12)
      for (h in 1..5) {
        for (i in out.indices) {
          out[i] = (out[i] + (0.2 / h) * sin((2 * PI * f0 * h * i) / sampleRate) * exp(-i.toDouble() / sampleRate / 1.5)).toFloat()
        }
      }
    }
    return out
  }

  private fun addClicks(audio: FloatArray, chunk: Int) {
    var t = 0
    while (t < audio.size) {
      var k = 0
      while (k < 40 && t + k < audio.size) {
        audio[t + k] = (audio[t + k] + (if (k % 2 == 0) 0.35 else -0.35) * exp(-k / 12.0)).toFloat()
        k++
      }
      t += chunk
    }
  }

  @Suppress("UNCHECKED_CAST")
  private fun clipsOf(step: Map<String, Any?>, sampleRate: Int, chunk: Int): List<FloatArray> {
    val seconds = step["seconds"] as Double
    return when (step["kind"]) {
      "silence" -> listOf(FloatArray(jsRound(seconds * sampleRate)))
      "chord" -> listOf(synthChord((step["midis"] as List<Double>).map { it.toInt() }, seconds, step["cents"] as Double, sampleRate))
      "progression" -> {
        val clips = ArrayList<FloatArray>()
        repeat((step["repeats"] as Double).toInt()) {
          for (c in step["chords"] as List<List<Double>>) {
            val audio = synthChord(c.map { it.toInt() }, seconds, step["cents"] as Double, sampleRate)
            if (step["clicks"] as Boolean) addClicks(audio, chunk)
            clips.add(audio)
          }
        }
        clips
      }
      else -> error("unknown step ${step["kind"]}")
    }
  }

  /** The fixture, found from the working directory up (Gradle runs tests in the module's android/ folder). */
  private fun fixture(): File {
    System.getProperty("keyDetect.fixture")?.let { return File(it) }
    var dir: File? = File(System.getProperty("user.dir")).absoluteFile
    while (dir != null) {
      val f = File(dir, "src/lib/__fixtures__/keyDetect.json")
      if (f.isFile) return f
      dir = dir.parentFile
    }
    error("mobile/src/lib/__fixtures__/keyDetect.json not found above ${System.getProperty("user.dir")}")
  }

  /** Just enough JSON for the fixture (org.json is a stub in Android unit tests). Numbers are Doubles. */
  private class Json(private val s: String) {
    private var i = 0

    fun parse(): Any? = value().also { space() }

    private fun space() {
      while (i < s.length && s[i].isWhitespace()) i++
    }

    private fun value(): Any? {
      space()
      return when (val ch = s[i]) {
        '{' -> obj()
        '[' -> arr()
        '"' -> str()
        't' -> { i += 4; true }
        'f' -> { i += 5; false }
        'n' -> { i += 4; null }
        else -> if (ch == '-' || ch.isDigit()) num() else error("bad JSON at $i")
      }
    }

    private fun obj(): Map<String, Any?> {
      val out = LinkedHashMap<String, Any?>()
      i++
      space()
      if (s[i] == '}') { i++; return out }
      while (true) {
        space()
        val key = str()
        space()
        check(s[i] == ':'); i++
        out[key] = value()
        space()
        if (s[i] == ',') { i++; continue }
        check(s[i] == '}'); i++
        return out
      }
    }

    private fun arr(): List<Any?> {
      val out = ArrayList<Any?>()
      i++
      space()
      if (s[i] == ']') { i++; return out }
      while (true) {
        out.add(value())
        space()
        if (s[i] == ',') { i++; continue }
        check(s[i] == ']'); i++
        return out
      }
    }

    private fun str(): String {
      check(s[i] == '"'); i++
      val b = StringBuilder()
      while (s[i] != '"') {
        if (s[i] == '\\') {
          i++
          when (s[i]) {
            'n' -> b.append('\n')
            't' -> b.append('\t')
            'u' -> { b.append(s.substring(i + 1, i + 5).toInt(16).toChar()); i += 4 }
            else -> b.append(s[i])
          }
        } else b.append(s[i])
        i++
      }
      i++
      return b.toString()
    }

    private fun num(): Double {
      val start = i
      while (i < s.length && (s[i].isDigit() || s[i] in "+-.eE")) i++
      return s.substring(start, i).toDouble()
    }
  }
}
