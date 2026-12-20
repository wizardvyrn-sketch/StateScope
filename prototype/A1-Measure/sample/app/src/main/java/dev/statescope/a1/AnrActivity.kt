package dev.statescope.a1

import android.app.Activity
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import android.view.ViewGroup
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView

/**
 * A-1 measurement screen: btn_block blocks the main thread for 15 s, starting 200 ms after the click
 * (so the click itself returns and the test can then send an input event that the blocked app cannot take = ANR).
 *   am start -n dev.statescope.a1/.AnrActivity
 */
class AnrActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true }
        val status = TextView(this).apply { id = R.id.anr_status; text = "idle"; textSize = 20f; setPadding(16, 16, 16, 16) }
        val block = Button(this).apply {
            id = R.id.btn_block; text = "Block UI 15s"
            setOnClickListener {
                status.text = "blocking"
                Handler(Looper.getMainLooper()).postDelayed({ Thread.sleep(15000); status.text = "recovered" }, 200)
            }
        }
        val other = Button(this).apply { id = R.id.btn_other; text = "Other"; setOnClickListener { status.text = "other clicked" } }
        val lp = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        root.addView(status, lp); root.addView(block, lp); root.addView(other, lp)
        setContentView(root)
    }
}
