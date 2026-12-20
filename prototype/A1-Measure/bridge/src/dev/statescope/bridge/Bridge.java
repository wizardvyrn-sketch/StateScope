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
 * A-1 measurement bridge (S-17 bridge + wins / find / hold / read3 / wait_text / scroll_row / collection info). Started with:  am instrument -w -e port 7720 -e token T dev.statescope.bridge/.Bridge
 * Speaks one JSON object per line over a TCP socket on the device's loopback (reached with adb forward).
 * First line must be {"token":"T"}. Operations: ping, windows, tree, wins, find, hold, read3, wait_text, act, back, events, quit.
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
        out.write("{\"ok\":true,\"hello\":\"statescope-bridge-a1\",\"sdk\":" + android.os.Build.VERSION.SDK_INT + "}\n");
        out.flush();
        String line;
        while ((line = in.readLine()) != null) {
            String reply;
            boolean quit = false;
            try {
                JSONObject req = new JSONObject(line);
                String op = req.optString("op");
                if (req.optBoolean("nocache")) ui.clearCache();     // A-1: drop the client-side accessibility cache before this read
                switch (op) {
                    case "ping": reply = "{\"ok\":true,\"up\":" + SystemClock.uptimeMillis() + "}"; break;
                    case "windows": reply = windows(false, req.optBoolean("refresh")); break;
                    case "tree": reply = windows(true, req.optBoolean("refresh")); break;
                    case "clear_cache": reply = "{\"ok\":true,\"cleared\":" + ui.clearCache() + "}"; break;
                    case "wins": reply = wins(); break;
                    case "find": reply = find(req); break;
                    case "findid": reply = findId(req); break;
                    case "hold": reply = hold(req); break;
                    case "read3": reply = read3(req); break;
                    case "wait_text": reply = waitText(req); break;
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
    private String windows(boolean withTree, boolean refresh) throws Exception {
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
            if (root != null && refresh) root.refresh();     // bypasses the client-side cache for this node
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
        AccessibilityNodeInfo.CollectionInfo coll = n.getCollectionInfo();
        if (coll != null) { o.put("rows", coll.getRowCount()); o.put("cols", coll.getColumnCount()); }
        AccessibilityNodeInfo.CollectionItemInfo item = n.getCollectionItemInfo();
        if (item != null) o.put("row", item.getRowIndex());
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
                case "scroll_back": performed = n.performAction(AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD); break;
                case "scroll_row": {
                    Bundle b = new Bundle();
                    b.putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_ROW_INT, req.optInt("row"));
                    b.putInt(AccessibilityNodeInfo.ACTION_ARGUMENT_COLUMN_INT, 0);
                    performed = n.performAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_TO_POSITION.getId(), b);
                    break;
                }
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

    // ---------------------------------------------------------------- A-1 additions
    private final java.util.HashMap<Integer, AccessibilityNodeInfo> held = new java.util.HashMap<>();
    private int nextHandle = 1;

    private List<AccessibilityNodeInfo> matchAll(JSONObject m) {
        if (m == null) m = new JSONObject();
        String id = m.optString("id", null), text = m.optString("text", null), desc = m.optString("desc", null), cls = m.optString("cls", null);
        List<AccessibilityNodeInfo> found = new ArrayList<>();
        List<AccessibilityWindowInfo> ws = ui.getWindows();
        ws.sort((a, b) -> Integer.compare(b.getLayer(), a.getLayer()));
        for (AccessibilityWindowInfo w : ws) {
            AccessibilityNodeInfo root = w.getRoot();
            if (root != null) collect(root, id, text, desc, cls, found, 0);
        }
        return found;
    }

    /** window list WITHOUT reading any root (a blocked app is not asked) */
    private String wins() throws Exception {
        long t0 = SystemClock.elapsedRealtimeNanos();
        List<AccessibilityWindowInfo> ws = ui.getWindows();
        JSONArray arr = new JSONArray();
        for (AccessibilityWindowInfo w : ws) {
            JSONObject o = new JSONObject();
            o.put("id", w.getId());
            o.put("type", w.getType());
            o.put("layer", w.getLayer());
            o.put("active", w.isActive());
            o.put("focused", w.isFocused());
            CharSequence title = w.getTitle();
            if (title != null) o.put("title", title.toString());
            arr.put(o);
        }
        double ms = (SystemClock.elapsedRealtimeNanos() - t0) / 1e6;
        return "{\"ok\":true,\"ms\":" + ms + ",\"up\":" + SystemClock.uptimeMillis() + ",\"windows\":" + arr + "}";
    }

    private JSONObject snap(AccessibilityNodeInfo n) throws Exception {
        JSONObject o = new JSONObject();
        String id = n.getViewIdResourceName();
        if (id != null) o.put("id", id);
        o.put("cls", String.valueOf(n.getClassName()));
        if (n.getText() != null) o.put("text", n.getText().toString());
        if (n.getContentDescription() != null) o.put("desc", n.getContentDescription().toString());
        o.put("vis", n.isVisibleToUser());
        o.put("clickable", n.isClickable());
        AccessibilityNodeInfo.CollectionItemInfo item = n.getCollectionItemInfo();
        if (item != null) o.put("row", item.getRowIndex());
        JSONArray acts = new JSONArray();
        for (AccessibilityNodeInfo.AccessibilityAction a : n.getActionList()) acts.put(a.getId() + (a.getLabel() != null ? ":" + a.getLabel() : ""));
        o.put("acts", acts);
        return o;
    }

    private String find(JSONObject req) throws Exception {
        long t0 = SystemClock.elapsedRealtimeNanos();
        List<AccessibilityNodeInfo> found = matchAll(req.optJSONObject("match"));
        JSONArray a = new JSONArray();
        int lim = req.optInt("limit", 50);
        for (int i = 0; i < found.size() && i < lim; i++) a.put(snap(found.get(i)));
        return "{\"ok\":true,\"found\":" + found.size() + ",\"ms\":" + ((SystemClock.elapsedRealtimeNanos() - t0) / 1e6) + ",\"nodes\":" + a + "}";
    }

    /** narrow read: the framework's own findAccessibilityNodeInfosByViewId (no full walk by us). Accepts "name" or "pkg:id/name" */
    private String findId(JSONObject req) throws Exception {
        long t0 = SystemClock.elapsedRealtimeNanos();
        String id = req.getString("id");
        JSONArray a = new JSONArray();
        int count = 0;
        for (AccessibilityWindowInfo w : ui.getWindows()) {
            AccessibilityNodeInfo root = w.getRoot();
            if (root == null) continue;
            List<AccessibilityNodeInfo> r = root.findAccessibilityNodeInfosByViewId(id);
            if ((r == null || r.isEmpty()) && id.indexOf(':') < 0) r = root.findAccessibilityNodeInfosByViewId(root.getPackageName() + ":id/" + id);
            if (r != null) for (AccessibilityNodeInfo n : r) { count++; if (a.length() < 20) a.put(snap(n)); }
        }
        return "{\"ok\":true,\"found\":" + count + ",\"ms\":" + ((SystemClock.elapsedRealtimeNanos() - t0) / 1e6) + ",\"nodes\":" + a + "}";
    }

    private String hold(JSONObject req) throws Exception {
        List<AccessibilityNodeInfo> found = matchAll(req.optJSONObject("match"));
        int index = req.optInt("index", 0);
        if (index >= found.size()) return "{\"ok\":true,\"found\":" + found.size() + ",\"h\":0}";
        int h = nextHandle++;
        held.put(h, found.get(index));
        return "{\"ok\":true,\"found\":" + found.size() + ",\"h\":" + h + ",\"node\":" + snap(found.get(index)) + "}";
    }

    /** three reads of one part: the held object as it is (no refresh), the held object after refresh(), a fresh find */
    private String read3(JSONObject req) throws Exception {
        AccessibilityNodeInfo n = held.get(req.getInt("h"));
        JSONObject o = new JSONObject();
        o.put("ok", true);
        long t0 = SystemClock.elapsedRealtimeNanos();
        o.put("held", n.getText() == null ? JSONObject.NULL : n.getText().toString());
        long t1 = SystemClock.elapsedRealtimeNanos();
        boolean ok = n.refresh();
        o.put("refreshed_ok", ok);
        o.put("refresh", n.getText() == null ? JSONObject.NULL : n.getText().toString());
        long t2 = SystemClock.elapsedRealtimeNanos();
        List<AccessibilityNodeInfo> f = matchAll(req.optJSONObject("match"));
        o.put("fresh", f.isEmpty() || f.get(0).getText() == null ? JSONObject.NULL : f.get(0).getText().toString());
        long t3 = SystemClock.elapsedRealtimeNanos();
        o.put("ms_held", (t1 - t0) / 1e6);
        o.put("ms_refresh", (t2 - t1) / 1e6);
        o.put("ms_fresh", (t3 - t2) / 1e6);
        return o.toString();
    }

    /** poll until the text equals "expect": mode "find" (fresh find each time) or "refresh" (held object refresh()) */
    private String waitText(JSONObject req) throws Exception {
        String expect = req.getString("expect");
        long timeout = req.optLong("timeout_ms", 3000);
        String mode = req.optString("mode", "find");
        AccessibilityNodeInfo n = mode.equals("refresh") ? held.get(req.getInt("h")) : null;
        long t0 = SystemClock.elapsedRealtimeNanos();
        int polls = 0;
        String last = null;
        boolean seen = false;
        while ((SystemClock.elapsedRealtimeNanos() - t0) / 1e6 < timeout) {
            polls++;
            if (req.optBoolean("clear_each")) ui.clearCache();
            if (n != null) { n.refresh(); last = n.getText() == null ? null : n.getText().toString(); }
            else {
                List<AccessibilityNodeInfo> f = matchAll(req.optJSONObject("match"));
                last = f.isEmpty() || f.get(0).getText() == null ? null : f.get(0).getText().toString();
            }
            if (expect.equals(last)) { seen = true; break; }
            SystemClock.sleep(2);
        }
        JSONObject o = new JSONObject();
        o.put("ok", true);
        o.put("seen", seen);
        o.put("polls", polls);
        o.put("ms", (SystemClock.elapsedRealtimeNanos() - t0) / 1e6);
        o.put("last", last == null ? JSONObject.NULL : last);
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
