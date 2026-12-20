package dev.statescope.a1

import android.app.Activity
import android.content.Context
import android.os.Bundle
import android.view.LayoutInflater
import android.view.ViewGroup
import android.widget.LinearLayout
import android.widget.TextView

/** A view subclass: R8 renames it (a view that reports javaClass.name as its accessibility class name shows the renamed class in the release build). */
class MyCustomLabel(context: Context) : TextView(context) {
    override fun getAccessibilityClassName(): CharSequence = javaClass.name
}

/**
 * A-1 measurement screen for the release build: which ids survive R8 and the resource shrinker.
 *   - dyn_static: a normal R.id reference
 *   - dyn_by_name: only found with getIdentifier (the shrinker cannot see the reference)
 *   - xml_label / xml_btn: inflated from a layout xml
 *   - a custom view class (name obfuscated)
 *   am start -n dev.statescope.a1/.DynActivity
 */
class DynActivity : Activity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val root = LinearLayout(this).apply { orientation = LinearLayout.VERTICAL; fitsSystemWindows = true }
        val lp = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
        root.addView(TextView(this).apply { id = R.id.dyn_static; text = "static id" }, lp)
        val byName = resources.getIdentifier("dyn_by_name", "id", packageName)
        root.addView(TextView(this).apply { id = byName; text = "by name id=$byName" }, lp)
        root.addView(LayoutInflater.from(this).inflate(R.layout.xml_layout, root, false), lp)
        root.addView(MyCustomLabel(this).apply { text = "custom view" }, lp)
        setContentView(root)
    }
}
