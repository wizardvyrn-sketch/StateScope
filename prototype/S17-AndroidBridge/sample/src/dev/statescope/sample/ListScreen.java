package dev.statescope.sample;

import android.app.Activity;
import android.os.Bundle;
import android.widget.ArrayAdapter;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.TextView;

/** A list screen (ListView; the AndroidX RecyclerView needs Gradle/Maven, so a real RecyclerView is measured in a system app instead). */
public class ListScreen extends Activity {
    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(0, 330, 0, 0);
        final TextView header = new TextView(this);
        header.setId(R.id.list_header);
        header.setText("row=none");
        root.addView(header);
        String[] rows = new String[30];
        for (int i = 0; i < rows.length; i++) rows[i] = "Item " + i;
        ListView lv = new ListView(this);
        lv.setId(R.id.list_view);
        lv.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_list_item_1, rows));
        lv.setOnItemClickListener((p, v, pos, id) -> header.setText("row=" + pos));
        root.addView(lv, new LinearLayout.LayoutParams(-1, 0, 1f));
        setContentView(root);
    }
}
