package com.gadgetcue.macdockcompanion

import android.app.Notification
import android.bluetooth.BluetoothManager
import android.bluetooth.BluetoothSocket
import android.os.Build
import android.provider.Settings
import android.service.notification.NotificationListenerService
import android.service.notification.StatusBarNotification
import org.json.JSONObject
import java.util.UUID
import java.util.concurrent.LinkedBlockingDeque
import java.util.concurrent.TimeUnit

/** Forwards notifications to MacDock over Bluetooth RFCOMM, one JSON object per line. */
class NotifService : NotificationListenerService() {
    private val queue = LinkedBlockingDeque<JSONObject>(100)
    @Volatile private var worker: Thread? = null
    @Volatile private var socket: BluetoothSocket? = null

    override fun onListenerConnected() { instance = this; restart() }
    override fun onListenerDisconnected() { stop(); instance = null }
    override fun onDestroy() { stop(); instance = null; super.onDestroy() }

    override fun onNotificationPosted(sbn: StatusBarNotification) {
        if (worker != null) json(sbn, false)?.let { push(it) }
    }

    override fun onNotificationRemoved(sbn: StatusBarNotification) {
        if (worker != null) push(JSONObject().put("t", "gone").put("key", sbn.key))
    }

    private fun push(o: JSONObject) {
        while (!queue.offer(o)) queue.poll()
    }

    private fun json(sbn: StatusBarNotification, silent: Boolean): JSONObject? {
        val n = sbn.notification
        if (sbn.packageName == packageName || n.flags and Notification.FLAG_GROUP_SUMMARY != 0) return null
        // Ongoing ones (music, downloads) are skipped, except calls.
        if (sbn.isOngoing && n.category != Notification.CATEGORY_CALL) return null
        val title = n.extras.getCharSequence(Notification.EXTRA_TITLE)?.toString().orEmpty()
        val text = (n.extras.getCharSequence(Notification.EXTRA_BIG_TEXT)
            ?: n.extras.getCharSequence(Notification.EXTRA_TEXT))?.toString().orEmpty()
        if (title.isEmpty() && text.isEmpty()) return null
        val app = try {
            packageManager.getApplicationLabel(packageManager.getApplicationInfo(sbn.packageName, 0)).toString()
        } catch (e: Exception) { sbn.packageName.substringAfterLast('.') }
        return JSONObject().put("t", "n").put("key", sbn.key).put("app", app)
            .put("title", title.take(200)).put("text", text.take(2000)).put("time", sbn.postTime).put("silent", silent)
    }

    @Synchronized private fun stop() {
        worker?.interrupt()
        worker = null
        try { socket?.close() } catch (e: Exception) { }
        status = "Off"
    }

    @Synchronized private fun restart() {
        stop()
        val prefs = MainActivity.prefs(this)
        val pc = prefs.getString("pc", null)
        if (!prefs.getBoolean("on", false) || pc == null) return
        worker = Thread { run(pc) }.also { it.start() }
    }

    private fun run(address: String) {
        val me = Thread.currentThread()
        var wait = 5L
        while (worker === me) {
            var s: BluetoothSocket? = null
            try {
                status = "Connecting..."
                val adapter = getSystemService(BluetoothManager::class.java).adapter
                s = adapter.getRemoteDevice(address).createRfcommSocketToServiceRecord(SERVICE)
                socket = s
                s.connect()
                val out = s.outputStream
                fun send(o: JSONObject) { out.write((o.toString() + "\n").toByteArray()); out.flush() }
                val name = Settings.Global.getString(contentResolver, Settings.Global.DEVICE_NAME) ?: Build.MODEL
                queue.clear()
                send(JSONObject().put("t", "hello").put("name", name))
                activeNotifications?.forEach { sbn -> json(sbn, true)?.let { send(it) } }
                status = "Connected"
                wait = 5L
                // A ping every 30 s notices a dropped link.
                while (worker === me) send(queue.poll(30, TimeUnit.SECONDS) ?: JSONObject().put("t", "ping"))
            } catch (e: InterruptedException) {
                return
            } catch (e: SecurityException) {
                status = "Allow Nearby devices"
            } catch (e: Exception) {
                status = "Not reachable"
            } finally {
                try { s?.close() } catch (e: Exception) { }
            }
            // Back off up to a minute while the PC is away.
            try { Thread.sleep(wait * 1000) } catch (e: InterruptedException) { return }
            wait = minOf(wait * 2, 60L)
        }
    }

    companion object {
        /** Must match PhoneLinkBt.ServiceId on the PC. */
        val SERVICE: UUID = UUID.fromString("6d616364-6f63-4b01-9a3e-70686f6e6531")
        @Volatile var status = "Waiting"
        @Volatile private var instance: NotifService? = null
        fun apply() { instance?.restart() }
    }
}
