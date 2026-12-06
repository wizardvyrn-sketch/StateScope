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
builder.Services.AddSingleton(new TicketStore(dbPath));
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

app.MapPost("/api/reset", async (TicketStore store, Notifier notify) =>
{
    store.Reset();
    log.LogInformation("reset");
    await notify.Changed();
    return Results.Ok();
});

app.MapGet("/api/bugs", () => Bugs.Active);

app.Run();

public sealed record RegisterRequest(string? Name);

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
