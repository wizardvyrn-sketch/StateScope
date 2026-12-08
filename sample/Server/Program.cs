using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Sample;

// サンプルの受付・呼出システムのサーバー。
// 使い方: Sample.Server [--urls http://localhost:5080] [--db sample.db] [--log logs/server.jsonl] [--bugs a,b]
Bugs.Init(args);
string dbPath = Path.GetFullPath(Bugs.Arg(args, "--db", "sample.db"));
string logPath = Path.GetFullPath(Bugs.Arg(args, "--log", Path.Combine("logs", "server.jsonl")));

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
    WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot"),
});
builder.WebHost.UseUrls(Bugs.Arg(args, "--urls", "http://localhost:5080"));
builder.Logging.ClearProviders();
builder.Logging.AddProvider(new JsonFileLoggerProvider(logPath));
builder.Logging.SetMinimumLevel(LogLevel.Information);
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
builder.Services.AddSignalR();
bool freshDb = !File.Exists(dbPath);
builder.Services.AddSingleton(new TicketStore(dbPath));
builder.Services.AddSingleton(new JobStore(dbPath, clearFiles: freshDb));
builder.Services.AddSingleton<Notifier>();

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Sample.Server");
log.LogInformation("server started (bugs: {Bugs})", string.Join(",", Bugs.Active));

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapHub<TicketHub>("/hub");

app.MapGet("/api/tickets", (TicketStore store) => store.List());

app.MapPost("/api/tickets", async (RegisterRequest req, TicketStore store, Notifier notify) =>
{
    var name = (req.Name ?? "").Trim();
    if (name.Length == 0) return Results.BadRequest(new { error = "name is required" });
    if (Bugs.On("name-exception") && name.Contains('!'))
        throw new InvalidOperationException($"failed to normalize name '{name}'");
    // バグ stale-notify: 登録の前に作った一覧を通知する(表示端末に新しい番号が出ない。次の変化まで食い違う)
    var stale = Bugs.On("stale-notify") ? store.List() : null;
    var t = store.Register(name, duplicate: Bugs.On("double-register"));
    log.LogInformation("registered {Number}", t.Number);
    await notify.Changed(stale);
    return Results.Ok(t);
});

app.MapPost("/api/call-next", async (TicketStore store, Notifier notify) =>
{
    bool consecutive = store.List().Any(x => x.Status == "called"); // 前に呼んだ番号がまだ呼出中
    var t = store.CallNext();
    if (t is null) return Results.NotFound(new { error = "no waiting ticket" });
    log.LogInformation("called {Number}", t.Number);
    // バグ recall-no-notify: 続けて呼び出したとき(前の呼出が残っているとき)は表示端末に通知しない
    if (!(Bugs.On("recall-no-notify") && consecutive)) await notify.Changed();
    return Results.Ok(t);
});

app.MapPost("/api/tickets/{number}/cancel", async (string number, TicketStore store, Notifier notify) =>
{
    if (!store.Cancel(number)) return Results.NotFound(new { error = $"{number} is not waiting" });
    log.LogInformation("canceled {Number}", number);
    if (!Bugs.On("cancel-no-notify")) await notify.Changed();
    return Results.Ok(new { number });
});

// 画像の切り出し(2026-12-08): 管理画面が画像を送り(依頼 J0001…)、切り出し端末が範囲を決めて切り出した PNG を返す。
// サーバーは受け取った画素が依頼した範囲の画素と一致するかを確かめて保存する。キャンセルされた依頼は保存しない
app.MapGet("/api/jobs", (JobStore jobs) => jobs.List());

app.MapPost("/api/jobs", async (SendRequest req, JobStore jobs, Notifier notify) =>
{
    var image = req.Image ?? "photo-a";
    if (!TestImage.Catalog.TryGetValue(image, out var size)) return Results.BadRequest(new { error = $"unknown image '{image}'" });
    var job = jobs.Create(image);
    log.LogInformation("image sent {Job} {Image} {W}x{H}", job.Job, image, size.W, size.H);
    await notify.JobSent(job);
    return Results.Ok(job);
});

app.MapGet("/api/jobs/{job}/image", async (string job, JobStore jobs) =>
{
    var j = jobs.Get(job);
    if (j is null) return Results.NotFound(new { error = $"{job} not found" });
    // バグ slow-image: 画像の転送を 4 秒遅らせる(端末に画像が出るまでの期限を超える)
    if (Bugs.On("slow-image")) await Task.Delay(4000);
    if (j.Status == "sent") jobs.SetStatus(job, "delivered");
    log.LogInformation("image delivered {Job}", job);
    return Results.File(TestImage.Png(j.Image), "image/png");
});

app.MapPost("/api/jobs/{job}/result", async (string job, int x, int y, int w, int h, HttpRequest http, JobStore jobs) =>
{
    var j = jobs.Get(job);
    if (j is null) return Results.NotFound(new { error = $"{job} not found" });
    if (j.Status is not ("sent" or "delivered")) return Results.Conflict(new { error = $"{job} is {j.Status}" });
    using var body = new MemoryStream();
    await http.Body.CopyToAsync(body);
    var png = body.ToArray();
    (int W, int H, byte[] Rgb) img;
    try { img = TestImage.Decode(png); }
    catch (Exception e) { log.LogError("crop rejected {Job}: {Reason}", job, e.Message); return Results.BadRequest(new { error = e.Message }); }
    bool match = img.W == w && img.H == h && TestImage.Matches(j.Image, x, y, w, h, img.Rgb);
    jobs.Save(job, x, y, img.W, img.H, match, png);
    log.LogInformation("crop saved {Job} {W}x{H} at {X},{Y} {Match}", job, img.W, img.H, x, y, match ? "match" : "mismatch");
    if (!match) log.LogError("crop does not match the requested range {Job} ({W}x{H} at {X},{Y})", job, w, h, x, y);
    return Results.Ok(jobs.Get(job));
});

app.MapPost("/api/jobs/{job}/cancel", (string job, JobStore jobs) =>
{
    var j = jobs.Get(job);
    if (j is null) return Results.NotFound(new { error = $"{job} not found" });
    if (j.Status is not ("sent" or "delivered")) return Results.Conflict(new { error = $"{job} is {j.Status}" });
    jobs.SetStatus(job, "canceled");
    log.LogInformation("crop canceled {Job}", job);
    return Results.Ok(jobs.Get(job));
});

app.MapPost("/api/reset", async (TicketStore store, JobStore jobs, Notifier notify) =>
{
    store.Reset();
    jobs.Reset();
    log.LogInformation("reset");
    await notify.Changed();
    return Results.Ok();
});

app.MapGet("/api/bugs", () => Bugs.Active);

app.Run();

public sealed record RegisterRequest(string? Name);

public sealed record SendRequest(string? Image);

/// <summary>切り出しの依頼。status: sent → delivered(端末が画像を取った) → saved / canceled。file: 保存した PNG が今あるか。</summary>
public sealed record CropJob(string Job, string Image, string Status, string? Size, string? At, bool? Match, bool File);

public sealed record Ticket(long Id, string Number, string Name, string Status);

public sealed class TicketHub : Hub;

/// <summary>端末へ最新の一覧を通知する。</summary>
public sealed class Notifier(IHubContext<TicketHub> hub, TicketStore store)
{
    public async Task Changed(List<Ticket>? list = null)
    {
        if (Bugs.On("slow-display"))
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(4000);
                await hub.Clients.All.SendAsync("changed", (list ?? store.List()));
            });
            return;
        }
        await hub.Clients.All.SendAsync("changed", (list ?? store.List()));
    }

    public Task JobSent(CropJob job) => hub.Clients.All.SendAsync("job", job);
}

/// <summary>切り出しの依頼の保存(同じ SQLite)。切り出した PNG は DB の隣の &lt;db&gt;.crops/ に置く。</summary>
public sealed class JobStore
{
    private readonly string _cs;
    private readonly string _dir;
    private readonly object _lock = new();

    public JobStore(string dbPath, bool clearFiles)
    {
        _dir = dbPath + ".crops";
        // DB を消して起動し直したとき(シナリオの reset-db)は、前の実行の画像も消す(同じ依頼の番号のファイルが残らないように)
        if (clearFiles && Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        Directory.CreateDirectory(_dir);
        _cs = new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString();
        Exec("CREATE TABLE IF NOT EXISTS jobs (id INTEGER PRIMARY KEY AUTOINCREMENT, job TEXT NOT NULL, image TEXT NOT NULL, status TEXT NOT NULL, " +
             "x INTEGER, y INTEGER, w INTEGER, h INTEGER, match INTEGER);");
    }

    public CropJob Create(string image)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO jobs (job, image, status) VALUES ('', $image, 'sent'); UPDATE jobs SET job = printf('J%04d', id) WHERE id = last_insert_rowid(); " +
                              "SELECT job FROM jobs WHERE id = last_insert_rowid();";
            cmd.Parameters.AddWithValue("$image", image);
            return Get((string)cmd.ExecuteScalar()!)!;
        }
    }

    public List<CropJob> List()
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT job, image, status, x, y, w, h, match FROM jobs ORDER BY id";
            using var r = cmd.ExecuteReader();
            var list = new List<CropJob>();
            while (r.Read())
            {
                string job = r.GetString(0);
                bool hasCrop = !r.IsDBNull(5);
                list.Add(new CropJob(job, r.GetString(1), r.GetString(2),
                    hasCrop ? $"{r.GetInt32(5)}x{r.GetInt32(6)}" : null,
                    hasCrop ? $"{r.GetInt32(3)},{r.GetInt32(4)}" : null,
                    hasCrop ? r.GetInt32(7) != 0 : null,
                    System.IO.File.Exists(FilePath(job))));
            }
            return list;
        }
    }

    public CropJob? Get(string job) => List().FirstOrDefault(j => j.Job == job);

    public void SetStatus(string job, string status) =>
        Exec("UPDATE jobs SET status = $s WHERE job = $j", ("$s", status), ("$j", job));

    public void Save(string job, int x, int y, int w, int h, bool match, byte[] png)
    {
        lock (_lock)
        {
            System.IO.File.WriteAllBytes(FilePath(job), png);
            Exec("UPDATE jobs SET status = 'saved', x = $x, y = $y, w = $w, h = $h, match = $m WHERE job = $j",
                ("$x", x), ("$y", y), ("$w", w), ("$h", h), ("$m", match ? 1 : 0), ("$j", job));
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            Exec("DELETE FROM jobs; DELETE FROM sqlite_sequence WHERE name = 'jobs';");
            foreach (var f in Directory.GetFiles(_dir)) System.IO.File.Delete(f);
        }
    }

    private string FilePath(string job) => Path.Combine(_dir, job + ".png");

    private void Exec(string sql, params (string Name, object Value)[] ps)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }
}

/// <summary>受付の保存(SQLite)。</summary>
public sealed class TicketStore
{
    private readonly string _cs;
    private readonly object _lock = new();

    public TicketStore(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        Exec("CREATE TABLE IF NOT EXISTS tickets (id INTEGER PRIMARY KEY AUTOINCREMENT, number TEXT NOT NULL, name TEXT NOT NULL, status TEXT NOT NULL);" +
             "CREATE TABLE IF NOT EXISTS counter (id INTEGER PRIMARY KEY CHECK (id = 1), value INTEGER NOT NULL);" +
             "INSERT OR IGNORE INTO counter (id, value) VALUES (1, 0);");
    }

    public List<Ticket> List()
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT id, number, name, status FROM tickets ORDER BY id";
            using var r = cmd.ExecuteReader();
            var list = new List<Ticket>();
            while (r.Read()) list.Add(new Ticket(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3)));
            return list;
        }
    }

    public Ticket Register(string name, bool duplicate)
    {
        if (Bugs.On("race-number")) return RegisterRacy(name);
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            long n = Scalar(c, "UPDATE counter SET value = value + 1 WHERE id = 1; SELECT value FROM counter WHERE id = 1;");
            string number = $"A{n:D4}";
            long id = Scalar(c, "INSERT INTO tickets (number, name, status) VALUES ($n, $name, 'waiting'); SELECT last_insert_rowid();", ("$n", number), ("$name", name));
            if (duplicate) Scalar(c, "INSERT INTO tickets (number, name, status) VALUES ($n, $name, 'waiting'); SELECT last_insert_rowid();", ("$n", number), ("$name", name));
            tx.Commit();
            return new Ticket(id, number, name, "waiting");
        }
    }

    /// <summary>バグ race-number: 番号を読んでから書くまでがロックの外で 0.3 秒あく。同時の登録が同じ番号になる。</summary>
    private Ticket RegisterRacy(string name)
    {
        long n;
        lock (_lock)
        {
            using var c = Open();
            n = Scalar(c, "SELECT value FROM counter WHERE id = 1;") + 1;
        }
        Thread.Sleep(300);
        lock (_lock)
        {
            using var c = Open();
            Scalar(c, "UPDATE counter SET value = $v WHERE id = 1; SELECT changes();", ("$v", n));
            string number = $"A{n:D4}";
            long id = Scalar(c, "INSERT INTO tickets (number, name, status) VALUES ($n, $name, 'waiting'); SELECT last_insert_rowid();", ("$n", number), ("$name", name));
            return new Ticket(id, number, name, "waiting");
        }
    }

    public Ticket? CallNext()
    {
        lock (_lock)
        {
            var next = List().FirstOrDefault(t => t.Status == "waiting");
            if (next is null) return null;
            using var c = Open();
            Scalar(c, "UPDATE tickets SET status = 'done' WHERE status = 'called'; UPDATE tickets SET status = 'called' WHERE number = $n AND status = 'waiting'; SELECT changes();", ("$n", next.Number));
            return next with { Status = "called" };
        }
    }

    public bool Cancel(string number)
    {
        lock (_lock)
        {
            using var c = Open();
            bool ok = Scalar(c, "UPDATE tickets SET status = 'canceled' WHERE number = $n AND status = 'waiting'; SELECT changes();", ("$n", number)) > 0;
            // バグ cancel-reuse(1.8A): 取り消した番号を「次に使う」つもりで番号の数を1つ戻す。最後の番号でなくても戻すので、
            // 2件受け付けて1件目を取り消してから受け付けると、2件目と同じ番号になる(シナリオに書いていない順序でだけ出る)
            if (ok && Bugs.On("cancel-reuse")) Scalar(c, "UPDATE counter SET value = value - 1 WHERE id = 1; SELECT changes();");
            return ok;
        }
    }

    public void Reset() => Exec("DELETE FROM tickets; UPDATE counter SET value = 0 WHERE id = 1;");

    private void Exec(string sql)
    {
        lock (_lock)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    private SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    private static long Scalar(SqliteConnection c, string sql, params (string Name, object Value)[] ps)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}

/// <summary>JSON(1行1件)でファイルに書くロガー。項目は time / level / category / msg(StateScope のログ転送が読む、U-9)。</summary>
public sealed class JsonFileLoggerProvider : ILoggerProvider
{
    private readonly StreamWriter _w;
    private readonly object _lock = new();

    public JsonFileLoggerProvider(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        _w = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
    }

    public ILogger CreateLogger(string categoryName) => new L(this, categoryName);

    public void Dispose() => _w.Dispose();

    private void Write(string category, LogLevel level, string msg, Exception? ex)
    {
        var line = JsonSerializer.Serialize(new
        {
            time = DateTimeOffset.Now.ToString("O"),
            level = level.ToString(),
            category,
            msg = ex is null ? msg : $"{msg} {ex.GetType().Name}: {ex.Message}",
        });
        lock (_lock) _w.WriteLine(line);
    }

    private sealed class L(JsonFileLoggerProvider p, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) p.Write(category, logLevel, formatter(state, exception), exception);
        }
    }
}
