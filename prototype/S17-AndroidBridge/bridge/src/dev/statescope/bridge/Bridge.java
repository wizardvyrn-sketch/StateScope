package dev.statescope.bridge;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.AccessibilityServiceInfo;
import android.app.Instrumentation;
import android.app.UiAutomation;
import android.graphics.Rect;
import android.os.Bundle;
import android.os.SystemClock;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;
import android.view.accessibility.AccessibilityWindowInfo;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.OutputStreamWriter;
import java.io.Writer;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.List;

/**
 * S-17 prototype bridge. Started with:  am instrument -w -e port 7720 -e token T dev.statescope.bridge/.Bridge
 * Speaks one JSON object per line over a TCP socket on the device's loopback (reached with adb forward).
 * First line must be {"token":"T"}. Operations: ping, windows, tree, act, back, events, quit.
 * No coordinate taps on purpose (design Q-3): only semantic actions; a part that ignores them is reported as not performed.
 */
public class Bridge extends Instrumentation {
    private UiAutomation ui;
    private int port;
    private String token;

    // window / content events (ring buffer, newest last)
    private final ArrayDeque<JSONObject> events = new ArrayDeque<>();
    private long seq;

    @Override
    public void onCreate(Bundle args) {
        super.onCreate(args);
        port = Integer.parseInt(args.getString("port", "7720"));
        token = args.getString("token", "");
        start();
    }

    @Override
    public void onStart() {
        super.onStart();
        ui = getUiAutomation();
        AccessibilityServiceInfo info = ui.getServiceInfo();
        info.flags |= AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
                | AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS
                | AccessibilityServiceInfo.FLAG_INCLUDE_NOT_IMPORTANT_VIEWS;
        info.eventTypes = AccessibilityEvent.TYPES_ALL_MASK;
        ui.setServiceInfo(info);
        ui.setOnAccessibilityEventListener(this::record);
        try (ServerSocket ss = new ServerSocket(port, 4, InetAddress.getByName("127.0.0.1"))) {
            boolean quit = false;
            while (!quit) {
                try (Socket s = ss.accept()) {
                    quit = serve(s);
                } catch (Exception e) {
                    // one bad connection must not stop the bridge
                }
            }
        } catch (Exception e) {
            Bundle r = new Bundle();
            r.putString("error", String.valueOf(e));
            finish(1, r);
            return;
        }
        finish(0, new Bundle());
    }

    private void record(AccessibilityEvent e) {
        JSONObject o = new JSONObject();
        try {
            o.put("t", SystemClock.uptimeMillis());
            o.put("type", AccessibilityEvent.eventTypeToString(e.getEventType()));
            o.put("pkg", String.valueOf(e.getPackageName()));
            o.put("cls", String.valueOf(e.getClassName()));
            o.put("win", e.getWindowId());
            o.put("wch", e.getWindowChanges());
            if (e.getText() != null && !e.getText().isEmpty()) o.put("text", String.valueOf(e.getText().get(0)));
        } catch (Exception ex) { /* ignore */ }
        synchronized (events) {
            o.remove("seq");
            try { o.put("seq", ++seq); } catch (Exception ex) { /* ignore */ }
            events.addLast(o);
            while (events.size() > 3000) events.removeFirst();
        }
    }

    /** returns true when the bridge should stop */
    private boolean serve(Socket s) throws Exception {
        s.setTcpNoDelay(true);
        BufferedReader in = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));
        Writer out = new OutputStreamWriter(s.getOutputStream(), StandardCharsets.UTF_8);
        String first = in.readLine();
        if (first == null || !token.equals(new JSONObject(first).optString("token"))) {
            out.write("{\"ok\":false,\"error\":\"bad token\"}\n");
            out.flush();
            return false;
        }
        out.write("{\"ok\":true,\"hello\":\"statescope-bridge-s17\",\"sdk\":" + android.os.Build.VERSION.SDK_INT + "}\n");
        out.flush();
        String line;
        while ((line = in.readLine()) != null) {
            String reply;
            boolean quit = false;
            try {
                JSONObject req = new JSONObject(line);
                String op = req.optString("op");
                switch (op) {
                    case "ping": reply = "{\"ok\":true,\"up\":" + SystemClock.uptimeMillis() + "}"; break;
                    case "windows": reply = windows(false); break;
                    case "tree": reply = windows(true); break;
                    case "act": reply = act(req); break;
                    case "back": reply = "{\"ok\":true,\"performed\":" + ui.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK) + "}"; break;
                    case "events": reply = events(req.optLong("since", 0)); break;
                    case "quit": reply = "{\"ok\":true}"; quit = true; break;
                    default: reply = "{\"ok\":false,\"error\":\"unknown op\"}";
                }
            } catch (Exception e) {
                reply = "{\"ok\":false,\"error\":" + JSONObject.quote(String.valueOf(e)) + "}";
            }
            out.write(reply + "\n");     // one write: two small writes + delayed ACK cost ~40 ms per reply
            out.flush();
            if (quit) return true;
        }
        return false;
    }

    // ---------------------------------------------------------------- reading
    private String windows(boolean withTree) throws Exception {
        long t0 = SystemClock.elapsedRealtimeNanos();
        List<AccessibilityWindowInfo> ws = ui.getWindows();
        JSONArray arr = new JSONArray();
        int[] count = {0};
        for (AccessibilityWindowInfo w : ws) {
            JSONObject o = new JSONObject();
            o.put("id", w.getId());
            o.put("type", w.getType());
            o.put("layer", w.getLayer());
            o.put("active", w.isActive());
            o.put("focused", w.isFocused());
            CharSequence title = w.getTitle();
            if (title != null) o.put("title", title.toString());
            AccessibilityNodeInfo root = w.getRoot();
            if (root != null) {
                o.put("pkg", String.valueOf(root.getPackageName()));
                if (withTree) o.put("root", node(root, count, 0));
            }
            arr.put(o);
        }
        long t1 = SystemClock.elapsedRealtimeNanos();
        String body = arr.toString();
        long t2 = SystemClock.elapsedRealtimeNanos();
        return "{\"ok\":true,\"stat\":{\"windows\":" + ws.size() + ",\"nodes\":" + count[0]
                + ",\"read_ms\":" + ((t1 - t0) / 1e6) + ",\"ser_ms\":" + ((t2 - t1) / 1e6) + ",\"bytes\":" + body.length()
                + "},\"windows\":" + body + "}";
    }

    private JSONObject node(AccessibilityNodeInfo n, int[] count, int depth) throws Exception {
        count[0]++;
        JSONObject o = new JSONObject();
        String id = n.getViewIdResourceName();
        if (id != null) o.put("id", id);
        o.put("cls", String.valueOf(n.getClassName()));
        if (n.getText() != null) o.put("text", n.getText().toString());
        if (n.getContentDescription() != null) o.put("desc", n.getContentDescription().toString());
        if (n.getHintText() != null) o.put("hint", n.getHintText().toString());
        int bits = (n.isClickable() ? 1 : 0) | (n.isEnabled() ? 2 : 0) | (n.isChecked() ? 4 : 0) | (n.isCheckable() ? 8 : 0)
                | (n.isSelected() ? 16 : 0) | (n.isFocused() ? 32 : 0) | (n.isPassword() ? 64 : 0) | (n.isVisibleToUser() ? 128 : 0)
                | (n.isEditable() ? 256 : 0) | (n.isScrollable() ? 512 : 0);
        o.put("st", bits);
        Rect r = new Rect();
        n.getBoundsInScreen(r);
        o.put("b", r.left + "," + r.top + "," + r.right + "," + r.bottom);
        int cc = n.getChildCount();
        if (cc > 0 && depth < 80) {
            JSONArray ch = new JSONArray();
            for (int i = 0; i < cc; i++) {
                AccessibilityNodeInfo c = n.getChild(i);
                if (c != null) ch.put(node(c, count, depth + 1));
            }
            o.put("ch", ch);
        }
        return o;
    }

    private String events(long since) throws Exception {
        JSONArray a = new JSONArray();
        synchronized (events) {
            for (JSONObject o : events) if (o.optLong("seq") > since) a.put(o);
        }
        return "{\"ok\":true,\"events\":" + a + "}";
    }

    // ---------------------------------------------------------------- acting (semantic actions only)
    private String act(JSONObject req) throws Exception {
        long t0 = SystemClock.elapsedRealtimeNanos();
        String action = req.getString("action");
        JSONObject m = req.optJSONObject("match");
        if (m == null) m = new JSONObject();
        String id = m.optString("id", null), text = m.optString("text", null), desc = m.optString("desc", null), cls = m.optString("cls", null);
        int index = m.optInt("index", 0);
        List<AccessibilityNodeInfo> found = new ArrayList<>();
        List<AccessibilityWindowInfo> ws = ui.getWindows();
        // top window first (higher layer)
        ws.sort((a, b) -> Integer.compare(b.getLayer(), a.getLayer()));
        for (AccessibilityWindowInfo w : ws) {
            AccessibilityNodeInfo root = w.getRoot();
            if (root != null) collect(root, id, text, desc, cls, found, 0);
        }
        JSONObject o = new JSONObject();
        o.put("ok", true);
        o.put("found", found.size());
        boolean performed = false;
        if (index < found.size()) {
            AccessibilityNodeInfo n = found.get(index);
            if ((action.equals("click")) && !n.isClickable()) {
                // a label inside a clickable row: act on the nearest clickable ancestor (reported as via_ancestor)
                AccessibilityNodeInfo p = n.getParent();
                int up = 1;
                while (p != null && !p.isClickable() && up < 8) { p = p.getParent(); up++; }
                if (p != null && p.isClickable()) { n = p; o.put("via_ancestor", up); }
            }
            switch (action) {
                case "click": performed = n.performAction(AccessibilityNodeInfo.ACTION_CLICK); break;
                case "select": performed = n.performAction(AccessibilityNodeInfo.ACTION_SELECT); break;
                case "focus": performed = n.performAction(AccessibilityNodeInfo.ACTION_FOCUS); break;
                case "scroll": performed = n.performAction(AccessibilityNodeInfo.ACTION_SCROLL_FORWARD); break;
                case "set_text": {
                    Bundle b = new Bundle();
                    b.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, req.optString("value"));
                    performed = n.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, b);
                    break;
                }
                default: o.put("error", "unknown action");
            }
            o.put("cls", String.valueOf(n.getClassName()));
        }
        o.put("performed", performed);
        o.put("ms", (SystemClock.elapsedRealtimeNanos() - t0) / 1e6);
        return o.toString();
    }

    private void collect(AccessibilityNodeInfo n, String id, String text, String desc, String cls, List<AccessibilityNodeInfo> out, int depth) {
        boolean ok = true;
        if (id != null) { String v = n.getViewIdResourceName(); ok &= v != null && (v.equals(id) || v.endsWith(":id/" + id)); }
        if (ok && text != null) { CharSequence v = n.getText(); ok &= v != null && v.toString().equals(text); }
        if (ok && desc != null) { CharSequence v = n.getContentDescription(); ok &= v != null && v.toString().equals(desc); }
        if (ok && cls != null) { ok &= String.valueOf(n.getClassName()).equals(cls); }
        if (ok && (id != null || text != null || desc != null || cls != null)) out.add(n);
        if (depth >= 80) return;
        for (int i = 0; i < n.getChildCount(); i++) {
            AccessibilityNodeInfo c = n.getChild(i);
            if (c != null) collect(c, id, text, desc, cls, out, depth + 1);
        }
    }
}
