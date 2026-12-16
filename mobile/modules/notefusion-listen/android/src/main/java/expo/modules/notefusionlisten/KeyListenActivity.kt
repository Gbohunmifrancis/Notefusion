package expo.modules.notefusionlisten

import android.Manifest
import android.app.Activity
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.widget.Toast
import androidx.core.content.ContextCompat

/**
 * Find the key with the app closed: what the widget's main area, the Find the key tile and the Listen notice's Find the
 * key open. Like `ListenTakeActivity`, a translucent activity in front for the moment `KeyListenerService` starts (a
 * microphone service may start only from the front on Android 14+), then gone; its own task, out of Recents, no
 * animation, so the app behind it (Spotify, YouTube) stays where it was.
 *
 * Already listening: it stops. No microphone permission yet: it opens the app's Listen screen instead, whose Start asks
 * for it. A take holding the microphone: it says so and does nothing.
 */
class KeyListenActivity : Activity() {
  private val main = Handler(Looper.getMainLooper())
  private var finished = false

  override fun onCreate(savedInstanceState: Bundle?) {
    super.onCreate(savedInstanceState)
    @Suppress("DEPRECATION")
    overridePendingTransition(0, 0)
    val from = intent.getStringExtra(EXTRA_FROM) ?: "widget"
    when {
      KeyListenerService.isRunning() -> {
        KeyListenerService.stop()
        done()
      }
      ListenOverlayService.isListening() -> {
        Toast.makeText(this, R.string.nf_key_take_busy, Toast.LENGTH_SHORT).show()
        done()
      }
      ContextCompat.checkSelfPermission(this, Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED -> openApp(from)
      else -> start(from)
    }
  }

  private fun start(from: String) {
    KeyListenerService.shortcutStartWatcher = { started -> main.post { if (started) done() else openApp(from) } }
    main.postDelayed({ done() }, START_WAIT_MS)
    runCatching { KeyListenerService.startFromShortcut(this) }.onFailure { openApp(from) }
  }

  /** The Listen screen, where Start asks for what is missing, or explains why Android said no. */
  private fun openApp(from: String) {
    if (finished) return
    runCatching { startActivity(ListenLink.intent(this, from)) }
    done()
  }

  private fun done() {
    if (finished) return
    finished = true
    KeyListenerService.shortcutStartWatcher = null
    main.removeCallbacksAndMessages(null)
    finish()
    @Suppress("DEPRECATION")
    overridePendingTransition(0, 0)
  }

  override fun onDestroy() {
    main.removeCallbacksAndMessages(null)
    if (!finished) KeyListenerService.shortcutStartWatcher = null
    super.onDestroy()
  }

  companion object {
    private const val EXTRA_FROM = "expo.modules.notefusionlisten.KEY_FROM"
    /** The service says it is capturing within a few hundred ms; this is the ceiling before the activity leaves anyway. */
    private const val START_WAIT_MS = 4_000L

    fun intent(context: Context, from: String): Intent =
      Intent(context, KeyListenActivity::class.java)
        .putExtra(EXTRA_FROM, from)
        .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_NO_ANIMATION)

    /** One per way in (its own request code), so their extras never overwrite each other's. */
    fun pendingIntent(context: Context, from: String, requestCode: Int): PendingIntent =
      PendingIntent.getActivity(context, requestCode, intent(context, from), PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE)
  }
}
