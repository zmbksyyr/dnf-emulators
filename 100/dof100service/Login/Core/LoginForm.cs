using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace DnfLogin;

/// <summary>
/// 外网登录器：账号密码 → 云服 HTTP /api/login 换令牌 → 本机 127.0.0.2 开 7001 频道转发 →
/// 精简启动器带令牌和转发端口启动游戏。游戏端口由服务端下发公网地址，客户端直连云服。
/// 频道转发要一直开着（回选角、切频道会重新走 7001），所以玩的时候不要关这个窗口。
/// </summary>
internal sealed class LoginForm : Form
{
    sealed class LoginSettings
    {
        public string Server { get; set; } = "124.222.92.17";
        public int HttpPort { get; set; } = 7000;
        public string Account { get; set; } = "";
        public string ClientDir { get; set; } = @"D:\WeGameApps\DNF100";
    }

    // 登录器目录：单文件 exe 外壳会传入 exe 所在目录（本体被解压到 LocalAppData），设置和客户端都按这个目录找。
    readonly string _home;
    readonly string _settingsPath;
    readonly LoginSettings _s;
    readonly TextBox _server = new() { Dock = DockStyle.Fill }, _port = new() { Dock = DockStyle.Fill },
        _account = new() { Dock = DockStyle.Fill }, _password = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true },
        _client = new() { Dock = DockStyle.Fill };
    readonly Button _login = new() { Text = "登录并启动游戏", Width = 140, Height = 34 },
        _register = new() { Text = "注册账号", Width = 100, Height = 34 },
        _rebuildIndex = new() { Text = "重建资源索引", Width = 120, Height = 34 };
    readonly RichTextBox _log = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(24, 24, 28), ForeColor = Color.Gainsboro,
        Font = new Font("Microsoft YaHei UI", 9f), BorderStyle = BorderStyle.None,
    };
    ChannelGateway? _gateway;
    bool _busy;

    public LoginForm(string? home = null)
    {
        _home = Directory.Exists(home) ? Path.GetFullPath(home!) : AppContext.BaseDirectory;
        _settingsPath = Path.Combine(_home, "dnflogin.local.json");
        _s = LoadSettings();
        Text = $"DNF100 外网登录器 v{Program.Version}";
        Font = new Font("Microsoft YaHei UI", 9f);
        ClientSize = new Size(620, 470);
        StartPosition = FormStartPosition.CenterScreen;

        var grid = new TableLayoutPanel { Dock = DockStyle.Top, Height = 200, ColumnCount = 3, Padding = new Padding(10) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
        Row(grid, 0, "服务器地址", _server);
        Row(grid, 1, "登录端口", _port);
        Row(grid, 2, "账号", _account);
        Row(grid, 3, "密码", _password);
        Row(grid, 4, "客户端目录", _client);
        var browse = new Button { Text = "浏览…", Dock = DockStyle.Fill };
        browse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { InitialDirectory = Directory.Exists(_client.Text) ? _client.Text : "" };
            if (d.ShowDialog(this) == DialogResult.OK) _client.Text = d.SelectedPath;
        };
        grid.Controls.Add(browse, 2, 4);

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(118, 6, 0, 0) };
        bar.Controls.AddRange([_login, _register, _rebuildIndex]);
        var logBox = new GroupBox { Text = "状态", Dock = DockStyle.Fill, Padding = new Padding(8) };
        logBox.Controls.Add(_log);
        Controls.Add(logBox); Controls.Add(bar); Controls.Add(grid);

        _server.Text = _s.Server; _port.Text = _s.HttpPort.ToString(); _account.Text = _s.Account; _client.Text = _s.ClientDir;
        _login.Click += async (_, _) => await Run(login: true);
        _register.Click += async (_, _) => await Run(login: false);
        _rebuildIndex.Click += async (_, _) => await RebuildIndex();
        AcceptButton = _login;
        FormClosing += OnClosing;
        // 批处理用 -WindowStyle Hidden 隐藏 dotnet 黑窗时窗体也会继承隐藏状态，建好句柄后显式显示（同 MainForm）。
        HandleCreated += (_, _) => BeginInvoke(() => { ShowWindow(Handle, 5); SetForegroundWindow(Handle); });
        Append("账号是 2~16 位小写字母/数字/下划线，密码 4~64 位；登录时账号不存在会自动注册。", Color.Gray);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);

    static void Row(TableLayoutPanel t, int row, string name, Control box)
    {
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        t.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(0, 8, 0, 0) }, 0, row);
        t.Controls.Add(box, 1, row);
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        if (IsDisposed || Disposing) return;
        _login.Enabled = _register.Enabled = _rebuildIndex.Enabled = !busy;
        UseWaitCursor = busy;
    }

    async Task RebuildIndex()
    {
        if (_busy) return;
        string client = _client.Text.Trim().Trim('"');
        if (!Directory.Exists(client) || !File.Exists(Path.Combine(client, "DNF.exe")) ||
            !Directory.Exists(Path.Combine(client, "ImagePacks2")))
        {
            Append("请选择包含 DNF.exe 和 ImagePacks2 的客户端目录。", Color.IndianRed);
            return;
        }
        SetBusy(true);
        try
        {
            var games = Process.GetProcessesByName("DNF");
            foreach (var game in games) game.Dispose();
            if (games.Length > 0) { Append("请先关闭游戏，再重建资源索引。", Color.IndianRed); return; }

            Append("正在重建资源索引…", Color.DeepSkyBlue);
            IProgress<string> progress = new Progress<string>(line => Append(line, Color.Gainsboro));
            bool ready = await Task.Run(() => global::NpkIndexCache.Prepare(client, progress.Report, force: true));
            if (ready) Append("✔ 资源索引已重建。", Color.LimeGreen);
            else Append("部分资源索引未重建，请查看上方提示。", Color.Orange);
        }
        catch (Exception e) { Append("✘ 重建资源索引失败：" + e.Message, Color.IndianRed); }
        finally { SetBusy(false); }
    }

    async Task Run(bool login)
    {
        if (_busy) return;
        string server = _server.Text.Trim(), account = _account.Text.Trim().ToLowerInvariant(), password = _password.Text;
        if (!int.TryParse(_port.Text.Trim(), out int httpPort) || httpPort is < 1 or > 65535) { Append("登录端口不对。", Color.IndianRed); return; }
        if (server.Length == 0 || account.Length == 0 || password.Length == 0) { Append("服务器、账号、密码都要填。", Color.IndianRed); return; }
        _s.Server = server; _s.HttpPort = httpPort; _s.Account = account; _s.ClientDir = _client.Text.Trim().Trim('"');
        Save();
        SetBusy(true);
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://{server}:{httpPort}/"), Timeout = TimeSpan.FromSeconds(10) };
            Append(login ? "正在登录…" : "正在注册…", Color.DeepSkyBlue);
            using var response = await http.PostAsJsonAsync(login ? "api/login" : "api/register", new { account, password });
            string body = await response.Content.ReadAsStringAsync();
            JsonDocument json;
            try { json = JsonDocument.Parse(body); }
            catch (JsonException)
            {
                Append((int)response.StatusCode == 403
                    ? "✘ 服务器拒绝了本机 IP（不在白名单），请让服主放行本机公网 IP。"
                    : $"✘ 登录服务返回异常（HTTP {(int)response.StatusCode}），端口是否填成了游戏端口？", Color.IndianRed);
                return;
            }
            using var _json = json;
            var root = json.RootElement;
            if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            {
                Append("✘ " + (root.TryGetProperty("message", out var m) ? m.GetString() : $"服务器拒绝（HTTP {(int)response.StatusCode}）"), Color.IndianRed);
                return;
            }
            if (!login) { Append("✔ 注册成功，点“登录并启动游戏”。", Color.LimeGreen); return; }
            string ticket = root.GetProperty("ticket").GetString()!;
            int channelPort = root.GetProperty("channelPort").GetInt32();
            Append($"✔ 登录成功（账号 {account}）", Color.LimeGreen);
            await StartGame(server, channelPort, ticket);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            Append($"✘ 连不上登录服务 {server}:{httpPort}：{e.Message}", Color.IndianRed);
        }
        catch (Exception e) { Append("✘ " + e.Message, Color.IndianRed); }
        finally { SetBusy(false); }
    }

    async Task StartGame(string server, int channelPort, string ticket)
    {
        if (Process.GetProcessesByName("DNF").Length > 0) { Append("✘ 已有 DNF.exe 在运行，先关掉再登录。", Color.IndianRed); return; }
        _gateway?.Dispose();
        _gateway = new ChannelGateway(server, channelPort, s => BeginInvoke(() => Append(s, Color.Gray)));
        Append($"频道转发：127.0.0.2:{_gateway.LocalPort} → {server}:{channelPort}", Color.Gray);

        // 用本 exe 自身以 --launcher 模式拉起精简启动器（自带运行时单文件，不依赖系统 dotnet）。
        var psi = new ProcessStartInfo(Environment.ProcessPath!)
        {
            WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "--launcher", _s.ClientDir, "--ticket", ticket, "--channel-port", _gateway.LocalPort.ToString() })
            psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) BeginInvoke(() => Append("启动器: " + Strip(e.Data), Color.Gainsboro)); };
        p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) BeginInvoke(() => Append("启动器错误: " + e.Data, Color.IndianRed)); };
        Append("启动游戏…", Color.DeepSkyBlue);
        p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
        await p.WaitForExitAsync();
        if (p.ExitCode == 0) Append("✔ 游戏已启动。玩的时候不要关这个窗口（频道转发在这里）。", Color.LimeGreen);
        else Append($"✘ 启动器失败 (exit {p.ExitCode})，详见启动器日志 minilauncher.log。", Color.IndianRed);
    }

    static string Strip(string line) =>
        line.Length > 13 && line[2] == ':' && line[5] == ':' && line[8] == '.' && line[12] == ' ' ? line[13..] : line;

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_gateway != null && Process.GetProcessesByName("DNF").Length > 0 &&
            MessageBox.Show(this, "游戏还在运行，关掉登录器后回选角/切频道会断线。确定关闭？", "退出",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        { e.Cancel = true; return; }
        _gateway?.Dispose();
    }

    void Append(string text, Color color)
    {
        if (IsDisposed || Disposing) return;
        _log.SelectionStart = _log.TextLength;
        _log.SelectionColor = Color.DimGray; _log.AppendText(DateTime.Now.ToString("HH:mm:ss "));
        _log.SelectionColor = color; _log.AppendText(text + Environment.NewLine);
        _log.ScrollToCaret();
    }

    LoginSettings LoadSettings()
    {
        LoginSettings s = new();
        try { if (File.Exists(_settingsPath)) s = JsonSerializer.Deserialize<LoginSettings>(File.ReadAllText(_settingsPath)) ?? new(); }
        catch { }
        // 登录器放在客户端目录（或其子目录）里时，直接用那个客户端，不用手填。
        if (FindClientNearLauncher() is { } near) s.ClientDir = near;
        return s;
    }

    string? FindClientNearLauncher()
    {
        var dir = new DirectoryInfo(_home);
        for (int i = 0; i < 2 && dir != null; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "DNF.exe"))) return dir.FullName;
        return null;
    }
    void Save()
    {
        try
        {
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_s, new JsonSerializerOptions
            { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
        }
        catch { }
    }
}
