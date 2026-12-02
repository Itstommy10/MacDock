package com.gadgetcue.macdockcompanion

import android.Manifest
import android.app.Activity
import android.app.AlertDialog
import android.bluetooth.BluetoothManager
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.res.ColorStateList
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.graphics.drawable.InsetDrawable
import android.graphics.drawable.RippleDrawable
import android.graphics.drawable.StateListDrawable
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.provider.Settings
import android.text.TextUtils
import android.view.Gravity
import android.view.View
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Switch
import android.widget.TextView

/** One screen laid out like an iOS Settings page: large title, rounded grouped rows. */
class MainActivity : Activity() {
    private lateinit var access: TextView
    private lateinit var pc: TextView
    private lateinit var status: TextView
    private val handler = Handler(Looper.getMainLooper())
    private val refresh = object : Runnable {
        override fun run() {
            val prefs = prefs(this@MainActivity)
            val granted = Settings.Secure.getString(contentResolver, "enabled_notification_listeners")?.contains(packageName) == true
            access.text = if (granted) "Allowed" else "Off"
            pc.text = prefs.getString("pcName", null) ?: "Choose"
            status.text = when {
                !prefs.getBoolean("on", false) -> "Off"
                !granted -> "No access"
                prefs.getString("pc", null) == null -> "Choose a PC"
                else -> NotifService.status
            }
            handler.postDelayed(this, 1000)
        }
    }

    private fun dp(v: Float) = (v * resources.displayMetrics.density).toInt()

    private fun label(text: String, size: Float, color: Int) = TextView(this).apply {
        this.text = text
        textSize = size
        setTextColor(getColor(color))
    }

    private fun group(page: LinearLayout, footer: String, vararg rows: View) {
        val card = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            background = GradientDrawable().apply { setColor(getColor(R.color.card)); cornerRadius = dp(12f).toFloat() }
            clipToOutline = true
        }
        rows.forEachIndexed { i, row ->
            if (i > 0) card.addView(View(this).apply { setBackgroundColor(getColor(R.color.line)) },
                LinearLayout.LayoutParams(-1, 1).apply { marginStart = dp(57f) })
            card.addView(row)
        }
        page.addView(card, LinearLayout.LayoutParams(-1, -2).apply { topMargin = dp(22f) })
        page.addView(label(footer, 13f, R.color.dim).apply { setPadding(dp(16f), dp(8f), dp(16f), 0) })
    }

    private fun row(icon: Int, tint: String, title: String, trailing: View?, tap: (() -> Unit)?): LinearLayout {
        val row = LinearLayout(this).apply {
            gravity = Gravity.CENTER_VERTICAL
            minimumHeight = dp(48f)
            setPadding(dp(14f), dp(6f), dp(14f), dp(6f))
        }
        row.addView(ImageView(this).apply {
            setImageResource(icon)
            setPadding(dp(3f), dp(3f), dp(3f), dp(3f))
            background = GradientDrawable().apply { setColor(Color.parseColor(tint)); cornerRadius = dp(7f).toFloat() }
        }, dp(29f), dp(29f))
        row.addView(label(title, 17f, R.color.text), LinearLayout.LayoutParams(0, -2, 1f).apply { marginStart = dp(14f) })
        if (trailing != null) row.addView(trailing)
        if (tap != null) {
            row.addView(label("›", 22f, R.color.dim).apply { setPadding(dp(8f), 0, 0, dp(3f)) })
            row.background = RippleDrawable(ColorStateList.valueOf(getColor(R.color.line)), null, GradientDrawable().apply { setColor(Color.WHITE) })
            row.setOnClickListener { tap() }
        }
        return row
    }

    private fun value() = label("", 17f, R.color.dim).apply {
        maxWidth = dp(150f)
        maxLines = 1
        ellipsize = TextUtils.TruncateAt.END
    }

    /** The system Switch drawn as the iOS one: 51 x 31 green track, white round thumb. */
    private fun toggle() = Switch(this).apply {
        fun track(color: Int) = GradientDrawable().apply { setColor(color); cornerRadius = dp(16f).toFloat(); setSize(dp(51f), dp(31f)) }
        trackDrawable = StateListDrawable().apply {
            addState(intArrayOf(android.R.attr.state_checked), track(Color.parseColor("#34C759")))
            addState(intArrayOf(), track(getColor(R.color.off)))
        }
        thumbDrawable = InsetDrawable(GradientDrawable().apply {
            shape = GradientDrawable.OVAL; setColor(Color.WHITE); setSize(dp(27f), dp(27f))
        }, dp(2f))
        thumbTintList = null
        trackTintList = null
        splitTrack = false
        switchMinWidth = dp(51f)
        showText = false
        background = null
        isChecked = prefs(context).getBoolean("on", false)
        setOnCheckedChangeListener { _, on ->
            prefs(context).edit().putBoolean("on", on).apply()
            NotifService.apply()
        }
    }

    override fun onCreate(state: Bundle?) {
        super.onCreate(state)
        val page = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(dp(16f), dp(40f), dp(16f), dp(24f))
        }
        page.addView(label("MacDock", 34f, R.color.text).apply { typeface = Typeface.DEFAULT_BOLD; setPadding(dp(4f), 0, 0, 0) })
        access = value()
        pc = value()
        status = value()
        group(page, "Notifications appear in your PC's Dynamic Island. Bluetooth only, no internet.",
            row(R.drawable.ic_bell, "#FF3B30", "Notifications", toggle(), null),
            row(R.drawable.ic_check, "#34C759", "Access", access) { startActivity(Intent(Settings.ACTION_NOTIFICATION_LISTENER_SETTINGS)) })
        group(page, "Pair the PC in Bluetooth settings first, then choose it here.",
            row(R.drawable.ic_desktop, "#8E8E93", "Paired PC", pc) { pickPc() },
            row(R.drawable.ic_bluetooth, "#007AFF", "Status", status, null),
            row(R.drawable.ic_bluetooth, "#007AFF", "Bluetooth settings", null) { startActivity(Intent(Settings.ACTION_BLUETOOTH_SETTINGS)) })
        setContentView(ScrollView(this).apply { fitsSystemWindows = true; addView(page) })
        askBluetooth()
    }

    override fun onResume() { super.onResume(); handler.post(refresh) }
    override fun onPause() { handler.removeCallbacks(refresh); super.onPause() }

    private fun askBluetooth(): Boolean {
        if (Build.VERSION.SDK_INT < 31 || checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED) return true
        requestPermissions(arrayOf(Manifest.permission.BLUETOOTH_CONNECT), 1)
        return false
    }

    private fun pickPc() {
        if (!askBluetooth()) return
        val devices = getSystemService(BluetoothManager::class.java).adapter?.bondedDevices?.toList().orEmpty()
        val dialog = AlertDialog.Builder(this).setTitle("Paired devices")
        if (devices.isEmpty()) dialog.setMessage("Turn on Bluetooth and pair your PC first.")
        else dialog.setItems(devices.map { it.name ?: it.address }.toTypedArray()) { _, i ->
            prefs(this).edit().putString("pc", devices[i].address).putString("pcName", devices[i].name ?: devices[i].address).apply()
            NotifService.apply()
        }
        dialog.show()
    }

    companion object {
        fun prefs(c: Context) = c.getSharedPreferences("link", MODE_PRIVATE)
    }
}
