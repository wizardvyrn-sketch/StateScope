package dev.statescope.a1

import android.os.Bundle
import android.os.Handler
import android.os.Looper
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.material3.Button
import androidx.compose.material3.Text
import androidx.compose.material3.TextField
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.ExperimentalComposeUiApi
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.testTag
import androidx.compose.ui.semantics.testTagsAsResourceId
import androidx.compose.ui.unit.dp

/**
 * A-1 measurement screen: Compose testTag, with testTagsAsResourceId on or off (intent extra rid), a long LazyColumn,
 * and counters that change immediately or after a delay (stale-cache measurement).
 *   am start -n dev.statescope.a1/.ComposeActivity --ez rid true --ei n 100
 */
@OptIn(ExperimentalComposeUiApi::class)
class ComposeActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val rid = intent.getBooleanExtra("rid", false)
        val n = intent.getIntExtra("n", 100)
        setContent {
            var count by remember { mutableIntStateOf(0) }
            var picked by remember { mutableStateOf("none") }
            var name by remember { mutableStateOf("") }
            val root = if (rid) Modifier.semantics { testTagsAsResourceId = true } else Modifier
            Column(root.fillMaxSize().safeDrawingPadding().padding(8.dp)) {
                Text("Count: $count", Modifier.semantics { testTag = "txt_status" })
                Row {
                    Button(onClick = { count++ }, modifier = Modifier.semantics { testTag = "btn_inc" }) { Text("Inc") }
                    Button(
                        onClick = { Handler(Looper.getMainLooper()).postDelayed({ count++ }, 300) },
                        modifier = Modifier.semantics { testTag = "btn_inc_later" },
                    ) { Text("Inc later") }
                }
                TextField(value = name, onValueChange = { name = it }, modifier = Modifier.semantics { testTag = "fld_name" })
                Text("Picked: $picked", Modifier.semantics { testTag = "txt_picked" })
                Text("desc only", Modifier.semantics { contentDescription = "cd_only" })
                LazyColumn(Modifier.fillMaxWidth().semantics { testTag = "list" }) {
                    items((0 until n).toList()) { i ->
                        Text(
                            "Item $i",
                            Modifier.fillMaxWidth().padding(6.dp).clickable { picked = "Item $i" }.semantics { testTag = "row_$i" },
                        )
                    }
                }
            }
        }
    }
}
