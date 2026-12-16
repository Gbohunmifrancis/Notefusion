package expo.modules.notefusionlisten

import kotlin.math.PI
import kotlin.math.atan2
import kotlin.math.ceil
import kotlin.math.cos
import kotlin.math.floor
import kotlin.math.hypot
import kotlin.math.log2
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

/*
 * MIRRORS mobile/src/lib/keyDetect.ts LINE FOR LINE: the same frames, peaks, tuning tracker, salience, overtone
 * suppression, profiles, bass bonus, confidence, wins-in-a-row rule and chord rule. Change one, change the other, and
 * regenerate the shared vectors both tests read (mobile/src/lib/__fixtures__/keyDetect.json:
 * `KEY_FIXTURES_WRITE=1 node --test src/lib/keyDetect.test.ts`). The names (KeyNames) mirror solfa.ts's KEY_CHOICES and
 * DOH_NAMES as useKeyListener.ts uses them.
 *
 * Pure Kotlin, no Android import: it runs in KeyListenerService on the capture thread so a key is found with no JS
 * running (the widget, the Find the key tile, the Listen notification), and in a plain JVM unit test.
 */

enum class KeyMode(val wire: String) { MAJOR("major"), MINOR("minor") }

data class KeyEstimate(
  /** Pitch class of the tonic, 0 = C. */
  val tonic: Int,
  val mode: KeyMode,
  /** 0..1, from the template correlation and how far ahead of the runner-up it is. */
  val confidence: Double,
)

data class ChordEstimate(val root: Int, val minor: Boolean)

data class KeyStatus(
  /** False after a second of nothing above the silence floor. */
  val hearing: Boolean,
  /** The key shown: changes only after `winsNeeded` consecutive frames agree with margin. */
  val stable: KeyEstimate?,
  val candidate: KeyEstimate?,
  val chord: ChordEstimate?,
)

/** "G major", "Doh is G": the words useKeyListener.ts writes, from the same tables. */
object KeyNames {
  /** solfa.ts PITCH_NAMES (KEY_CHOICES is these + " major", then + " minor"). */
  private val PITCH_NAMES = arrayOf("C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B")
  /** solfa.ts DOH_NAMES: spelled as the key signature spells it. */
  private val DOH_NAMES = arrayOf("C", "Db", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B")

  fun keyName(key: KeyEstimate): String = "${PITCH_NAMES[key.tonic]} ${key.mode.wire}"

  /** solfa.ts dohPitchClass: la-based minor, so a minor key's doh is its relative major's tonic. */
  fun doh(key: KeyEstimate): String =
    DOH_NAMES[if (key.mode == KeyMode.MAJOR) key.tonic else (key.tonic + 3) % 12]
}

class KeyDetector(
  private val sampleRate: Int = 16000,
  halfLifeSec: Double = 8.0,
  winsNeeded: Int = 3,
  minMargin: Double = 0.03,
) {
  private val win = DoubleArray(FFT_SIZE) { i -> 0.5 - 0.5 * cos((2 * PI * i) / FFT_SIZE) }
  private val decay: Double
  private val chordDecay: Double
  private val tuningDecay: Double
  private val winsNeeded = winsNeeded
  private val minMargin = minMargin

  private var pending = FloatArray(0)
  private val chroma = DoubleArray(12)
  private val bassChroma = DoubleArray(12)
  private val chordChroma = DoubleArray(12)
  private val re = DoubleArray(FFT_SIZE)
  private val im = DoubleArray(FFT_SIZE)
  private val mag = DoubleArray(FFT_SIZE / 2)
  private val prevMag = DoubleArray(FFT_SIZE / 2)
  private val salience = DoubleArray(128)

  private var tuningCos = 1.0
  private var tuningSin = 0.0

  private var silentFrames = SILENT_FRAMES
  private var stable: KeyEstimate? = null
  private var candidate: KeyEstimate? = null
  private var candidateWins = 0
  private var chord: ChordEstimate? = null

  init {
    val hopSec = HOP.toDouble() / sampleRate
    decay = 0.5.pow(hopSec / halfLifeSec)
    chordDecay = 0.5.pow(hopSec / 0.5)
    tuningDecay = 0.5.pow(hopSec / 4.0)
  }

  fun reset() {
    pending = FloatArray(0)
    chroma.fill(0.0)
    bassChroma.fill(0.0)
    chordChroma.fill(0.0)
    prevMag.fill(0.0)
    tuningCos = 1.0
    tuningSin = 0.0
    silentFrames = SILENT_FRAMES
    stable = null
    candidate = null
    candidateWins = 0
    chord = null
  }

  /** Feeds a chunk of mono samples (any length) and returns the status afterwards. */
  fun push(samples: FloatArray): KeyStatus {
    val merged = FloatArray(pending.size + samples.size)
    pending.copyInto(merged, 0)
    samples.copyInto(merged, pending.size)
    var offset = 0
    while (merged.size - offset >= FFT_SIZE) {
      frame(merged, offset)
      offset += HOP
    }
    pending = merged.copyOfRange(offset, merged.size)
    return status()
  }

  fun status(): KeyStatus = KeyStatus(silentFrames < SILENT_FRAMES, stable, candidate, chord)

  private fun frame(x: FloatArray, offset: Int) {
    var energy = 0.0
    for (i in 0 until FFT_SIZE) {
      val v = x[offset + i].toDouble()
      energy += v * v
      re[i] = v * win[i]
      im[i] = 0.0
    }
    if (sqrt(energy / FFT_SIZE) < SILENCE_RMS) {
      silentFrames = min(SILENT_FRAMES, silentFrames + 1)
      if (silentFrames >= SILENT_FRAMES) chord = null
      return
    }
    silentFrames = 0

    fft(re, im)
    val half = FFT_SIZE / 2
    val binHz = sampleRate.toDouble() / FFT_SIZE
    var totalMag = 0.0
    var posFlux = 0.0
    for (k in 0 until half) {
      val m = sqrt(re[k] * re[k] + im[k] * im[k])
      mag[k] = m
      totalMag += m
      if (m > prevMag[k]) posFlux += m - prevMag[k]
      prevMag[k] = m
    }
    if (totalMag <= 1e-12) return

    val fluxRatio = posFlux / totalMag
    val frameWeight = if (fluxRatio > 0.65) 0.25 else 1.0

    val loPeakBin = max(2, floor(130 / binHz).toInt())
    val hiPeakBin = min(half - 2, ceil(2000 / binHz).toInt())
    var sumCos = 0.0
    var sumSin = 0.0
    var peakW = 0.0
    for (k in loPeakBin until hiPeakBin) {
      val m0 = mag[k - 1]
      val m1 = mag[k]
      val m2 = mag[k + 1]
      if (m1 > m0 && m1 >= m2 && m1 > 0.002 * totalMag) {
        val denom = m0 - 2 * m1 + m2
        val delta = if (denom != 0.0) 0.5 * (m0 - m2) / denom else 0.0
        val freq = (k + max(-0.5, min(0.5, delta))) * binHz
        val midi = 69 + 12 * log2(freq / 440)
        val dev = midi - jsRound(midi)
        val ang = 2 * PI * dev
        sumCos += m1 * cos(ang)
        sumSin += m1 * sin(ang)
        peakW += m1
      }
    }
    if (peakW > 0) {
      tuningCos = tuningCos * tuningDecay + sumCos / peakW
      tuningSin = tuningSin * tuningDecay + sumSin / peakW
    }
    val tuningNorm = hypot(tuningCos, tuningSin)
    val tuningSt = if (tuningNorm > 0.15) atan2(tuningSin, tuningCos) / (2 * PI) else 0.0

    fun at(f: Double): Double {
      val exact = f / binHz
      val k = jsRound(exact).toInt()
      if (k < 1 || k >= half - 1) return 0.0
      val frac = exact - k
      return if (frac >= 0) mag[k] * (1 - frac) + mag[k + 1] * frac else mag[k] * (1 + frac) + mag[k - 1] * -frac
    }

    val sal = salience
    sal.fill(0.0)
    for (m in LOW_MIDI..HIGH_MIDI) {
      val f0 = 440 * 2.0.pow((m + tuningSt - 69) / 12)
      var s = 0.0
      for (h in 1..4) s += at(f0 * h) * 0.8.pow(h - 1)
      sal[m] = s
    }
    for (m in HIGH_MIDI downTo LOW_MIDI) {
      var sub = 0.0
      if (m - 12 >= LOW_MIDI) sub += 0.35 * sal[m - 12]
      if (m - 19 >= LOW_MIDI) sub += 0.50 * sal[m - 19]
      if (m - 28 >= LOW_MIDI) sub += 0.25 * sal[m - 28]
      if (sub > 0) sal[m] = max(0.0, sal[m] - sub)
    }

    val c = DoubleArray(12)
    val b = DoubleArray(12)
    for (m in LOW_MIDI..HIGH_MIDI) {
      val w = sqrt(sal[m])
      c[m % 12] += w
      if (m <= BASS_HIGH_MIDI) b[m % 12] += w
    }
    var sum = 0.0
    var bSum = 0.0
    for (i in 0 until 12) {
      sum += c[i]
      bSum += b[i]
    }
    if (sum <= 0) return
    for (i in 0 until 12) {
      val v = (c[i] / sum) * frameWeight
      chroma[i] = chroma[i] * decay + v
      chordChroma[i] = chordChroma[i] * chordDecay + c[i] / sum
      if (bSum > 0) bassChroma[i] = bassChroma[i] * decay + (b[i] / bSum) * frameWeight
    }

    vote()
    chord = chordOf(chordChroma)
  }

  private fun vote() {
    val ranked = rankKeys(chroma, bassChroma)
    val best = ranked[0]
    val margin = best.score - ranked[1].score
    val estimate = KeyEstimate(best.tonic, best.mode, max(0.0, min(1.0, best.score * 0.6 + min(margin, 0.2) * 2)))

    val cand = candidate
    candidateWins = if (cand != null && cand.tonic == best.tonic && cand.mode == best.mode) candidateWins + 1 else 1
    candidate = estimate

    val st = stable
    val same = st != null && st.tonic == best.tonic && st.mode == best.mode
    if (same) {
      stable = estimate
    } else if (candidateWins >= winsNeeded && margin >= minMargin) {
      stable = estimate
    }
  }

  private class Scored(val tonic: Int, val mode: KeyMode, val score: Double)

  companion object {
    private val KK_MAJOR = doubleArrayOf(6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88)
    private val KK_MINOR = doubleArrayOf(6.33, 2.68, 3.52, 5.38, 2.6, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17)
    private val TEMP_MAJOR = doubleArrayOf(5.0, 2.0, 3.5, 2.0, 4.5, 4.0, 2.0, 4.5, 2.0, 3.5, 1.5, 4.0)
    private val TEMP_MINOR = doubleArrayOf(5.0, 2.0, 3.5, 4.5, 2.0, 4.0, 2.0, 4.5, 3.5, 2.0, 1.5, 4.0)
    private val SHAATH_MAJOR = doubleArrayOf(6.6, 2.0, 3.5, 2.3, 4.6, 4.0, 2.5, 5.2, 2.4, 3.7, 2.3, 3.4)
    private val SHAATH_MINOR = doubleArrayOf(6.5, 2.7, 3.5, 5.4, 2.6, 3.5, 2.5, 5.2, 4.0, 2.7, 4.3, 3.2)
    private val MAJOR_PROFILES = arrayOf(KK_MAJOR, TEMP_MAJOR, SHAATH_MAJOR)
    private val MINOR_PROFILES = arrayOf(KK_MINOR, TEMP_MINOR, SHAATH_MINOR)

    private const val FFT_SIZE = 4096
    private const val HOP = FFT_SIZE / 2
    private const val LOW_MIDI = 36
    private const val HIGH_MIDI = 84
    private const val BASS_HIGH_MIDI = 59
    private const val SILENCE_RMS = 0.004
    private const val SILENT_FRAMES = 8

    /** JavaScript's Math.round: halves go up (towards +∞), -2.5 → -2. */
    private fun jsRound(x: Double): Double = floor(x + 0.5)

    /** In-place radix-2 FFT. */
    private fun fft(re: DoubleArray, im: DoubleArray) {
      val n = re.size
      var j = 0
      for (i in 1 until n) {
        var bit = n shr 1
        while (j and bit != 0) {
          j = j xor bit
          bit = bit shr 1
        }
        j = j xor bit
        if (i < j) {
          val tr = re[i]; re[i] = re[j]; re[j] = tr
          val ti = im[i]; im[i] = im[j]; im[j] = ti
        }
      }
      var len = 2
      while (len <= n) {
        val ang = (-2 * PI) / len
        val wr = cos(ang)
        val wi = sin(ang)
        var i = 0
        while (i < n) {
          var cr = 1.0
          var ci = 0.0
          for (k in 0 until len / 2) {
            val a = i + k
            val b = a + len / 2
            val tr = re[b] * cr - im[b] * ci
            val ti = re[b] * ci + im[b] * cr
            re[b] = re[a] - tr
            im[b] = im[a] - ti
            re[a] += tr
            im[a] += ti
            val nr = cr * wr - ci * wi
            ci = cr * wi + ci * wr
            cr = nr
          }
          i += len
        }
        len = len shl 1
      }
    }

    /** Pearson correlation of two 12-vectors. */
    private fun corr(a: DoubleArray, b: DoubleArray): Double {
      var ma = 0.0
      var mb = 0.0
      for (i in 0 until 12) {
        ma += a[i]
        mb += b[i]
      }
      ma /= 12
      mb /= 12
      var num = 0.0
      var da = 0.0
      var db = 0.0
      for (i in 0 until 12) {
        num += (a[i] - ma) * (b[i] - mb)
        da += (a[i] - ma).pow(2)
        db += (b[i] - mb).pow(2)
      }
      return if (da > 0 && db > 0) num / sqrt(da * db) else 0.0
    }

    /** All 24 keys scored against chroma + bass register using the 3-profile ensemble, best first (a stable sort, as JS's). */
    private fun rankKeys(chroma: DoubleArray, bass: DoubleArray): List<Scored> {
      val out = ArrayList<Scored>(24)
      val rolled = DoubleArray(12)
      var bassSum = 0.0
      for (i in 0 until 12) bassSum += bass[i]
      for (t in 0 until 12) {
        for (i in 0 until 12) rolled[i] = chroma[(i + t) % 12]
        var maj = 0.0
        var mi = 0.0
        for (p in MAJOR_PROFILES.indices) {
          maj += corr(rolled, MAJOR_PROFILES[p])
          mi += corr(rolled, MINOR_PROFILES[p])
        }
        maj /= MAJOR_PROFILES.size
        mi /= MINOR_PROFILES.size
        val bassBonus = if (bassSum > 0) 0.08 * (bass[t] / bassSum) else 0.0
        out.add(Scored(t, KeyMode.MAJOR, maj + bassBonus))
        out.add(Scored(t, KeyMode.MINOR, mi + bassBonus))
      }
      return out.sortedByDescending { it.score }
    }

    /** The triad holding most of a short-memory chroma, or null when none holds well over half of it. */
    fun chordOf(chroma: DoubleArray): ChordEstimate? {
      var total = 0.0
      for (i in 0 until 12) total += chroma[i]
      if (total <= 0) return null
      var best: ChordEstimate? = null
      var bestMass = 0.0
      for (root in 0 until 12) {
        val fifth = chroma[(root + 7) % 12]
        val maj = chroma[root] + chroma[(root + 4) % 12] + fifth
        val mi = chroma[root] + chroma[(root + 3) % 12] + fifth
        if (maj > bestMass) {
          bestMass = maj
          best = ChordEstimate(root, minor = false)
        }
        if (mi > bestMass) {
          bestMass = mi
          best = ChordEstimate(root, minor = true)
        }
      }
      return if (best != null && bestMass / total >= 0.55) best else null
    }
  }
}
