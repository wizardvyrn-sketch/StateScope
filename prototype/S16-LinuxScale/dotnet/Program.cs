// S-16: 使い方
//   S16 tree <pid>            木を出す(役割・id・名前・状態・操作の名前)
//   S16 bench <pid> <回数>    木の写しの時間と要素の数、要素を使い回したときの時間(id が btn の要素 10 個の GetState + Name)、Collection の有無
//   S16 press <pid> <id の最後の区切り> [文字]   その要素を押す(文字があれば入れる)、0.5 秒後に木を出す
using System.Diagnostics;
using StateScope.Core.Accessibility;
using S16;
using Tmds.DBus.Protocol;

string mode = args[0]; int pid = int.Parse(args[1]);
await using var bus = await AtspiBus.ConnectAsync();
string? app = null;
foreach (var a in await bus.AppsAsync())
{
    try { if (await bus.PidOfAsync(a) == pid) { app = a; break; } } catch (DBusExceptionBase) { }
}
if (app is null) { Console.WriteLine($"no AT-SPI application for pid {pid}"); return 1; }

switch (mode)
{
    case "tree":
    {
        var sw = Stopwatch.StartNew();
        var t = await bus.SnapshotAsync(app);
        Console.WriteLine($"snapshot {Count(t)} nodes in {sw.ElapsedMilliseconds} ms");
        await Print(t, 0);
        break;
    }
    case "bench":
    {
        int n = int.Parse(args[2]);
        AxNode? tree = null;
        var times = new List<long>();
        for (int i = 0; i < n; i++)
        {
            var sw = Stopwatch.StartNew();
            tree = await bus.SnapshotAsync(app);
            times.Add(sw.ElapsedMilliseconds);
        }
        int total = Count(tree!);
        var full = await bus.SnapshotAsync(app, int.MaxValue);
        Console.WriteLine($"btn0 in limited snapshot: {All(tree!).Any(x => x.Id.EndsWith(".btn0"))}; showing nodes {All(full).Count(x => x.Showing)} of {Count(full)}; roles {string.Join(" ", All(full).GroupBy(x => x.Role).OrderByDescending(g => g.Count()).Take(4).Select(g => $"{g.Key}x{g.Count()}"))}");
        Console.WriteLine($"snapshot (limit 3000): {total} nodes, ms {string.Join(" ", times)} (median {times.Order().ElementAt(times.Count / 2)}); without limit {Count(full)} nodes");
        // 要素を使い回す: 見つけた参照の状態と名前だけ読む
        var picked = All(full).Where(x => x.Id.Split('.')[^1].StartsWith("btn") || x.Id.EndsWith("grid")).Take(10).ToList();
        var reuse = new List<long>();
        for (int i = 0; i < n; i++)
        {
            var sw = Stopwatch.StartNew();
            await Task.WhenAll(picked.Select(async p => { await bus.StatesAsync(p.Ref); await bus.PropStringAsync(p.Ref, "org.a11y.atspi.Accessible", "Name"); }));
            reuse.Add(sw.ElapsedMilliseconds);
        }
        Console.WriteLine($"reuse {picked.Count} elements (GetState + Name): ms {string.Join(" ", reuse)}");
        // 1 回の D-Bus の往復
        var rt = Stopwatch.StartNew();
        for (int i = 0; i < 100; i++) await bus.RoleAsync(app);
        Console.WriteLine($"round trip: {rt.Elapsed.TotalMilliseconds / 100:F2} ms");
        var ifaces = await bus.Call(app, "org.a11y.atspi.Accessible", "GetInterfaces", null, null, (m, _) => { var r = m.GetBodyReader(); var end = r.ReadArrayStart(DBusType.String); var l = new List<string>(); while (r.HasNext(end)) l.Add(r.ReadString()); return l; });
        AxNode? win = full.Children.FirstOrDefault();
        var winIfaces = win is null ? [] : await bus.Call(win.Ref, "org.a11y.atspi.Accessible", "GetInterfaces", null, null, (m, _) => { var r = m.GetBodyReader(); var end = r.ReadArrayStart(DBusType.String); var l = new List<string>(); while (r.HasNext(end)) l.Add(r.ReadString()); return l; });
        // 幅優先・段ごとに並べて投げる写し(案)
        var par = new List<long>(); int pn = 0; bool pbtn = false;
        for (int i = 0; i < n; i++)
        {
            var sw = Stopwatch.StartNew();
            var pt = await ParallelSnapshot(bus, app, 3000);
            par.Add(sw.ElapsedMilliseconds); pn = Count(pt); pbtn = All(pt).Any(x => x.Id.EndsWith(".btn0"));
        }
        Console.WriteLine($"parallel BFS snapshot (limit 3000): {pn} nodes, btn0 found {pbtn}, ms {string.Join(" ", par)}");
        // Collection.GetMatches: 表示中(SHOWING)の子孫の参照を 1 回の呼び出しで(Qt の中でたどる)
        foreach (bool showingOnly in new[] { true, false })
        {
            var gm = new List<long>(); int got = 0;
            for (int i = 0; i < n; i++)
            {
                var sw = Stopwatch.StartNew();
                var refs = await GetMatches(bus, win!.Ref, showingOnly);
                gm.Add(sw.ElapsedMilliseconds); got = refs.Count;
            }
            Console.WriteLine($"GetMatches(showing only={showingOnly}): {got} refs, ms {string.Join(" ", gm)}");
        }
        // 参照ごとの id(参照は変わらないので覚えておける)を読む時間
        var all = await GetMatches(bus, win!.Ref, true);
        var idsw = Stopwatch.StartNew();
        await Task.WhenAll(all.Select(r => bus.PropStringAsync(r, "org.a11y.atspi.Accessible", "AccessibleId")));
        Console.WriteLine($"ids of {all.Count} refs (parallel): {idsw.ElapsedMilliseconds} ms");
        Console.WriteLine($"app interfaces: {string.Join(",", ifaces.Select(s => s.Replace("org.a11y.atspi.", "")))}; window: {string.Join(",", winIfaces.Select(s => s.Replace("org.a11y.atspi.", "")))}");
        break;
    }
    case "press":
    {
        var t = await bus.SnapshotAsync(app);
        var hit = All(t).FirstOrDefault(x => x.Id.Split('.')[^1] == args[2] || x.Name == args[2]);
        if (hit is null) { Console.WriteLine($"no element {args[2]}"); return 1; }
        if (args.Length > 3) Console.WriteLine($"set text: {await bus.SetTextAsync(hit.Ref, args[3])}");
        else
        {
            var names = await bus.ActionNamesAsync(hit.Ref);
            Console.WriteLine($"actions of {args[2]}: [{string.Join(", ", names)}]");
            if (names.Count > 0) Console.WriteLine($"do {names[0]}: {await bus.DoActionAsync(hit.Ref, 0)}");
        }
        await Task.Delay(500);
        var after = await bus.SnapshotAsync(app);
        Console.WriteLine($"after: {Count(after)} nodes");
        await Print(after, 0);
        break;
    }
}
return 0;

static int Count(AxNode n) => 1 + n.Children.Sum(Count);
static IEnumerable<AxNode> All(AxNode n) => new[] { n }.Concat(n.Children.SelectMany(All));

async Task Print(AxNode n, int depth)
{
    var acts = n.Children.Count == 0 || n.Role is AxRole.PushButton ? await bus.ActionNamesAsync(n.Ref) : [];
    string st = $"{(n.Showing ? "S" : "-")}{(n.Sensitive ? "E" : "-")}";
    Console.WriteLine($"{new string(' ', depth * 2)}role {n.Role} id '{n.Id}' name '{n.Name}' {st}{(n.Text is null ? "" : $" text '{n.Text}'")}{(acts.Count > 0 ? $" actions [{string.Join(",", acts)}]" : "")}");
    if (depth < 12) foreach (var c in n.Children) await Print(c, depth + 1);
}

static async Task<List<string>> GetMatches(AtspiBus bus, string reference, bool showingOnly)
{
    // MatchRule (aiia{ss}iaiiasib): 状態の集合と照合の種類(ALL = 1)・属性(なし)・役割(なし)・インターフェース(なし)・反転なし
    uint showing = 1u << (25 - 0);   // AT-SPI の状態 SHOWING = 25 → 1 つ目の 32 ビットの 25 番目のビット
    return await bus.Call(reference, "org.a11y.atspi.Collection", "GetMatches", "(aiia{ss}iaiiasib)uib", (ref MessageWriter w) =>
    {
        w.WriteStructureStart();
        var a = w.WriteArrayStart(DBusType.Int32); w.WriteInt32(showingOnly ? (int)showing : 0); w.WriteInt32(0); w.WriteArrayEnd(a);
        w.WriteInt32(1);
        var d = w.WriteDictionaryStart(); w.WriteDictionaryEnd(d);
        w.WriteInt32(1);
        var r = w.WriteArrayStart(DBusType.Int32); w.WriteArrayEnd(r);
        w.WriteInt32(1);
        var f = w.WriteArrayStart(DBusType.String); w.WriteArrayEnd(f);
        w.WriteInt32(1);
        w.WriteBool(false);
        w.WriteUInt32(0);      // sortby: canonical
        w.WriteInt32(0);       // count: 0 = 全部
        w.WriteBool(true);     // traverse: 子孫まで
    }, (m, _) =>
    {
        var rd = m.GetBodyReader();
        var list = new List<string>();
        var end = rd.ReadArrayStart(DBusType.Struct);
        while (rd.HasNext(end)) { rd.AlignStruct(); list.Add(AtspiBus.Ref(rd.ReadString(), rd.ReadObjectPathAsString())); }
        return list;
    });
}

static async Task<AxNode> ParallelSnapshot(AtspiBus bus, string root, int maxNodes)
{
    // 段ごとに: その段の全部の要素の役割・状態・id・名前を一度に投げ、表示中の要素の子の一覧を一度に投げる。上限は浅い段から
    var info = new Dictionary<string, (int Role, uint[] States, string Id, string Name)>();
    var kids = new Dictionary<string, List<string>>();
    var level = new List<string> { root };
    int count = 0, depth = 0;
    while (level.Count > 0 && count < maxNodes)
    {
        if (count + level.Count > maxNodes) level = level.Take(maxNodes - count).ToList();
        count += level.Count;
        var got = await Task.WhenAll(level.Select(async r =>
        {
            var role = bus.RoleAsync(r); var st = bus.StatesAsync(r);
            var id = bus.PropStringAsync(r, "org.a11y.atspi.Accessible", "AccessibleId"); var nm = bus.PropStringAsync(r, "org.a11y.atspi.Accessible", "Name");
            await Task.WhenAll(role, st, id, nm);
            return (r, role.Result, st.Result, id.Result, nm.Result);
        }));
        foreach (var g in got) info[g.r] = (g.Item2, g.Item3, g.Item4, g.Item5);
        var expand = got.Where(g => depth == 0 || (g.Item3.Length > 0 && (g.Item3[0] & (1u << 25)) != 0) || g.Item2 is AxRole.List or AxRole.ComboBox).Select(g => g.r).ToList();
        var lists = await Task.WhenAll(expand.Select(async r => (r, await bus.ChildrenAsync(r))));
        var next = new List<string>();
        foreach (var (r, l) in lists) { kids[r] = l; next.AddRange(l); }
        level = next; depth++;
    }
    AxNode Build(string r) => new(r, info[r].Id, info[r].Name, info[r].Role, info[r].States, null, null,
        kids.TryGetValue(r, out var l) ? l.Where(info.ContainsKey).Select(Build).ToList() : []);
    return Build(root);
}
