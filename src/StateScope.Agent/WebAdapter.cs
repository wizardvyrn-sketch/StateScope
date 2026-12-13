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

    private const string ReaderScript = """
        ({ keys, css, all }) => {
          const cache = {}, many = {};
          const selOf = (name) => css[name] || `[data-testid="${name}"], #${CSS.escape(name)}`;
          const find = (name) => {
            if (name in cache) return cache[name];
            return cache[name] = document.querySelector(selOf(name));
          };
          const findAll = (name) => many[name] || (many[name] = Array.from(document.querySelectorAll(selOf(name))));
          const items = (el) => el.tagName === 'SELECT'
            ? Array.from(el.options).map(o => o.textContent.trim())
            : Array.from(el.children).map(c => c.textContent.trim());
          const visible = (el) => !!(el.offsetWidth || el.offsetHeight || el.getClientRects().length);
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
        _css = config.Screens.Elements.Where(p => p.Value.Css is not null).ToDictionary(p => p.Key, p => p.Value.Css!);
        _all = config.Screens.Elements.Where(p => p.Value.All).Select(p => p.Key).ToList();
    }

    private readonly List<string> _all;

    /// <summary>1.51A: browser: chromium のとき使う Chromium の実行ファイル(エージェントの PC の環境変数)。</summary>
    public const string ChromiumEnv = "STATESCOPE_CHROMIUM";

    public async Task<JsonNode?> LaunchAsync(LaunchDef? overrideLaunch = null)
    {
        var launch = _config.Launch ?? throw new InvalidOperationException("no launch settings");
        await CloseAsync();
        _closing = false;
        _jsProbe.Clear();
        _pw ??= await Playwright.CreateAsync();
        string browser = launch.Browser ?? "msedge";
        var opts = new BrowserTypeLaunchOptions { Headless = launch.Headless };
        if (browser == "firefox") _browser = await _pw.Firefox.LaunchAsync(opts);
        else if (browser == "chromium")
        {
            // 1.51A(Linux 対応 L-1): Playwright の Chromium(Linux には Edge・Chrome が無いことが多い)。
            // 取り込み先が網で止まる環境(クラウドなど)では、入っている Chromium を環境変数 STATESCOPE_CHROMIUM で指す(PC ごとの場所なので定義には書かない)
            if (Environment.GetEnvironmentVariable(ChromiumEnv) is { Length: > 0 } exe) opts.ExecutablePath = exe;
            _browser = await _pw.Chromium.LaunchAsync(opts);
        }
        else
        {
            opts.Channel = browser; // msedge / chrome: 端末にインストールされた通常版(U-8)
            _browser = await _pw.Chromium.LaunchAsync(opts);
        }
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
        return new JsonObject { ["browser"] = $"{browser} {_browser.Version}" };
    }

    /// <summary>ブラウザは Playwright が起動したものだけを操作する。借りるものは無い。</summary>
    public Task<JsonNode?> AttachAsync() =>
        throw new InvalidOperationException("attach is not supported for web terminals (the browser is always started by the agent)");

    private const string CountScript = """
        ({ names, css }) => {
          const out = {};
          for (const name of names) {
            const sel = css[name] || `[data-testid="${name}"], #${CSS.escape(name)}`;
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
        var css = elements.Where(p => p.Value.Css is not null).ToDictionary(p => p.Key, p => p.Value.Css!);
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
        var r = await page.EvaluateAsync<JsonElement>(ReaderScript, new { keys, css = okCss, all });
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
                var r = page.EvaluateAsync<JsonElement>(ReaderScript, new { keys = _keys, css = _css, all = _all }).WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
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
