using StateScope.Core.Accessibility;
using Tmds.DBus.Protocol;

namespace StateScope.Agent;

/// <summary>
/// 1.52A(Linux 対応 L-2、spec 03 §3.1.5): AT-SPI の D-Bus を直接呼ぶ(Tmds.DBus.Protocol、MIT。libatspi〔LGPL〕は使わない)。
/// セッションのバスの <c>org.a11y.Bus.GetAddress</c> で AT-SPI のバスの場所を聞き、そこへつなぐ。
/// 試作 S-13・S-14 の罠: MessageWriter は構造体なので ref で渡す(値で渡すと本体の長さが合わずバスに切られる)。役割は名前でなく数で読む。
/// </summary>
sealed class AtspiBus : IAsyncDisposable
{
    private const string Accessible = "org.a11y.atspi.Accessible";
    private readonly DBusConnection _a11y;
    private readonly Dictionary<string, int> _pidOf = new(StringComparer.Ordinal);

    private AtspiBus(DBusConnection a11y) => _a11y = a11y;

    public static async Task<AtspiBus> ConnectAsync()
    {
        string address;
        try
        {
            var session = DBusConnection.Session;
            await session.ConnectAsync();
            address = await Call(session, "org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress", null, null, (m, _) => m.GetBodyReader().ReadString());
        }
        catch (Exception e) when (e is DBusExceptionBase or InvalidOperationException or ArgumentException)
        {
            throw new InvalidOperationException($"no accessibility bus ({e.Message}); run inside a desktop session, or start dbus-run-session and at-spi-bus-launcher (scripts/linux-session.sh)");
        }
        var a11y = new DBusConnection(address);
        await a11y.ConnectAsync();
        return new AtspiBus(a11y);
    }

    private delegate void BodyWriter(ref MessageWriter w);

    private static MessageBuffer Build(DBusConnection conn, string dest, string path, string iface, string member, string? sig, BodyWriter? body)
    {
        var w = conn.GetMessageWriter();
        w.WriteMethodCallHeader(dest, path, iface, member, sig, MessageFlags.None);
        body?.Invoke(ref w);
        return w.CreateMessage();
    }

    private static Task<T> Call<T>(DBusConnection conn, string dest, string path, string iface, string member, string? sig, BodyWriter? body, MessageValueReader<T> reader) =>
        conn.CallMethodAsync(Build(conn, dest, path, iface, member, sig, body), reader, null);

    private Task<T> Call<T>(string reference, string iface, string member, string? sig, BodyWriter? body, MessageValueReader<T> reader)
    {
        var (bus, path) = Split(reference);
        return Call(_a11y, bus, path, iface, member, sig, body, reader);
    }

    public static string Ref(string bus, string path) => bus + "|" + path;
    private static (string, string) Split(string reference) { int i = reference.IndexOf('|'); return (reference[..i], reference[(i + 1)..]); }

    /// <summary>レジストリに出ているアプリ(参照)。</summary>
    public Task<List<string>> AppsAsync() => ChildrenAsync(Ref("org.a11y.atspi.Registry", "/org/a11y/atspi/accessible/root"));

    public Task<List<string>> ChildrenAsync(string reference) => Call(reference, Accessible, "GetChildren", null, null, (m, _) =>
    {
        var r = m.GetBodyReader();
        var list = new List<string>();
        var end = r.ReadArrayStart(DBusType.Struct);
        while (r.HasNext(end)) { r.AlignStruct(); list.Add(Ref(r.ReadString(), r.ReadObjectPathAsString())); }
        return list;
    });

    /// <summary>アプリのプロセスの ID(バスの名前の持ち主。対象のプロセスのアプリだけを操作するため)。</summary>
    public async Task<int> PidOfAsync(string appRef)
    {
        var (bus, _) = Split(appRef);
        lock (_pidOf) if (_pidOf.TryGetValue(bus, out var cached)) return cached;
        int pid = (int)await Call(_a11y, "org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetConnectionUnixProcessID", "s",
            (ref MessageWriter w) => w.WriteString(bus), (m, _) => m.GetBodyReader().ReadUInt32());
        lock (_pidOf) _pidOf[bus] = pid;
        return pid;
    }

    private async Task<string> PropStringAsync(string reference, string iface, string prop)
    {
        try
        {
            return await Call(reference, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString(iface); w.WriteString(prop); },
                (m, _) => { var v = m.GetBodyReader().ReadVariantValue(); return v.Type == VariantValueType.String ? v.GetString() : ""; });
        }
        catch (DBusErrorReplyException) { return ""; }
    }

    private async Task<double?> ValueAsync(string reference)
    {
        try
        {
            return await Call(reference, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString("org.a11y.atspi.Value"); w.WriteString("CurrentValue"); },
                (m, _) => { var v = m.GetBodyReader().ReadVariantValue(); return v.Type == VariantValueType.Double ? v.GetDouble() : (double?)null; });
        }
        catch (DBusErrorReplyException) { return null; }
    }

    private Task<int> RoleAsync(string reference) => Call(reference, Accessible, "GetRole", null, null, (m, _) => (int)m.GetBodyReader().ReadUInt32());

    private Task<uint[]> StatesAsync(string reference) => Call(reference, Accessible, "GetState", null, null, (m, _) =>
    {
        var r = m.GetBodyReader();
        var end = r.ReadArrayStart(DBusType.UInt32);
        var s = new List<uint>();
        while (r.HasNext(end)) s.Add(r.ReadUInt32());
        return s.ToArray();
    });

    private async Task<string?> TextAsync(string reference)
    {
        try
        {
            return await Call(reference, "org.a11y.atspi.Text", "GetText", "ii", (ref MessageWriter w) => { w.WriteInt32(0); w.WriteInt32(-1); },
                (m, _) => m.GetBodyReader().ReadString());
        }
        catch (DBusErrorReplyException) { return null; }
    }

    /// <summary>
    /// 木の写しを作る。表示中でない枝の下は読まない(Qt の QStackedWidget の隠れたページなど。読む数を減らす)。
    /// ただしコンボ・一覧の項目は、閉じていても items を数えるため、項目の役割の子は読む。上限 <paramref name="maxNodes"/> 個。
    /// 1.57A(試作 S-16): **幅優先で、段ごとにその段の全部の要素への呼び出しを並べて投げる**(往復を待つ回数が段の数になる。2〜4 倍速い)。
    /// 上限は浅い段から使う(深さ優先では、大きな表のスクロールの外のセルが上限を使い切り、表の後ろの要素を取り逃した)。
    /// </summary>
    public async Task<AxNode> SnapshotAsync(string reference, int maxNodes = 3000)
    {
        var nodes = new Dictionary<string, AxNode>(StringComparer.Ordinal);
        var kids = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var level = new List<string> { reference };
        int count = 0, depth = 0;
        while (level.Count > 0 && count < maxNodes)
        {
            if (count + level.Count > maxNodes) level = level.Take(maxNodes - count).ToList();
            count += level.Count;
            var read = await Task.WhenAll(level.Select(NodeAsync));
            var expand = new List<string>();
            foreach (var n in read)
            {
                nodes[n.Ref] = n;
                if (n.Showing || depth == 0 || n.Role is AxRole.List or AxRole.ComboBox) expand.Add(n.Ref);
            }
            var lists = await Task.WhenAll(expand.Select(async r => (Ref: r, Children: await ChildrenAsync(r))));
            var next = new List<string>();
            foreach (var (r, children) in lists)
            {
                var fresh = children.Where(c => !nodes.ContainsKey(c) && !kids.ContainsKey(c)).ToList();   // 同じ参照を 2 度読まない(輪にしない)
                kids[r] = fresh;
                next.AddRange(fresh);
            }
            level = next.Distinct(StringComparer.Ordinal).ToList();
            depth++;
        }
        AxNode Build(string r) => nodes[r] with
        {
            Children = kids.TryGetValue(r, out var l) ? l.Where(nodes.ContainsKey).Select(Build).ToList() : [],
        };
        return Build(reference);

        async Task<AxNode> NodeAsync(string r)
        {
            var roleT = RoleAsync(r);
            var statesT = StatesAsync(r);
            var idT = PropStringAsync(r, Accessible, "AccessibleId");
            var nameT = PropStringAsync(r, Accessible, "Name");
            await Task.WhenAll(roleT, statesT, idT, nameT);
            int role = roleT.Result;
            string? text = AxRole.IsTextInput(role) && role != AxRole.PasswordText ? await TextAsync(r) : null;
            if (role == AxRole.PasswordText) text = await TextAsync(r) is { Length: > 0 } ? "*" : "";   // 中身は持たない(入力あり / なしだけ)
            double? value = role is AxRole.Slider or AxRole.SpinButton ? await ValueAsync(r) : null;
            return new AxNode(r, idT.Result, nameT.Result, role, statesT.Result, text, value, []);
        }
    }

    /// <summary>操作の名前の一覧(Action インターフェース)。無ければ空。</summary>
    public async Task<List<string>> ActionNamesAsync(string reference)
    {
        try
        {
            int n = await Call(reference, "org.freedesktop.DBus.Properties", "Get", "ss", (ref MessageWriter w) => { w.WriteString("org.a11y.atspi.Action"); w.WriteString("NActions"); },
                (m, _) => { var v = m.GetBodyReader().ReadVariantValue(); return v.Type == VariantValueType.Int32 ? v.GetInt32() : 0; });
            var names = new List<string>();
            for (int i = 0; i < n; i++)
            {
                int k = i;
                names.Add(await Call(reference, "org.a11y.atspi.Action", "GetName", "i", (ref MessageWriter w) => w.WriteInt32(k), (m, _) => m.GetBodyReader().ReadString()));
            }
            return names;
        }
        catch (DBusErrorReplyException) { return []; }
    }

    public Task<bool> DoActionAsync(string reference, int index) =>
        Call(reference, "org.a11y.atspi.Action", "DoAction", "i", (ref MessageWriter w) => w.WriteInt32(index), (m, _) => m.GetBodyReader().ReadBool());

    public Task<bool> SetTextAsync(string reference, string text) =>
        Call(reference, "org.a11y.atspi.EditableText", "SetTextContents", "s", (ref MessageWriter w) => w.WriteString(text), (m, _) => m.GetBodyReader().ReadBool());

    public Task<bool> SelectChildAsync(string containerRef, int index) =>
        Call(containerRef, "org.a11y.atspi.Selection", "SelectChild", "i", (ref MessageWriter w) => w.WriteInt32(index), (m, _) => m.GetBodyReader().ReadBool());

    public ValueTask DisposeAsync()
    {
        _a11y.Dispose();
        return ValueTask.CompletedTask;
    }
}
