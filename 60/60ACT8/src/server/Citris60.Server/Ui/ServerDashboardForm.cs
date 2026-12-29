using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Citris60.Server;

/// <summary>
/// DNF 60ACT8 本地服务端简体中文实时管理面板（原生 .NET 10 WinForms，支持高分屏缩放与远程桌面重连）。
/// </summary>
public sealed class ServerDashboardForm : Form
{
    private enum PendingOp
    {
        Idle,
        Starting,
        Stopping,
    }

    private readonly ServerConfig _config;
    private readonly string _runtimeDir;
    private ServerCore? _core;
    private PendingOp _pending = PendingOp.Idle;
    private bool _closingRequested;
    private long _lastLogTotal = -1;
    private string _errorMessage = string.Empty;

    private readonly Label _statusLabel;
    private readonly Label _metricsLabel;
    private readonly Label _errorLabel;
    private readonly TextBox _hostBox;
    private readonly TextBox _advHostBox;
    private readonly NumericUpDown _citrisPortBox;
    private readonly NumericUpDown _hfPortBox;
    private readonly NumericUpDown _corePortBox;
    private readonly Button _toggleServerBtn;
    private readonly TextBox _clientDirBox;
    private readonly Button _browseClientBtn;
    private readonly CheckBox _windowedCheck;
    private readonly Button _launchClientBtn;
    private readonly Button _convertPvfBtn;
    private readonly CheckBox _autoScrollCheck;
    private readonly RichTextBox _logBox;
    private readonly ListView _endpointList;
    private readonly System.Windows.Forms.Timer _refreshTimer;

    public ServerDashboardForm(ServerConfig config, string runtimeDir)
    {
        _config = config;
        _runtimeDir = runtimeDir;

        Text = "DNF 60ACT8 本地服务端 (.NET 10)";
        Size = new Size(1060, 740);
        MinimumSize = new Size(880, 560);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(20, 24, 30);
        ForeColor = Color.FromArgb(230, 235, 242);
        Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Regular);

        var rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12),
        };
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        // 1. 顶部运行状态卡片
        var headerPanel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Color.FromArgb(28, 34, 43),
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0, 0, 0, 8),
        };

        var headerStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
        };

        _statusLabel = new Label
        {
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold),
            ForeColor = Color.FromArgb(240, 180, 90),
            Text = "正在初始化服务端...",
            Margin = new Padding(0, 0, 0, 4),
        };

        _metricsLabel = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(175, 188, 205),
            Text = $"运行目录: {_runtimeDir}",
            Margin = new Padding(0, 0, 0, 2),
        };

        _errorLabel = new Label
        {
            AutoSize = true,
            ForeColor = Color.FromArgb(255, 105, 105),
            Visible = false,
        };

        headerStack.Controls.Add(_statusLabel);
        headerStack.Controls.Add(_metricsLabel);
        headerStack.Controls.Add(_errorLabel);
        headerPanel.Controls.Add(headerStack);

        // 2. 控制与客户端快捷启动面板
        var controlPanel = new Panel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            BackColor = Color.FromArgb(28, 34, 43),
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0, 0, 0, 8),
        };

        var controlRows = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
        };

        var netRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = new Padding(0, 0, 0, 6),
        };

        _hostBox = CreateTextBox(_config.Host, 115);
        _advHostBox = CreateTextBox(_config.AdvertisedHost, 115);
        _citrisPortBox = CreatePortBox(_config.CitrisPort);
        _hfPortBox = CreatePortBox(_config.Hf2009Port);
        _corePortBox = CreatePortBox(_config.Port);

        _toggleServerBtn = CreateButton("停止服务端", Color.FromArgb(190, 65, 65), 115);
        _toggleServerBtn.Click += OnToggleServerClick;

        netRow.Controls.Add(CreateInlineLabel("监听IP:"));
        netRow.Controls.Add(_hostBox);
        netRow.Controls.Add(CreateInlineLabel("广播IP:"));
        netRow.Controls.Add(_advHostBox);
        netRow.Controls.Add(CreateInlineLabel("60ACT8:"));
        netRow.Controls.Add(_citrisPortBox);
        netRow.Controls.Add(CreateInlineLabel("HF2009:"));
        netRow.Controls.Add(_hfPortBox);
        netRow.Controls.Add(CreateInlineLabel("60ACT8核心:"));
        netRow.Controls.Add(_corePortBox);
        netRow.Controls.Add(_toggleServerBtn);

        var clientRow = new FlowLayoutPanel
        {
            AutoSize = true,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
        };

        _clientDirBox = CreateTextBox(DetectDefaultClientDir(), 360);
        _browseClientBtn = CreateButton("浏览...", Color.FromArgb(55, 68, 88), 76);
        _browseClientBtn.Click += OnBrowseClientClick;

        _windowedCheck = new CheckBox
        {
            Text = "窗口化模式",
            Checked = true,
            AutoSize = true,
            ForeColor = Color.FromArgb(220, 228, 238),
            Margin = new Padding(8, 6, 8, 0),
        };

        _launchClientBtn = CreateButton("启动游戏客户端", Color.FromArgb(46, 134, 95), 136);
        _launchClientBtn.Click += OnLaunchClientClick;

        _convertPvfBtn = CreateButton("PVF 双向转换", Color.FromArgb(68, 92, 138), 124);
        _convertPvfBtn.Click += OnConvertPvfClick;

        clientRow.Controls.Add(CreateInlineLabel("客户端目录:"));
        clientRow.Controls.Add(_clientDirBox);
        clientRow.Controls.Add(_browseClientBtn);
        clientRow.Controls.Add(_windowedCheck);
        clientRow.Controls.Add(_launchClientBtn);
        clientRow.Controls.Add(_convertPvfBtn);

        controlRows.Controls.Add(netRow, 0, 0);
        controlRows.Controls.Add(clientRow, 0, 1);
        controlPanel.Controls.Add(controlRows);

        // 3. 底部日志与监听端点页签
        var tabs = new TabControl
        {
            Dock = DockStyle.Fill,
        };

        var logTab = new TabPage("实时日志")
        {
            BackColor = Color.FromArgb(20, 24, 30),
            Padding = new Padding(6),
        };

        var logTopBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            Padding = new Padding(2, 2, 2, 6),
        };
        _autoScrollCheck = new CheckBox
        {
            Text = "自动滚动到底部",
            Checked = true,
            AutoSize = true,
            ForeColor = Color.FromArgb(220, 228, 238),
        };
        logTopBar.Controls.Add(_autoScrollCheck);

        _logBox = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            WordWrap = false,
            BackColor = Color.FromArgb(14, 17, 22),
            ForeColor = Color.FromArgb(212, 220, 230),
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 9.5f, FontStyle.Regular),
        };

        logTab.Controls.Add(_logBox);
        logTab.Controls.Add(logTopBar);

        var endpointTab = new TabPage("监听端点与频道")
        {
            BackColor = Color.FromArgb(20, 24, 30),
            Padding = new Padding(6),
        };

        _endpointList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            BackColor = Color.FromArgb(18, 22, 28),
            ForeColor = Color.FromArgb(225, 232, 240),
            BorderStyle = BorderStyle.None,
        };
        _endpointList.Columns.Add("端点 / 频道", 280);
        _endpointList.Columns.Add("绑定地址", 220);
        _endpointList.Columns.Add("监听端口", 140);
        endpointTab.Controls.Add(_endpointList);

        tabs.TabPages.Add(logTab);
        tabs.TabPages.Add(endpointTab);

        rootLayout.Controls.Add(headerPanel, 0, 0);
        rootLayout.Controls.Add(controlPanel, 0, 1);
        rootLayout.Controls.Add(tabs, 0, 2);
        Controls.Add(rootLayout);

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _refreshTimer.Tick += OnRefreshTick;

        Shown += (_, _) =>
        {
            _refreshTimer.Start();
            StartServerAsync();
        };
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (_core is not null || _pending != PendingOp.Idle)
        {
            e.Cancel = true;
            _closingRequested = true;
            if (_pending == PendingOp.Idle && _core is not null)
                StopServerAsync();
            return;
        }
        _refreshTimer.Stop();
        base.OnFormClosing(e);
    }

    private async void StartServerAsync()
    {
        if (_pending != PendingOp.Idle) return;
        _pending = PendingOp.Starting;
        _errorMessage = string.Empty;
        UpdateDashboardState();

        var cfgSnapshot = _config.Clone();
        try
        {
            var started = await Task.Run(() => ServerCore.StartServerFromConfig(cfgSnapshot));
            _core = started;
            if (!_core.Running)
                _errorMessage = "服务端启动失败，请查看下方实时日志排查原因。";
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
            DnfLog.Err("ui", $"server startup failed: {ex.Message}");
        }
        finally
        {
            _pending = PendingOp.Idle;
            RefreshEndpoints();
            UpdateDashboardState();
            if (_closingRequested && _core is not null)
                StopServerAsync();
        }
    }

    private async void StopServerAsync()
    {
        if (_pending != PendingOp.Idle || _core is null) return;
        _pending = PendingOp.Stopping;
        UpdateDashboardState();

        var target = _core;
        _core = null;
        try
        {
            await Task.Run(() =>
            {
                target.Stop();
                target.Dispose();
            });
        }
        catch (Exception ex)
        {
            _errorMessage = ex.Message;
            DnfLog.Err("ui", $"server stop failed: {ex.Message}");
        }
        finally
        {
            _pending = PendingOp.Idle;
            RefreshEndpoints();
            UpdateDashboardState();
            if (_closingRequested)
                Close();
        }
    }

    private void OnToggleServerClick(object? sender, EventArgs e)
    {
        if (_pending != PendingOp.Idle) return;
        if (_core is not null && _core.Running)
        {
            StopServerAsync();
        }
        else
        {
            _config.Host = _hostBox.Text.Trim();
            _config.AdvertisedHost = _advHostBox.Text.Trim();
            _config.CitrisPort = (ushort)_citrisPortBox.Value;
            _config.Hf2009Port = (ushort)_hfPortBox.Value;
            _config.Port = (ushort)_corePortBox.Value;
            StartServerAsync();
        }
    }

    private void OnBrowseClientClick(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择包含 DNF.exe 的 60ACT8 客户端目录",
            UseDescriptionForTitle = true,
        };
        if (Directory.Exists(_clientDirBox.Text))
            dialog.InitialDirectory = _clientDirBox.Text;

        if (dialog.ShowDialog(this) == DialogResult.OK)
            _clientDirBox.Text = dialog.SelectedPath;
    }

    private void OnLaunchClientClick(object? sender, EventArgs e)
    {
        string clientDir = _clientDirBox.Text.Trim();
        if (string.IsNullOrEmpty(clientDir) || !File.Exists(Path.Combine(clientDir, "DNF.exe")))
        {
            MessageBox.Show(this, "请先选择包含 DNF.exe 的有效 60ACT8 客户端目录。",
                "未找到客户端", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string? launcher = LocateLauncherExe(clientDir);
        if (launcher is null)
        {
            MessageBox.Show(this, "未找到 launch_citris.exe，请先在仓库根目录运行 build.cmd 编译 client_mod。",
                "缺少客户端启动器", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = launcher,
                WorkingDirectory = clientDir,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add(clientDir);
            if (!_windowedCheck.Checked)
                psi.ArgumentList.Add("--fullscreen");

            Process.Start(psi);
            DnfLog.Info("ui", $"已拉起客户端: {clientDir} (windowed={_windowedCheck.Checked})");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"启动客户端失败：{ex.Message}",
                "启动异常", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async void OnConvertPvfClick(object? sender, EventArgs e)
    {
        using var openDlg = new OpenFileDialog
        {
            Title = "选择要转换的 Script.pvf（自动识别客户端加密版 / 标准 GUID 版）",
            Filter = "PVF 数据包 (*.pvf)|*.pvf|所有文件 (*.*)|*.*",
        };
        if (Directory.Exists(_clientDirBox.Text))
            openDlg.InitialDirectory = _clientDirBox.Text;

        if (openDlg.ShowDialog(this) != DialogResult.OK)
            return;

        string inputPath = openDlg.FileName;
        if (!PvfConverter.TryInspectFile(inputPath, out var srcFormat, out uint count, out string guid))
        {
            MessageBox.Show(this, "无法识别该 PVF 文件头部格式。", "PVF 转换", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var dstFormat = srcFormat == PvfContainerFormat.CitrisEncrypted
            ? PvfContainerFormat.StandardGuid
            : PvfContainerFormat.CitrisEncrypted;
        string defaultSuffix = dstFormat == PvfContainerFormat.StandardGuid ? "Script.standard.pvf" : "Script.citris.pvf";

        using var saveDlg = new SaveFileDialog
        {
            Title = $"保存转换后的 {PvfConverter.FormatLabel(dstFormat)}（原包 {count:N0} 项，GUID={guid}）",
            Filter = "PVF 数据包 (*.pvf)|*.pvf|所有文件 (*.*)|*.*",
            InitialDirectory = Path.GetDirectoryName(inputPath) ?? _runtimeDir,
            FileName = defaultSuffix,
        };
        if (saveDlg.ShowDialog(this) != DialogResult.OK)
            return;

        string outputPath = saveDlg.FileName;
        _convertPvfBtn.Enabled = false;
        _convertPvfBtn.Text = "正在转换...";
        try
        {
            var (ok, msg) = await Task.Run(() =>
            {
                bool success = PvfConverter.ConvertFile(inputPath, outputPath, PvfConvertTarget.Auto, out string message);
                return (success, message);
            });

            if (ok)
            {
                DnfLog.Info("pvf", msg);
                MessageBox.Show(this, msg, "PVF 转换完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                DnfLog.Err("pvf", msg);
                MessageBox.Show(this, msg, "PVF 转换失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _convertPvfBtn.Text = "PVF 双向转换";
            _convertPvfBtn.Enabled = true;
        }
    }

    private void OnRefreshTick(object? sender, EventArgs e)
    {
        string stopFile = Path.Combine(_runtimeDir, "stop.request");
        if (!_closingRequested && File.Exists(stopFile))
        {
            try { File.Delete(stopFile); } catch { }
            _closingRequested = true;
            if (_pending == PendingOp.Idle && _core is not null)
                StopServerAsync();
            else if (_pending == PendingOp.Idle)
                Close();
            return;
        }

        UpdateDashboardState();
        RefreshLogs();
    }

    private void UpdateDashboardState()
    {
        bool running = _core is not null && _core.Running;
        bool editable = _pending == PendingOp.Idle && !running && !_closingRequested;

        _hostBox.Enabled = editable;
        _advHostBox.Enabled = editable;
        _citrisPortBox.Enabled = editable;
        _hfPortBox.Enabled = editable;
        _corePortBox.Enabled = editable;
        _toggleServerBtn.Enabled = _pending == PendingOp.Idle && !_closingRequested;

        if (_closingRequested || _pending == PendingOp.Stopping)
        {
            _statusLabel.ForeColor = Color.FromArgb(240, 180, 90);
            _statusLabel.Text = "正在断开连接并安全收敛 SQLite 单文件存档...";
        }
        else if (_pending == PendingOp.Starting)
        {
            _statusLabel.ForeColor = Color.FromArgb(110, 185, 255);
            _statusLabel.Text = "正在加载 Script.pvf、初始化 SQLite 存档与网络监听端口...";
        }
        else if (running && _core is not null)
        {
            var cfg = _core.Config;
            _statusLabel.ForeColor = Color.FromArgb(88, 224, 132);
            _statusLabel.Text =
                $"运行中  {cfg.Host}  |  60ACT8:{cfg.CitrisPort}  HF2009:{cfg.Hf2009Port}  Bootstrap:{cfg.CitrisBootstrapPort}  60ACT8核心:{cfg.Port}  GM:{cfg.GmControlPort}  注册:{cfg.RegisterPort}  |  在线连接: {_core.ConnectedClients}";
            _metricsLabel.Text =
                $"PVF 条目数: {_core.PvfEntryCount:N0}  |  频道脚本: {_core.ChannelScriptBytes:N0} 字节  |  激活频道: {_core.Endpoints.Count}  |  运行目录: {_runtimeDir}";
            _toggleServerBtn.Text = "停止服务端";
            _toggleServerBtn.BackColor = Color.FromArgb(190, 65, 65);
        }
        else
        {
            _statusLabel.ForeColor = Color.FromArgb(225, 145, 90);
            _statusLabel.Text = "服务端已停止";
            _toggleServerBtn.Text = "启动服务端";
            _toggleServerBtn.BackColor = Color.FromArgb(46, 134, 95);
        }

        _errorLabel.Visible = !string.IsNullOrEmpty(_errorMessage);
        _errorLabel.Text = _errorMessage;
    }

    private void RefreshEndpoints()
    {
        _endpointList.BeginUpdate();
        try
        {
            _endpointList.Items.Clear();
            if (_core is null || !_core.Running)
                return;

            var cfg = _core.Config;
            (string Name, string Host, ushort Port)[] fixedRows =
            [
                ("60ACT8 2009 游戏前端", cfg.Host, cfg.CitrisPort),
                ("HF2009 兼容前端", cfg.Host, cfg.Hf2009Port),
                ("60ACT8 Bootstrap 控制口", cfg.Host, cfg.CitrisBootstrapPort),
                ("60ACT8 核心入口", cfg.Host, cfg.Port),
                ("在线 JSON GM 控制口", "127.0.0.1", cfg.GmControlPort),
                ("玩家注册口（玩家登录器）", cfg.Host, cfg.RegisterPort),
            ];

            foreach (var row in fixedRows)
            {
                if (row.Port == 0) continue;
                var item = new ListViewItem(row.Name);
                item.SubItems.Add(row.Host);
                item.SubItems.Add(row.Port.ToString());
                _endpointList.Items.Add(item);
            }

            foreach (var ep in _core.Endpoints)
            {
                var item = new ListViewItem($"60ACT8 频道 #{ep.Id}");
                item.SubItems.Add(cfg.Host);
                item.SubItems.Add(ep.Port.ToString());
                _endpointList.Items.Add(item);
            }
        }
        finally
        {
            _endpointList.EndUpdate();
        }
    }

    private void RefreshLogs()
    {
        long total = LogSink.Instance.TotalWritten;
        if (total == _lastLogTotal)
            return;
        _lastLogTotal = total;

        var lines = LogSink.Instance.Snapshot(400);
        var sb = new System.Text.StringBuilder(lines.Count * 80);
        foreach (var line in lines)
        {
            string tag = line.Level switch
            {
                LogLevel.Warn => "WARN",
                LogLevel.Error => "ERROR",
                _ => "INFO",
            };
            sb.Append('[')
              .Append(line.Stamp.ToString("HH:mm:ss"))
              .Append("][")
              .Append(tag)
              .Append("][")
              .Append(line.Module)
              .Append("] ")
              .AppendLine(line.Text);
        }

        _logBox.Text = sb.ToString();
        if (_autoScrollCheck.Checked && _logBox.TextLength > 0)
        {
            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.ScrollToCaret();
        }
    }

    private string DetectDefaultClientDir()
    {
        string? envDir = Environment.GetEnvironmentVariable("CITRIS_CLIENT_DIR");
        if (!string.IsNullOrEmpty(envDir) && File.Exists(Path.Combine(envDir, "DNF.exe")))
            return envDir;

        string? repoRoot = Path.GetDirectoryName(_runtimeDir);
        if (!string.IsNullOrEmpty(repoRoot))
        {
            string c1 = Path.Combine(repoRoot, "client");
            if (File.Exists(Path.Combine(c1, "DNF.exe"))) return c1;
            string? parent = Path.GetDirectoryName(repoRoot);
            if (!string.IsNullOrEmpty(parent))
            {
                string c2 = Path.Combine(parent, "client");
                if (File.Exists(Path.Combine(c2, "DNF.exe"))) return c2;
            }
        }
        return string.Empty;
    }

    private string? LocateLauncherExe(string clientDir)
    {
        string inClient = Path.Combine(clientDir, "launch_citris.exe");
        if (File.Exists(inClient)) return inClient;

        string besideServer = Path.Combine(RuntimeConfig.ServerExecutableDirectory(), "launch_citris.exe");
        if (File.Exists(besideServer)) return besideServer;

        string? repoRoot = Path.GetDirectoryName(_runtimeDir);
        if (!string.IsNullOrEmpty(repoRoot))
        {
            string topRelease = Path.Combine(repoRoot, "Release", "launch_citris.exe");
            if (File.Exists(topRelease)) return topRelease;

            string built = Path.Combine(repoRoot, "client_mod", "Release", "launch_citris.exe");
            if (File.Exists(built)) return built;
        }
        return null;
    }

    private static Label CreateInlineLabel(string text) => new()
    {
        Text = text,
        AutoSize = true,
        ForeColor = Color.FromArgb(190, 200, 215),
        Margin = new Padding(4, 6, 2, 0),
    };

    private static TextBox CreateTextBox(string initial, int width) => new()
    {
        Text = initial,
        Width = width,
        BackColor = Color.FromArgb(18, 22, 28),
        ForeColor = Color.FromArgb(235, 240, 245),
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(2, 3, 8, 3),
    };

    private static NumericUpDown CreatePortBox(ushort value) => new()
    {
        Minimum = 0,
        Maximum = 65535,
        Value = value,
        Width = 76,
        BackColor = Color.FromArgb(18, 22, 28),
        ForeColor = Color.FromArgb(235, 240, 245),
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(2, 3, 8, 3),
    };

    private static Button CreateButton(string text, Color backColor, int width) => new()
    {
        Text = text,
        Width = width,
        Height = 29,
        FlatStyle = FlatStyle.Flat,
        BackColor = backColor,
        ForeColor = Color.White,
        Margin = new Padding(6, 1, 4, 1),
    };
}
