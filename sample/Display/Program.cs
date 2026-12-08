using Microsoft.AspNetCore.SignalR.Client;
using StateScope.Probe;

namespace Sample.Display;

// 呼出表示端末(WinForms)。SignalR で一覧の変化を受け取り、待ちの番号(lstWaiting)と呼出中の番号(lblCalling)を出す。
// 画面 ID はプローブで申告する(画面判定ルールより優先される例)。
// 使い方: Sample.Display [--server http://localhost:5080]
static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Bugs.Init(args);
        ApplicationConfiguration.Initialize();
        Application.Run(new BoardForm(Bugs.Arg(args, "--server", "http://localhost:5080")));
    }
}

sealed class BoardForm : Form
{
    private readonly ListBox _lstWaiting = new() { Name = "lstWaiting", Dock = DockStyle.Fill, Font = new Font("Segoe UI", 14) };
    private readonly Label _lblCalling = new() { Name = "lblCalling", Dock = DockStyle.Top, Height = 48, Font = new Font("Segoe UI", 24, FontStyle.Bold), Text = "" };
    private readonly Label _lblStatus = new() { Name = "lblStatus", Dock = DockStyle.Bottom, Height = 24, Text = "接続中" };
    private readonly HubConnection _hub;
    private readonly string _server;

    protected override bool ShowWithoutActivation => true;

    public BoardForm(string server)
    {
        _server = server;
        Text = "呼出表示";
        Width = 360;
        Height = 420;
        StartPosition = FormStartPosition.Manual;
        Location = new Point(480, 40);
        Controls.Add(_lstWaiting);
        Controls.Add(new Label { Text = "お待ちの番号", Dock = DockStyle.Top, Height = 24 });
        Controls.Add(_lblCalling);
        Controls.Add(new Label { Text = "呼出中", Dock = DockStyle.Top, Height = 24 });
        Controls.Add(_lblStatus);

        var builder = new HubConnectionBuilder().WithUrl(server.TrimEnd('/') + "/hub");
        // バグ display-no-reconnect: 自動の再接続を付けない(サーバーが起動し直すと切れたままになり、古い一覧を出し続ける)
        if (!Bugs.On("display-no-reconnect")) builder.WithAutomaticReconnect();
        _hub = builder.Build();
        _hub.On<List<TicketDto>>("changed", list => BeginInvoke(() => Render(list)));
        _hub.Reconnecting += _ => { BeginInvoke(() => SetStatus("再接続中")); return Task.CompletedTask; };
        _hub.Reconnected += async _ => { BeginInvoke(() => SetStatus("接続中")); await Reload(); };
        _hub.Closed += _ => { BeginInvoke(() => SetStatus("切断")); return Task.CompletedTask; };
        Shown += async (_, _) => await Connect();
        StateProbe.Screen("Board");
    }

    private async Task Connect()
    {
        for (int i = 0; ; i++)
        {
            try
            {
                await _hub.StartAsync();
                SetStatus("接続中");
                await Reload();
                return;
            }
            catch
            {
                SetStatus("切断");
                await Task.Delay(Math.Min(2000, 200 * (i + 1)));
            }
        }
    }

    private async Task Reload()
    {
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(_server) };
            var list = await System.Net.Http.Json.HttpClientJsonExtensions.GetFromJsonAsync<List<TicketDto>>(http, "/api/tickets");
            if (list is not null) BeginInvoke(() => Render(list));
        }
        catch
        {
        }
    }

    private void Render(List<TicketDto> list)
    {
        var waiting = list.Where(t => t.Status == "waiting").Select(t => t.Number).ToArray();
        if (!_lstWaiting.Items.Cast<string>().SequenceEqual(waiting))
        {
            _lstWaiting.BeginUpdate();
            _lstWaiting.Items.Clear();
            _lstWaiting.Items.AddRange(waiting);
            _lstWaiting.EndUpdate();
        }
        _lblCalling.Text = list.FirstOrDefault(t => t.Status == "called")?.Number ?? "";
        StateProbe.Report("board.waiting", waiting.Length);
    }

    private void SetStatus(string s)
    {
        _lblStatus.Text = s;
        StateProbe.Report("hub.state", s);
    }

    private sealed record TicketDto(long Id, string Number, string Name, string Status);
}
