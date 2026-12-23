package dev.statescope.bridge;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.AccessibilityServiceInfo;
import android.app.Instrumentation;
import android.app.UiAutomation;
import android.content.Context;
import android.graphics.Rect;
import android.os.Bundle;
import android.os.ParcelFileDescriptor;
import android.util.DisplayMetrics;
import android.util.Log;
import android.view.WindowManager;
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
import java.security.MessageDigest;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.TimeoutException;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/**
 * StateScope bridge (spec 03 section 3.1.6, protocol 1). Runs inside the emulator as an instrumentation:
 *   am instrument -w -e port 7720 -e token T dev.statescope.bridge/.Bridge
 * Listens on the device loopback only (reached through adb forward). One JSON object per line, one write per reply.
 * The first request must be {"op":"hello","token":T}. Operations: hello, windows, tree, find, act, back.
 * It returns candidates and performs accessibility actions only: it never injects input (no coordinate taps).
 * Matching (which candidate is the element) is decided by the agent (StateScope.Core.Android), not here.
 * Logs (tag StateScopeBridge) carry counts, times and error kinds only, never screen text.
 */
public class Bridge extends Instrumentation {
    static final int PROTOCOL = 1;
    static final String TAG = "StateScopeBridge";
    static final long ROOT_TIMEOUT_MS = 300;    // a blocked app (main thread stopped) makes getRoot() wait ~5 s (A-1); report it as blocked instead
    static final int MAX_NODES = 3000;
    static final int MAX_DEPTH = 80;

    private UiAutomation ui;
    private int port;
    private String token;
    private final ExecutorService rootReader = Executors.newCachedThreadPool();

    // change events: sequence number and the last activity-like class per package (TYPE_WINDOW_STATE_CHANGED)
    private volatile long seq;
    private final Map<String, String> activityByPackage = new HashMap<>();
    private final Map<Integer, String> packageByWindow = new HashMap<>();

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
        try {
            ui = getUiAutomation();
        } catch (RuntimeException e) {
            fail("UiAutomation is used by another client (" + e.getClass().getSimpleName() + ")");
            return;
        }
        AccessibilityServiceInfo info = ui.getServiceInfo();
        info.flags |= AccessibilityServiceInfo.FLAG_RETRIEVE_INTERACTIVE_WINDOWS
                | AccessibilityServiceInfo.FLAG_REPORT_VIEW_IDS
                | AccessibilityServiceInfo.FLAG_INCLUDE_NOT_IMPORTANT_VIEWS;
        info.eventTypes = AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED | AccessibilityEvent.TYPE_WINDOWS_CHANGED
                | AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED | AccessibilityEvent.TYPE_VIEW_TEXT_CHANGED
                | AccessibilityEvent.TYPE_VIEW_SELECTED | AccessibilityEvent.TYPE_VIEW_SCROLLED;
        ui.setServiceInfo(info);
        ui.setOnAccessibilityEventListener(this::onEvent);
        Log.i(TAG, "listening on loopback port " + port + ", protocol " + PROTOCOL);
        try (ServerSocket ss = new ServerSocket(port, 4, InetAddress.getByName("127.0.0.1"))) {
            while (true) {
                try (Socket s = ss.accept()) {
                    s.setTcpNoDelay(true);
                    if (serve(s)) break;
                } catch (Exception e) {
                    Log.w(TAG, "connection ended: " + e.getClass().getSimpleName());   // one bad connection must not stop the bridge
                }
            }
        } catch (Exception e) {
            fail("cannot listen: " + e.getClass().getSimpleName());
            return;
        }
        finish(0, new Bundle());
    }

    private void fail(String why) {
        Log.e(TAG, why);
        Bundle r = new Bundle();
        r.putString("error", why);
        finish(1, r);
    }

    private void onEvent(AccessibilityEvent e) {
        seq++;
        if (e.getEventType() == AccessibilityEvent.TYPE_WINDOW_STATE_CHANGED && e.getPackageName() != null && e.getClassName() != null) {
            String cls = e.getClassName().toString();
            // remember activity-like classes only (dialogs, popups and framework widgets also send this event)
            if (!cls.contains("Dialog") && !cls.contains("Popup") && !cls.startsWith("android.widget.") && !cls.startsWith("android.view.")) {
                synchronized (activityByPackage) { activityByPackage.put(e.getPackageName().toString(), cls); }
            }
        }
    }

    /** Serves one connection. Returns true when the bridge should stop. */
    private boolean serve(Socket s) throws Exception {
        BufferedReader in = new BufferedReader(new InputStreamReader(s.getInputStream(), StandardCharsets.UTF_8));
        Writer out = new OutputStreamWriter(s.getOutputStream(), StandardCharsets.UTF_8);
        boolean authed = false;
        String line;
        while ((line = in.readLine()) != null) {
            String reply;
            boolean quit = false;
            try {
                JSONObject req = new JSONObject(line);
                String op = req.optString("op");
                if (!authed) {
                    if (!op.equals("hello") || !same(req.optString("token"), token)) {
                        out.write("{\"ok\":false,\"error\":\"bad token\"}\n");
                        out.flush();
                        Log.w(TAG, "rejected a connection: bad token");
                        return false;
                    }
                    authed = true;
                    reply = "{\"ok\":true,\"protocol\":" + PROTOCOL + "}";
                } else {
                    switch (op) {
                        case "windows": reply = windows(str(req, "pkg"), false).toString(); break;
                        case "tree": { boolean fresh = clearCache(); JSONObject t = windows(str(req, "pkg"), true); t.put("fresh", fresh); reply = t.toString(); break; }
                        case "find": reply = find(req).toString(); break;
                        case "act": reply = act(req).toString(); break;
                        case "back": reply = "{\"ok\":true,\"performed\":" + ui.performGlobalAction(AccessibilityService.GLOBAL_ACTION_BACK) + "}"; break;
                        case "quit": reply = "{\"ok\":true}"; quit = true; break;
                        default: reply = "{\"ok\":false,\"error\":\"unknown op\"}";
                    }
                }
            } catch (Exception e) {
                reply = "{\"ok\":false,\"error\":" + JSONObject.quote(e.getClass().getSimpleName()) + "}";
                Log.w(TAG, "request failed: " + e.getClass().getSimpleName());
            }
            out.write(reply + "\n");     // one write: two small writes + delayed ACK cost ~40 ms per reply (S-17)
            out.flush();
            if (quit) return true;
        }
        return false;
    }

    private boolean cacheWarned;

    /** A string member, or null when it is missing or JSON null (optString would give the text "null"). */
    private static String str(JSONObject o, String key) {
        return o.isNull(key) ? null : o.optString(key, null);
    }

    /** Re-reads a node (and its children when deep) from the app: the fallback where clearCache() is missing. */
    private void refreshTree(AccessibilityNodeInfo n, boolean deep, int depth) {
        n.refresh();
        if (!deep || depth >= MAX_DEPTH) return;
        for (int i = 0; i < n.getChildCount(); i++) {
            AccessibilityNodeInfo c = n.getChild(i);
            if (c != null) refreshTree(c, true, depth + 1);
        }
    }

    /** UiAutomation.clearCache() where the platform has it; false (and one log line) where it does not: reads may then be stale on Compose. */
    private boolean clearCache() {
        try {
            return ui.clearCache();
        } catch (NoSuchMethodError e) {
            if (!cacheWarned) { Log.w(TAG, "clearCache is not available on this API level; Compose values may be stale"); cacheWarned = true; }
            return false;
        }
    }

    private static boolean same(String a, String b) {
        return MessageDigest.isEqual(a.getBytes(StandardCharsets.UTF_8), b.getBytes(StandardCharsets.UTF_8));
    }

    // ---------------------------------------------------------------- windows

    /** A window's root, read on a worker thread with a short time limit (null = blocked). */
    private AccessibilityNodeInfo rootOf(AccessibilityWindowInfo w, boolean[] blocked) {
        Future<AccessibilityNodeInfo> f = rootReader.submit((java.util.concurrent.Callable<AccessibilityNodeInfo>) w::getRoot);
        try {
            return f.get(ROOT_TIMEOUT_MS, TimeUnit.MILLISECONDS);
        } catch (TimeoutException e) {
            f.cancel(true);
            blocked[0] = true;
            return null;
        } catch (Exception e) {
            return null;
        }
    }

    private JSONObject windows(String pkg, boolean withTree) throws Exception {
        JSONObject disp = display();
        int dw = disp.getInt("w"), dh = disp.getInt("h");
        JSONArray arr = new JSONArray();
        int[] count = {0};
        for (AccessibilityWindowInfo w : ui.getWindows()) {
            JSONObject o = new JSONObject();
            o.put("id", w.getId());
            o.put("type", w.getType());
            o.put("layer", w.getLayer());
            o.put("active", w.isActive());
            o.put("focused", w.isFocused());
            if (w.getTitle() != null) o.put("title", w.getTitle().toString());
            Rect r = new Rect();
            w.getBoundsInScreen(r);
            o.put("b", r.left + "," + r.top + "," + r.right + "," + r.bottom);
            boolean[] blocked = {false};
            AccessibilityNodeInfo root = rootOf(w, blocked);
            String p = root != null && root.getPackageName() != null ? root.getPackageName().toString() : null;
            synchronized (packageByWindow) {
                if (p != null) packageByWindow.put(w.getId(), p);
                else p = packageByWindow.get(w.getId());      // the last package seen for this window (a blocked app keeps its name)
            }
            if (p != null) o.put("pkg", p);
            if (blocked[0]) o.put("blocked", true);
            // the tree: on request, and always for system windows (ANR / crash dialogs are told apart by their button ids) and for
            // application windows smaller than the screen (dialogs: their text names them). Full-screen app windows are read with find.
            boolean small = r.width() < dw * 0.98 || r.height() < dh * 0.6;
            boolean wantTree = withTree || w.getType() == AccessibilityWindowInfo.TYPE_SYSTEM || (w.getType() == AccessibilityWindowInfo.TYPE_APPLICATION && small);
            if (root != null && wantTree) o.put("root", node(root, w.getId(), "w" + w.getId(), count, 0, true));
            arr.put(o);
        }
        JSONObject res = new JSONObject();
        res.put("ok", true);
        res.put("windows", arr);
        res.put("display", disp);
        res.put("seq", seq);
        if (pkg != null) {
            String act;
            synchronized (activityByPackage) { act = activityByPackage.get(pkg); }
            if (act == null) act = resumedActivity(pkg);
            if (act != null) res.put("activity", act);
        }
        return res;
    }

    private long lastDumpsys;

    /**
     * The resumed activity from dumpsys, for a package that has sent no window-state event yet
     * (right after launch, 1.63A local check). At most once a second; null when it is another package.
     */
    private String resumedActivity(String pkg) {
        long now = android.os.SystemClock.uptimeMillis();
        if (now - lastDumpsys < 1000) return null;
        lastDumpsys = now;
        try (ParcelFileDescriptor.AutoCloseInputStream in = new ParcelFileDescriptor.AutoCloseInputStream(ui.executeShellCommand("dumpsys activity activities"))) {
            BufferedReader r = new BufferedReader(new InputStreamReader(in, StandardCharsets.UTF_8));
            String line;
            while ((line = r.readLine()) != null) {
                if (!line.contains("ResumedActivity")) continue;   // topResumedActivity= (API 29+) / mResumedActivity: / ResumedActivity:
                Matcher m = RESUMED.matcher(line);
                if (!m.find() || !m.group(1).equals(pkg)) continue;
                String cls = m.group(2).startsWith(".") ? pkg + m.group(2) : m.group(2);
                synchronized (activityByPackage) { activityByPackage.putIfAbsent(pkg, cls); }
                return cls;
            }
        } catch (Exception e) {
            Log.w(TAG, "dumpsys activity failed: " + e.getClass().getSimpleName());
        }
        return null;
    }

    private static final Pattern RESUMED = Pattern.compile("\\s([A-Za-z0-9_.]+)/([A-Za-z0-9_.$]+)");

    private JSONObject display() throws Exception {
        DisplayMetrics dm = new DisplayMetrics();
        WindowManager wm = (WindowManager) getContext().getSystemService(Context.WINDOW_SERVICE);
        wm.getDefaultDisplay().getRealMetrics(dm);
        JSONObject d = new JSONObject();
        d.put("w", dm.widthPixels);
        d.put("h", dm.heightPixels);
        return d;
    }

    private JSONObject node(AccessibilityNodeInfo n, int win, String ref, int[] count, int depth, boolean deep) throws Exception {
        count[0]++;
        JSONObject o = new JSONObject();
        o.put("ref", ref);
        o.put("win", win);
        String id = n.getViewIdResourceName();
        if (id != null) o.put("id", id);
        o.put("cls", String.valueOf(n.getClassName()));
        if (n.getText() != null && !n.isPassword()) o.put("text", n.getText().toString());
        else if (n.isPassword() && n.getText() != null && n.getText().length() > 0) o.put("text", "*");   // only filled / empty
        if (n.getContentDescription() != null) o.put("desc", n.getContentDescription().toString());
        if (n.getHintText() != null) o.put("hint", n.getHintText().toString());
        int bits = (n.isClickable() ? 1 : 0) | (n.isEnabled() ? 2 : 0) | (n.isChecked() ? 4 : 0) | (n.isCheckable() ? 8 : 0)
                | (n.isSelected() ? 16 : 0) | (n.isFocused() ? 32 : 0) | (n.isPassword() ? 64 : 0) | (n.isVisibleToUser() ? 128 : 0)
                | (n.isEditable() ? 256 : 0) | (n.isScrollable() ? 512 : 0);
        o.put("st", bits);
        AccessibilityNodeInfo.CollectionInfo ci = n.getCollectionInfo();
        if (ci != null && ci.getRowCount() >= 0) o.put("rows", ci.getRowCount());   // whole list size (only visible rows are in the tree, A-1)
        int cc = n.getChildCount();
        if (deep && cc > 0 && depth < MAX_DEPTH && count[0] < MAX_NODES) {
            JSONArray ch = new JSONArray();
            for (int i = 0; i < cc; i++) {
                AccessibilityNodeInfo c = n.getChild(i);
                if (c != null) ch.put(node(c, win, ref + "/" + i, count, depth + 1, true));
            }
            o.put("ch", ch);
        }
        return o;
    }

    // ---------------------------------------------------------------- find

    private static String shortId(String resId) {
        if (resId == null) return "";
        int i = resId.indexOf(":id/");
        return i < 0 ? resId : resId.substring(i + 4);
    }

    /**
     * find: {"specs":[{"key","id","name","deep"}], "cache": false} -> {"hits":{key:[node + "anc"]}}.
     * The cache is cleared first unless "cache": true (Compose returns stale values from the cache: A-1 saw 1/20 fresh without it).
     * Walks the tree itself (findAccessibilityNodeInfosByViewId does not see Compose testTags, A-1).
     */
    private JSONObject find(JSONObject req) throws Exception {
        boolean useCache = req.optBoolean("cache", false);
        boolean cleared = !useCache && clearCache();
        // API 33 and older have no clearCache (1.63A local check): refresh() the hit nodes instead (1.63B)
        boolean refresh = !useCache && !cleared;
        JSONArray specs = req.optJSONArray("specs");
        JSONObject hits = new JSONObject();
        List<JSONObject> list = new ArrayList<>();
        for (int i = 0; specs != null && i < specs.length(); i++) {
            list.add(specs.getJSONObject(i));
            hits.put(specs.getJSONObject(i).getString("key"), new JSONArray());
        }
        int[] count = {0};
        boolean anyBlocked = false;
        for (AccessibilityWindowInfo w : ui.getWindows()) {
            boolean[] blocked = {false};
            AccessibilityNodeInfo root = rootOf(w, blocked);
            anyBlocked |= blocked[0];
            if (root != null) walk(root, w.getId(), "w" + w.getId(), new ArrayList<>(), list, hits, count, 0, refresh);
        }
        JSONObject res = new JSONObject();
        res.put("ok", true);
        res.put("hits", hits);
        res.put("fresh", cleared || refresh);
        res.put("how", useCache ? "cache" : cleared ? "clear" : "refresh");
        if (anyBlocked) res.put("blocked", true);
        return res;
    }

    private void walk(AccessibilityNodeInfo n, int win, String ref, List<String> anc, List<JSONObject> specs, JSONObject hits, int[] count, int depth, boolean refresh) throws Exception {
        if (++count[0] > MAX_NODES || depth > MAX_DEPTH) return;
        String sid = shortId(n.getViewIdResourceName());
        String text = n.getText() == null ? null : n.getText().toString();
        String desc = n.getContentDescription() == null ? null : n.getContentDescription().toString();
        for (JSONObject sp : specs) {
            // org.json returns the text "null" for a JSON null: read with str() (1.63B recheck: "id": null hid every name: element)
            String id = str(sp, "id"), name = str(sp, "name");
            // name: ignores case (Material buttons report "GREET" for "Greet"; [仮案-95]); the agent decides the final hit
            boolean hit = id != null ? id.equals(sid) : name != null && (name.equalsIgnoreCase(text) || name.equalsIgnoreCase(desc));
            if (!hit) continue;
            if (refresh) refreshTree(n, sp.optBoolean("deep", false), 0);
            JSONObject o = node(n, win, ref, new int[]{0}, 0, sp.optBoolean("deep", false));
            o.put("anc", new JSONArray(anc));
            hits.getJSONArray(sp.getString("key")).put(o);
        }
        int cc = n.getChildCount();
        List<String> next = anc;
        if (!sid.isEmpty()) { next = new ArrayList<>(anc); next.add(sid); }
        for (int i = 0; i < cc; i++) {
            AccessibilityNodeInfo c = n.getChild(i);
            if (c != null) walk(c, win, ref + "/" + i, next, specs, hits, count, depth + 1, refresh);
        }
    }

    // ---------------------------------------------------------------- act

    /** Resolves "w<window>/<i>/<j>..." to a node (null when the tree changed). */
    private AccessibilityNodeInfo resolve(String ref) {
        String[] parts = ref.split("/");
        if (parts.length == 0 || !parts[0].startsWith("w")) return null;
        int winId = Integer.parseInt(parts[0].substring(1));
        for (AccessibilityWindowInfo w : ui.getWindows()) {
            if (w.getId() != winId) continue;
            boolean[] blocked = {false};
            AccessibilityNodeInfo n = rootOf(w, blocked);
            for (int i = 1; n != null && i < parts.length; i++) {
                int idx = Integer.parseInt(parts[i]);
                n = idx < n.getChildCount() ? n.getChild(idx) : null;
            }
            return n;
        }
        return null;
    }

    /** act: {"ref","action":click|set_text,"value","max_up"} -> {"performed","via_ancestor"?,"error"?}. Accessibility actions only. */
    private JSONObject act(JSONObject req) throws Exception {
        clearCache();
        JSONObject o = new JSONObject();
        o.put("ok", true);
        AccessibilityNodeInfo n = resolve(req.getString("ref"));
        if (n == null) {
            o.put("performed", false);
            o.put("error", "element changed before the action (stale reference)");
            return o;
        }
        String action = req.getString("action");
        boolean performed;
        switch (action) {
            case "click": {
                int maxUp = req.optInt("max_up", 0), up = 0;
                AccessibilityNodeInfo target = n;
                while (!target.isClickable() && up < maxUp && target.getParent() != null) { target = target.getParent(); up++; }
                if (!target.isClickable()) { target = n; up = 0; }   // nothing clickable within max_up: try the element itself and report
                performed = target.performAction(AccessibilityNodeInfo.ACTION_CLICK);
                if (performed && up > 0) o.put("via_ancestor", up);
                break;
            }
            case "set_text": {
                Bundle b = new Bundle();
                b.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE, req.optString("value", ""));
                performed = n.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT, b);
                break;
            }
            default:
                o.put("error", "unknown action " + action);
                performed = false;
        }
        o.put("performed", performed);
        return o;
    }
}
