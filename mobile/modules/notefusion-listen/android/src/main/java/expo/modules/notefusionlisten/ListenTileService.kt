package expo.modules.notefusionlisten

import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService

/**
 * The Find the key Quick Settings tile: a tap starts listening for the key with the app closed (`KeyListenActivity`, in
 * front for the moment the microphone service starts, as Android 14+ asks); tapped again it stops, and the shade stays
 * open. Active while listening, its line the key found so far ("Doh is G"), or the last one.
 */
class ListenTileService : TileService() {
  override fun onStartListening() {
    super.onStartListening()
    val tile = qsTile ?: return
    val listening = ShortcutState.isListening(this)
    tile.state = if (listening) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
      tile.subtitle = if (listening) {
        ShortcutState.liveKey(this)?.let { getString(R.string.nf_tile_live, it.second) } ?: getString(R.string.nf_tile_listening)
      } else {
        ShortcutState.lastKey(this)?.let { getString(R.string.nf_tile_subtitle, it.second) }
      }
    }
    tile.updateTile()
  }

  override fun onClick() {
    super.onClick()
    if (KeyListenerService.isRunning()) {
      KeyListenerService.stop()
      onStartListening()
      return
    }
    // Never start the microphone over the keyguard: unlock first.
    if (isLocked) unlockAndRun { open() } else open()
  }

  private fun open() {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
      // API 34+ throws UnsupportedOperationException for the Intent overload.
      startActivityAndCollapse(KeyListenActivity.pendingIntent(this, "tile", 1))
    } else {
      @Suppress("DEPRECATION")
      startActivityAndCollapse(KeyListenActivity.intent(this, "tile"))
    }
  }
}
