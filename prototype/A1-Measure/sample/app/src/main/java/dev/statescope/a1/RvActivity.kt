package dev.statescope.a1

import android.app.Activity
import android.graphics.Color
import android.os.Bundle
import android.view.View
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.TextView
import androidx.recyclerview.widget.LinearLayoutManager
import androidx.recyclerview.widget.RecyclerView

/**
 * A-1 measurement screen: an own RecyclerView with many rows (rows off screen are not attached / not in the tree).
 *   am start -n dev.statescope.a1/.RvActivity --ei n 300
 */
class RvActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val n = intent.getIntExtra("n", 300)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true }
        val status = TextView(this).apply { id = R.id.rv_status; text = "Clicked: none"; textSize = 18f; setPadding(16, 16, 16, 16) }
        root.addView(status)
        val list = RecyclerView(this).apply {
            id = R.id.rv_list
            layoutManager = LinearLayoutManager(this@RvActivity)
            adapter = object : RecyclerView.Adapter<RecyclerView.ViewHolder>() {
                override fun getItemCount() = n
                override fun onCreateViewHolder(p: ViewGroup, t: Int): RecyclerView.ViewHolder {
                    val row = LinearLayout(p.context).apply {
                        id = R.id.rv_row
                        isClickable = true
                        setPadding(24, 28, 24, 28)
                        setBackgroundColor(Color.rgb(240, 240, 240))
                        layoutParams = RecyclerView.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
                    }
                    val label = TextView(p.context).apply { id = R.id.row_label; textSize = 16f }
                    row.addView(label)
                    return object : RecyclerView.ViewHolder(row) {}
                }

                override fun onBindViewHolder(h: RecyclerView.ViewHolder, i: Int) {
                    val row = h.itemView as LinearLayout
                    (row.getChildAt(0) as TextView).text = "Row $i"
                    row.setOnClickListener { status.text = "Clicked: $i" }
                }
            }
        }
        root.addView(list, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f))
        setContentView(root)
    }
}
