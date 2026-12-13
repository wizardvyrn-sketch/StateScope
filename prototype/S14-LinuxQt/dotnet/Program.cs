// S-14（C#）: S-13 の読み手を Qt（PySide6）の対象に当てる。Qt の accessible id は objectName を親からつないだ「a.b.c.btnNew」なので最後の区切りで当てる。
// 押すのは操作の名前で選ぶ（Qt は Press / Toggle、GTK は click）。Tmds.DBus.Protocol（MIT）だけを使う。
// 手順は probe_atspi.py と同じ: 対象を見つける → 要素を accessible id で探す → 押す（Action）・入れる（EditableText）・読む（名前・状態・Text）。
using System.Diagnostics;
using System.Text.Json;
using Tmds.DBus.Protocol;

string appName = args.Length > 0 ? args[0] : "qt_target";
const int SENSITIVE = 24, SHOWING = 25;   // AtspiStateType
void Log(object o) => Console.WriteLine(JsonSerializer.Serialize(o, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

// 1. セッションのバスから AT-SPI のバスの場所を聞く
var session = DBusConnection.Session;
await session.ConnectAsync();
string address = await Call(session, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress", null, null, (m, _) => m.GetBodyReader().ReadString());
var a11y = new DBusConnection(address);
await a11y.ConnectAsync();
Log(new { step = "a11y-bus", ok = true });

// 2. 対象のアプリ
var sw = Stopwatch.StartNew();
Node? app = null;
while (app is null && sw.ElapsedMilliseconds < 10000)
{
    var kids = await Children(new Node("org.a11y.atspi.Registry", "/org/a11y/atspi/accessible/root"));
    if (Environment.GetEnvironmentVariable("S13_DEBUG") == "1")
    {
        Log(new { kids = kids.Select(k => k.Bus + " " + k.Path).ToArray() });
        Log(new { grandkids = (await Children(kids[0])).Count });
        string role = await Call(a11y, kids[0].Bus, kids[0].Path, "org.a11y.atspi.Accessible", "GetRoleName", null, null, (m, _) => m.GetBodyReader().ReadString());
        Log(new { role });
        Log(new { child0 = await Call(a11y, kids[0].Bus, kids[0].Path, "org.a11y.atspi.Accessible", "GetChildAtIndex", "i", (ref MessageWriter w) => w.WriteInt32(0), (m, _) => { var r = m.GetBodyReader(); r.AlignStruct(); return r.ReadString() + " " + r.ReadObjectPathAsString(); }) });
    }
    foreach (var c in kids)
        if ((await Name(c)).Contains(appName)) app = c;
    if (app is null) await Task.Delay(200);
}
Log(new { step = "find-app", ok = app is not null });
if (app is null) return 2;

var t = Stopwatch.StartNew();
var tree = await Walk(app);
Log(new { step = "walk", nodes = tree.Count, ms = t.ElapsedMilliseconds });

Log(new { step = "click btnNew", ok = await Click("btnNew") });
var reach = await WaitFor(async () => await ById("txtName") is not null);
Log(new { step = "reach Editing", ok = reach.ok, ms = reach.ms, btnSubmitEnabled = await Enabled("btnSubmit") });
Log(new { step = "type txtName", ok = await TypeText("txtName", "テスト 太郎") });
reach = await WaitFor(async () => await Enabled("btnSubmit") == true);
Log(new { step = "btnSubmit enabled", ok = reach.ok, ms = reach.ms });
Log(new { step = "click btnSubmit", ok = await Click("btnSubmit") });
string number = "";
reach = await WaitFor(async () => (number = await TextOf("lblNumber")).StartsWith('A'));
Log(new { step = "reach Sent", ok = reach.ok, ms = reach.ms, number });
// エラーのダイアログ: 名前に '!' を入れて登録
await Click("btnHome");
await WaitFor(async () => await ById("btnNew") is not null);
await Click("btnNew");
await WaitFor(async () => await ById("txtName") is not null);
Log(new { step = "error: type", ok = await TypeText("txtName", "鈴木!一郎") });
await WaitFor(async () => await Enabled("btnSubmit") == true);
Log(new { step = "error: submit", ok = await Click("btnSubmit") });
if (Environment.GetEnvironmentVariable("S14_DEBUG") == "1")
{
    await Task.Delay(800);
    foreach (var top in await Children(app))
        Log(new { top = top.Path, role = await Call(a11y, top.Bus, top.Path, "org.a11y.atspi.Accessible", "GetRoleName", null, null, (m, _) => m.GetBodyReader().ReadString()), name = await Name(top) });
}
string dialog = "";
reach = await WaitFor(async () =>
{
    foreach (var top in await Children(app))
    {
        // 役割は数で比べる: GetRoleName は道具の文字（Qt は "alert message"、libatspi の名前は "alert"）
        uint role = await Call(a11y, top.Bus, top.Path, "org.a11y.atspi.Accessible", "GetRole", null, null, (m, _) => m.GetBodyReader().ReadUInt32());
        if (role is 2 /* ALERT */ or 16 /* DIALOG */ && Has(await States(top), SHOWING)) { dialog = $"role {role} '{await Name(top)}' id={await Id(top)}"; return true; }
    }
    return false;
});
Log(new { step = "error dialog", ok = reach.ok, ms = reach.ms, dialog });
return 0;

// ---- AT-SPI の呼び出し
Task<T> Call<T>(DBusConnection conn, string dest, string path, string iface, string member, string? sig, BodyWriter? body, MessageValueReader<T> reader)
{
    return conn.CallMethodAsync(Build(conn, dest, path, iface, member, sig, body), reader, null);
}

// 書き手は await をまたいで持てない（ref struct）ので、同期の関数でメッセージにする。Dispose はしない（CreateMessage が持ち主を移す）
static MessageBuffer Build(DBusConnection conn, string dest, string path, string iface, string member, string? sig, BodyWriter? body)
{
    var w = conn.GetMessageWriter();
    w.WriteMethodCallHeader(dest, path, iface, member, sig, MessageFlags.None);
    body?.Invoke(ref w);   // MessageWriter は構造体: 値で渡すと写しに書かれ、本体の長さが合わずバスに切られる
    return w.CreateMessage();
}

async Task<List<Node>> Children(Node n) => await Call(a11y, n.Bus, n.Path, "org.a11y.atspi.Accessible", "GetChildren", null, null, (m, _) =>
{
    var r = m.GetBodyReader();
    var list = new List<Node>();
    var end = r.ReadArrayStart(DBusType.Struct);
    while (r.HasNext(end)) { r.AlignStruct(); list.Add(new Node(r.ReadString(), r.ReadObjectPathAsString())); }
    return list;
});

async Task<string> Prop(Node n, string iface, string prop)
{
    try
    {
        return await Call(a11y, n.Bus, n.Path, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString(iface); w.WriteString(prop); },
            (m, _) => { var v = m.GetBodyReader().ReadVariantValue(); return v.Type switch { VariantValueType.String => v.GetString(), VariantValueType.Int32 => v.GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture), _ => v.ToString() }; });
    }
    catch (DBusErrorReplyException) { return ""; }
}

Task<string> Name(Node n) => Prop(n, "org.a11y.atspi.Accessible", "Name");
Task<string> Id(Node n) => Prop(n, "org.a11y.atspi.Accessible", "AccessibleId");

async Task<uint[]> States(Node n) => await Call(a11y, n.Bus, n.Path, "org.a11y.atspi.Accessible", "GetState", null, null, (m, _) =>
{
    var r = m.GetBodyReader();
    var end = r.ReadArrayStart(DBusType.UInt32);
    var s = new List<uint>();
    while (r.HasNext(end)) s.Add(r.ReadUInt32());
    return s.ToArray();
});

static string Last(string id) { int i = id.LastIndexOf('.'); return i < 0 ? id : id[(i + 1)..]; }
static bool Has(uint[] states, int bit) => (states[bit / 32] & (1u << (bit % 32))) != 0;

async Task<List<Node>> Walk(Node root)
{
    var all = new List<Node> { root };
    for (int i = 0; i < all.Count; i++) all.AddRange(await Children(all[i]));
    return all;
}

async Task<Node?> ById(string id)
{
    foreach (var n in await Walk(app!))
        if (Last(await Id(n)) == id && Has(await States(n), SHOWING)) return n;
    return null;
}

async Task<bool?> Enabled(string id) => await ById(id) is { } n ? Has(await States(n), SENSITIVE) : null;

async Task<bool> Click(string id)
{
    if (await ById(id) is not { } n) return false;
    int count = int.Parse(await Prop(n, "org.a11y.atspi.Action", "NActions") is { Length: > 0 } c ? c : "0");
    for (int i = 0; i < count; i++)
    {
        int k = i;
        string an = await Call(a11y, n.Bus, n.Path, "org.a11y.atspi.Action", "GetName", "i", (ref MessageWriter w) => w.WriteInt32(k), (m, _) => m.GetBodyReader().ReadString());
        if (an is "Press" or "press" or "click" or "activate")
            return await Call(a11y, n.Bus, n.Path, "org.a11y.atspi.Action", "DoAction", "i", (ref MessageWriter w) => w.WriteInt32(k), (m, _) => m.GetBodyReader().ReadBool());
    }
    return false;
}

async Task<bool> TypeText(string id, string text)
{
    if (await ById(id) is not { } n) return false;
    return await Call(a11y, n.Bus, n.Path, "org.a11y.atspi.EditableText", "SetTextContents", "s", (ref MessageWriter w) => w.WriteString(text), (m, _) => m.GetBodyReader().ReadBool());
}

async Task<string> TextOf(string id) => await ById(id) is { } n ? await Name(n) : "";

async Task<(bool ok, long ms)> WaitFor(Func<Task<bool>> pred, int timeoutMs = 3000)
{
    var w = Stopwatch.StartNew();
    while (w.ElapsedMilliseconds < timeoutMs) { if (await pred()) return (true, w.ElapsedMilliseconds); await Task.Delay(50); }
    return (false, w.ElapsedMilliseconds);
}

record Node(string Bus, string Path);
delegate void BodyWriter(ref MessageWriter w);
