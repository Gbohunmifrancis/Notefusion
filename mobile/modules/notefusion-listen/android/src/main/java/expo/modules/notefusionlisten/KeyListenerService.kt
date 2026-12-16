package expo.modules.notefusionlisten

import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.media.AudioFormat
import android.media.AudioManager
import android.media.AudioRecord
import android.media.MediaRecorder
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import android.os.SystemClock
import androidx.core.app.NotificationCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat

/**
 * The microphone foreground service behind "Find the key".
 *
 * It owns one `AudioRecord` (16 kHz mono float) on a capture thread. Every ~250 ms chunk goes through its own
 * `KeyDetector` (a port of keyDetect.ts) and on to the module, which forwards it to JS while the app is alive. It never
 * asks for audio focus, so Spotify or YouTube keep playing out loud, which is the whole point.
 *
 * Two kinds of session, one service:
 * - **The app's** (the Listen screen's Start, `start`): JS reads the buffers and writes the notification, tile and
 *   widget as before; it ends with the screen, the app swiped away or the JS module going.
 * - **A shortcut's** (the widget, the Find the key tile, the Listen notice's Find the key, through
 *   `KeyListenActivity`, `startFromShortcut`): no JS needed. The service's own detector writes the notification
 *   ("Doh is G · G major"), the tile and the widget, at most once a second and only on a change, ignores what JS says
 *   meanwhile, and stops by itself after `SHORTCUT_LIMIT_MS` or `SHORTCUT_QUIET_MS` with nothing heard, leaving the
 *   last key on the widget and tile and, when it found one, a quiet note in the shade.
 *
 * Android 14+ only lets a microphone service start while the app has a visible activity, and refuses
 * with ForegroundServiceStartNotAllowedException / SecurityException otherwise — that is caught here
 * and reported as a plain error code rather than a crash.
 */
class KeyListenerService : Service() {
  interface Listener {
    fun onBuffer(samples: FloatArray, sampleRate: Int)
    /** `running` flips with capture; `reason` says why ("started", "stopped", "silenced", "unsilenced", "error"). */
    fun onStatus(running: Boolean, reason: String, code: String? = null, message: String? = null)
  }

  private var record: AudioRecord? = null
  private var thread: Thread? = null
  private val main = Handler(Looper.getMainLooper())
  @Volatile private var capturing = false
  private var recordingCallback: AudioManager.AudioRecordingCallback? = null

  /** A shortcut's session: the service, not JS, writes the notification, tile and widget, and ends it by itself. */
  @Volatile private var fromShortcut = false
  /** Touched by the capture thread only (reset before it starts). */
  private val detector = KeyDetector(SAMPLE_RATE)
  private var startedAt = 0L
  private var heardAt = 0L
  /** The words last shown (key name, or null while none; and whether anything is heard), and when. */
  @Volatile private var shownKey: KeyEstimate? = null
  @Volatile private var shownHearing = true
  @Volatile private var publishedName: String? = null
  @Volatile private var publishedHearing = true
  @Volatile private var publishedAt = 0L
  @Volatile private var publishQueued = false
  @Volatile private var ending = false

  override fun onBind(intent: Intent?): IBinder? = null

  override fun onCreate() {
    super.onCreate()
    instance = this
  }

  override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
    if (intent?.action == ACTION_STOP) {
      shutdown("notification")
      return START_NOT_STICKY
    }

    // A shortcut asks for its own session; one already running (the app's or a shortcut's) stays what it is.
    if (!capturing) {
      fromShortcut = intent?.getBooleanExtra(EXTRA_SHORTCUT, false) == true
      title = getString(R.string.nf_listen_title)
      body = getString(R.string.nf_listen_body)
    }

    ensureChannel()
    // Promoted before anything else: the system gives a started service a few seconds to call this.
    try {
      ServiceCompat.startForeground(
        this,
        NOTIFICATION_ID,
        buildNotification(title, body),
        // The microphone type constant arrived in API 30; before that the manifest type alone applies.
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) ServiceInfo.FOREGROUND_SERVICE_TYPE_MICROPHONE else 0
      )
    } catch (e: Exception) {
      // Android 14+: SecurityException when the app is not on screen or the microphone permission is
      // missing; ForegroundServiceStartNotAllowedException (an IllegalStateException, API 31+) when
      // the system refuses the start outright. Both are the same "not now" to JS. Reported, never thrown.
      val notAllowed = e is SecurityException ||
        (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && e is android.app.ForegroundServiceStartNotAllowedException)
      val code = if (notAllowed) "E_NOT_ALLOWED" else "E_START_FAILED"
      listener?.onStatus(false, "error", code, e.message)
      settleShortcut(false)
      stopSelf()
      return START_NOT_STICKY
    }

    if (!capturing) startCapture() else settleShortcut(true)
    return START_NOT_STICKY
  }

  private fun startCapture() {
    val minBytes = AudioRecord.getMinBufferSize(SAMPLE_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_FLOAT)
    val chunk = SAMPLE_RATE / 4 // 250 ms
    val recorder = try {
      AudioRecord(
        // As TakeRecorder: the source whose noise suppression and automatic gain Android requires off.
        MediaRecorder.AudioSource.VOICE_RECOGNITION,
        SAMPLE_RATE,
        AudioFormat.CHANNEL_IN_MONO,
        AudioFormat.ENCODING_PCM_FLOAT,
        maxOf(minBytes, chunk * 4 * 4)
      )
    } catch (e: Exception) {
      fail("E_MIC_UNAVAILABLE", e.message)
      return
    }
    if (recorder.state != AudioRecord.STATE_INITIALIZED) {
      recorder.release()
      fail("E_MIC_UNAVAILABLE", "AudioRecord did not initialise")
      return
    }

    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
      // Another app (a call, a voice assistant) taking the mic shows up here as our client being silenced.
      val callback = object : AudioManager.AudioRecordingCallback() {
        override fun onRecordingConfigChanged(configs: MutableList<android.media.AudioRecordingConfiguration>?) {
          val mine = configs?.firstOrNull { it.clientAudioSessionId == recorder.audioSessionId } ?: return
          listener?.onStatus(true, if (mine.isClientSilenced) "silenced" else "unsilenced")
        }
      }
      recorder.registerAudioRecordingCallback(ContextCompat.getMainExecutor(this), callback)
      recordingCallback = callback
    }

    try {
      recorder.startRecording()
    } catch (e: Exception) {
      discard(recorder)
      fail("E_MIC_UNAVAILABLE", e.message)
      return
    }
    if (recorder.recordingState != AudioRecord.RECORDSTATE_RECORDING) {
      discard(recorder)
      fail("E_MIC_UNAVAILABLE", "The microphone did not start")
      return
    }

    record = recorder
    capturing = true
    detector.reset()
    startedAt = SystemClock.elapsedRealtime()
    heardAt = startedAt
    shownKey = null
    shownHearing = true
    publishedName = null
    publishedHearing = true
    publishedAt = 0L
    ending = false
    runCatching { getSystemService(NotificationManager::class.java)?.cancel(ENDED_ID) }
    ShortcutState.setListening(this, true)
    listener?.onStatus(true, "started")
    settleShortcut(true)

    thread = Thread({
      val buf = FloatArray(chunk)
      var broken = false
      while (capturing) {
        val n = recorder.read(buf, 0, chunk, AudioRecord.READ_BLOCKING)
        if (n > 0) {
          val samples = if (n == chunk) buf.copyOf() else buf.copyOf(n)
          heard(detector.push(samples))
          listener?.onBuffer(samples, SAMPLE_RATE)
        } else if (n < 0) {
          // ERROR_* — the mic went away under us. A stop() from shutdown() also ends the read, but
          // then `capturing` is already false and nothing is reported twice.
          broken = capturing
          break
        }
      }
      if (broken) {
        // Off this thread: shutdown() waits for it to finish.
        main.post { if (capturing) shutdown("error", "E_MIC_UNAVAILABLE", "The microphone stopped") }
      }
    }, "nf-key-listener").apply { start() }
  }

  /** Releases a recorder that never got going, with the callback it may already carry. */
  private fun discard(recorder: AudioRecord) {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) recordingCallback?.let { runCatching { recorder.unregisterAudioRecordingCallback(it) } }
    recordingCallback = null
    recorder.release()
  }

  private fun fail(code: String, message: String?) {
    listener?.onStatus(false, "error", code, message)
    settleShortcut(false)
    stopSelf()
  }

  // ── The key, with no JS (a shortcut's session) ────────────────────────────

  /** On the capture thread, after every chunk. Cheap: compares, and posts to the main thread only on a change. */
  private fun heard(status: KeyStatus) {
    val now = SystemClock.elapsedRealtime()
    if (status.hearing) heardAt = now
    if (!fromShortcut) return
    val stable = status.stable
    if (stable != null) shownKey = stable
    if (shownHearing != status.hearing) shownHearing = status.hearing
    if (ending) return
    when {
      now - startedAt >= SHORTCUT_LIMIT_MS -> endShortcut(R.string.nf_key_ended_limit)
      now - heardAt >= SHORTCUT_QUIET_MS -> endShortcut(R.string.nf_key_ended_quiet)
      else -> schedulePublish(now)
    }
  }

  private fun endShortcut(why: Int) {
    ending = true
    main.post {
      if (!capturing || !fromShortcut) return@post
      val key = shownKey
      shutdown("stopped")
      ended(key, why)
    }
  }

  /** At most once a second, and only when the words would change. */
  private fun schedulePublish(now: Long) {
    val name = shownKey?.let { KeyNames.keyName(it) }
    if (name == publishedName && shownHearing == publishedHearing) return
    if (publishQueued) return
    publishQueued = true
    main.postDelayed({
      publishQueued = false
      publish()
    }, (PUBLISH_EVERY_MS - (now - publishedAt)).coerceAtLeast(0L))
  }

  /** On the main thread: the notification, the tile and the widget say what the detector hears now. */
  private fun publish() {
    if (!capturing || !fromShortcut) return
    val key = shownKey
    val name = key?.let { KeyNames.keyName(it) }
    val hearing = shownHearing
    publishedAt = SystemClock.elapsedRealtime()
    val keyChanged = name != publishedName
    publishedName = name
    publishedHearing = hearing
    title = if (key != null) getString(R.string.nf_key_title, KeyNames.doh(key), name) else getString(R.string.nf_listen_title)
    body = getString(if (hearing) (if (key != null) R.string.nf_key_still else R.string.nf_listen_body) else R.string.nf_key_cant_hear)
    runCatching { getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(title, body)) }
    if (keyChanged && key != null && name != null) {
      ShortcutState.setLastKey(this, name, KeyNames.doh(key))
      ListenWidgetProvider.refreshAll(this)
      ShortcutState.refreshTile(this)
    }
  }

  /** A shortcut's session that ended by itself: what it found, quietly, for someone in another app. */
  private fun ended(key: KeyEstimate?, why: Int) {
    val manager = getSystemService(NotificationManager::class.java) ?: return
    val n = NotificationCompat.Builder(this, CHANNEL_ID)
      .setSmallIcon(R.drawable.nf_tile_icon)
      .setContentTitle(
        if (key != null) getString(R.string.nf_key_title, KeyNames.doh(key), KeyNames.keyName(key))
        else getString(R.string.nf_key_none_title)
      )
      .setContentText(getString(if (key != null) why else R.string.nf_key_none_body))
      .setAutoCancel(true)
      .setSilent(true)
      .setTimeoutAfter(ENDED_TIMEOUT_MS)
      .setContentIntent(ListenLink.pendingIntent(this, "notification", 3))
      .build()
    runCatching { manager.notify(ENDED_ID, n) }
  }

  /**
   * Stops capture, drops the notification and ends the service. Reached from the module (JS stop,
   * JS gone), the notification's Stop action, onTaskRemoved and the capture thread's own failure, so
   * it is synchronised and waits for the capture thread to leave its last read before the recorder
   * is released — reading a released AudioRecord is a native use-after-free.
   */
  @Synchronized
  fun shutdown(reason: String, code: String? = null, message: String? = null) {
    val wasCapturing = capturing
    capturing = false
    record?.let { r ->
      if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) recordingCallback?.let { runCatching { r.unregisterAudioRecordingCallback(it) } }
      runCatching { r.stop() } // unblocks the read
      thread?.takeIf { it !== Thread.currentThread() }?.let { runCatching { it.join(1_000) } }
      r.release()
    }
    record = null
    recordingCallback = null
    thread = null
    ShortcutState.setListening(this, false)
    fromShortcut = false
    publishQueued = false
    if (wasCapturing) listener?.onStatus(false, reason, code, message)
    ServiceCompat.stopForeground(this, ServiceCompat.STOP_FOREGROUND_REMOVE)
    stopSelf()
  }

  /**
   * The user swiped the app away: an app's session has no JS left to read the buffers, so it stops rather than listen
   * for nothing. A shortcut's needs no JS and goes on.
   */
  override fun onTaskRemoved(rootIntent: Intent?) {
    if (!fromShortcut) shutdown("stopped")
    super.onTaskRemoved(rootIntent)
  }

  override fun onDestroy() {
    if (capturing) shutdown("stopped")
    if (instance === this) instance = null
    super.onDestroy()
  }

  // ── Notification ────────────────────────────────────────────────────────────

  private fun ensureChannel() {
    if (Build.VERSION.SDK_INT < Build.VERSION_CODES.O) return
    val manager = getSystemService(NotificationManager::class.java)
    if (manager.getNotificationChannel(CHANNEL_ID) != null) return
    manager.createNotificationChannel(
      NotificationChannel(CHANNEL_ID, getString(R.string.nf_listen_channel), NotificationManager.IMPORTANCE_LOW).apply {
        description = getString(R.string.nf_listen_channel_description)
        setShowBadge(false)
      }
    )
  }

  private fun buildNotification(title: String, body: String) =
    NotificationCompat.Builder(this, CHANNEL_ID)
      .setSmallIcon(R.drawable.nf_tile_icon)
      .setContentTitle(title)
      .setContentText(body)
      .setOngoing(true)
      .setOnlyAlertOnce(true)
      .setSilent(true)
      .setCategory(NotificationCompat.CATEGORY_SERVICE)
      .setVisibility(NotificationCompat.VISIBILITY_PUBLIC)
      .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
      .setContentIntent(ListenLink.pendingIntent(this, "notification", 3))
      .addAction(
        0,
        getString(R.string.nf_listen_stop),
        PendingIntent.getService(
          this,
          4,
          Intent(this, KeyListenerService::class.java).setAction(ACTION_STOP),
          PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
      )
      .build()

  /** Rewrites the ongoing notification in place (same id, alert once), e.g. "Doh is G · G major". JS's, so not in a shortcut's session. */
  fun updateNotification(newTitle: String, newBody: String) {
    if (fromShortcut) return
    title = newTitle
    body = newBody
    if (!capturing) return
    getSystemService(NotificationManager::class.java).notify(NOTIFICATION_ID, buildNotification(newTitle, newBody))
  }

  companion object {
    const val ACTION_STOP = "expo.modules.notefusionlisten.STOP"
    const val SAMPLE_RATE = 16000
    private const val EXTRA_SHORTCUT = "expo.modules.notefusionlisten.KEY_SHORTCUT"
    private const val CHANNEL_ID = "key_listener"
    private const val NOTIFICATION_ID = 7201
    /** The note a shortcut's session leaves when it ends by itself. */
    private const val ENDED_ID = 7205
    private const val ENDED_TIMEOUT_MS = 6L * 60 * 60 * 1000

    /** A shortcut's session: a quick look at what is playing, ended by itself after two minutes… */
    const val SHORTCUT_LIMIT_MS = 2L * 60 * 1000
    /** …or this long with nothing above the silence floor (from the start too: nothing playing). */
    const val SHORTCUT_QUIET_MS = 30L * 1000
    private const val PUBLISH_EVERY_MS = 1_000L

    /** Set by the module while JS is alive; the service talks to nobody else. */
    @Volatile var listener: Listener? = null
    @Volatile private var instance: KeyListenerService? = null

    private var title = "Listening for the key…"
    private var body = "Play the music out loud"

    /** Told once whether a shortcut's start reached capture (KeyListenActivity waits on it before it leaves). */
    @Volatile var shortcutStartWatcher: ((Boolean) -> Unit)? = null

    fun isRunning(): Boolean = instance?.capturing == true

    /** Running, and a shortcut's: what JS says about the key is not shown. */
    fun isShortcutSession(): Boolean = instance?.let { it.capturing && it.fromShortcut } == true

    /** The app's session: the Listen screen's Start. */
    fun start(context: Context) {
      ContextCompat.startForegroundService(context, Intent(context, KeyListenerService::class.java))
    }

    /** A shortcut's session; from an activity in front (KeyListenActivity), as Android 14+ asks of a microphone service. */
    fun startFromShortcut(context: Context) {
      ContextCompat.startForegroundService(
        context,
        Intent(context, KeyListenerService::class.java).putExtra(EXTRA_SHORTCUT, true)
      )
    }

    private fun settleShortcut(started: Boolean) {
      val watcher = shortcutStartWatcher ?: return
      shortcutStartWatcher = null
      watcher(started)
    }

    /** Direct call rather than a second startService: a background app may not start services. */
    fun stop(): Boolean {
      val s = instance ?: return false
      s.shutdown("stopped")
      return true
    }

    /**
     * The Listen screen took over a shortcut's session (opened from its notification): from now on it is the app's,
     * written by JS and ended with the screen, never by the shortcut's two minutes.
     */
    fun adopt() {
      instance?.fromShortcut = false
    }

    /** The JS module is going: its own session stops with it (nothing could read the buffers); a shortcut's goes on. */
    fun stopIfApps(): Boolean {
      val s = instance ?: return false
      if (s.fromShortcut) return false
      s.shutdown("stopped")
      return true
    }

    fun update(title: String, body: String) {
      instance?.updateNotification(title, body)
    }
  }
}
