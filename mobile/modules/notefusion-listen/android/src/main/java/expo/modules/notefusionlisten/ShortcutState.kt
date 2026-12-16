package expo.modules.notefusionlisten

import android.content.ComponentName
import android.content.Context
import android.service.quicksettings.TileService

/** Survives the app being killed: the tile and widget read it with no JS running. */
internal object ShortcutState {
  private const val PREFS = "notefusion_listen"

  private fun prefs(context: Context) = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)

  fun setListening(context: Context, listening: Boolean) {
    val edit = prefs(context).edit().putBoolean("listening", listening)
    // A key found from here on is this session's: the widget and tile show it live.
    if (listening) edit.putLong("sessionAt", System.currentTimeMillis())
    edit.apply()
    refreshTile(context)
    runCatching { ListenWidgetProvider.refreshAll(context) }
  }

  /**
   * Listening, as this process knows it: the stored flag alone outlives a process Android killed mid-session, and a
   * widget or tile drawn from it would say "Listening" for good.
   */
  fun isListening(context: Context) = prefs(context).getBoolean("listening", false) && KeyListenerService.isRunning()

  /** The tile redraws itself in onStartListening; this asks the system to call it now. */
  fun refreshTile(context: Context) {
    runCatching {
      TileService.requestListeningState(context, ComponentName(context, ListenTileService::class.java))
    }
  }

  fun setLastKey(context: Context, key: String, doh: String) =
    prefs(context).edit().putString("key", key).putString("doh", doh).putLong("keyAt", System.currentTimeMillis()).apply()

  /** (key, doh), e.g. ("G major", "G"); null until a key has been found. */
  fun lastKey(context: Context): Pair<String, String>? {
    val p = prefs(context)
    val key = p.getString("key", null) ?: return null
    return key to (p.getString("doh", null) ?: "")
  }

  /** The key found in the session running now, or null while it has found none yet (or none runs). */
  fun liveKey(context: Context): Pair<String, String>? {
    if (!isListening(context)) return null
    val p = prefs(context)
    return if (p.getLong("keyAt", 0L) >= p.getLong("sessionAt", Long.MAX_VALUE)) lastKey(context) else null
  }
}
