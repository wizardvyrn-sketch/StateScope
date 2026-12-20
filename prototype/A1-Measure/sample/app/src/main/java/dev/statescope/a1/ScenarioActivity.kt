package dev.statescope.a1

import android.app.Activity
import android.app.AlertDialog
import android.content.Intent
import android.os.Bundle
import android.view.ViewGroup
import android.widget.Button
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.TextView

/**
 * Screen 1 of the small StateScope scenario (1.63A check): type a name, press Greet (the greeting shows),
 * press Confirm (an AlertDialog "Confirm" with OK / Cancel), press Next (screen 2 = RvActivity).
 *   am start -n dev.statescope.a1/.ScenarioActivity
 */
class ScenarioActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true }
        val lp = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        val name = EditText(this).apply { id = R.id.fld_name; hint = "Name" }
        val greeting = TextView(this).apply { id = R.id.txt_greeting; text = "Hello, nobody"; textSize = 20f; setPadding(16, 16, 16, 16) }
        val confirmed = TextView(this).apply { id = R.id.txt_confirmed; text = "not confirmed"; textSize = 18f; setPadding(16, 8, 16, 8) }
        val greet = Button(this).apply { id = R.id.btn_greet; text = "Greet"; setOnClickListener { greeting.text = "Hello, " + name.text } }
        val confirm = Button(this).apply {
            id = R.id.btn_confirm; text = "Confirm"
            setOnClickListener {
                AlertDialog.Builder(this@ScenarioActivity).setTitle("Confirm").setMessage("Proceed?")
                    .setPositiveButton("OK") { _, _ -> confirmed.text = "confirmed" }
                    .setNegativeButton("Cancel") { _, _ -> confirmed.text = "cancelled" }
                    .setOnCancelListener { confirmed.text = "dismissed" }
                    .show()
            }
        }
        val next = Button(this).apply { id = R.id.btn_next; text = "Next"; setOnClickListener { startActivity(Intent(this@ScenarioActivity, RvActivity::class.java).putExtra("n", 30)) } }
        listOf(name, greeting, greet, confirmed, confirm, next).forEach { root.addView(it, lp) }
        setContentView(root)
    }
}
