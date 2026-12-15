using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DnfConsole;

internal sealed class MainForm : Form
{
    readonly Core _core;
    readonly string _settingsPath;

    readonly Label _srvDot = Dot(), _srvText = Val();
    readonly Label _portDot = Dot(), _portText = Val();
    readonly Label _gameDot = Dot(), _gameText = Val();
    readonly Label _clientDot = Dot(), _clientText = Val();
    readonly Label _buildText = Val();
    readonly Label _gmDot = Dot(), _gmState = Val();
    readonly TextBox _txtGmUrl = new() { ReadOnly = true, Width = 360, Margin = new Padding(0, 3, 8, 0), Text = "（服务器启动后自动生成）" };
    readonly Button _btnGmOpen = new() { Text = "🌐 打开网页 GM", Width = 130, Height = 30, Margin = new Padding(0, 0, 8, 0) },
        _btnGmCopy = new() { Text = "复制网址", Width = 90, Height = 30, Margin = new Padding(0, 0, 8, 0) };

    readonly Button _btnStart = Btn("▶ 启动服务器"), _btnStop = Btn("■ 停止服务器"), _btnGame = Btn("🎮 启动游戏"),
        _btnAll = Btn("⚡ 一键启动"), _btnBuild = Btn("🔨 编译服务器"),
        _btnLogs = Btn("📁 日志目录"), _btnClear = Btn("清空日志");
    readonly TextBox _txtServer = new() { Dock = DockStyle.Fill }, _txtClient = new() { Dock = DockStyle.Fill };
    readonly RichTextBox _log = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BackColor = Color.FromArgb(24, 24, 28), ForeColor = Color.Gainsboro,
        Font = new Font("Microsoft YaHei UI", 9.5f), BorderStyle = BorderStyle.None, WordWrap = false, HideSelection = false,
    };

    readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 1500 }, _logTimer = new() { Interval = 500 }, _drainTimer = new() { Interval = 200 };
    const int MaxLinesPerDrain = 300;
    bool _busy, _statusRunning, _logRunning;

    public MainForm(Settings settings, string settingsPath, string repo)
    {
        _core = new Core(settings, repo);
        _settingsPath = settingsPath;

        Text = $"DNF100 控制台 v{Program.Version}";
        Font = new Font("Microsoft YaHei UI", 9f);
        ClientSize = new Size(1120, 700);
        MinimumSize = new Size(900, 520);
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

        // ── 日志（Fill，先加）──
        var logBox = new GroupBox { Text = "日志", Dock = DockStyle.Fill, Padding = new Padding(8) };
        logBox.Controls.Add(_log);
        Controls.Add(logBox);

        // ── 路径设置 ──
        var paths = new GroupBox { Text = "路径设置", Dock = DockStyle.Top, Height = 120, Padding = new Padding(8) };
        var pt = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3 };
        pt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        pt.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pt.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        AddPathRow(pt, 0, "服务端 (S9A1\\Server)", _txtServer, folder: true);
        AddPathRow(pt, 1, "客户端目录 (含 DNF.exe)", _txtClient, folder: true);
        var save = new Button { Text = "保存路径", Width = 100, Height = 28 };
        save.Click += (_, _) => SavePaths();
        pt.Controls.Add(save, 1, 2);
        paths.Controls.Add(pt);
        Controls.Add(paths);

        // ── 网页 GM ──（随服务器一起启动，只监听本机 127.0.0.1，端口每次启动可能不同）
        var gm = new GroupBox { Text = "网页 GM", Dock = DockStyle.Top, Height = 62, Padding = new Padding(10, 4, 10, 4) };
        var gf = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        gf.Controls.AddRange([_gmDot, new Label { Text = "网址", AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 7, 6, 0) },
            _txtGmUrl, _btnGmOpen, _btnGmCopy, _gmState]);
        _gmState.Margin = new Padding(0, 7, 0, 0);
        gm.Controls.Add(gf);
        Controls.Add(gm);

        // ── 按钮 ──
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 56, Padding = new Padding(8, 10, 8, 4), WrapContents = false };
        bar.Controls.AddRange([_btnStart, _btnStop, _btnGame, _btnAll, _btnBuild, _btnLogs, _btnClear]);
        _btnClear.Width = 90;
        Controls.Add(bar);

        // ── 状态 ──
        var status = new GroupBox { Text = "状态", Dock = DockStyle.Top, Height = 150, Padding = new Padding(10, 6, 10, 6) };
        var st = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5 };
        st.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 22));
        st.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
        st.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddStatusRow(st, 0, _srvDot, "我方服务器", _srvText);
        AddStatusRow(st, 1, _portDot, "端口", _portText);
        AddStatusRow(st, 2, _gameDot, "游戏", _gameText);
        AddStatusRow(st, 3, _clientDot, "客户端", _clientText);
        AddStatusRow(st, 4, Dot(), "最近编译", _buildText);
        status.Controls.Add(st);
        Controls.Add(status);

        _txtServer.Text = settings.ServerRoot;
        _txtClient.Text = settings.ClientDir;

        // 启动/停止都在后台跑，不锁界面；重复点击由 Core 拦下。只有编译会锁住冲突按钮（编译时 dll 被占用）。
        _btnStart.Click += (_, _) => RunBackground(() => _core.StartServer());
        _btnStop.Click += (_, _) => RunBackground(() => _core.StopServer(Confirm));
        _btnGame.Click += (_, _) => RunBackground(() => _core.StartGame());
        _btnAll.Click += (_, _) => RunBackground(async () => await _core.StartServer() && await _core.StartGame());
        _btnBuild.Click += async (_, _) => await RunAction(() => _core.Build(Confirm));
        _btnGmOpen.Click += (_, _) => OpenGm();
        _txtGmUrl.DoubleClick += (_, _) => OpenGm();
        _btnGmCopy.Click += (_, _) => CopyGmUrl();
        _btnLogs.Click += (_, _) => { Directory.CreateDirectory(_core.LogDir); Process.Start("explorer.exe", $"\"{_core.LogDir}\""); };
        _btnClear.Click += (_, _) => _log.Clear();

        _statusTimer.Tick += async (_, _) => await RefreshStatus();
        _logTimer.Tick += async (_, _) =>
        {
            if (_logRunning) return;
            _logRunning = true;
            try { await Task.Run(_core.PumpLog); } catch { } finally { _logRunning = false; }
        };
        _drainTimer.Tick += (_, _) => DrainLog();
        Shown += async (_, _) =>
        {
            Append($"DNF100 控制台 v{Program.Version} 已就绪。这里只管我们自己的 S9A1 服务端，不会碰成品服。", LogKind.Info);
            _drainTimer.Start();
            await RefreshStatus();
            _statusTimer.Start(); _logTimer.Start();
        };
        FormClosing += OnClosing;

        // 启动脚本用 -WindowStyle Hidden 隐藏 dotnet 的控制台窗口时，WinForms 主窗体
        // 也可能继承隐藏状态。等消息循环建立后显式显示本窗体，避免控制台界面不可见。
        HandleCreated += (_, _) => BeginInvoke((Action)(() =>
        {
            ShowWindow(Handle, 5);
            SetForegroundWindow(Handle);
        }));
    }

    [DllImport("user32.dll")]
    static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    static extern bool SetForegroundWindow(IntPtr hWnd);

    // ───────────────────────── 动作 ─────────────────────────
    void RunBackground(Func<Task<bool>> action)
    {
        _ = Task.Run(async () =>
        {
            try { await action(); }
            catch (Exception e) { _core.Pending.Enqueue(("✘ 出错：" + e.Message, LogKind.Error)); }
            finally { if (IsHandleCreated) BeginInvoke(async () => await RefreshStatus()); }
        });
    }

    async Task RunAction(Func<Task<bool>> action)
    {
        if (_busy) return;
        SetBusy(true);
        try { await Task.Run(action); }
        catch (Exception e) { Append("✘ 出错：" + e.Message, LogKind.Error); }
        finally { SetBusy(false); await RefreshStatus(); }
    }

    void SetBusy(bool busy)
    {
        _busy = busy;
        foreach (var b in new[] { _btnStart, _btnStop, _btnGame, _btnAll, _btnBuild }) b.Enabled = !busy;
        UseWaitCursor = busy;
    }

    bool Confirm(string question) =>
        (bool)Invoke(() => MessageBox.Show(this, question, "确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes);

    void OpenGm()
    {
        if (_core.ServerProcess() is null)
        {
            MessageBox.Show(this, "服务器没有在运行。网页 GM 随服务器一起启动，请先启动服务器。", "网页 GM",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var url = _core.GmWebUrl();
        if (url is null)
        {
            MessageBox.Show(this, "网页 GM 还没有就绪。如果服务器刚启动，请稍等几秒再试；一直不就绪请看日志里的 GmWeb 字样。", "网页 GM",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        try
        {
            _txtGmUrl.Text = url;
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            Append("已打开网页 GM：" + url, LogKind.Ok);
        }
        catch (Exception error)
        {
            Append("打开网页 GM 失败：" + error.Message, LogKind.Error);
        }
    }

    void CopyGmUrl()
    {
        var url = _core.ServerProcess() is null ? null : _core.GmWebUrl();
        if (url is null) { Append("网页 GM 还没就绪，没有可复制的网址（先启动服务器）。", LogKind.Warn); return; }
        try { Clipboard.SetText(url); Append("已复制网页 GM 网址：" + url, LogKind.Ok); }
        catch (Exception error) { Append("复制失败：" + error.Message, LogKind.Error); }
    }

    void SavePaths()
    {
        _core.S.ServerRoot = _txtServer.Text.Trim().Trim('"');
        _core.S.ClientDir = _txtClient.Text.Trim().Trim('"');
        _core.S.Save(_settingsPath);
        Append("✔ 路径已保存：" + _settingsPath, LogKind.Ok);
        _ = RefreshStatus();
    }

    async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_core.ServerProcess() == null) return;
        var r = MessageBox.Show(this, "我们的服务器还在运行。\n\n是 = 停掉再退出\n否 = 让它继续跑，只关界面\n取消 = 不退出",
            "退出", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) { e.Cancel = true; return; }
        if (r == DialogResult.Yes)
        {
            e.Cancel = true;
            FormClosing -= OnClosing;
            await RunAction(() => _core.StopServer(Confirm));
            Close();
        }
    }

    // ───────────────────────── 状态刷新 ─────────────────────────
    async Task RefreshStatus()
    {
        if (_statusRunning) return;
        _statusRunning = true;
        try
        {
            var s = await Task.Run(_core.Snap);
            bool ours = s.ServerPid != null;
            bool ready = ours && s.ChannelListening && s.GameListening;
            SetDot(_srvDot, ready ? Color.LimeGreen : ours ? Color.Orange : Color.Gray);
            _srvText.Text = !ours ? "未运行" : ready ? $"运行中（PID {s.ServerPid}）" : $"启动中（PID {s.ServerPid}）";

            string Port(int port, bool listening, string? owner) =>
                !listening ? $"{port} 空闲" : ours ? $"{port} 监听" : $"{port} 被 {owner ?? "其它程序"} 占用";
            bool foreign = !ours && (s.ChannelListening || s.GameListening);
            SetDot(_portDot, foreign ? Color.Orange : ready ? Color.LimeGreen : Color.Gray);
            _portText.Text = Port(Core.ChannelPort, s.ChannelListening, s.ChannelOwner) + "      " + Port(Core.GamePort, s.GameListening, s.GameOwner)
                + (foreign && (s.ChannelOwner ?? s.GameOwner ?? "").Contains("DNF100CN") ? "      （成品服在跑，我们的服务器启动不了）" : "");

            SetDot(_gameDot, s.DnfCount > 0 ? Color.LimeGreen : Color.Gray);
            _gameText.Text = s.DnfCount == 0 ? "未运行" : $"DNF.exe 运行中 ×{s.DnfCount}";

            SetDot(_clientDot, s.ClientDir != null ? Color.LimeGreen : Color.IndianRed);
            _clientText.Text = s.ClientDir ?? $"找不到 DNF.exe（{_core.S.ClientDir}）";

            SetDot(_gmDot, s.GmUrl != null ? Color.LimeGreen : ours ? Color.Orange : Color.Gray);
            string gmText = s.GmUrl ?? (ours ? "（等待网页 GM 就绪…）" : "（服务器启动后自动生成）");
            if (_txtGmUrl.Text != gmText) _txtGmUrl.Text = gmText;
            _btnGmOpen.Enabled = _btnGmCopy.Enabled = s.GmUrl != null;
            _gmState.Text = s.GmUrl != null ? "就绪，只能在本机打开" : ours ? "启动中" : "未运行";

            _buildText.Text = s.BuildTime?.ToString("yyyy-MM-dd HH:mm:ss") ?? "未编译";
        }
        catch { }
        finally { _statusRunning = false; }
    }

    // ───────────────────────── 日志 ─────────────────────────
    /// <summary>每 200ms 批量取一次队列。积压太多时只显示最新的 300 行，其余计数提示（完整内容在 console-server.out）。</summary>
    void DrainLog()
    {
        if (_core.Pending.IsEmpty) return;
        var batch = new List<(string Text, LogKind Kind)>();
        while (_core.Pending.TryDequeue(out var item)) batch.Add(item);
        int skipped = Math.Max(0, batch.Count - MaxLinesPerDrain);
        _log.SuspendLayout();
        if (skipped > 0) Append($"（日志太多，省略 {skipped} 行，完整内容见 runtime\\logs\\console-server.out）", LogKind.Muted, scroll: false);
        foreach (var (text, kind) in batch.Skip(skipped)) Append(text, kind, scroll: false);
        _log.ScrollToCaret();
        _log.ResumeLayout();
    }

    void Append(string msg, LogKind kind, bool scroll = true)
    {
        if (_log.TextLength > 2_000_000) { _log.Select(0, _log.TextLength / 2); _log.SelectedText = ""; }
        _log.SelectionStart = _log.TextLength;
        _log.SelectionColor = Color.DimGray;
        _log.AppendText(DateTime.Now.ToString("HH:mm:ss "));
        _log.SelectionColor = kind switch
        {
            LogKind.Ok => Color.LimeGreen,
            LogKind.Warn => Color.Gold,
            LogKind.Error => Color.FromArgb(255, 110, 110),
            LogKind.Info => Color.DeepSkyBlue,
            LogKind.Muted => Color.Gray,
            _ => Color.Gainsboro,
        };
        _log.AppendText(msg + Environment.NewLine);
        if (scroll) _log.ScrollToCaret();
    }

    // ───────────────────────── 控件工厂 ─────────────────────────
    static Label Dot() => new() { Text = "●", AutoSize = true, ForeColor = Color.Gray, Font = new Font("Segoe UI", 11f), Margin = new Padding(0, 1, 0, 0) };
    static Label Val() => new() { AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
    static void SetDot(Label l, Color c) => l.ForeColor = c;

    static Button Btn(string text) => new() { Text = text, Width = 126, Height = 36, Margin = new Padding(0, 0, 8, 0) };

    static void AddStatusRow(TableLayoutPanel t, int row, Label dot, string name, Label value)
    {
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        t.Controls.Add(dot, 0, row);
        t.Controls.Add(new Label { Text = name, AutoSize = true, ForeColor = Color.DimGray, Margin = new Padding(0, 4, 0, 0) }, 1, row);
        t.Controls.Add(value, 2, row);
    }

    void AddPathRow(TableLayoutPanel t, int row, string name, TextBox box, bool folder)
    {
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        t.Controls.Add(new Label { Text = name, AutoSize = true, Margin = new Padding(0, 6, 0, 0) }, 0, row);
        t.Controls.Add(box, 1, row);
        var browse = new Button { Text = "浏览…", Dock = DockStyle.Fill, Margin = new Padding(4, 2, 0, 2) };
        browse.Click += (_, _) =>
        {
            if (folder)
            {
                using var d = new FolderBrowserDialog { InitialDirectory = Directory.Exists(box.Text) ? box.Text : "", UseDescriptionForTitle = true, Description = name };
                if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.SelectedPath;
            }
            else
            {
                using var d = new OpenFileDialog { Filter = "dll|*.dll", FileName = box.Text };
                if (d.ShowDialog(this) == DialogResult.OK) box.Text = d.FileName;
            }
        };
        t.Controls.Add(browse, 2, row);
    }
}
