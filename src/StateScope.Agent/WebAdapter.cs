using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Playwright;
using StateScope.Core.Definitions;
using StateScope.Core.Judging;
using StateScope.Core.Protocol;

namespace StateScope.Agent;

/// <summary>
/// Web のアダプタ(Playwright .NET)。Chrome / Edge は端末にインストールされた通常版を使い(U-8)、版を起動結果に返す。
/// 参照要素は、ページの中で1回の評価でまとめて読む。DOM の変化は MutationObserver からの呼び出しで知らせてもらう。
/// プローブ(JS 版)は window.StateProbe として差し込む(ExposeFunction、U-4)。ダイアログ(alert など)は記録してから閉じる。
/// </summary>
sealed class WebAdapter : IAdapter
{
    private const string InitScript = """
        (() => {
          const call = (m) => { try { window.__statescopeProbe(JSON.stringify(m)); } catch (e) {} };
          window.StateProbe = {
            screen: (id) => call({ screen: id ?? null }),
            report: (key, value) => call({ key, value: value ?? null }),
            event: (name, data) => call({ event: name, data: data ?? null }),
          };
          let pending = false;
          const notify = () => {
            if (pending) return;
            pending = true;
            setTimeout(() => { pending = false; try { window.__statescopeChanged(); } catch (e) {} }, 20);
          };
          const start = () => new MutationObserver(notify).observe(document, { subtree: true, childList: true, attributes: true, characterData: true });
          if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start); else start();
          document.addEventListener('input', notify, true);
        })();
        """;

    /// <summary>
    /// 1.68A([仮案-101]): 表(table、role=grid / table)の行とセル。行は番号・名前(最初の列の文字)・列のセルの文字の条件・選ばれている行(aria-selected)。
    /// 規則は Core の <see cref="ItemPick"/> と同じ(複数当たれば誤り)。返すのは { el } か { error }。
    /// </summary>
    private const string TableScript = """
        // 要素の名前で引くときは、渡された表の自分の項目だけを見る(空の表は配列で届くことがあり、map・find などの名前が組み込みの関数に当たる。1.68B)
        const own = (o, k) => o != null && Object.prototype.hasOwnProperty.call(o, k) ? o[k] : undefined;
        const ss = (() => {
          const text = (e) => (e.textContent || '').replace(/\s+/g, ' ').trim();
          const cellsOf = (r) => r.cells ? Array.from(r.cells) : Array.from(r.querySelectorAll('[role=gridcell],[role=cell],[role=columnheader],[role=rowheader]'));
          const isHead = (r) => { const c = cellsOf(r); return (r.parentElement && r.parentElement.tagName === 'THEAD') || (c.length > 0 && c.every(x => x.tagName === 'TH' && x.scope !== 'row' || x.getAttribute('role') === 'columnheader')); };
          const isTable = (t) => t.tagName === 'TABLE' || ['grid', 'table', 'treegrid'].includes(t.getAttribute('role'));
          const rowsOf = (t) => (t.tagName === 'TABLE' ? Array.from(t.rows) : Array.from(t.querySelectorAll('[role=row]')));
          // 1.69A: 閉じた <details> の中(見出しは別)。大きさは残っていることがあるが、画面にも、窓の UI Automation にも出ない
          const folded = (e) => {
            for (let d = e.parentElement && e.parentElement.closest('details:not([open])'); d; d = d.parentElement && d.parentElement.closest('details:not([open])')) {
              const s = d.querySelector(':scope > summary');
              if (!s || !s.contains(e)) return true;
            }
            return false;
          };
          const shown = (e) => !!(e.offsetWidth || e.offsetHeight || e.getClientRects().length) && !folded(e);
          const matches = (p, s) => p.kind === 'equal' ? s === p.value : p.kind === 'contains' ? s.includes(p.value) : new RegExp(p.value, 'u').test(s);
          const pick = (p, texts) => {
            const hits = texts.map((s, i) => s !== null && matches(p, s) ? i : -1).filter(i => i >= 0);
            const list = (xs) => xs.slice(0, 5).map(x => `'${x}'`).join(', ') + (xs.length > 5 ? ', …' : '');
            if (hits.length === 1 || (hits.length > 1 && p.kind === 'equal' && !p.column)) return { i: hits[0] };
            return { error: hits.length > 1 ? `${hits.length} items match ${p.shown} (one is needed): ${list(hits.map(i => texts[i]))}` : `no item matches ${p.shown}${texts.length ? '; items: ' + list(texts.map(x => x ?? '')) : ' (it has no items)'}` };
          };
          const colOf = (t, name) => {
            if (/^\d+$/.test(name)) return +name;
            const h = rowsOf(t).find(isHead);
            return h ? cellsOf(h).map(text).indexOf(name) : -1;
          };
          const rowOf = (t, p) => {
            if (!isTable(t)) return { error: 'not a table' };
            const rows = rowsOf(t).filter(r => !isHead(r));
            if (p.kind === 'selected') { const s = rows.filter(r => r.getAttribute('aria-selected') === 'true'); return s.length === 1 ? { el: s[0] } : { error: `${s.length} rows are selected (one is needed)` }; }
            if (p.number !== null) return rows[p.number] ? { el: rows[p.number] } : { error: `no row ${p.number} (${rows.length} rows)` };
            const c = p.column ? colOf(t, p.column) : 0;
            if (c < 0) return { error: `no column '${p.column}'` };
            const r = pick(p, rows.map(x => { const e = cellsOf(x)[c]; return e ? text(e) : null; }));
            return r.error ? r : { el: rows[r.i] };
          };
          const cellOf = (t, p, column) => {
            const r = rowOf(t, p); if (r.error) return r;
            const c = colOf(t, column); if (c < 0) return { error: `no column '${column}'` };
            const e = cellsOf(r.el)[c]; return e ? { el: e } : { error: `the row has no column '${column}'` };
          };
          return { text, isTable, rowsOf, isHead, cellsOf, folded, shown, pick, rowOf, cellOf };
        })();
        """;

    private const string ReaderScript = "({ keys, css, all, cells }) => {\n" + TableScript + """
          const cache = new Map(), many = new Map();
          const selOf = (name) => own(css, name) || `[data-testid="${name}"], #${CSS.escape(name)}`;
          const find = (name) => {
            if (cache.has(name)) return cache.get(name);
            const base = document.querySelector(selOf(name));
            const cell = own(cells, name);
            const el = cell && base ? (ss.cellOf(base, cell.row, cell.column).el || null) : cell ? null : base; // 1.68A: 表の中のセル
            const got = el && ss.folded(el) ? null : el; // 1.69A: 閉じた折りたたみの中は、無いものとして読む
            cache.set(name, got);
            return got;
          };
          const findAll = (name) => { if (!many.has(name)) many.set(name, Array.from(document.querySelectorAll(selOf(name))).filter(e => !ss.folded(e))); return many.get(name); };
          const items = (el) => ss.isTable(el)
            ? ss.rowsOf(el).filter(r => !ss.isHead(r)).map(r => ss.text(ss.cellsOf(r)[0] || r)) // 1.68A: 表は行の名前(最初の列)
            : el.tagName === 'SELECT'
            ? Array.from(el.options).map(o => o.textContent.trim())
            : Array.from(el.children).map(c => c.textContent.trim());
          const visible = ss.shown;
          const out = {};
          for (const key of keys) {
            const i = key.lastIndexOf('.');
            const el = find(key.slice(0, i));
            const attr = key.slice(i + 1);
            let v = null;
            const name = key.slice(0, i);
            if (all && all.includes(name) && (attr === 'items' || attr === 'count' || attr === 'exists')) {
              // 1.19A(G-1): 当たったすべての要素
              const els = findAll(name);
              out[key] = attr === 'items' ? els.map(e => e.textContent.trim()) : attr === 'count' ? els.length : els.some(visible);
              continue;
            }
            if (attr === 'exists') v = !!el && visible(el);
            else if (el) {
              switch (attr) {
                case 'visible': v = visible(el); break;
                case 'enabled': v = !el.disabled; break;
                case 'text': v = el.textContent.trim(); break;
                case 'value':
                  if (el.type === 'password') v = el.value ? 'filled' : 'empty';
                  else if (el.tagName === 'INPUT' || el.tagName === 'TEXTAREA' || el.tagName === 'SELECT') v = el.value;
                  else v = el.textContent.trim();
                  break;
                case 'checked': v = !!el.checked; break;
                case 'count': v = items(el).length; break;
                case 'items': v = items(el); break;
                case 'selected': v = el.tagName === 'SELECT' ? (el.selectedOptions[0]?.textContent.trim() ?? null) : null; break;
                case 'selectedItems': v = el.tagName === 'SELECT' ? Array.from(el.selectedOptions, o => o.textContent.trim()) : null; break; // 1.38A(W-2)
                case 'covered': {
                  // 1.25A(G-13): 中心の点で一番上にあるものが、この要素でも子孫でもない [仮案-51]
                  if (!visible(el)) { v = false; break; }
                  const r = el.getBoundingClientRect();
                  const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
                  v = !!hit && hit !== el && !el.contains(hit);
                  break;
                }
              }
            }
            out[key] = v;
          }
          return { title: document.title, url: location.href, values: out };
        }
        """;

    /// <summary>1.25A(G-13): 操作が終わらなかった理由(要素が無い・見えない・無効・覆われている)。覆うものはタグ・id・クラスと短い文字。</summary>
    private const string WhyScript = """
        (sel) => {
          let el;
          try { el = document.querySelector(sel); } catch { return ''; }
          if (!el) return 'not found';
          for (let d = el.parentElement && el.parentElement.closest('details:not([open])'); d; d = d.parentElement && d.parentElement.closest('details:not([open])')) {
            const s = d.querySelector(':scope > summary');
            if (!s || !s.contains(el)) return 'inside a closed <details>; expand it first';
          }
          if (!(el.offsetWidth || el.offsetHeight || el.getClientRects().length)) return 'not visible';
          if (el.disabled) return 'not enabled';
          const r = el.getBoundingClientRect();
          const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
          if (!hit || hit === el || el.contains(hit)) return '';
          const name = hit.tagName.toLowerCase() + (hit.id ? '#' + hit.id : '')
            + Array.from(hit.classList).slice(0, 2).map(c => '.' + c).join('');
          const text = hit.type === 'password' ? '' : (hit.textContent || '').replace(/\s+/g, ' ').trim();
          return { covered: name, text: text.length > 60 ? text.slice(0, 60) + '…' : text };
        }
        """;

    private readonly TerminalConfig _config;
    private readonly IReadOnlyList<string> _masks;
    private readonly ConcurrentQueue<string> _transient = new();
    private readonly ProbeState _jsProbe = new();
    private readonly List<string> _keys;
    private readonly Dictionary<string, string> _css;
    private IPlaywright? _pw;
    private IBrowser? _browser;
    private IPage? _page;
    private volatile string _state = "notStarted";
    private volatile string? _dialog;
    private bool _closing;

    public event Action? Changed;

    /// <summary>JS のプローブはパイプを通らないので、プロセスで結びつける必要がない。</summary>
    public int? ProcessId => null;

    public WebAdapter(TerminalConfig config)
    {
        _config = config;
        _masks = config.Screens.Masks ?? Masks.Default;
        _keys = config.Watch.Where(k => k.Contains('.')).ToList();
        _css = config.Screens.Elements.Where(p => p.Value.WebSelector is not null).ToDictionary(p => p.Key, p => p.Value.WebSelector!);
        _all = config.Screens.Elements.Where(p => p.Value.All).Select(p => p.Key).ToList();
    }

    private readonly List<string> _all;

    /// <summary>1.68A: 表のセルの要素(行の決まっているもの)を、ページの中の規則に渡す形で。</summary>
    private static Dictionary<string, object> Cells(IEnumerable<KeyValuePair<string, ElementDef>> elements) =>
        elements.Where(p => p.Value.Cell is { Row.Length: > 0 }).ToDictionary(p => p.Key, p => (object)new { row = PickArg(p.Value.Cell!.Row), column = p.Value.Cell.Column });

    private static object PickArg(string row) => PickArg(ItemPick.Of(row), ItemPick.Parse(row) is null && int.TryParse(row, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n) ? n : null);

    private static object PickArg(ItemPick p, int? number = null) => new { kind = p.Kind, value = p.Value, column = p.Column, number, shown = p.ToString() };

    /// <summary>1.51A: browser: chromium のとき使う Chromium の実行ファイル(エージェントの PC の環境変数)。</summary>
    public const string ChromiumEnv = "STATESCOPE_CHROMIUM";

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var launch = _config.Launch ?? throw new InvalidOperationException("no launch settings");
        await CloseAsync();
        _closing = false;
        _jsProbe.Clear();
        string browser = launch.Browser ?? "msedge";
        var opts = new BrowserTypeLaunchOptions { Headless = launch.Headless };
        if (browser == "chromium")
        {
            // 1.51A(Linux 対応 L-1): Playwright の Chromium(Linux には Edge・Chrome が無いことが多い)。
            // 取り込み先が網で止まる環境(クラウドなど)では、入っている Chromium を環境変数 STATESCOPE_CHROMIUM で指す(PC ごとの場所なので定義には書かない)
            if (Environment.GetEnvironmentVariable(ChromiumEnv) is { Length: > 0 } exe) opts.ExecutablePath = exe;
        }
        else if (browser != "firefox") opts.Channel = browser; // msedge / chrome: 端末にインストールされた通常版(U-8)
        (_browser, var driverRestarted) = await StartBrowserAsync(browser == "firefox", opts);
        _browser.Disconnected += (_, _) => { _state = _closing ? "closed" : "exited"; Changed?.Invoke(); };
        // 1.23A(P-6): 言語と時間帯を固定できる(画面の文字が OS の言語で変わらないように)
        var context = await _browser.NewContextAsync(new BrowserNewContextOptions
        {
            ViewportSize = new ViewportSize { Width = 900, Height = 700 },
            Locale = launch.Locale,
            TimezoneId = launch.Timezone,
        });
        await context.ExposeFunctionAsync<string>("__statescopeProbe", json =>
        {
            try { if (JsonNode.Parse(json) is JsonObject o) _jsProbe.Apply(o); } catch { }
            Changed?.Invoke();
        });
        await context.ExposeFunctionAsync("__statescopeChanged", () => Changed?.Invoke());
        await context.AddInitScriptAsync(InitScript);
        _page = await context.NewPageAsync();
        _page.Crash += (_, _) => { _state = "crashed"; Changed?.Invoke(); };
        _page.Dialog += async (_, d) =>
        {
            var id = ScreenResolver.DialogId(_config.Screens.Dialogs, d.Message);
            _dialog = id;
            if (id is not null) _transient.Enqueue(id);
            Changed?.Invoke();
            await Task.Delay(300); // 記録されるまで少し残してから閉じる
            try { await d.DismissAsync(); } catch { }
            _dialog = null;
            Changed?.Invoke();
        };
        _state = "starting";
        var ready = Duration.Parse(launch.Ready, TimeSpan.FromSeconds(30));
        await _page.GotoAsync(launch.Url!, new PageGotoOptions { Timeout = (float)ready.TotalMilliseconds });
        _state = "running";
        var started = new JsonObject { ["browser"] = $"{browser} {_browser.Version}" };
        if (driverRestarted is not null) started["driverRestarted"] = driverRestarted;
        return started;
    }

    /// <summary>
    /// ブラウザーを起動する。1.69B: Playwright のドライバー(node のプロセス)が終わっていると、同じ IPlaywright では何度起動しても失敗する。
    /// 失敗したときにドライバーが応えなければ、作り直して 1 回だけやり直し、その理由を返す(起動の記録とログに残す)。
    /// ドライバーが応えるなら別の原因なので、やり直さない。
    /// </summary>
    private async Task<(IBrowser Browser, string? DriverRestarted)> StartBrowserAsync(bool firefox, BrowserTypeLaunchOptions opts)
    {
        async Task<IBrowser> Start()
        {
            _pw ??= await Playwright.CreateAsync();
            return await (firefox ? _pw.Firefox : _pw.Chromium).LaunchAsync(opts);
        }
        try { return (await Start(), null); }
        catch (Exception e) when (e is PlaywrightException or IOException or ObjectDisposedException)
        {
            if (_pw is not null && await DriverAnswersAsync(_pw)) throw; // _pw が無い: ドライバーを作る途中で終わった
            string why = e.Message.Split('\n')[0].Trim();
            AgentLog.Info($"{_config.Name}: the browser driver had ended ({why}); starting a new one and launching again");
            try { _pw?.Dispose(); } catch { }
            _pw = null;
            try { return (await Start(), why); }
            catch (Exception again) when (again is PlaywrightException or IOException)
            {
                throw new InvalidOperationException($"{again.Message} (launched again with a new browser driver; the first failure: {why})", again);
            }
        }
    }

    /// <summary>ドライバーが生きているか。ブラウザーの要らない呼び出しを 1 往復させる。</summary>
    private static async Task<bool> DriverAnswersAsync(IPlaywright pw)
    {
        try
        {
            var probe = await pw.APIRequest.NewContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await probe.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            return true;
        }
        catch { return false; }
    }

    /// <summary>ブラウザは Playwright が起動したものだけを操作する。借りるものは無い。</summary>
    public Task<JsonNode?> AttachAsync() =>
        throw new InvalidOperationException("attach is not supported for web terminals (the browser is always started by the agent)");

    private const string CountScript = """
        ({ names, css }) => {
          const out = {};
          for (const name of names) {
            const sel = (css != null && Object.prototype.hasOwnProperty.call(css, name) ? css[name] : null) || `[data-testid="${name}"], #${CSS.escape(name)}`;
            try { out[name] = { count: document.querySelectorAll(sel).length }; }
            catch (e) { out[name] = { count: 0, error: String(e && e.message || e) }; }
          }
          return out;
        }
        """;

    /// <summary>渡した定義で要素を数え、値を読む(statescope check)。CSS の書き方の誤りは誤りとして返す。</summary>
    public async Task<InspectResult> InspectAsync(InspectRequest request, ProbeState probe)
    {
        var page = _page;
        var (probeScreen, probeValues) = _jsProbe.Snapshot();
        if (page is null || _state != "running") return new InspectResult { Process = _state };
        var probeElements = ProbeState.Elements(probeValues);
        var elements = request.Elements.Where(p => !probeElements.Contains(p.Key)).ToDictionary(); // プローブが申告する要素は探さない(1.32A)
        var css = elements.Where(p => p.Value.WebSelector is not null).ToDictionary(p => p.Key, p => p.Value.WebSelector!);
        var counts = await page.EvaluateAsync<JsonElement>(CountScript, new { names = elements.Keys.ToList(), css });
        var matches = new Dictionary<string, ElementMatch>(StringComparer.Ordinal);
        foreach (var p in counts.EnumerateObject().Where(p => !p.Name.StartsWith('$')))
            matches[p.Name] = new ElementMatch
            {
                Count = p.Value.GetProperty("count").GetInt32(),
                Error = p.Value.TryGetProperty("error", out var err) ? err.GetString() : null,
            };
        // 書き方の誤りがある CSS は値の読み取りから外す(querySelector が例外を出し、全部の値が読めなくなるため)
        var okCss = css.Where(c => matches.GetValueOrDefault(c.Key)?.Error is null).ToDictionary(c => c.Key, c => c.Value);
        var keys = request.Keys.Where(k => k.Contains('.') && !probeElements.Contains(k[..k.LastIndexOf('.')]) && matches.GetValueOrDefault(k[..k.LastIndexOf('.')])?.Error is null).ToList();
        var all = elements.Where(p => p.Value.All).Select(p => p.Key).ToList();
        var r = await page.EvaluateAsync<JsonElement>(ReaderScript, new { keys, css = okCss, all, cells = Cells(elements) });
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var p in r.GetProperty("values").EnumerateObject().Where(p => !p.Name.StartsWith('$')))
            values[p.Name] = TerminalRuntime.Mask(JsonNode.Parse(p.Value.GetRawText()), Element(p.Name));
        foreach (var (k, v) in probeValues) if (request.Keys.Contains(k)) values[k] = TerminalRuntime.Mask(v, _masks);
        return new InspectResult
        {
            Process = _state,
            Title = r.GetProperty("title").GetString(),
            Url = r.GetProperty("url").GetString(),
            Dialog = _dialog,
            ProbeScreen = probeScreen,
            Values = values,
            Matches = matches,
            ProbeElements = [.. probeElements.Order(StringComparer.Ordinal)],
        };
    }

    public async Task CloseAsync()
    {
        _closing = true;
        var b = _browser;
        _browser = null;
        _page = null;
        if (b is not null)
        {
            try { await b.CloseAsync(); } catch { }
            _state = "closed";
        }
    }

    public List<(DateTimeOffset Time, string Name, JsonObject? Data)> DrainProbeEvents() => _jsProbe.DrainEvents();

    public Observation Observe(ProbeState probe)
    {
        var values = new Dictionary<string, JsonNode?>(StringComparer.Ordinal) { ["process.state"] = _state };
        var (probeScreen, probeValues) = _jsProbe.Snapshot();
        var page = _page;
        if (page is null || _state != "running") return new Observation(null, null, values);

        string? title = null, url = null;
        if (_dialog is null) // alert が出ている間はページの評価が止まるので読まない(前の値のまま)
        {
            try
            {
                var r = page.EvaluateAsync<JsonElement>(ReaderScript, new { keys = _keys, css = _css, all = _all, cells = Cells(_config.Screens.Elements) }).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
                title = r.GetProperty("title").GetString();
                url = r.GetProperty("url").GetString();
                if (!_loggedShape) { _loggedShape = true; AgentLog.Info($"{_config.Name}: reader returned {r.GetRawText().Length} chars, keys: {string.Join(",", r.GetProperty("values").EnumerateObject().Select(p => p.Name))}"); }
                foreach (var p in r.GetProperty("values").EnumerateObject().Where(p => !p.Name.StartsWith('$'))) // Playwright が付ける $id などは除く
                    values[p.Name] = TerminalRuntime.Mask(JsonNode.Parse(p.Value.GetRawText()), Element(p.Name));
            }
            catch (Exception e) when (e is PlaywrightException or TimeoutException)
            {
                return new Observation(null, _dialog, values); // 遷移中など
            }
        }
        foreach (var (k, v) in probeValues) if (_config.Watch.Contains(k)) values[k] = TerminalRuntime.Mask(v, _masks);
        string? screen = probeScreen ?? ScreenResolver.Resolve(_config.Screens.Screens, title, url,
            k => values.TryGetValue(k + ".exists", out var v) && v?.GetValue<bool>() == true);
        return new Observation(screen, _dialog, values);
    }

    private bool _loggedShape;

    private IReadOnlyList<string> Element(string key)
    {
        int dot = key.LastIndexOf('.');
        var name = dot < 0 ? key : key[..dot];
        return _config.Screens.Elements.GetValueOrDefault(name)?.Mask is { } m ? _masks.Concat(m).ToList() : _masks;
    }

    /// <summary>
    /// 操作する。要素が操作できるようになるまで Playwright に待たせる(上限 wait、1.36A で settings.actWait から。0 でも 100ms は待つ)。
    /// Playwright は待った時間を返さないので、待った時間は 0 を返す。
    /// </summary>
    public async Task<ActResult> ActAsync(string action, string key, string? text, TimeSpan wait)
    {
        var page = _page ?? throw new InvalidOperationException("browser is not running");
        var sw = System.Diagnostics.Stopwatch.StartNew(); // 1.41A(N-1): Playwright は探すと呼ぶを分けないので、全体を callMs に
        if (action is "goto" or "reload")
        {
            // 1.23A(P-6): 行き先は launch.url と同じオリジンだけ(エージェント自身が確かめる、[仮案-50])
            try
            {
                if (action == "reload") await page.ReloadAsync(new PageReloadOptions { Timeout = 10000 });
                else
                {
                    var (url, error) = WebNavigation.Resolve(page.Url, _config.Launch?.Url ?? "", text ?? "");
                    if (url is null) throw new InvalidOperationException(error);
                    await page.GotoAsync(url.AbsoluteUri, new PageGotoOptions { Timeout = 10000 });
                }
            }
            catch (TimeoutException)
            {
                throw new InvalidOperationException($"{action}: the page did not load within 10s");
            }
            Changed?.Invoke();
            return new ActResult(0, CallMs: (int)sw.ElapsedMilliseconds);
        }
        float limit = (float)Math.Max(wait.TotalMilliseconds, 100);
        // 1.68A: 表のセル・行、条件での選択、<select> でない一覧(role=combobox / listbox)
        var (name, row) = ItemPick.SplitKey(key);
        var cell = _config.Screens.Elements.GetValueOrDefault(name)?.Cell;
        if (action is "expand" or "collapse")
        {
            await ExpandAsync(page, action == "expand", name, cell is not null, limit);
            return new ActResult(0, CallMs: (int)sw.ElapsedMilliseconds);
        }
        if (cell is not null || (action == "select" && await NeedsPickAsync(page, _css.GetValueOrDefault(name) ?? $"[data-testid=\"{name}\"], #{name}", text)))
        {
            await PickActAsync(page, action, name, cell is null ? null : new { row = row is null ? PickArg(cell.Row) : PickArg(row), column = cell.Column }, text, limit, sw);
            return new ActResult(0, CallMs: (int)sw.ElapsedMilliseconds);
        }
        var sel = _css.GetValueOrDefault(key) ?? $"[data-testid=\"{key}\"], #{key}";
        var loc = page.Locator(sel).First;
        try
        {
            switch (action)
            {
                case "click": await loc.ClickAsync(new LocatorClickOptions { Timeout = limit }); break;
                case "type": await loc.FillAsync(text ?? "", new LocatorFillOptions { Timeout = limit }); break;
                case "select": await loc.SelectOptionAsync(new SelectOptionValue { Label = text }, new LocatorSelectOptionOptions { Timeout = limit }); break;
                default: throw new ArgumentException($"unknown action '{action}'");
            }
        }
        catch (TimeoutException)
        {
            var why = await WhyAsync(page, sel);
            throw new InvalidOperationException($"element not found or not operable: {key}" + (why.Length > 0 ? $" ({why})" : ""));
        }
        return new ActResult(0, CallMs: (int)sw.ElapsedMilliseconds);
    }

    /// <summary>
    /// 1.69A([仮案-102]): 開く・閉じる。&lt;details&gt; か見出し(&lt;summary&gt;)は open、ほかは aria-expanded を見て、違うときだけ押す(窓の UIA と同じで、もう開いていれば何もしない)。
    /// どちらも無い要素は開閉の状態が分からないので断る(押してしまうと、開いているものを閉じるかもしれない)。
    /// </summary>
    private async Task ExpandAsync(IPage page, bool open, string name, bool cell, float limit)
    {
        var what = open ? "expand" : "collapse";
        if (cell) throw new InvalidOperationException($"{what} does not work on a table cell on web terminals: {name}");
        var sel = _css.GetValueOrDefault(name) ?? $"[data-testid=\"{name}\"], #{name}";
        var loc = page.Locator(sel).First;
        try
        {
            await loc.WaitForAsync(new LocatorWaitForOptions { Timeout = limit });
            var now = await loc.EvaluateAsync<string>("""
                (e) => {
                  const d = e.tagName === 'DETAILS' ? e : e.tagName === 'SUMMARY' && e.parentElement && e.parentElement.tagName === 'DETAILS' ? e.parentElement : null;
                  if (d) return d.open ? 'open' : 'closed';
                  const a = e.getAttribute('aria-expanded');
                  return a === 'true' ? 'open' : a === 'false' ? 'closed' : 'unknown';
                }
                """);
            if (now == "unknown") throw new InvalidOperationException($"cannot {what} {name}: it is not <details>, its <summary>, or an element with aria-expanded (use click)");
            if (now == (open ? "open" : "closed")) return;
            var isDetails = await loc.EvaluateAsync<bool>("(e) => e.tagName === 'DETAILS'");
            await (isDetails ? loc.Locator(":scope > summary").First : loc).ClickAsync(new LocatorClickOptions { Timeout = limit });
        }
        catch (TimeoutException)
        {
            var why = await WhyAsync(page, sel);
            throw new InvalidOperationException($"element not found or not operable: {name}" + (why.Length > 0 ? $" ({why})" : ""));
        }
    }

    /// <summary>名前での &lt;select&gt; の選択(前からの動き)でないもの: 条件で選ぶ、&lt;select&gt; でない要素。</summary>
    private static async Task<bool> NeedsPickAsync(IPage page, string sel, string? text) =>
        ItemPick.Parse(text) is not null || await page.EvaluateAsync<bool>("(s) => { const e = document.querySelector(s); return !!e && e.tagName !== 'SELECT'; }", sel);

    /// <summary>
    /// 操作する相手を決める。cell があれば表のセル(押す・入力・選ぶのは、セルの中の最初の見える部品。無ければセル自身)。
    /// select では、選ぶ項目: &lt;select&gt; は項目の番号、表は行、ほかは開いた一覧の項目(role=option。閉じていれば open で要素自身を返し、押してから探し直す)。
    /// </summary>
    private const string TargetScript = "({ sel, cell, action, item }) => {\n" + TableScript + """

          let el = document.querySelector(sel);
          if (!el) return { error: 'element not found' };
          if (cell) {
            const c = ss.cellOf(el, cell.row, cell.column);
            if (c.error) return c;
            const inner = action === 'type' ? 'input,textarea' : action === 'select' ? 'select,[role=combobox],[role=listbox]' : 'button,a[href],input,[role=button],[role=checkbox],[role=link]';
            el = Array.from(c.el.querySelectorAll(inner)).find(ss.shown) || c.el;
          }
          if (action !== 'select') return { el };
          if (el.tagName === 'SELECT') {
            const r = ss.pick(item, Array.from(el.options).map(ss.text));
            return r.error ? r : { el, index: r.i };
          }
          if (ss.isTable(el)) return ss.rowOf(el, item);
          if (item.column) return { error: 'column needs a table' };
          const owned = (el.getAttribute('aria-controls') || el.getAttribute('aria-owns') || '').split(/\s+/).filter(Boolean).map(id => document.getElementById(id)).filter(Boolean);
          const lists = el.getAttribute('role') === 'listbox' ? [el] : owned.length ? owned : [el];
          const options = lists.flatMap(l => Array.from(l.querySelectorAll('[role=option]'))).filter(ss.shown);
          if (options.length === 0) return { el, open: true, error: 'no open list (role=option)' };
          const r = ss.pick(item, options.map(ss.text));
          return r.error ? r : { el: options[r.i] };
        }
        """;

    private async Task PickActAsync(IPage page, string action, string name, object? cell, string? text, float limit, System.Diagnostics.Stopwatch sw)
    {
        var sel = _css.GetValueOrDefault(name) ?? $"[data-testid=\"{name}\"], #{name}";
        var item = action == "select" ? PickArg(ItemPick.Of(text ?? "")) : null;
        bool opened = false;
        while (true)
        {
            await using var r = await page.EvaluateHandleAsync(TargetScript, new { sel, cell, action, item });
            var info = await r.EvaluateAsync<JsonElement>("(x) => ({ error: x.error ?? null, open: !!x.open, index: x.index ?? -1 })");
            var error = info.GetProperty("error").GetString();
            float left = Math.Max(limit - sw.ElapsedMilliseconds, 100);
            try
            {
                if (error is null || (info.GetProperty("open").GetBoolean() && !opened))
                {
                    await using var h = await r.GetPropertyAsync("el");
                    var target = h.AsElement() ?? throw new InvalidOperationException($"element not found: {name}");
                    if (error is not null) { opened = true; await target.ClickAsync(new ElementHandleClickOptions { Timeout = left }); continue; } // 閉じた一覧を開いて探し直す
                    if (info.GetProperty("index").GetInt32() is >= 0 and var index) await target.SelectOptionAsync(new SelectOptionValue { Index = index }, new ElementHandleSelectOptionOptions { Timeout = left });
                    else if (action == "type") await target.FillAsync(text ?? "", new ElementHandleFillOptions { Timeout = left });
                    else await target.ClickAsync(new ElementHandleClickOptions { Timeout = left });
                    return;
                }
            }
            catch (TimeoutException) { throw new InvalidOperationException($"element not found or not operable: {name}"); }
            // 描き直しで要素が入れ替わった: 期限まで探し直す
            catch (PlaywrightException e) when (e.Message.Contains("not attached", StringComparison.Ordinal) && sw.ElapsedMilliseconds < limit) { }
            if (error is not null && sw.ElapsedMilliseconds >= limit) throw new InvalidOperationException($"{action} {name}: {Masks.Apply(error, _masks)}");
            await Task.Delay(50);
        }
    }

    /// <summary>1.25A(G-13): 操作が終わらなかった理由。分からなければ空(理由を調べる失敗で、元の誤りを隠さない)。</summary>
    private async Task<string> WhyAsync(IPage page, string sel)
    {
        try
        {
            var r = await page.EvaluateAsync<JsonElement>(WhyScript, sel).WaitAsync(TimeSpan.FromSeconds(2));
            if (r.ValueKind == JsonValueKind.String) return r.GetString() ?? "";
            if (r.ValueKind != JsonValueKind.Object) return "";
            var name = r.GetProperty("covered").GetString() ?? "";
            var text = Masks.Apply(r.GetProperty("text").GetString() ?? "", _masks);
            return text.Length > 0 ? $"covered by {name} \"{text}\"" : $"covered by {name}";
        }
        catch (Exception e) when (e is PlaywrightException or TimeoutException or InvalidOperationException or KeyNotFoundException)
        {
            return "";
        }
    }

    public async Task<JsonNode?> ScreenshotAsync()
    {
        var images = new JsonArray();
        if (_page is { } p)
        {
            var png = await p.ScreenshotAsync();
            images.Add(new JsonObject { ["title"] = await p.TitleAsync(), ["png"] = Convert.ToBase64String(png) });
        }
        return new JsonObject { ["images"] = images };
    }

    public async Task<JsonNode?> TreeAsync()
    {
        if (_page is not { } p) return new JsonObject();
        var aria = await p.Locator("body").AriaSnapshotAsync();
        return new JsonObject { ["url"] = p.Url, ["title"] = await p.TitleAsync(), ["aria"] = Masks.Apply(aria, _masks) };
    }

    public List<string> DrainTransientDialogs()
    {
        var list = new List<string>();
        while (_transient.TryDequeue(out var d)) list.Add(d);
        return list;
    }

    public List<LogLine> DrainLogs() => [];

    public void Dispose()
    {
        try { CloseAsync().Wait(5000); } catch { }
        _pw?.Dispose();
    }
}
