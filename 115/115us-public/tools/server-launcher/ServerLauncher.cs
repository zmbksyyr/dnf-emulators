// DFO 115US 游戏服务器启动器（.NET Framework 4.x / WinForms 单文件）
// 用 C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe 编译，无需安装 SDK。
// 功能：选择本机模式或自定义公网 IP，一键启动/停止 wireprobe-pvf.exe；
//       可勾选随服启动 GM 后台(端口 5051，密码登录)；
//       可填写网关环境变量（KEY=VALUE，; 或换行分隔），随子进程注入，不改写本机/系统级变量；
//       存档 dfolan.sqlite3 的备份列表管理（手动备份/恢复，首次启动无备份时自动备份）；
//       启动前自动执行 prepare-inner-pvf 生成/校验内层 PVF。
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Net;
using System.Windows.Forms;

namespace DfoServerLauncher115
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new LauncherForm());
        }
    }

    internal sealed class LauncherForm : Form
    {
        private const string ServerExeName = "wireprobe-pvf.exe";
        private const string LauncherExeName = "dfolauncher.exe";
        private const string SettingsFileName = "launcher-settings.ini";
        private const int GmPort = 5051;
        private const int MinimumGmPasswordLength = 8;
        // 频道目录端口：客户端启动载荷（3?host?7001?probe?…）指向它，必须与 channel.local35.json 的 Listen 一致，不可随意改。
        private const int DirectoryPort = 7001;
        // 游戏频道端口块起点：一个频道一个端口（块长=频道数，默认 51 → 7101-7151）。
        // 2026-10-18 云服事故：游戏块曾从 7001 起与频道目录进程内双重绑定，整块挪到 7001 之外。
        private const int GamePortBase = 7101;
        private const int GamePortCountFallback = 51;
        // 原生自动选频道会排除 127.0.0.1（next33-channel.md）；目录/API 仍用它，
        // 游戏频道用同属本机回环的 127.0.0.2，沿用已验证的单机启动链。
        private const string LocalGameHost = "127.0.0.2";

        internal static string GameNetworkArguments(bool publicMode, string publicHost)
        {
            var listenHost = publicMode ? "0.0.0.0" : LocalGameHost;
            var advertiseHost = publicMode ? publicHost : LocalGameHost;
            return " -game-listen " + listenHost + ":" + GamePortBase
                + " -advertise-host " + advertiseHost;
        }

        private readonly RadioButton _localRadio = new RadioButton();
        private readonly RadioButton _publicRadio = new RadioButton();
        private readonly TextBox _ipBox = new TextBox();
        private readonly Label _modeDesc = new Label();
        private readonly CheckBox _gmBox = new CheckBox();
        private readonly TextBox _gmPasswordBox = new TextBox();
        private readonly Label _gmHint = new Label();
        private readonly TextBox _envBox = new TextBox();
        private readonly CheckBox _probeCheck = new CheckBox();
        private readonly CheckBox _utf8Check = new CheckBox();
        private readonly CheckBox _partyPopupCheck = new CheckBox();
        private readonly Button _startButton = new Button();
        private readonly Button _stopButton = new Button();
        private readonly Button _restartGmButton = new Button();
        private readonly Button _stopGmButton = new Button();
        private readonly Button _startGmButton = new Button();
        private readonly Button _backupButton = new Button();
        private readonly Button _precheckButton = new Button();
        private readonly Label _statusLabel = new Label();

        // 最近一次启动 GM 后台时的配置，供「重启GM后台」复用（无需重新走完整启动流程）
        private string _gmRootDir;
        private string _gmStorageCfg;
        private bool _gmPublicMode;
        private string _gmPassword;
        private readonly Timer _pollTimer = new Timer();
        private readonly BackgroundWorker _autoBackupWorker = new BackgroundWorker();
        private readonly BackgroundWorker _prepareWorker = new BackgroundWorker();

        public LauncherForm()
        {
            Text = "DFO 115US 服务器启动器（GM连接修复版）";
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(470, 720);
            BackColor = Color.FromArgb(0x14, 0x18, 0x22);
            Font = new Font("Microsoft YaHei UI", 9F);
            try { Icon = SystemIcons.Application; } catch { }

            BuildUi();
            LoadSettings();
            UpdateModeUi();
            UpdateGmUi();

            _pollTimer.Interval = 2000;
            _pollTimer.Tick += delegate { RefreshRunningState(); };
            _pollTimer.Start();
            RefreshRunningState();

            _autoBackupWorker.DoWork += AutoBackupWorker_DoWork;
            _autoBackupWorker.RunWorkerCompleted += AutoBackupWorker_Completed;
            _prepareWorker.DoWork += PrepareWorker_DoWork;
            _prepareWorker.RunWorkerCompleted += PrepareWorker_Completed;
            Shown += delegate { EnsureFirstStartupBackup(); };
        }

        private static Font F(float size, FontStyle style)
        {
            return new Font("Microsoft YaHei UI", size, style);
        }

        private string BaseDir
        {
            get { return AppDomain.CurrentDomain.BaseDirectory; }
        }

        private string ServerExePath
        {
            get { return Path.Combine(BaseDir, "bin", ServerExeName); }
        }

        private string LauncherExePath
        {
            get { return Path.Combine(BaseDir, "bin", LauncherExeName); }
        }

        private string GmToolExePath
        {
            get { return Path.Combine(BaseDir, "bin", "gmtool.exe"); }
        }

        private string SettingsPath
        {
            get { return Path.Combine(BaseDir, SettingsFileName); }
        }

        private string LogPath
        {
            get { return Path.Combine(BaseDir, "launcher.log"); }
        }

        private void WriteLog(string message)
        {
            try
            {
                File.AppendAllText(LogPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + "\n");
            }
            catch { /* logging must not crash the launcher */ }
        }

        private void BuildUi()
        {
            var title = new Label
            {
                Text = "DFO 115US 游戏服务器",
                ForeColor = Color.White,
                Font = F(17F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(28, 18),
                BackColor = BackColor
            };

            var sub = new Label
            {
                Text = "选择服务器工作模式后点击启动，IP 配置会自动切换",
                ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD),
                AutoSize = true,
                Location = new Point(30, 50),
                BackColor = BackColor
            };

            // ---- 模式选择卡片 ----
            var card = new Panel
            {
                Location = new Point(28, 78),
                Size = new Size(414, 178),
                BackColor = Color.FromArgb(0x1C, 0x22, 0x30)
            };

            _localRadio.Text = "本机模式（仅此电脑）";
            _localRadio.ForeColor = Color.White;
            _localRadio.Font = F(11F, FontStyle.Bold);
            _localRadio.AutoSize = true;
            _localRadio.Location = new Point(18, 14);
            _localRadio.Checked = true;
            _localRadio.BackColor = card.BackColor;
            _localRadio.CheckedChanged += delegate { UpdateModeUi(); };

            var localHint = new Label
            {
                Text = "仅本机能连接，用于单机调试。登录器 API 与管理面板只监听 127.0.0.1。",
                ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD),
                AutoSize = true,
                Location = new Point(40, 40),
                BackColor = card.BackColor
            };

            _publicRadio.Text = "公网模式（自定义 IP）";
            _publicRadio.ForeColor = Color.White;
            _publicRadio.Font = F(11F, FontStyle.Bold);
            _publicRadio.AutoSize = true;
            _publicRadio.Location = new Point(18, 84);
            _publicRadio.BackColor = card.BackColor;
            _publicRadio.CheckedChanged += delegate { UpdateModeUi(); };

            var ipLabel = new Label
            {
                Text = "公网 IP：",
                ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD),
                AutoSize = true,
                Location = new Point(40, 114),
                BackColor = card.BackColor
            };

            StyleInput(_ipBox);
            _ipBox.Location = new Point(108, 110);
            _ipBox.Width = 200;
            _ipBox.Text = "127.0.0.1";

            var ipHint = new Label
            {
                Text = "外网玩家连接此 IP；登录器 API 监听 5051。需在云安全组和防火墙放行端口。",
                ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD),
                AutoSize = true,
                Location = new Point(40, 138),
                BackColor = card.BackColor
            };

            card.Controls.AddRange(new Control[] { _localRadio, localHint, _publicRadio, ipLabel, _ipBox, ipHint });

            // ---- GM 后台卡片 ----
            var gmCard = new Panel
            {
                Location = new Point(28, 266),
                Size = new Size(414, 108),
                BackColor = Color.FromArgb(0x1C, 0x22, 0x30)
            };

            _gmBox.Text = "同时启动 GM 工具后台（网页管理，端口 " + GmPort + "）";
            _gmBox.ForeColor = Color.White;
            _gmBox.Font = F(10.5F, FontStyle.Bold);
            _gmBox.AutoSize = true;
            _gmBox.Location = new Point(18, 12);
            _gmBox.BackColor = gmCard.BackColor;
            _gmBox.CheckedChanged += delegate { UpdateGmUi(); };

            var gmPwdLabel = new Label
            {
                Text = "登录密码：",
                ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD),
                AutoSize = true,
                Location = new Point(40, 50),
                BackColor = gmCard.BackColor
            };

            StyleInput(_gmPasswordBox);
            _gmPasswordBox.Location = new Point(118, 46);
            _gmPasswordBox.Width = 180;
            _gmPasswordBox.PasswordChar = '●';
            _gmPasswordBox.Text = "";

            _gmHint.Text = "本机模式仅 127.0.0.1 可访问；公网模式需放行 TCP " + GmPort + "。密码至少 " + MinimumGmPasswordLength + " 位。";
            _gmHint.ForeColor = Color.FromArgb(0x6E, 0x7B, 0x93);
            _gmHint.Font = F(8F, FontStyle.Regular);
            _gmHint.AutoSize = true;
            _gmHint.Location = new Point(18, 80);
            _gmHint.BackColor = gmCard.BackColor;

            gmCard.Controls.AddRange(new Control[] { _gmBox, gmPwdLabel, _gmPasswordBox, _gmHint });

            // ---- 存档备份卡片 ----
            var backupCard = new Panel
            {
                Location = new Point(28, 384),
                Size = new Size(414, 56),
                BackColor = Color.FromArgb(0x1C, 0x22, 0x30)
            };

            _backupButton.Text = "存档备份管理…";
            _backupButton.Location = new Point(14, 12);
            _backupButton.Size = new Size(158, 32);
            _backupButton.FlatStyle = FlatStyle.Flat;
            _backupButton.FlatAppearance.BorderSize = 0;
            _backupButton.BackColor = Color.FromArgb(0x2E, 0x36, 0x48);
            _backupButton.ForeColor = Color.White;
            _backupButton.Font = F(10F, FontStyle.Bold);
            _backupButton.Cursor = Cursors.Hand;
            _backupButton.Click += BackupButton_Click;

            var backupHint = new Label
            {
                Text = "手动备份/恢复角色存档（runtime\\storage\\dfolan.sqlite3）。\n首次启动无任何备份时会自动备份；备份恢复需先停服。",
                ForeColor = Color.FromArgb(0x6E, 0x7B, 0x93),
                Font = F(8F, FontStyle.Regular),
                AutoSize = true,
                Location = new Point(184, 9),
                BackColor = backupCard.BackColor
            };

            backupCard.Controls.AddRange(new Control[] { _backupButton, backupHint });

            // ---- 模式动态说明 ----
            _modeDesc.ForeColor = Color.FromArgb(0x6E, 0x7B, 0x93);
            _modeDesc.AutoSize = true;
            _modeDesc.Location = new Point(30, 452);
            _modeDesc.BackColor = BackColor;

            // ---- 按钮 ----
            _startButton.Text = "启 动 服 务 器";
            _startButton.Location = new Point(28, 478);
            _startButton.Size = new Size(170, 46);
            _startButton.FlatStyle = FlatStyle.Flat;
            _startButton.FlatAppearance.BorderSize = 0;
            _startButton.BackColor = Color.FromArgb(0xFF, 0xB3, 0x00);
            _startButton.ForeColor = Color.FromArgb(0x1A, 0x12, 0x00);
            _startButton.Font = F(12F, FontStyle.Bold);
            _startButton.Cursor = Cursors.Hand;
            _startButton.Click += Start_Click;

            _stopButton.Text = "停 止 全 部";
            _stopButton.Location = new Point(206, 478);
            _stopButton.Size = new Size(110, 46);
            _stopButton.FlatStyle = FlatStyle.Flat;
            _stopButton.FlatAppearance.BorderSize = 0;
            _stopButton.BackColor = Color.FromArgb(0x2E, 0x36, 0x48);
            _stopButton.ForeColor = Color.FromArgb(0xE5, 0x48, 0x4D);
            _stopButton.Font = F(11F, FontStyle.Bold);
            _stopButton.Cursor = Cursors.Hand;
            _stopButton.Click += Stop_Click;

            _restartGmButton.Text = "重启GM后台";
            _restartGmButton.Location = new Point(324, 478);
            _restartGmButton.Size = new Size(118, 46);
            _restartGmButton.FlatStyle = FlatStyle.Flat;
            _restartGmButton.FlatAppearance.BorderSize = 0;
            _restartGmButton.BackColor = Color.FromArgb(0x2E, 0x36, 0x48);
            _restartGmButton.ForeColor = Color.FromArgb(0x4F, 0xC3, 0xF7);
            _restartGmButton.Font = F(10.5F, FontStyle.Bold);
            _restartGmButton.Cursor = Cursors.Hand;
            _restartGmButton.Click += RestartGm_Click;

            _startGmButton.Text = "启动GM后台";
            _startGmButton.Location = new Point(28, 528);
            _startGmButton.Size = new Size(180, 34);
            _startGmButton.FlatStyle = FlatStyle.Flat;
            _startGmButton.FlatAppearance.BorderSize = 0;
            _startGmButton.BackColor = Color.FromArgb(0x2E, 0x36, 0x48);
            _startGmButton.ForeColor = Color.FromArgb(0x36, 0xB3, 0x7E);
            _startGmButton.Font = F(10F, FontStyle.Bold);
            _startGmButton.Cursor = Cursors.Hand;
            _startGmButton.Click += StartGm_Click;

            _stopGmButton.Text = "仅停止GM后台";
            _stopGmButton.Location = new Point(216, 528);
            _stopGmButton.Size = new Size(180, 34);
            _stopGmButton.FlatStyle = FlatStyle.Flat;
            _stopGmButton.FlatAppearance.BorderSize = 0;
            _stopGmButton.BackColor = Color.FromArgb(0x2E, 0x36, 0x48);
            _stopGmButton.ForeColor = Color.FromArgb(0xE0, 0xA5, 0x2C);
            _stopGmButton.Font = F(10F, FontStyle.Bold);
            _stopGmButton.Cursor = Cursors.Hand;
            _stopGmButton.Click += StopGmOnly_Click;

            _precheckButton.Text = "环境预检";
            _precheckButton.Location = new Point(356, 22);
            _precheckButton.Size = new Size(86, 30);
            _precheckButton.FlatStyle = FlatStyle.Flat;
            _precheckButton.FlatAppearance.BorderSize = 0;
            _precheckButton.BackColor = Color.FromArgb(0x2E, 0x36, 0x48);
            _precheckButton.ForeColor = Color.FromArgb(0x4F, 0xC3, 0xF7);
            _precheckButton.Font = F(9F, FontStyle.Bold);
            _precheckButton.Cursor = Cursors.Hand;
            _precheckButton.Click += Precheck_Click;

            // ---- 网关环境变量卡片 ----
            var envCard = new Panel
            {
                Location = new Point(28, 566),
                Size = new Size(414, 130),
                BackColor = Color.FromArgb(0x1C, 0x22, 0x30)
            };

            var envTitle = new Label
            {
                Text = "网关环境变量（改动后需停止再启动才生效）",
                ForeColor = Color.White,
                Font = F(10.5F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(18, 8),
                BackColor = envCard.BackColor
            };

            _probeCheck.Text = "红门探针：CH.103 红门直进命运抉择 400001963";
            _probeCheck.ForeColor = Color.FromArgb(0xE0, 0xA5, 0x2C);
            _probeCheck.Font = F(9.5F, FontStyle.Bold);
            _probeCheck.AutoSize = true;
            _probeCheck.Location = new Point(18, 32);
            _probeCheck.BackColor = envCard.BackColor;

            _utf8Check.Text = "线路文本 UTF-8（B-1 中文角色名/频道名口径）";
            _utf8Check.ForeColor = Color.FromArgb(0x4F, 0xC3, 0xF7);
            _utf8Check.Font = F(9.5F, FontStyle.Bold);
            _utf8Check.AutoSize = true;
            _utf8Check.Location = new Point(18, 56);
            _utf8Check.BackColor = envCard.BackColor;
            _utf8Check.Checked = true; // B-1 已是网关基线，默认注入；ini 里 wire_utf8=0 仍可关闭

            _partyPopupCheck.Text = "真人组队邀请原生弹窗（被邀请人确认后才入队）";
            _partyPopupCheck.ForeColor = Color.FromArgb(0x6F, 0xD8, 0x8A);
            _partyPopupCheck.Font = F(9.5F, FontStyle.Bold);
            _partyPopupCheck.AutoSize = true;
            _partyPopupCheck.Location = new Point(18, 80);
            _partyPopupCheck.BackColor = envCard.BackColor;
            _partyPopupCheck.Checked = true; // 不注入时网关沿用「直接入队、不弹窗」旧行为；ini 里 party_popup=0 可关

            var envOtherLabel = new Label
            {
                Text = "其它：",
                ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD),
                Font = F(9F, FontStyle.Regular),
                AutoSize = true,
                Location = new Point(18, 108),
                BackColor = envCard.BackColor
            };

            StyleInput(_envBox);
            _envBox.Location = new Point(62, 104);
            _envBox.Size = new Size(334, 22);
            _envBox.Font = F(9.5F, FontStyle.Regular);
            var envTip = new ToolTip();
            envTip.SetToolTip(_envBox, "额外变量：KEY=VALUE，多条用 ; 或换行分隔；同名键以这里为准。");
            envTip.SetToolTip(_probeCheck, "注入 DFO_GUIDE_DUNGEON_OVERRIDE=103=400001963");
            envTip.SetToolTip(_utf8Check, "注入 DFO_WIRE_TEXT_UTF8=1");
            envTip.SetToolTip(_partyPopupCheck, "注入 DFO_PARTY_INVITE_POPUP=1；关掉后回到不弹窗直接入队");

            envCard.Controls.AddRange(new Control[] { envTitle, _probeCheck, _utf8Check, _partyPopupCheck, envOtherLabel, _envBox });

            _statusLabel.ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD);
            _statusLabel.AutoSize = true;
            _statusLabel.Location = new Point(30, 700);
            _statusLabel.BackColor = BackColor;

            Controls.AddRange(new Control[] { title, sub, card, gmCard, backupCard, envCard, _modeDesc, _startButton, _stopButton, _restartGmButton, _stopGmButton, _startGmButton, _precheckButton, _statusLabel });
            AcceptButton = _startButton;
        }

        private static void StyleInput(TextBox box)
        {
            box.BackColor = Color.FromArgb(0x0F, 0x13, 0x1C);
            box.ForeColor = Color.White;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Font = F(11F, FontStyle.Regular);
        }

        // ---------- 设置记忆 ----------

        private void LoadSettings()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return;
                foreach (var raw in File.ReadAllLines(SettingsPath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    var val = line.Substring(eq + 1).Trim();
                    if (key == "public_ip" && val.Length > 0) _ipBox.Text = val;
                    else if (key == "mode" && val == "public") _publicRadio.Checked = true;
                    else if (key == "gm_enabled") _gmBox.Checked = (val == "1" || val.ToLowerInvariant() == "true");
                    else if (key == "gm_password" && val.Length > 0) _gmPasswordBox.Text = val;
                    else if (key == "env") _envBox.Text = val;
                    else if (key == "fate_probe") _probeCheck.Checked = (val == "1");
                    else if (key == "wire_utf8") _utf8Check.Checked = (val == "1");
                    else if (key == "party_popup") _partyPopupCheck.Checked = (val == "1");
                }
            }
            catch { /* 配置损坏不影响使用 */ }
        }

        private void SaveSettings(string host)
        {
            try
            {
                File.WriteAllText(SettingsPath,
                    "# DFO 115US 服务器启动器配置" + Environment.NewLine +
                    "mode=" + (_publicRadio.Checked ? "public" : "local") + Environment.NewLine +
                    "public_ip=" + host + Environment.NewLine +
                    "gm_enabled=" + (_gmBox.Checked ? "1" : "0") + Environment.NewLine +
                    "gm_password=" + _gmPasswordBox.Text.Trim() + Environment.NewLine +
                    "fate_probe=" + (_probeCheck.Checked ? "1" : "0") + Environment.NewLine +
                    "wire_utf8=" + (_utf8Check.Checked ? "1" : "0") + Environment.NewLine +
                    "party_popup=" + (_partyPopupCheck.Checked ? "1" : "0") + Environment.NewLine +
                    "env=" + NormalizeEnvText(_envBox.Text) + Environment.NewLine);
            }
            catch { /* 只读目录不影响本次启动 */ }
        }

        // ---------- 网关环境变量（给网关子进程注入取证开关，不改写本机/系统级变量） ----------

        private const string ProbeEnvPair = "DFO_GUIDE_DUNGEON_OVERRIDE=103=400001963";
        private const string Utf8EnvPair = "DFO_WIRE_TEXT_UTF8=1";
        private const string PartyPopupEnvPair = "DFO_PARTY_INVITE_POPUP=1";

        // 三个勾选项拼成同一份 KEY=VALUE 文本，和「其它」输入框一起交给 ParseManualEnv 解析。
        private string CurrentEnvSpec()
        {
            var parts = new List<string>();
            if (_probeCheck.Checked) parts.Add(ProbeEnvPair);
            if (_utf8Check.Checked) parts.Add(Utf8EnvPair);
            if (_partyPopupCheck.Checked) parts.Add(PartyPopupEnvPair);
            var extra = _envBox.Text.Trim();
            if (extra.Length > 0) parts.Add(extra);
            return string.Join("; ", Array.ConvertAll(parts.ToArray(), s => s));
        }

        // ini 里只存一行；换行与 ; 等价，读回后仍由 ParseManualEnv 拆开。
        private string NormalizeEnvText(string raw)
        {
            List<string> invalid;
            var pairs = ParseManualEnv(raw, out invalid);
            var parts = new string[pairs.Count];
            for (var i = 0; i < pairs.Count; i++) parts[i] = pairs[i].Key + "=" + pairs[i].Value;
            foreach (var bad in invalid) WriteLog("网关环境变量未保存（格式应为 KEY=VALUE）: " + bad);
            return string.Join("; ", parts);
        }

        internal static List<KeyValuePair<string, string>> ParseManualEnv(string raw, out List<string> invalid)
        {
            var pairs = new List<KeyValuePair<string, string>>();
            invalid = new List<string>();
            if (string.IsNullOrEmpty(raw)) return pairs;
            foreach (var piece in raw.Split(new[] { ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var entry = piece.Trim();
                if (entry.Length == 0) continue;
                var eq = entry.IndexOf('=');
                var key = eq > 0 ? entry.Substring(0, eq).Trim() : string.Empty;
                if (key.Length == 0 || key.IndexOf(' ') >= 0)
                {
                    invalid.Add(entry);
                    continue;
                }
                pairs.Add(new KeyValuePair<string, string>(key, entry.Substring(eq + 1).Trim()));
            }
            return pairs;
        }

        // ---------- 界面状态 ----------

        private bool PublicMode
        {
            get { return _publicRadio.Checked; }
        }

        private bool GmEnabled
        {
            get { return _gmBox.Checked; }
        }

        private void UpdateModeUi()
        {
            if (PublicMode)
            {
                _modeDesc.Text = "当前模式：公网模式  →  -game-listen 0.0.0.0:" + GamePortBase + " -advertise-host " + (_ipBox.Text.Trim().Length > 0 ? _ipBox.Text.Trim() : "<IP>") + "（频道目录 0.0.0.0:" + DirectoryPort + "）";
                _ipBox.Focus();
            }
            else
            {
                _modeDesc.Text = "当前模式：本机模式  →" + GameNetworkArguments(false, null) + "（频道目录 127.0.0.1:" + DirectoryPort + "）";
            }
        }

        private void UpdateGmUi()
        {
            _gmPasswordBox.Enabled = _gmBox.Checked;
        }

        private static Process[] GetServerProcesses()
        {
            return Array.FindAll(Process.GetProcesses(), p =>
            {
                try { return string.Equals(p.ProcessName, "wireprobe-pvf", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
        }

        private static Process[] GetGmToolProcesses()
        {
            return Array.FindAll(Process.GetProcesses(), p =>
            {
                try { return string.Equals(p.ProcessName, "gmtool", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
        }

        // 完整 GM 工具子进程（与 gmtool 一起随「停止」结束）。
        private static Process[] GetGmBridgeProcesses()
        {
            return Array.FindAll(Process.GetProcesses(), p =>
            {
                try { return string.Equals(p.ProcessName, "gmbridge", StringComparison.OrdinalIgnoreCase); }
                catch { return false; }
            });
        }

        private void RefreshRunningState()
        {
            var procs = GetServerProcesses();
            var gmProcs = GetGmToolProcesses();
            var gbProcs = GetGmBridgeProcesses();

            var gameRunning = procs.Length > 0;
            var gmRunning = gmProcs.Length > 0 || gbProcs.Length > 0;

            // GM 独立按钮：停止/重启在 GM 运行时可用；启动在 GM 未运行时可用
            _stopGmButton.Enabled = gmRunning;
            _restartGmButton.Enabled = gmRunning;
            _startGmButton.Enabled = !gmRunning;

            var gameDesc = gameRunning
                ? "● 游戏运行中（wireprobe PID: " + string.Join(", ", Array.ConvertAll(procs, p => p.Id.ToString())) + "）"
                : "○ 游戏未运行";

            var gmDesc = gmRunning
                ? "GM后台运行中"
                : "GM后台未运行";

            if (gameRunning)
            {
                _statusLabel.Text = gameDesc + "  |  " + gmDesc;
                _statusLabel.ForeColor = Color.FromArgb(0x36, 0xB3, 0x7E);
                _startButton.Enabled = false;
                _stopButton.Enabled = true;
                return;
            }
            // 网关未运行但 GM 后台进程仍在（gmtool / gmbridge）：同样允许「停止」清理，
            // 否则残留进程占住 5051/5052，重新启动时 gmtool 拉不起来。
            if (gmRunning)
            {
                var gmDetail = new List<string>();
                foreach (var p in gmProcs) gmDetail.Add("gmtool PID=" + p.Id);
                foreach (var p in gbProcs) gmDetail.Add("gmbridge PID=" + p.Id);
                _statusLabel.Text = gameDesc + "  |  " + gmDesc + "（" + string.Join("、", gmDetail.ToArray()) + "）";
                _statusLabel.ForeColor = Color.FromArgb(0xE0, 0xA5, 0x2C);
                _startButton.Enabled = false;
                _stopButton.Enabled = true;
                return;
            }
            _statusLabel.Text = gameDesc + "  |  " + gmDesc;
            _statusLabel.ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD);
            _startButton.Enabled = true;
            _stopButton.Enabled = false;
        }

        // ---------- 启动 / 停止 ----------

        private void Start_Click(object sender, EventArgs e)
        {
            if (!File.Exists(ServerExePath))
            {
                MessageBox.Show(this,
                    "在启动器同目录的 bin\\ 下找不到 " + ServerExeName + "。\n请把本程序放到服务器部署目录后再运行。\n\n当前目录：" + BaseDir,
                    "缺少服务器程序", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string ip;
            if (PublicMode)
            {
                ip = _ipBox.Text.Trim();
                IPAddress parsed;
                if (ip.Length == 0 || !IPAddress.TryParse(ip, out parsed) || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                {
                    MessageBox.Show(this, "请填写正确的公网 IPv4 地址，例如 192.0.2.140。", "IP 格式不正确", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _ipBox.Focus();
                    return;
                }
                if (IPAddress.IsLoopback(parsed))
                {
                    var r = MessageBox.Show(this, "填写的是回环地址 127.x.x.x，外网玩家将无法连接。\n是否改用“本机模式”启动？",
                        "确认 IP", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r == DialogResult.Yes) { _localRadio.Checked = true; return; }
                }
            }
            else
            {
                ip = LocalGameHost;
            }

            string gmPassword = null;
            if (GmEnabled)
            {
                gmPassword = _gmPasswordBox.Text.Trim();
                if (gmPassword.Length < MinimumGmPasswordLength)
                {
                    MessageBox.Show(this, "已勾选启动 GM 后台，请填写至少 " + MinimumGmPasswordLength + " 位的登录密码。",
                        "GM 密码不符合要求", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    _gmPasswordBox.Focus();
                    return;
                }
                if (!File.Exists(GmToolExePath))
                {
                    MessageBox.Show(this, "已勾选启动 GM 后台，但 bin\\ 下找不到 gmtool.exe。\n请重新运行 tools\\pack-server.bat 生成完整部署包。",
                        "缺少 GM 工具程序", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return;
                }
            }

            if (GetServerProcesses().Length > 0 || GetGmToolProcesses().Length > 0 || GetGmBridgeProcesses().Length > 0)
            {
                MessageBox.Show(this, "检测到 wireprobe-pvf.exe / gmtool.exe / gmbridge.exe 已在运行，请勿重复启动。\n如需切换 IP 或 GM 设置，请先点击“停止”再启动。",
                    "服务器已在运行", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var pendingEnvText = CurrentEnvSpec();
            List<string> badEnv;
            var pendingEnv = ParseManualEnv(pendingEnvText, out badEnv);
            if (badEnv.Count > 0)
            {
                var warn = MessageBox.Show(this,
                    "下面这几行不是 KEY=VALUE，本次不会注入网关：\n\n" + string.Join("\n", Array.ConvertAll(badEnv.ToArray(), s => "  " + s))
                    + "\n\n本次仍会注入 " + pendingEnv.Count + " 个变量。点「确定」继续启动，点「取消」回去修改。",
                    "网关环境变量格式", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
                if (warn != DialogResult.OK) return;
            }

            // 先执行 prepare-inner-pvf
            _startButton.Enabled = false;
            _statusLabel.Text = "正在准备内层 PVF（约 760 MB，请稍候）…";
            _statusLabel.ForeColor = Color.FromArgb(0xFF, 0xB3, 0x00);

            _prepareWorker.RunWorkerAsync(new PrepareArgs { Ip = ip, PublicMode = PublicMode, GmEnabled = GmEnabled, GmPassword = gmPassword, ManualEnv = pendingEnvText });
        }

        private sealed class PrepareArgs
        {
            public string Ip;
            public bool PublicMode;
            public bool GmEnabled;
            public string GmPassword;
            public string ManualEnv;
        }

        private void PrepareWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            var args = (PrepareArgs)e.Argument;

            // 1. prepare-inner-pvf
            var psi = new ProcessStartInfo();
            psi.FileName = LauncherExePath;
            // BaseDir 以 \ 结尾，直接拼进引号会导致 \" 被解析为转义符，必须先 TrimEnd
            var rootDir = BaseDir.TrimEnd('\\');
            var clientDir = Path.Combine(rootDir, "data");
            psi.Arguments = "prepare-inner-pvf --root \"" + rootDir + "\" --client \"" + clientDir + "\"";
            psi.WorkingDirectory = BaseDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;

            using (var p = Process.Start(psi))
            {
                string stdout = p.StandardOutput.ReadToEnd();
                string stderr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                WriteLog("=== prepare-inner-pvf ===");
                WriteLog("cmd: " + psi.FileName + " " + psi.Arguments);
                WriteLog("exit: " + p.ExitCode);
                if (!string.IsNullOrEmpty(stdout)) WriteLog("stdout:\n" + stdout);
                if (!string.IsNullOrEmpty(stderr)) WriteLog("stderr:\n" + stderr);
                if (p.ExitCode != 0)
                {
                    throw new InvalidOperationException("prepare-inner-pvf 失败：" + stderr + "\n" + stdout);
                }
            }

            // 2. Read manifest SHA256 — must extract inner.sha256 exactly as 64 hex chars
            string pvfSha256 = "";
            var manifestPath = Path.Combine(BaseDir, "server", "work", "client-build", "Script.inner.manifest.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    var json = File.ReadAllText(manifestPath);
                    // Regex: find "inner" object, then "sha256":"64-hex-chars" inside it
                    var match = System.Text.RegularExpressions.Regex.Match(json,
                        "\"inner\"[^}]*\"sha256\"\\s*:\\s*\"([0-9a-fA-F]{64})\"",
                        System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (match.Success)
                    {
                        pvfSha256 = match.Groups[1].Value.ToLowerInvariant();
                    }
                    WriteLog("manifest sha256 extracted: " + (pvfSha256.Length > 0 ? pvfSha256.Substring(0, Math.Min(16, pvfSha256.Length)) + "... (" + pvfSha256.Length + " chars)" : "(empty)"));
                }
                catch (Exception ex)
                {
                    WriteLog("manifest parse failed: " + ex.Message);
                }
            }
            else
            {
                WriteLog("manifest not found: " + manifestPath);
            }

            e.Result = new LaunchArgs { Ip = args.Ip, PublicMode = args.PublicMode, GmEnabled = args.GmEnabled, GmPassword = args.GmPassword, PvfSha256 = pvfSha256, ManualEnv = args.ManualEnv };
        }

        private sealed class LaunchArgs
        {
            public string Ip;
            public bool PublicMode;
            public bool GmEnabled;
            public string GmPassword;
            public string PvfSha256;
            public string ManualEnv;
        }

        private void PrepareWorker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Error != null)
            {
                WriteLog("启动失败：" + e.Error.Message);
                WriteLog("日志文件：" + LogPath);
                _statusLabel.Text = "○ 服务器未运行";
                _statusLabel.ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD);
                _startButton.Enabled = true;
                MessageBox.Show(this, "内层 PVF 准备失败：\n" + e.Error.Message + "\n\n详细日志已保存到：\n" + LogPath, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            var args = (LaunchArgs)e.Result;
            try
            {
                LaunchServer(args.Ip, args.PublicMode, args.GmEnabled, args.GmPassword, args.PvfSha256, args.ManualEnv);
                SaveSettings(args.Ip);
                WriteLog("服务器启动成功，IP=" + args.Ip + (args.PublicMode ? " (公网模式)" : " (本机模式)"));
                RefreshRunningState();
            }
            catch (Exception ex)
            {
                WriteLog("启动失败：" + ex.Message);
                _statusLabel.Text = "○ 服务器未运行";
                _statusLabel.ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD);
                _startButton.Enabled = true;
                MessageBox.Show(this, "启动失败：\n" + ex.Message + "\n\n详细日志已保存到：\n" + LogPath, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // SetEnvIfFileExists sets env[key]=relativePath only when the file exists under BaseDir.
        // Mirrors gateway.go mountEnvTable behavior: skip silently when missing.
        private void SetEnvIfFileExists(System.Collections.Specialized.StringDictionary env, string key, string relativePath)
        {
            if (File.Exists(Path.Combine(BaseDir, relativePath.Replace('/', '\\'))))
            {
                env[key] = relativePath;
                WriteLog(key + " set");
            }
        }

        // TestBind：直接试绑定 0.0.0.0:port。比 connect 探测更可靠——能捕捉 winnat 保留段
        // 这类"没有监听者但 bind 失败"的占用（云服务器常见，netstat 里看不到）。
        private static bool TestBind(int port, out string error)
        {
            error = null;
            System.Net.Sockets.TcpListener l = null;
            try { l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, port); l.Start(); return true; }
            catch (Exception ex) { error = ex.Message; return false; }
            finally { if (l != null) l.Stop(); }
        }

        private static string RunCapture(string file, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(file, args);
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (var p = Process.Start(psi)) { var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(6000); return o ?? ""; }
            }
            catch { return ""; }
        }

        // IsInReservedTcpRange：7001 是否落在 Hyper-V/winnat 保留端口段内
        private static bool IsInReservedTcpRange(int port, out string matchedRange)
        {
            matchedRange = null;
            foreach (var raw in RunCapture("netsh.exe", "interface ipv4 show excludedportrange protocol=tcp").Split('\n'))
            {
                var parts = raw.Trim().Split(new char[0], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                int a, b;
                if (!int.TryParse(parts[0], out a) || !int.TryParse(parts[1], out b)) continue;
                if (port >= a && port <= b) { matchedRange = a + " - " + b; return true; }
            }
            return false;
        }

        // FindTcpListeners returns PIDs of processes LISTENING on the given TCP port (netstat parse).
        private static System.Collections.Generic.List<int> FindTcpListeners(int port)
        {
            var pids = new System.Collections.Generic.List<int>();
            var suffix = ":" + port.ToString();
            foreach (var raw in RunCapture("netstat.exe", "-ano -p tcp").Split('\n'))
            {
                var line = raw;
                if (line.IndexOf("LISTENING", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var parts = line.Split(new char[0], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5) continue;
                if (!parts[1].EndsWith(suffix, StringComparison.Ordinal)) continue;
                int pid;
                if (int.TryParse(parts[parts.Length - 1], out pid) && pid > 0 && !pids.Contains(pid))
                    pids.Add(pid);
            }
            return pids;
        }

        // FindUdpHolders：扫描 UDP 端口段 [from,to] 的占用进程（组队/PvP 中继段）
        private static List<int> FindUdpHolders(int portFrom, int portTo)
        {
            var pids = new List<int>();
            foreach (var raw in RunCapture("netstat.exe", "-ano -p udp").Split('\n'))
            {
                var parts = raw.Trim().Split(new char[0], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 4 || !parts[0].StartsWith("UDP", StringComparison.OrdinalIgnoreCase)) continue;
                var colon = parts[1].LastIndexOf(':');
                if (colon < 0) continue;
                int port;
                if (!int.TryParse(parts[1].Substring(colon + 1), out port)) continue;
                if (port < portFrom || port > portTo) continue;
                int pid;
                if (int.TryParse(parts[parts.Length - 1], out pid) && pid > 0 && !pids.Contains(pid)) pids.Add(pid);
            }
            return pids;
        }

        // 端口占用自检：先试绑定，发现占用时自动清理。残留的本方网关直接结束；其他进程弹窗确认后结束。
        private void EnsureGamePortFree(int port)
        {
            string bindErr;
            if (TestBind(port, out bindErr)) return;
            WriteLog("端口 " + port + " 试绑定失败(" + bindErr + ")，启动自检清理");
            foreach (var pid in FindTcpListeners(port))
            {
                Process proc = null;
                string name = "?";
                try { proc = Process.GetProcessById(pid); name = proc.ProcessName; } catch { }
                WriteLog("占用者: PID=" + pid + " 进程=" + name);
                if (proc == null) continue; // 刚好看完就退了
                if (name.Equals("wireprobe-pvf", StringComparison.OrdinalIgnoreCase))
                {
                    try { proc.Kill(); proc.WaitForExit(5000); WriteLog("已自动结束残留网关 PID=" + pid); }
                    catch (Exception ex) { WriteLog("结束残留网关 PID=" + pid + " 失败: " + ex.Message); }
                    continue;
                }
                if (pid == 4) break; // 系统进程：留给下方保留段/预检提示
                var text = "端口 " + port + " 被以下进程占用：\n\n    " + name + " (PID " + pid + ")\n\n是否结束它并继续启动？";
                var r = (DialogResult)this.Invoke((Func<DialogResult>)delegate
                {
                    return MessageBox.Show(this, text, "端口占用自检", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                });
                if (r != DialogResult.Yes)
                    throw new InvalidOperationException("端口 " + port + " 被 " + name + " (PID " + pid + ") 占用，已取消启动。");
                try { proc.Kill(); proc.WaitForExit(5000); WriteLog("用户确认，已结束 PID=" + pid + " (" + name + ")"); }
                catch (Exception ex)
                {
                    WriteLog("结束 PID=" + pid + " 失败: " + ex.Message);
                    throw new InvalidOperationException("无法结束占用进程 " + name + " (PID " + pid + ")：\n" + ex.Message + "\n\n请以管理员身份运行启动器后重试。");
                }
            }
            System.Threading.Thread.Sleep(300);
            if (TestBind(port, out bindErr)) { WriteLog("端口 " + port + " 已释放，继续启动"); return; }
            string range;
            if (IsInReservedTcpRange(port, out range))
                throw new InvalidOperationException("端口 " + port + " 落在 Windows 保留端口段(" + range + ")——没有监听进程但系统拒绝绑定。\n请点主界面右上角「环境预检」→「一键修复全部」重置 winnat 后重试。");
            throw new InvalidOperationException("端口 " + port + " 仍不可用：" + bindErr + "\n请点主界面右上角「环境预检」按钮排查。");
        }

        // 启动前端口自检：频道目录 7001 + 游戏频道端口块（7101 起，块长=频道数）。
        // 2026-10-18 云服事故：游戏块曾从 7001 起，与频道目录在进程内双重绑定 —— 两个段都要查。
        private void EnsureLaunchPortsFree(bool gmEnabled)
        {
            EnsureGamePortFree(DirectoryPort);
            var count = GetChannelCount(BaseDir.TrimEnd('\\'));
            for (int p = GamePortBase; p < GamePortBase + count; p++)
                EnsureGamePortFree(p);
            if (gmEnabled) EnsureGamePortFree(GmPort);
        }

        // 频道数 = 游戏端口块长度（wireprobe 的 extraPorts = 频道数 - 1，主监听 + 额外端口 = 频道数个端口）。
        // 从 configs\channel.local35.json 数 "ID" 行；读不到时退回 51（当前部署包的实际频道数）。
        private static int GetChannelCount(string rootDir)
        {
            try
            {
                var json = File.ReadAllText(Path.Combine(rootDir, "configs", "channel.local35.json"));
                var n = System.Text.RegularExpressions.Regex.Matches(json, "\"ID\"\\s*:").Count;
                return n > 0 ? n : GamePortCountFallback;
            }
            catch { return GamePortCountFallback; }
        }

        // FindTcpListenersInRange：一次 netstat 扫描 TCP 端口段 [from,to] 内所有 LISTENING 占用（端口 → PID 列表）
        private static System.Collections.Generic.Dictionary<int, List<int>> FindTcpListenersInRange(int from, int to)
        {
            var map = new System.Collections.Generic.Dictionary<int, List<int>>();
            foreach (var raw in RunCapture("netstat.exe", "-ano -p tcp").Split('\n'))
            {
                if (raw.IndexOf("LISTENING", StringComparison.OrdinalIgnoreCase) < 0) continue;
                var parts = raw.Split(new char[0], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 5) continue;
                var colon = parts[1].LastIndexOf(':');
                if (colon < 0) continue;
                int port;
                if (!int.TryParse(parts[1].Substring(colon + 1), out port) || port < from || port > to) continue;
                int pid;
                if (!int.TryParse(parts[parts.Length - 1], out pid) || pid <= 0) continue;
                List<int> list;
                if (!map.TryGetValue(port, out list)) { list = new List<int>(); map[port] = list; }
                if (!list.Contains(pid)) list.Add(pid);
            }
            return map;
        }

        // ---------- 环境预检 ----------

        private void Precheck_Click(object sender, EventArgs e)
        {
            WriteLog("环境预检: 开始扫描");
            using (var f = new PrecheckForm(RunPrechecks(), new Func<List<CheckItem>>(RunPrechecks)))
                f.ShowDialog(this);
        }

        private void AddEnvLeakItem(List<CheckItem> items, EnvironmentVariableTarget target)
        {
            var label = target == EnvironmentVariableTarget.User ? "用户级" : "系统级";
            var leaked = new List<string>();
            try
            {
                foreach (System.Collections.DictionaryEntry de in Environment.GetEnvironmentVariables(target))
                {
                    var k = de.Key.ToString();
                    if (k.StartsWith("DFO_", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("GOMEMLIMIT", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("GOGC", StringComparison.OrdinalIgnoreCase) ||
                        k.Equals("GOMAXPROCS", StringComparison.OrdinalIgnoreCase))
                        leaked.Add(k);
                }
            }
            catch { }
            if (leaked.Count == 0)
            {
                items.Add(new CheckItem { Name = label + "环境变量泄漏", Status = 0, Detail = "无残留 DFO_* / Go 调优变量" });
                return;
            }
            leaked.Sort();
            items.Add(new CheckItem
            {
                Name = label + "环境变量泄漏",
                Status = 2,
                Detail = "发现 " + leaked.Count + " 个残留变量（会静默覆盖启动器注入的配置）：" + string.Join("、", leaked.ToArray()),
                Fix = delegate
                {
                    var cleared = 0;
                    var failed = new List<string>();
                    foreach (var k in leaked)
                    {
                        try { Environment.SetEnvironmentVariable(k, null, target); cleared++; WriteLog("预检清理: 清除" + label + "变量 " + k); }
                        catch { failed.Add(k); }
                    }
                    return failed.Count == 0
                        ? "已清除 " + cleared + " 个变量"
                        : "已清除 " + cleared + " 个；" + failed.Count + " 个失败（需管理员权限）：" + string.Join("、", failed.ToArray());
                }
            });
        }

        private string KillPidsForPort(List<int> pids)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var pid in pids)
            {
                Process proc = null; string name = "?";
                try { proc = Process.GetProcessById(pid); name = proc.ProcessName; } catch { }
                if (proc == null) { sb.AppendLine("PID " + pid + " 已自行退出"); continue; }
                if (pid == 4) { sb.AppendLine("跳过系统进程 (PID 4)"); continue; }
                if (!name.Equals("wireprobe-pvf", StringComparison.OrdinalIgnoreCase))
                {
                    var r = MessageBox.Show(this, "确认结束进程 " + name + " (PID " + pid + ")？", "端口清理确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) { sb.AppendLine("跳过 " + name + " (PID " + pid + ")"); continue; }
                }
                try { proc.Kill(); proc.WaitForExit(5000); WriteLog("预检清理: 结束 " + name + " PID=" + pid); sb.AppendLine("已结束 " + name + " (PID " + pid + ")"); }
                catch (Exception ex) { sb.AppendLine("结束 " + name + " (PID " + pid + ") 失败：" + ex.Message + "（可右键管理员运行启动器）"); }
            }
            var s = sb.ToString().Trim();
            return s.Length == 0 ? "无可处理进程" : s;
        }

        private string ResetWinnat()
        {
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c net stop winnat && net start winnat && echo. && echo winnat 重置完成，可关闭本窗口 && pause");
                psi.Verb = "runas";
                psi.UseShellExecute = true;
                Process.Start(psi);
                WriteLog("预检修复: 请求管理员重置 winnat");
                return "已弹出管理员窗口执行 net stop/start winnat（请在 UAC 中确认），完成后点「重新扫描」验证";
            }
            catch (Exception ex) { return "请求管理员权限失败：" + ex.Message; }
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        internal class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            public MEMORYSTATUSEX() { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(MEMORYSTATUSEX)); }
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        private static extern bool GlobalMemoryStatusEx(MEMORYSTATUSEX lpBuffer);

        private List<CheckItem> RunPrechecks()
        {
            var items = new List<CheckItem>();
            var rootDir = BaseDir.TrimEnd('\\');

            // 1. 频道目录 TCP 7001 监听占用（客户端启动载荷指向此端口）
            var holders = FindTcpListeners(DirectoryPort);
            if (holders.Count == 0)
                items.Add(new CheckItem { Name = "频道目录 TCP " + DirectoryPort + " — 监听占用", Status = 0, Detail = "无进程监听该端口" });
            else
            {
                var desc = new List<string>();
                foreach (var pid in holders)
                {
                    string name = "?";
                    try { name = Process.GetProcessById(pid).ProcessName; } catch { }
                    desc.Add(name + " (PID " + pid + ")");
                }
                items.Add(new CheckItem
                {
                    Name = "频道目录 TCP " + DirectoryPort + " — 监听占用",
                    Status = 2,
                    Detail = "被占用：" + string.Join("、", desc.ToArray()),
                    Fix = delegate { return KillPidsForPort(holders); }
                });
            }

            // 2. 频道目录 TCP 7001 试绑定
            string bindErr;
            if (TestBind(DirectoryPort, out bindErr))
                items.Add(new CheckItem { Name = "频道目录 TCP " + DirectoryPort + " — 试绑定", Status = 0, Detail = "可以正常绑定 0.0.0.0:" + DirectoryPort });
            else
            {
                string range;
                if (IsInReservedTcpRange(DirectoryPort, out range))
                    items.Add(new CheckItem
                    {
                        Name = "频道目录 TCP " + DirectoryPort + " — 试绑定",
                        Status = 2,
                        Detail = "无监听进程但绑定失败——" + DirectoryPort + " 落在 Windows 保留端口段(" + range + ")，需重置 winnat",
                        Fix = ResetWinnat
                    });
                else
                    items.Add(new CheckItem { Name = "频道目录 TCP " + DirectoryPort + " — 试绑定", Status = 2, Detail = "绑定失败：" + bindErr });
            }

            // 3. 游戏频道端口块（7101 起，块长=频道数）监听占用
            var chanCount = GetChannelCount(rootDir);
            var gameTo = GamePortBase + chanCount - 1;
            var blockName = "游戏端口块 TCP " + GamePortBase + "-" + gameTo;
            var blockHolders = FindTcpListenersInRange(GamePortBase, gameTo);
            var blockPids = new List<int>();
            foreach (var kv in blockHolders)
                foreach (var pid in kv.Value)
                    if (!blockPids.Contains(pid)) blockPids.Add(pid);
            if (blockHolders.Count == 0)
                items.Add(new CheckItem { Name = blockName + " — 监听占用", Status = 0, Detail = "无进程监听该段端口" });
            else
            {
                var desc = new List<string>();
                foreach (var kv in blockHolders)
                    foreach (var pid in kv.Value)
                    {
                        string name = "?";
                        try { name = Process.GetProcessById(pid).ProcessName; } catch { }
                        desc.Add(name + " (PID " + pid + ", 端口 " + kv.Key + ")");
                    }
                items.Add(new CheckItem
                {
                    Name = blockName + " — 监听占用",
                    Status = 2,
                    Detail = "被占用：" + string.Join("、", desc.ToArray()),
                    Fix = delegate { return KillPidsForPort(blockPids); }
                });
            }

            // 4. 游戏频道端口块试绑定（wireprobe 启动时会整组绑定，任一失败即启动失败）
            var badPorts = new List<string>();
            string firstBindErr = null;
            var firstBad = -1;
            for (int p = GamePortBase; p <= gameTo; p++)
            {
                string be;
                if (!TestBind(p, out be))
                {
                    badPorts.Add(p.ToString());
                    if (firstBindErr == null) { firstBindErr = be; firstBad = p; }
                }
            }
            if (badPorts.Count == 0)
                items.Add(new CheckItem { Name = blockName + " — 试绑定", Status = 0, Detail = chanCount + " 个端口全部可绑定" });
            else
            {
                string range;
                if (blockPids.Count > 0)
                    items.Add(new CheckItem
                    {
                        Name = blockName + " — 试绑定",
                        Status = 2,
                        Detail = "绑定失败端口：" + string.Join("、", badPorts.ToArray()) + "——与上一项的监听占用同源，清理占用进程后即可",
                        Fix = delegate { return KillPidsForPort(blockPids); }
                    });
                else if (firstBad > 0 && IsInReservedTcpRange(firstBad, out range))
                    items.Add(new CheckItem
                    {
                        Name = blockName + " — 试绑定",
                        Status = 2,
                        Detail = "绑定失败端口：" + string.Join("、", badPorts.ToArray()) + "——" + firstBad + " 落在 Windows 保留端口段(" + range + ")，需重置 winnat",
                        Fix = ResetWinnat
                    });
                else
                    items.Add(new CheckItem { Name = blockName + " — 试绑定", Status = 2, Detail = "绑定失败端口：" + string.Join("、", badPorts.ToArray()) + "（" + firstBindErr + "）" });
            }

            // GM 后台端口（5051 管理后台 / 5052 完整 GM 工具）监听占用：
            // 残留的 gmtool/gmbridge 会占住这两个端口，导致重新启动时后台拉不起来。
            var gmPids = new List<int>();
            var gmPortDesc = new List<string>();
            foreach (var port in new[] { GmPort, 5052 })
            {
                foreach (var pid in FindTcpListeners(port))
                {
                    if (!gmPids.Contains(pid)) gmPids.Add(pid);
                    string name = "?";
                    try { name = Process.GetProcessById(pid).ProcessName; } catch { }
                    gmPortDesc.Add(name + " (PID " + pid + ", 端口 " + port + ")");
                }
            }
            var gmPortName = "GM 后台端口 TCP " + GmPort + "/5052 — 监听占用";
            if (gmPortDesc.Count == 0)
                items.Add(new CheckItem { Name = gmPortName, Status = 0, Detail = "无进程监听（5051/5052 均空闲）" });
            else
                items.Add(new CheckItem
                {
                    Name = gmPortName,
                    Status = 2,
                    Detail = "被占用：" + string.Join("、", gmPortDesc.ToArray()) + "——残留的 GM 后台进程，点修复结束它",
                    Fix = delegate { return KillPidsForPort(gmPids); }
                });

            // 本方进程运行状态（信息项）：让预检能看见 wireprobe / gmtool / gmbridge。
            var procDesc = new List<string>();
            foreach (var p in GetServerProcesses()) procDesc.Add("wireprobe-pvf PID=" + p.Id);
            foreach (var p in GetGmToolProcesses()) procDesc.Add("gmtool PID=" + p.Id);
            foreach (var p in GetGmBridgeProcesses()) procDesc.Add("gmbridge PID=" + p.Id);
            items.Add(procDesc.Count == 0
                ? new CheckItem { Name = "本方进程（wireprobe / gmtool / gmbridge）", Status = 0, Detail = "当前均未运行" }
                : new CheckItem { Name = "本方进程（wireprobe / gmtool / gmbridge）", Status = 1, Detail = "运行中：" + string.Join("、", procDesc.ToArray()) + "——重启前请先点「停止」" });

            // 5/6. 环境变量泄漏
            AddEnvLeakItem(items, EnvironmentVariableTarget.User);
            AddEnvLeakItem(items, EnvironmentVariableTarget.Machine);

            // 5. 必需文件
            var reqRel = new string[]
            {
                "bin\\wireprobe-pvf.exe", "bin\\dfolauncher.exe",
                "data\\DFO.exe", "data\\sk.dat", "data\\Script.pvf",
                "configs\\pvf-default.json", "configs\\pvf-mine-policy.json",
                "configs\\equipment-wear.full-candidate.json",
                "configs\\select-world-probe.json", "configs\\town-entry-probe.json",
                "configs\\fixtures\\channelinfo.bin", "configs\\fixtures\\login-normal22.bin",
                "configs\\fixtures\\precheck_ok.bin", "configs\\fixtures\\characters_ok.bin",
                "configs\\fixtures\\name_ok.bin"
            };
            var missing = new List<string>();
            foreach (var rel in reqRel)
                if (!File.Exists(Path.Combine(rootDir, rel))) missing.Add(rel);
            items.Add(missing.Count == 0
                ? new CheckItem { Name = "必需文件（程序/三件套/配置/夹具 15 项）", Status = 0, Detail = "全部存在" }
                : new CheckItem { Name = "必需文件（程序/三件套/配置/夹具 15 项）", Status = 2, Detail = "缺失 " + missing.Count + " 项：" + string.Join("、", missing.ToArray()) });

            // 6. 内层 PVF 产物
            var innerPvf = Path.Combine(rootDir, "server", "work", "client-build", "Script.inner.pvf");
            var manifest = Path.Combine(rootDir, "server", "work", "client-build", "Script.inner.manifest.json");
            if (File.Exists(innerPvf) && File.Exists(manifest))
            {
                var mb = new FileInfo(innerPvf).Length / 1048576;
                items.Add(new CheckItem { Name = "内层 PVF 产物", Status = 0, Detail = "已生成（" + mb + " MB），启动时校验哈希" });
            }
            else
                items.Add(new CheckItem { Name = "内层 PVF 产物", Status = 1, Detail = "尚未生成——首次点「启动」会自动从 data\\ 三件套构建（约 1-2 分钟）" });

            // 9. 防火墙规则（频道目录 7001 + 游戏端口块 + UDP 中继段）
            var fwRuleGame = "DFO Game TCP " + GamePortBase + "-" + gameTo;
            var fwDir = RunCapture("netsh.exe", "advfirewall firewall show rule name=\"DFO Game TCP 7001\"");
            var fwGame = RunCapture("netsh.exe", "advfirewall firewall show rule name=\"" + fwRuleGame + "\"");
            var fwUdp = RunCapture("netsh.exe", "advfirewall firewall show rule name=\"DFO Party/PvP UDP Relay 30000-30511\"");
            var fwOk = fwDir.IndexOf("DFO Game TCP 7001", StringComparison.Ordinal) >= 0
                    && fwGame.IndexOf(fwRuleGame, StringComparison.Ordinal) >= 0
                    && fwUdp.IndexOf("DFO Party/PvP UDP Relay 30000-30511", StringComparison.Ordinal) >= 0;
            items.Add(fwOk
                ? new CheckItem { Name = "防火墙放行（TCP 7001 + " + GamePortBase + "-" + gameTo + " / UDP 30000-30511）", Status = 0, Detail = "规则已存在" }
                : new CheckItem
                {
                    Name = "防火墙放行（TCP 7001 + " + GamePortBase + "-" + gameTo + " / UDP 30000-30511）",
                    Status = 1,
                    Detail = "规则缺失（公网模式启动时会自动添加；也可现在修复。云服务器还需在安全组放行这些端口）",
                    Fix = delegate
                    {
                        TryAddFirewallRule("DFO Game TCP 7001", "TCP", "7001");
                        TryAddFirewallRule(fwRuleGame, "TCP", GamePortBase + "-" + gameTo);
                        TryAddFirewallRule("DFO Party/PvP UDP Relay 30000-30511", "UDP", "30000-30511");
                        return "已尝试添加 TCP 7001、TCP " + GamePortBase + "-" + gameTo + " 与 UDP 30000-30511 放行规则（未提权时会静默失败，可右键管理员运行启动器）\n注意：云服务器的【安全组】也要放行这些端口，Windows 防火墙之外还有一层。";
                    }
                });

            // 8. UDP 中继端口段冲突
            var udpHolders = FindUdpHolders(30000, 30511);
            if (udpHolders.Count == 0)
                items.Add(new CheckItem { Name = "UDP 中继端口段 30000-30511", Status = 0, Detail = "无冲突" });
            else
            {
                var desc = new List<string>();
                foreach (var pid in udpHolders)
                {
                    string name = "?";
                    try { name = Process.GetProcessById(pid).ProcessName; } catch { }
                    desc.Add(name + " (PID " + pid + ")");
                }
                items.Add(new CheckItem
                {
                    Name = "UDP 中继端口段 30000-30511",
                    Status = 1,
                    Detail = "段内端口被占用：" + string.Join("、", desc.ToArray()) + "（组队/PvP 中继可能失效）",
                    Fix = delegate { return KillPidsForPort(udpHolders); }
                });
            }

            // 9. 可用物理内存
            var mem = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(mem))
            {
                var availGb = mem.ullAvailPhys / 1073741824.0;
                var st = availGb >= 2.5 ? 0 : availGb >= 1.5 ? 1 : 2;
                items.Add(new CheckItem { Name = "可用物理内存", Status = st, Detail = availGb.ToString("0.0") + " GB 可用（PVF 装载峰值约需 2-3 GB）" });
            }

            return items;
        }

        private void LaunchServer(string ip, bool publicMode, bool gmEnabled, string gmPassword, string pvfSha256, string manualEnv)
        {
            EnsureLaunchPortsFree(gmEnabled);

            // ---- 会话与存储准备（镜像 dfolauncher 的 serverrun.go / session_storage.go）----
            var rootDir = BaseDir.TrimEnd('\\');
            var cfgDir = Path.Combine(rootDir, "configs");
            var fixturesDir = Path.Combine(cfgDir, "fixtures");
            var storageDir = Path.Combine(rootDir, "runtime", "storage");
            var sessionDir = Path.Combine(rootDir, "runtime", "sessions", "launch_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.CreateDirectory(storageDir);
            Directory.CreateDirectory(sessionDir);

            Func<string, string> js = delegate(string s) { return s.Replace("\\", "\\\\"); };
            Func<string, string> q = delegate(string s) { return "\"" + s + "\""; };

            // storage 配置：指向部署包内的 sqlite 存档（dfolauncher 每次启动也生成同内容的解析副本）
            var dbPath = Path.Combine(storageDir, "dfolan.sqlite3");
            if (!File.Exists(dbPath))
            {
                File.WriteAllBytes(dbPath, new byte[0]);
                WriteLog("dfolan.sqlite3 不存在，已创建空库（首次启动会自动建表）");
            }
            var storageCfg = Path.Combine(storageDir, "local.json");
            File.WriteAllText(storageCfg,
                "{\n  \"driver\": \"sqlite\",\n  \"sqlite_path\": \"" + js(dbPath) + "\",\n  \"sqlite_busy_timeout_ms\": 5000,\n  \"max_connections\": 4\n}\n");
            WriteLog("storage config written: " + storageCfg);

            // responses.json：登录/预检/角色列表/改名四条固定应答（与本地 dfolauncher 会话一致）
            var responsesPath = Path.Combine(sessionDir, "responses.json");
            File.WriteAllText(responsesPath,
                "{\"1554\": \"" + js(Path.Combine(fixturesDir, "precheck_ok.bin")) +
                "\", \"1\": \"" + js(Path.Combine(fixturesDir, "login-normal22.bin")) +
                "\", \"8\": \"" + js(Path.Combine(fixturesDir, "characters_ok.bin")) +
                "\", \"684\": \"" + js(Path.Combine(fixturesDir, "name_ok.bin")) + "\"}");
            WriteLog("responses.json written: " + responsesPath);

            // 必需文件检查：缺文件就在这里报清楚，不让网关带病启动
            var required = new string[]
            {
                Path.Combine(fixturesDir, "channelinfo.bin"),
                Path.Combine(fixturesDir, "login-normal22.bin"),
                Path.Combine(fixturesDir, "precheck_ok.bin"),
                Path.Combine(fixturesDir, "characters_ok.bin"),
                Path.Combine(fixturesDir, "name_ok.bin"),
                Path.Combine(cfgDir, "select-world-probe.json"),
                Path.Combine(cfgDir, "town-entry-probe.json"),
            };
            var missing = new List<string>();
            foreach (var f in required) { if (!File.Exists(f)) missing.Add(f); }
            if (missing.Count > 0)
                throw new FileNotFoundException("启动必需文件缺失：\n" + string.Join("\n", missing.ToArray()));

            // ---- 命令行：逐项对齐本地 dfolauncher 实测可用的完整网关命令（gateway.out 首行）----
            // 游戏端口块从 GamePortBase(7101) 起整组绑定（块长=频道数）；频道目录固定 7001，二者不可重叠。
            var args =
                " -fixture " + q(Path.Combine(fixturesDir, "channelinfo.bin")) +
                " -output " + q(sessionDir) +
                " -character-storage " + q(storageCfg) +
                " -character-catalog " + q(Path.Combine(cfgDir, "characters.skycastle-release.json")) +
                " -character-rules " + q(Path.Combine(cfgDir, "character-rules.odyssey-release.json")) +
                " -select-probe-config " + q(Path.Combine(cfgDir, "select-world-probe.json")) +
                " -entry-basic-probe" +
                " -town-entry-probe " + q(Path.Combine(cfgDir, "town-entry-probe.json")) +
                " -responses " + q(responsesPath) +
                " -world-rules " + q(Path.Combine(cfgDir, "world-probe.json")) +
                " -vault-rules " + q(Path.Combine(cfgDir, "vault.generated.json")) +
                " -entry-addition-probe" +
                " -fatigue-rules " + q(Path.Combine(cfgDir, "fatigue-probe.json")) +
                " -progression-rules " + q(Path.Combine(cfgDir, "experience.compat90.json")) +
                " -loot-catalog pvf" +
                " -loot-rules " + q(Path.Combine(cfgDir, "drop.current36.json")) +
                " -bag-rules " + q(Path.Combine(cfgDir, "inventory.current37.json")) +
                " -card-rules " + q(Path.Combine(cfgDir, "cards.compat90.json")) +
                " -channel-refresh-config " + q(Path.Combine(cfgDir, "channel.local35.json")) +
                GameNetworkArguments(publicMode, ip) +
                " -equipment-wear-rules " + q(Path.Combine(cfgDir, "equipment-wear.current35.json")) +
                " -account-options " + q(Path.Combine(cfgDir, "account-options.current35.json")) +
                " -tutorial-routes " + q(Path.Combine(cfgDir, "tutorial-routes.current35.json")) +
                " -tutorial-dungeons " + q(Path.Combine(cfgDir, "tutorial-dungeons.current36.json")) +
                " -solo-party-bootstrap" +
                " -item-shop " + q(Path.Combine(cfgDir, "itemshop-candidate.json")) +
                " -apocalypse-catalog " + q(Path.Combine(cfgDir, "apocalypse.generated.json")) +
                " -random-option-catalog " + q(Path.Combine(cfgDir, "randomoption.current37.json")) +
                " -venus-flip-gear " + q(Path.Combine(cfgDir, "venus-flip-gear.generated.json")) +
                " -apocalypse-flip-gear " + q(Path.Combine(cfgDir, "apocalypse-flip-gear.generated.json")) +
                " -quest-equipment-catalog pvf" +
                " -account probe";

            var psi = new ProcessStartInfo();
            psi.FileName = "cmd.exe";
            psi.Arguments = "/k \"\"" + ServerExePath + "\"" + args + "\"";
            psi.WorkingDirectory = BaseDir;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = false;

            var env = psi.EnvironmentVariables;
            env["DFO_PVF_ARCHIVE"] = "server/work/client-build/Script.inner.pvf";
            if (!string.IsNullOrEmpty(pvfSha256))
                env["DFO_PVF_SHA256"] = pvfSha256;

            // Load ALL DFO_* environment variables from pvf-default.json's "environment" object.
            // Skip DFO_PVF_ARCHIVE and DFO_PVF_SHA256 because we set them explicitly from manifest.
            var pvfConfigPath = Path.Combine(BaseDir, "configs", "pvf-default.json");
            if (File.Exists(pvfConfigPath))
            {
                try
                {
                    var json = File.ReadAllText(pvfConfigPath);
                    // Match all "DFO_*":"value" pairs inside the JSON（键名可含数字，如 DFO_WIRE_TEXT_UTF8）
                    var matches = System.Text.RegularExpressions.Regex.Matches(json,
                        "\"(DFO_[A-Z0-9_]+)\"\\s*:\\s*\"([^\"]*)\"",
                        System.Text.RegularExpressions.RegexOptions.Singleline);
                    foreach (System.Text.RegularExpressions.Match m in matches)
                    {
                        var key = m.Groups[1].Value;
                        var value = m.Groups[2].Value;
                        if (key == "DFO_PVF_ARCHIVE" || key == "DFO_PVF_SHA256")
                            continue; // we set these explicitly above
                        if (!string.IsNullOrEmpty(value))
                        {
                            env[key] = value;
                            WriteLog(key + " loaded from pvf-default.json");
                        }
                    }
                }
                catch (Exception ex)
                {
                    WriteLog("pvf-default.json parse failed: " + ex.Message);
                }
            }
            else
            {
                WriteLog("pvf-default.json not found: " + pvfConfigPath);
            }

            // gateway.go L360: launcher normally sets this from configs/equipment-wear.full-candidate.json
            var wearRulesPath = Path.Combine(BaseDir, "configs", "equipment-wear.full-candidate.json");
            if (File.Exists(wearRulesPath))
            {
                env["DFO_EQUIPMENT_WEAR_RULES"] = "configs/equipment-wear.full-candidate.json";
                WriteLog("DFO_EQUIPMENT_WEAR_RULES set");
            }

            // gateway.go L353-358: Odyssey mountEnvTable — five configs, set only when file exists
            SetEnvIfFileExists(env, "DFO_ODYSSEY_COIN_RULES", "configs/odyssey-currency.json");
            SetEnvIfFileExists(env, "DFO_ODYSSEY_WEAPON_BOX", "configs/odyssey-weapon-box-release.json");
            if (File.Exists(Path.Combine(BaseDir, "configs", "odyssey-weapon-box-release.json")))
                env["DFO_ODYSSEY_REWARDS_RELEASE"] = "1";
            SetEnvIfFileExists(env, "DFO_ODYSSEY_GROWTH", "configs/odyssey-growth-release.json");
            SetEnvIfFileExists(env, "DFO_ODYSSEY_CHAPTERS", "configs/odyssey-chapters-release.json");
            SetEnvIfFileExists(env, "DFO_ODYSSEY_CHAPTER_DROP", "configs/odyssey-chapter-drop-release.json");

            // gateway.go L388-390: three absolute-path tables
            SetEnvIfFileExists(env, "DFO_ATTUNEMENT_REWARDS", "configs/attunement-rewards.generated.json");
            SetEnvIfFileExists(env, "DFO_EQUIPMENT_JOURNAL_RULES", "configs/equipment-journal.generated.json");
            SetEnvIfFileExists(env, "DFO_EQUIPMENT_CREATE_COST", "configs/equipment-create-cost.generated.json");

            // gateway.go L393: attendance calendar (only when the file exists)
            SetEnvIfFileExists(env, "DFO_ATTENDANCE_CALENDAR", "configs/attendance-calendar.json");

            // gateway.go L377-379: native PVF build sources equipment awards from PVF;
            // without this every equipment drop is silently dropped and startup aborts.
            env["DFO_EQUIPMENT_CATALOG"] = "pvf";

            // serverrun.go L127-137: runtime tuning
            env["DFO_CHANNEL_IDENTITY"] = "0";
            env["DFO_ENABLE_OBSERVER"] = "0";
            env["GOMEMLIMIT"] = "2GiB";
            env["GOGC"] = "100";
            env["GOMAXPROCS"] = "4";

            if (publicMode)
            {
                env["DFO_UDP_RELAY"] = "1";
                env["DFO_PVP_UDP_RELAY"] = "1";
                env["DFO_UDP_RELAY_PUBLIC_IP"] = ip;
                env["DFO_UDP_RELAY_PORT_BASE"] = "30000";
                env["DFO_UDP_RELAY_PORT_COUNT"] = "256";
                env["DFO_PVP_UDP_RELAY_PORT_BASE"] = "30256";
                env["DFO_PVP_UDP_RELAY_PORT_COUNT"] = "256";
            }
            else
            {
                env["DFO_UDP_RELAY"] = "0";
                env["DFO_PVP_UDP_RELAY"] = "0";
                if (env.ContainsKey("DFO_UDP_RELAY_PUBLIC_IP")) env.Remove("DFO_UDP_RELAY_PUBLIC_IP");
            }

            // 界面填写的变量放最后：同名键覆盖上面由 configs 推导出的默认值，方便临时切换取证口径。
            List<string> ignoredEnv;
            var manualPairs = ParseManualEnv(manualEnv, out ignoredEnv);
            foreach (var kv in manualPairs)
            {
                env[kv.Key] = kv.Value;
                WriteLog("网关环境变量注入: " + kv.Key + "=" + kv.Value);
            }
            foreach (var bad in ignoredEnv)
                WriteLog("网关环境变量忽略（格式应为 KEY=VALUE）: " + bad);
            if (manualPairs.Count == 0) WriteLog("网关环境变量注入: 无（界面留空）");

            Process.Start(psi);
            WriteLog("启动 wireprobe-pvf: " + psi.Arguments);

            // 5051 网页管理后台：独立拉起 gmtool（-launcher-api 模式，与 wireprobe 共用同一 SQLite 存档）
            if (gmEnabled)
                LaunchGmTool(rootDir, storageCfg, publicMode, gmPassword);

            // 防火墙规则在进程启动后尽力添加（未提权时静默失败）
            if (publicMode)
            {
                var gameTo = GamePortBase + GetChannelCount(rootDir) - 1;
                TryAddFirewallRule("DFO Game TCP 7001", "TCP", "7001");
                TryAddFirewallRule("DFO Game TCP " + GamePortBase + "-" + gameTo, "TCP", GamePortBase + "-" + gameTo);
                TryAddFirewallRule("DFO Party/PvP UDP Relay 30000-30511", "UDP", "30000-30511");
                if (gmEnabled)
                    TryAddFirewallRule("DFO GM Tool TCP " + GmPort, "TCP", GmPort.ToString());
            }
        }

        private static void TryAddFirewallRule(string ruleName, string protocol, string port)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = "advfirewall firewall add rule name=\"" + ruleName + "\" dir=in action=allow protocol=" + protocol + " localport=" + port,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit(4000);
                }
            }
            catch { /* 忽略：可右键管理员运行，或手动在防火墙放行 */ }
        }

        // 5051 网页管理后台：gmtool -launcher-api（lite 模式，不加载 PVF 物品目录，内存占用小）。
        // 主 GM 密码只通过环境变量传给子进程，不出现在命令行里。
        // 若 gmbridge\gmbridge.exe 存在，则先拉起完整 GM 工具（127.0.0.1:5052），
        // 并把会话 token 同时传给两者：gmtool 反代 /gm/* 时以 X-GM-Token 注入，
        // gmbridge 校验同一 token —— 与 start-server.bat 的编排保持一致。
        // 2026-10-20：gmtool / gmbridge 改为独立可见 cmd 窗口（与 wireprobe 一致），
        // 便于独立更新时手动关闭对应窗口，或通过「重启GM后台」按钮一键重载。
        private void LaunchGmTool(string rootDir, string storageCfg, bool publicMode, string gmPassword)
        {
            // 保存配置，供「重启GM后台」复用（无需重新走完整启动流程）
            _gmRootDir = rootDir;
            _gmStorageCfg = storageCfg;
            _gmPublicMode = publicMode;
            _gmPassword = gmPassword;

            if (!File.Exists(GmToolExePath))
            {
                WriteLog("gmtool.exe 不存在，跳过 GM 后台启动: " + GmToolExePath);
                return;
            }
            var gmListen = (publicMode ? "0.0.0.0:" : "127.0.0.1:") + GmPort;
            var gmArgs = " -root \"" + rootDir + "\"" +
                         " -storage \"" + storageCfg + "\"" +
                         " -listen " + gmListen +
                         " -launcher-api -open=false" +
                         (publicMode ? " -public" : "");

            // 完整 GM 工具（gmbridge）：存在即编排启动；失败只记日志，不阻断 5051 后台。
            var gmbridgeExe = Path.Combine(BaseDir, "gmbridge", "gmbridge.exe");
            if (File.Exists(gmbridgeExe))
            {
                try
                {
                    var token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
                    // 客户端基准用部署包 data\ 三件套（Script.pvf + DFO.exe + sk.dat）：
                    // gmbridge 的展示缓存指纹硬性要求 pvf 同目录存在 DFO.exe/sk.dat，
                    // 而 server\work\client-build\ 只有内层 PVF，会启动失败退出。
                    var clientPvf = Path.Combine(rootDir, "data", "Script.pvf");
                    var gbArgs = " -root \"" + rootDir + "\"" +
                                 " -client-pvf \"" + clientPvf + "\"" +
                                 " -storage \"" + storageCfg + "\"" +
                                 " -loot-catalog \"" + Path.Combine(rootDir, "configs", "loot.next25.json") + "\"" +
                                 " -bag-rules \"" + Path.Combine(rootDir, "configs", "inventory.next29.json") + "\"" +
                                 " -equipment-catalog \"" + Path.Combine(rootDir, "configs", "equipment.current37.json") + "\"" +
                                 " -listen 127.0.0.1:5052 -open=false";
                    // 独立可见窗口：start "gmbridge" cmd /k "..." —— 外层 cmd 隐藏，
                    // start 弹出标题为 gmbridge 的可见窗口；/k 保持窗口常驻（崩溃后可见报错）。
                    var gbPsi = new ProcessStartInfo();
                    gbPsi.FileName = "cmd.exe";
                    gbPsi.Arguments = "/c start \"gmbridge\" cmd /k \"\"" + gmbridgeExe + "\"" + gbArgs + "\"";
                    gbPsi.WorkingDirectory = BaseDir;
                    gbPsi.UseShellExecute = false;
                    gbPsi.CreateNoWindow = true;
                    // cmd/start 的子进程继承此环境，与 5051 反代使用同一令牌。
                    gbPsi.EnvironmentVariables["GM_BRIDGE_TOKEN"] = token;
                    Process.Start(gbPsi);
                    WriteLog("启动 gmbridge(完整 GM 工具): listen=127.0.0.1:5052 (独立窗口)");
                    gmArgs += " -gmbridge-target http://127.0.0.1:5052 -gmbridge-token " + token;
                }
                catch (Exception ex)
                {
                    WriteLog("gmbridge 启动失败（5051 后台继续，/gm/ 显示提示页）: " + ex.Message);
                }
            }
            else
            {
                WriteLog("gmbridge\\gmbridge.exe 不存在，5051 的 /gm/ 将显示提示页（轻量快捷操作不受影响）");
            }

            // gmtool 5051 管理后台：独立可见窗口（start "gmtool-5051" cmd /k ...）
            var gmPsi = new ProcessStartInfo();
            gmPsi.FileName = "cmd.exe";
            gmPsi.Arguments = "/c start \"gmtool-5051\" cmd /k \"\"" + GmToolExePath + "\"" + gmArgs + "\"";
            gmPsi.WorkingDirectory = BaseDir;
            gmPsi.UseShellExecute = false;
            gmPsi.CreateNoWindow = true;
            gmPsi.EnvironmentVariables["GM_TOOL_PASSWORD"] = gmPassword;
            Process.Start(gmPsi);
            WriteLog("启动 gmtool(5051 管理后台): listen=" + gmListen + " (独立窗口)");
        }

        private void Stop_Click(object sender, EventArgs e)
        {
            var procs = GetServerProcesses();
            var gmProcs = GetGmToolProcesses();
            var gbProcs = GetGmBridgeProcesses();
            if (procs.Length == 0 && gmProcs.Length == 0 && gbProcs.Length == 0)
            {
                RefreshRunningState();
                return;
            }

            var r = MessageBox.Show(this, "确认停止正在运行的 wireprobe-pvf.exe / gmtool.exe / gmbridge.exe？\n停止后所有在线玩家和 GM 后台会话都会断开。",
                "确认停止", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;

            foreach (var p in procs)
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch { /* 进程可能已退出 */ }
            }
            KillGmProcesses(gmProcs, gbProcs);
            RefreshRunningState();
        }

        // 仅结束 gmtool / gmbridge，不动 wireprobe（游戏继续运行）。
        // 用于替换 gmtool.exe / gmbridge.exe 后准备重启，或单独关闭 GM 后台。
        private void StopGmOnly_Click(object sender, EventArgs e)
        {
            var gmProcs = GetGmToolProcesses();
            var gbProcs = GetGmBridgeProcesses();
            if (gmProcs.Length == 0 && gbProcs.Length == 0)
            {
                RefreshRunningState();
                return;
            }

            var r = MessageBox.Show(this,
                "确认仅停止 GM 后台（gmtool.exe / gmbridge.exe）？\n游戏服务器（wireprobe-pvf）不受影响，在线玩家不会断开。",
                "确认停止 GM 后台", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) return;

            KillGmProcesses(gmProcs, gbProcs);
            WriteLog("已停止 GM 后台（gmtool/gmbridge），游戏服务器继续运行");
            RefreshRunningState();
        }

        // 单独启动 GM 后台（不碰 wireprobe）。
        // 场景：游戏在跑但 GM 未启动（启动时未勾选 / 手动停过 / 替换 exe 后）。
        // 配置优先复用上次保存的；没有（启动器重启过）则按当前界面设置重建。
        private void StartGm_Click(object sender, EventArgs e)
        {
            if (GetGmToolProcesses().Length > 0 || GetGmBridgeProcesses().Length > 0)
            {
                RefreshRunningState();
                return;
            }
            if (!File.Exists(GmToolExePath))
            {
                MessageBox.Show(this, "bin\\ 下找不到 gmtool.exe，无法启动 GM 后台。",
                    "缺少 GM 工具程序", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string storageCfg, gmPassword;
            bool publicMode;
            if (!TryGetGmConfig(out storageCfg, out publicMode, out gmPassword)) return;

            try
            {
                LaunchGmTool(BaseDir.TrimEnd('\\'), storageCfg, publicMode, gmPassword);
                WriteLog("单独启动 GM 后台完成");
            }
            catch (Exception ex)
            {
                WriteLog("启动 GM 后台失败: " + ex.Message);
                MessageBox.Show(this, "启动 GM 后台失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            RefreshRunningState();
        }

        // 取 GM 启动配置：优先上次保存的（_gmStorageCfg 等字段），
        // 否则按当前界面（模式单选 + 密码框）重建，并确保 storage local.json 存在。
        // 成功返回 true；密码不合规时弹窗并返回 false。
        private bool TryGetGmConfig(out string storageCfg, out bool publicMode, out string gmPassword)
        {
            if (_gmStorageCfg != null)
            {
                storageCfg = _gmStorageCfg;
                publicMode = _gmPublicMode;
                gmPassword = _gmPassword;
                return true;
            }

            gmPassword = _gmPasswordBox.Text.Trim();
            if (gmPassword.Length < MinimumGmPasswordLength)
            {
                MessageBox.Show(this, "请在上方 GM 后台卡片填写至少 " + MinimumGmPasswordLength + " 位的登录密码。",
                    "GM 密码不符合要求", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                _gmPasswordBox.Focus();
                storageCfg = null; publicMode = false;
                return false;
            }
            publicMode = PublicMode;

            // 与 LaunchServer 相同的 storage 配置（幂等，存在即覆盖同内容）
            var rootDir = BaseDir.TrimEnd('\\');
            var storageDir = Path.Combine(rootDir, "runtime", "storage");
            Directory.CreateDirectory(storageDir);
            var dbPath = Path.Combine(storageDir, "dfolan.sqlite3");
            if (!File.Exists(dbPath))
            {
                File.WriteAllBytes(dbPath, new byte[0]);
                WriteLog("dfolan.sqlite3 不存在，已创建空库（首次启动会自动建表）");
            }
            storageCfg = Path.Combine(storageDir, "local.json");
            File.WriteAllText(storageCfg,
                "{\n  \"driver\": \"sqlite\",\n  \"sqlite_path\": \"" + dbPath.Replace("\\", "\\\\") + "\",\n  \"sqlite_busy_timeout_ms\": 5000,\n  \"max_connections\": 4\n}\n");
            WriteLog("GM 单独启动：已按当前界面设置重建 storage 配置");
            return true;
        }

        // 重启 GM 后台：先结束 gmtool/gmbridge，再用上次保存的配置重新拉起。
        // 核心用途：替换 gmtool.exe 后一键重载，无需重启整个游戏服务器。
        private void RestartGm_Click(object sender, EventArgs e)
        {
            var gmProcs = GetGmToolProcesses();
            var gbProcs = GetGmBridgeProcesses();
            if (gmProcs.Length > 0 || gbProcs.Length > 0)
            {
                KillGmProcesses(gmProcs, gbProcs);
                WriteLog("重启GM后台：已结束旧进程");
                System.Threading.Thread.Sleep(500);
            }

            string storageCfg, gmPassword;
            bool publicMode;
            if (!TryGetGmConfig(out storageCfg, out publicMode, out gmPassword)) return;

            try
            {
                LaunchGmTool(BaseDir.TrimEnd('\\'), storageCfg, publicMode, gmPassword);
                WriteLog("重启GM后台：已重新拉起 gmtool/gmbridge");
                _statusLabel.Text = "● GM 后台已重启（游戏服务器未受影响）";
                _statusLabel.ForeColor = Color.FromArgb(0x36, 0xB3, 0x7E);
            }
            catch (Exception ex)
            {
                WriteLog("重启GM后台失败: " + ex.Message);
                MessageBox.Show(this, "重启 GM 后台失败：\n" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            RefreshRunningState();
        }

        private static void KillGmProcesses(Process[] gmProcs, Process[] gbProcs)
        {
            foreach (var p in gmProcs)
            {
                try { p.Kill(); p.WaitForExit(5000); }
                catch { /* 进程可能已退出 */ }
            }
            foreach (var p in gbProcs)
            {
                try { p.Kill(); p.WaitForExit(5000); }
                catch { /* 进程可能已退出 */ }
            }
        }

        // ---------- 存档备份 ----------

        private void BackupButton_Click(object sender, EventArgs e)
        {
            using (var form = new BackupManagerForm(BaseDir))
            {
                form.ShowDialog(this);
            }
        }

        private void EnsureFirstStartupBackup()
        {
            try
            {
                if (!SaveBackupStore.SaveExists(BaseDir)) return;
                if (SaveBackupStore.HasAnyBackup(BaseDir)) return;
                if (GetServerProcesses().Length > 0) return;

                _statusLabel.Text = "首次启动：正在自动备份角色存档…";
                _statusLabel.ForeColor = Color.FromArgb(0xFF, 0xB3, 0x00);
                _startButton.Enabled = false;
                _backupButton.Enabled = false;
                _autoBackupWorker.RunWorkerAsync();
            }
            catch (Exception ex)
            {
                FileLoggerSafe("首启自动备份检查失败: " + ex.Message);
            }
        }

        private void AutoBackupWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            if (GetServerProcesses().Length > 0)
                throw new InvalidOperationException("服务器正在运行，已跳过自动备份");
            SaveBackupStore.CreateBackup(BaseDir, SaveBackupStore.TypeAuto, "首次启动自动备份", null);
        }

        private void AutoBackupWorker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            _startButton.Enabled = true;
            _backupButton.Enabled = true;
            if (e.Error != null)
            {
                FileLoggerSafe("首启自动备份失败: " + e.Error.Message);
                _statusLabel.Text = "○ 服务器未运行（首次自动备份未完成，可在“存档备份管理”中手动备份）";
                _statusLabel.ForeColor = Color.FromArgb(0xE5, 0x48, 0x4D);
            }
            else
            {
                RefreshRunningState();
            }
        }

        private static void FileLoggerSafe(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
            }
            catch { }
        }
    }

    // ---------- 存档备份管理 ----------

    internal static class SaveBackupStore
    {
        public const string TypeAuto = "auto";
        public const string TypeManual = "manual";

        public static string SavePath(string baseDir)
        {
            return Path.Combine(baseDir, "runtime", "storage", "dfolan.sqlite3");
        }

        public static string BackupDir(string baseDir)
        {
            return Path.Combine(baseDir, "runtime", "storage", "backups");
        }

        public static bool SaveExists(string baseDir)
        {
            return File.Exists(SavePath(baseDir));
        }

        public static bool HasAnyBackup(string baseDir)
        {
            var dir = BackupDir(baseDir);
            return Directory.Exists(dir) && Directory.GetFiles(dir, "*.sqlite3").Length > 0;
        }

        public static string CreateBackup(string baseDir, string type, string label, Func<string, string> rename)
        {
            var source = SavePath(baseDir);
            if (!File.Exists(source))
                throw new FileNotFoundException("存档不存在，无法备份", source);

            var dir = BackupDir(baseDir);
            Directory.CreateDirectory(dir);

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var name = type + "-" + stamp + ".sqlite3";
            if (rename != null)
                name = rename(name) ?? name;
            if (!string.IsNullOrWhiteSpace(label))
                name = label.Replace(" ", "_") + "-" + name;

            var target = Path.Combine(dir, name);
            File.Copy(source, target, true);
            return target;
        }

        public static List<BackupInfo> ListBackups(string baseDir)
        {
            var dir = BackupDir(baseDir);
            var list = new List<BackupInfo>();
            if (!Directory.Exists(dir)) return list;

            foreach (var file in Directory.GetFiles(dir, "*.sqlite3"))
            {
                var fi = new FileInfo(file);
                list.Add(new BackupInfo
                {
                    Path = file,
                    Name = fi.Name,
                    Size = fi.Length,
                    CreatedAt = fi.CreationTime,
                    ModifiedAt = fi.LastWriteTime
                });
            }
            list.Sort((a, b) => b.ModifiedAt.CompareTo(a.ModifiedAt));
            return list;
        }

        public static void RestoreBackup(string baseDir, string backupPath)
        {
            var target = SavePath(baseDir);
            File.Copy(backupPath, target, true);
        }

        public static void DeleteBackup(string path)
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    internal sealed class BackupInfo
    {
        public string Path;
        public string Name;
        public long Size;
        public DateTime CreatedAt;
        public DateTime ModifiedAt;

        public string SizeText
        {
            get
            {
                if (Size >= 1048576) return (Size / 1048576.0).ToString("F1") + " MB";
                if (Size >= 1024) return (Size / 1024.0).ToString("F1") + " KB";
                return Size + " B";
            }
        }
    }

    internal class CheckItem
    {
        public string Name;
        public int Status;       // 0=正常 1=警告 2=失败
        public string Detail;
        public Func<string> Fix; // null=不可自动修复；返回修复结果描述
    }

    internal sealed class PrecheckForm : Form
    {
        private List<CheckItem> _items;
        private readonly Func<List<CheckItem>> _rescan;
        private readonly RichTextBox _box = new RichTextBox();
        private readonly Button _fixAllBtn = new Button();
        private readonly Button _rescanBtn = new Button();
        private readonly Button _closeBtn = new Button();

        private static readonly Color OkColor = Color.FromArgb(0x6A, 0xD7, 0x5F);
        private static readonly Color WarnColor = Color.FromArgb(0xFF, 0xB3, 0x00);
        private static readonly Color FailColor = Color.FromArgb(0xE5, 0x48, 0x4D);
        private static readonly Color TextColor = Color.FromArgb(0xC8, 0xD0, 0xE0);
        private static readonly Color DimColor = Color.FromArgb(0x9A, 0xA6, 0xBD);

        public PrecheckForm(List<CheckItem> items, Func<List<CheckItem>> rescan)
        {
            _items = items;
            _rescan = rescan;
            Text = "环境预检";
            ClientSize = new Size(640, 470);
            BackColor = Color.FromArgb(0x14, 0x18, 0x22);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9F);

            _box.Dock = DockStyle.Fill;
            _box.ReadOnly = true;
            _box.BackColor = Color.FromArgb(0x0F, 0x13, 0x1C);
            _box.ForeColor = Color.White;
            _box.BorderStyle = BorderStyle.None;
            _box.Font = new Font("Microsoft YaHei UI", 9.5F);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = BackColor };
            StyleBtn(_fixAllBtn, "一键修复全部", 12, 130, Color.FromArgb(0xFF, 0xB3, 0x00), Color.FromArgb(0x1A, 0x12, 0x00));
            _fixAllBtn.Click += FixAll_Click;
            StyleBtn(_rescanBtn, "重新扫描", 152, 100, Color.FromArgb(0x2E, 0x36, 0x48), Color.White);
            _rescanBtn.Click += delegate { _items = _rescan(); Render(); };
            StyleBtn(_closeBtn, "关 闭", 528, 100, Color.FromArgb(0x2E, 0x36, 0x48), Color.White);
            _closeBtn.Click += delegate { Close(); };
            bottom.Controls.AddRange(new Control[] { _fixAllBtn, _rescanBtn, _closeBtn });

            Controls.Add(_box);
            Controls.Add(bottom);
            Render();
        }

        private static void StyleBtn(Button b, string text, int x, int w, Color bg, Color fg)
        {
            b.Text = text;
            b.Location = new Point(x, 8);
            b.Size = new Size(w, 30);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 0;
            b.BackColor = bg;
            b.ForeColor = fg;
            b.Cursor = Cursors.Hand;
        }

        private void Append(string text, Color color)
        {
            _box.SelectionStart = _box.TextLength;
            _box.SelectionColor = color;
            _box.AppendText(text);
            _box.SelectionColor = _box.ForeColor;
        }

        private void Render()
        {
            _box.Clear();
            var ok = 0; var warn = 0; var fail = 0;
            foreach (var it in _items) { if (it.Status == 0) ok++; else if (it.Status == 1) warn++; else fail++; }
            Append("扫描时间 " + DateTime.Now.ToString("HH:mm:ss") + "    ", DimColor);
            Append("✓ " + ok + "  ", OkColor);
            Append("⚠ " + warn + "  ", WarnColor);
            Append("✗ " + fail + "\n\n", FailColor);
            foreach (var it in _items)
            {
                var color = it.Status == 0 ? OkColor : it.Status == 1 ? WarnColor : FailColor;
                var mark = it.Status == 0 ? "✓ " : it.Status == 1 ? "⚠ " : "✗ ";
                Append(mark + it.Name + "\n", color);
                Append("    " + it.Detail + (it.Fix != null && it.Status != 0 ? "    [可自动修复]" : "") + "\n\n", TextColor);
            }
        }

        private void FixAll_Click(object sender, EventArgs e)
        {
            var any = false;
            foreach (var it in _items)
            {
                if (it.Status == 0 || it.Fix == null) continue;
                any = true;
                Append("—— 修复「" + it.Name + "」……\n", Color.FromArgb(0x4F, 0xC3, 0xF7));
                try
                {
                    var msg = it.Fix();
                    if (string.IsNullOrEmpty(msg)) msg = "完成";
                    Append("    " + msg.Replace("\n", "\n    ") + "\n", TextColor);
                }
                catch (Exception ex) { Append("    失败：" + ex.Message + "\n", FailColor); }
            }
            if (!any) { Append("没有可自动修复的项。\n", DimColor); return; }
            Append("\n修复流程结束，2 秒后重新扫描……\n", DimColor);
            var t = new Timer { Interval = 2000 };
            t.Tick += delegate { t.Stop(); t.Dispose(); _items = _rescan(); Render(); };
            t.Start();
        }
    }

    internal sealed class BackupManagerForm : Form
    {
        private readonly string _baseDir;
        private readonly ListBox _list = new ListBox();
        private readonly Button _createBtn = new Button();
        private readonly Button _restoreBtn = new Button();
        private readonly Button _deleteBtn = new Button();
        private readonly Label _infoLabel = new Label();

        public BackupManagerForm(string baseDir)
        {
            _baseDir = baseDir;
            Text = "存档备份管理";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(520, 380);
            BackColor = Color.FromArgb(0x14, 0x18, 0x22);
            Font = new Font("Microsoft YaHei UI", 9F);

            BuildUi();
            RefreshList();
        }

        private void BuildUi()
        {
            var title = new Label
            {
                Text = "存档备份（runtime\\storage\\dfolan.sqlite3）",
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                AutoSize = true,
                Location = new Point(20, 16),
                BackColor = BackColor
            };

            _list.Location = new Point(20, 48);
            _list.Size = new Size(480, 220);
            _list.BackColor = Color.FromArgb(0x0F, 0x13, 0x1C);
            _list.ForeColor = Color.White;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.Font = new Font("Consolas", 9F);
            _list.SelectedIndexChanged += delegate { UpdateInfo(); };

            _createBtn.Text = "手动备份";
            _createBtn.Location = new Point(20, 280);
            _createBtn.Size = new Size(120, 34);
            _createBtn.FlatStyle = FlatStyle.Flat;
            _createBtn.FlatAppearance.BorderSize = 0;
            _createBtn.BackColor = Color.FromArgb(0x36, 0xB3, 0x7E);
            _createBtn.ForeColor = Color.White;
            _createBtn.Cursor = Cursors.Hand;
            _createBtn.Click += CreateBtn_Click;

            _restoreBtn.Text = "恢复选中";
            _restoreBtn.Location = new Point(150, 280);
            _restoreBtn.Size = new Size(120, 34);
            _restoreBtn.FlatStyle = FlatStyle.Flat;
            _restoreBtn.FlatAppearance.BorderSize = 0;
            _restoreBtn.BackColor = Color.FromArgb(0xFF, 0xB3, 0x00);
            _restoreBtn.ForeColor = Color.FromArgb(0x1A, 0x12, 0x00);
            _restoreBtn.Cursor = Cursors.Hand;
            _restoreBtn.Click += RestoreBtn_Click;

            _deleteBtn.Text = "删除选中";
            _deleteBtn.Location = new Point(280, 280);
            _deleteBtn.Size = new Size(120, 34);
            _deleteBtn.FlatStyle = FlatStyle.Flat;
            _deleteBtn.FlatAppearance.BorderSize = 0;
            _deleteBtn.BackColor = Color.FromArgb(0xE5, 0x48, 0x4D);
            _deleteBtn.ForeColor = Color.White;
            _deleteBtn.Cursor = Cursors.Hand;
            _deleteBtn.Click += DeleteBtn_Click;

            _infoLabel.ForeColor = Color.FromArgb(0x9A, 0xA6, 0xBD);
            _infoLabel.AutoSize = true;
            _infoLabel.Location = new Point(20, 324);
            _infoLabel.BackColor = BackColor;

            Controls.AddRange(new Control[] { title, _list, _createBtn, _restoreBtn, _deleteBtn, _infoLabel });
        }

        private void RefreshList()
        {
            _list.Items.Clear();
            var backups = SaveBackupStore.ListBackups(_baseDir);
            foreach (var b in backups)
            {
                _list.Items.Add(b.Name + "  (" + b.SizeText + ", " + b.ModifiedAt.ToString("MM-dd HH:mm") + ")");
            }
            UpdateInfo();
        }

        private void UpdateInfo()
        {
            if (_list.SelectedIndex < 0)
            {
                _infoLabel.Text = "共 " + _list.Items.Count + " 个备份";
                return;
            }
            var backups = SaveBackupStore.ListBackups(_baseDir);
            if (_list.SelectedIndex < backups.Count)
            {
                var b = backups[_list.SelectedIndex];
                _infoLabel.Text = "选中：" + b.Name + "  大小：" + b.SizeText + "  修改时间：" + b.ModifiedAt.ToString("yyyy-MM-dd HH:mm:ss");
            }
        }

        private void CreateBtn_Click(object sender, EventArgs e)
        {
            if (!SaveBackupStore.SaveExists(_baseDir))
            {
                MessageBox.Show(this, "存档不存在，无法备份。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using (var input = new InputDialog("手动备份", "输入备份标签（可留空）："))
            {
                if (input.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SaveBackupStore.CreateBackup(_baseDir, SaveBackupStore.TypeManual, input.Value, null);
                    RefreshList();
                    MessageBox.Show(this, "备份完成。", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "备份失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        private void RestoreBtn_Click(object sender, EventArgs e)
        {
            if (_list.SelectedIndex < 0)
            {
                MessageBox.Show(this, "请先选择一个备份。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var backups = SaveBackupStore.ListBackups(_baseDir);
            if (_list.SelectedIndex >= backups.Count) return;
            var backup = backups[_list.SelectedIndex];

            var r = MessageBox.Show(this, "确认恢复备份 " + backup.Name + "？\n当前存档将被覆盖，且需要服务器处于停止状态。",
                "确认恢复", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;

            try
            {
                SaveBackupStore.RestoreBackup(_baseDir, backup.Path);
                MessageBox.Show(this, "恢复完成。", "成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "恢复失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void DeleteBtn_Click(object sender, EventArgs e)
        {
            if (_list.SelectedIndex < 0)
            {
                MessageBox.Show(this, "请先选择一个备份。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var backups = SaveBackupStore.ListBackups(_baseDir);
            if (_list.SelectedIndex >= backups.Count) return;
            var backup = backups[_list.SelectedIndex];

            var r = MessageBox.Show(this, "确认删除备份 " + backup.Name + "？", "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (r != DialogResult.Yes) return;

            try
            {
                SaveBackupStore.DeleteBackup(backup.Path);
                RefreshList();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "删除失败：" + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    // ---------- 简易输入对话框 ----------

    internal sealed class InputDialog : Form
    {
        private readonly TextBox _textBox = new TextBox();
        public string Value { get { return _textBox.Text.Trim(); } }

        public InputDialog(string title, string prompt)
        {
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(360, 140);
            BackColor = Color.FromArgb(0x14, 0x18, 0x22);
            Font = new Font("Microsoft YaHei UI", 9F);

            var label = new Label
            {
                Text = prompt,
                ForeColor = Color.White,
                AutoSize = true,
                Location = new Point(20, 16),
                BackColor = BackColor
            };

            _textBox.Location = new Point(20, 44);
            _textBox.Size = new Size(320, 24);
            _textBox.BackColor = Color.FromArgb(0x0F, 0x13, 0x1C);
            _textBox.ForeColor = Color.White;
            _textBox.BorderStyle = BorderStyle.FixedSingle;

            var okBtn = new Button
            {
                Text = "确定",
                Location = new Point(260, 78),
                Size = new Size(80, 28),
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 0 },
                BackColor = Color.FromArgb(0x36, 0xB3, 0x7E),
                ForeColor = Color.White,
                DialogResult = DialogResult.OK
            };

            Controls.AddRange(new Control[] { label, _textBox, okBtn });
            AcceptButton = okBtn;
        }
    }
}
