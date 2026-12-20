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
 * A-1 measurement screen (View): a text that changes at once (btn_set) or 300 ms later (btn_later).
 *   am start -n dev.statescope.a1/.StaleActivity
 */
class StaleActivity : Activity() {
    private var v = 0
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true }
        val value = TextView(this).apply { id = R.id.val_view; text = "v0"; textSize = 24f; setPadding(16, 16, 16, 16) }
        val set = Button(this).apply { id = R.id.btn_set; text = "Set now"; setOnClickListener { v++; value.text = "v$v" } }
        val later = Button(this).apply {
            id = R.id.btn_later; text = "Set later"
            setOnClickListener { Handler(Looper.getMainLooper()).postDelayed({ v++; value.text = "v$v" }, 300) }
        }
        val lp = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        root.addView(value, lp); root.addView(set, lp); root.addView(later, lp)
        setContentView(root)
    }
}
