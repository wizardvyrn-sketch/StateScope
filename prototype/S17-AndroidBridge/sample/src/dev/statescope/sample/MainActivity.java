package dev.statescope.sample;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import android.view.ViewGroup;
import android.widget.ArrayAdapter;
import android.widget.AdapterView;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.Spinner;
import android.widget.TextView;

/** S-17 sample: one of each part the bridge has to read and operate. Plain framework Views, no resources except ids. */
public class MainActivity extends Activity {
    private TextView status;
    private int clicks;

    private Button button(int id, String text, View.OnClickListener l) {
        Button b = new Button(this);
        b.setId(id);
        b.setText(text);
        b.setOnClickListener(l);
        return b;
    }

    @Override
    protected void onCreate(Bundle b) {
        super.onCreate(b);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(0, 330, 0, 150);   // SDK 35 draws under the status bar and action bar; keep every part tappable

        status = new TextView(this);
        status.setId(R.id.status);
        status.setText("ready");
        root.addView(status);

        root.addView(button(R.id.btn_ok, "OK button", v -> status.setText("clicked " + (++clicks))));

        EditText name = new EditText(this);
        name.setId(R.id.edit_name);
        name.setHint("name");
        root.addView(name);

        CheckBox chk = new CheckBox(this);
        chk.setId(R.id.chk_agree);
        chk.setText("I agree");
        chk.setOnCheckedChangeListener((v, on) -> status.setText("agree=" + on));
        root.addView(chk);

        Spinner spin = new Spinner(this);
        spin.setId(R.id.spin);
        spin.setAdapter(new ArrayAdapter<>(this, android.R.layout.simple_spinner_dropdown_item, new String[]{"Alpha", "Beta", "Gamma"}));
        spin.setOnItemSelectedListener(new AdapterView.OnItemSelectedListener() {
            boolean first = true;
            @Override public void onItemSelected(AdapterView<?> p, View v, int pos, long id) {
                if (first) { first = false; return; }
                status.setText("spin=" + p.getItemAtPosition(pos));
            }
            @Override public void onNothingSelected(AdapterView<?> p) { }
        });
        root.addView(spin);

        root.addView(button(R.id.btn_list, "Open list", v -> startActivity(new Intent(this, ListScreen.class))));

        root.addView(button(R.id.btn_dialog, "Show dialog", v -> new AlertDialog.Builder(this)
                .setTitle("Confirm").setMessage("Proceed?")
                .setPositiveButton("Yes", (d, w) -> status.setText("dialog=yes"))
                .setNegativeButton("No", (d, w) -> status.setText("dialog=no")).show()));

        // a dialog that goes away by itself after 1 second
        root.addView(button(R.id.btn_flash, "Flash dialog", v -> {
            final AlertDialog d = new AlertDialog.Builder(this).setTitle("Flash").setMessage("gone in 1s")
                    .setPositiveButton("Close", null).create();
            d.show();
            new Handler(Looper.getMainLooper()).postDelayed(d::dismiss, 1000);
        }));

        root.addView(button(R.id.btn_perm, "Ask permission", v -> requestPermissions(new String[]{"android.permission.CAMERA"}, 1)));
        root.addView(button(R.id.btn_anr, "Block UI 15s", v -> {
            try { Thread.sleep(15000); } catch (InterruptedException e) { /* ignore */ }
        }));
        root.addView(button(R.id.btn_crash, "Crash", v -> { throw new IllegalStateException("S-17 sample crash"); }));

        // N extra labels (--ei n 500), to size the tree
        int n = getIntent().getIntExtra("n", 0);
        LinearLayout bulk = new LinearLayout(this);
        bulk.setId(R.id.bulk);
        bulk.setOrientation(LinearLayout.VERTICAL);
        for (int i = 0; i < n; i++) {
            TextView t = new TextView(this);
            t.setText("row " + i);
            t.setLayoutParams(new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 40));
            bulk.addView(t);
        }
        root.addView(bulk);

        ScrollView sv = new ScrollView(this);
        sv.addView(root);
        setContentView(sv);
    }
}
