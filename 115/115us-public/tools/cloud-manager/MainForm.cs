using System.Diagnostics;
using System.Text.RegularExpressions;

namespace SshManager;

public sealed partial class MainForm : Form
{
    readonly string configPath;
    readonly TextBox host = new() { Name = "CloudHost" }, port = new() { Text = "22" }, user = new(), password = new() { UseSystemPasswordChar = true };
    readonly TextBox key = new(), fingerprint = new(), remote = new(), services = new(), local = new();
    readonly CheckBox remember = new() { Text = "在本机加密保存密码", AutoSize = true }, sudo = new() { Text = "systemctl 使用 sudo -n", AutoSize = true };
    readonly CheckBox stopForUpdate = new() { Text = "上传前停止服务，全部成功后启动（失败时保持停止）", AutoSize = true };
    readonly RichTextBox terminal = new() { ReadOnly = true, Dock = DockStyle.Fill, BackColor = Color.FromArgb(22, 27, 35), ForeColor = Color.FromArgb(216, 226, 240), Font = new Font("Consolas", 10), DetectUrls = false };
    readonly TextBox command = new() { Dock = DockStyle.Fill, PlaceholderText = "输入 SSH 命令，按 Enter 发送" };
    readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Maximum = 1000 };
    readonly Label status = new() { Text = "未连接", Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button connect = new(), disconnect = new(), upload = new(), cancel = new(), save = new();
    readonly Button openGm = new();
    readonly TextBox pvfFile = new() { ReadOnly = true }, unwrapTool = new();
    readonly Button pvfUpload = new();
    readonly List<Button> remoteButtons = [];
    readonly TableLayoutPanel connection = new();
    RemoteSession? session;
    CancellationTokenSource? uploadCancel;
    bool busy, closing;
    string encrypted = "";
    ServerConfig? connectedConfig;

    public MainForm(string configPath)
    {
        this.configPath = Path.GetFullPath(configPath);
        Text = "115US 工作台"; StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1160, Math.Min(878, Screen.PrimaryScreen!.WorkingArea.Height-20)); MinimumSize = new Size(860, 610);
        Font = new Font("Microsoft YaHei UI", 9); AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Color.FromArgb(243, 246, 250);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize)); layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 40)); layout.RowStyles.Add(new(SizeType.Absolute, 26));
        BuildPages(layout);

        connection.Dock = DockStyle.Top; connection.AutoSize = true; connection.ColumnCount = 4;
        connection.ColumnStyles.Add(new(SizeType.Absolute, 90)); connection.ColumnStyles.Add(new(SizeType.Percent, 58));
        connection.ColumnStyles.Add(new(SizeType.Absolute, 90)); connection.ColumnStyles.Add(new(SizeType.Percent, 42));
        AddPair(0, "服务器地址", host, "SSH 端口", port);
        AddPair(1, "用户名", user, "密码/口令", password);
        AddPair(2, "私钥（可选）", key, "登录方式", remember);
        AddWide(3, "主机指纹", fingerprint);
        AddWide(4, "更新目标目录", remote);
        AddWide(5, "服务名", services);
        AddWide(6, "PVF解封工具", unwrapTool);
        var configHint = new Label { Text = "新服填前两行后连接 SSH，核对指纹再选首次部署。云端 GM 通过 SSH 转发。" , AutoSize = true, Padding = new Padding(0, 5, 0, 5) };
        connection.Controls.Add(configHint, 1, 7); connection.SetColumnSpan(configHint, 3);
        layout.Controls.Add(connection);
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 6, 0, 8) };
        AddButton(toolbar, save, "保存配置", (_, _) => SaveSettings());
        AddButton(toolbar,new Button{BackColor=Color.FromArgb(203,232,254)},"导出登录器配置",(_,_)=>{
            try {
                string data=PlayerLink.Cloud(host.Text);
                using var dialog=new SaveFileDialog{Title="保存到登录器目录，文件名为 server.json",Filter="登录器配置|server.json",
                    FileName="server.json",InitialDirectory=Directory.Exists(PlayerLink.LauncherDir)?PlayerLink.LauncherDir:AppContext.BaseDirectory,OverwritePrompt=true};
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                if(!string.Equals(Path.GetFileName(dialog.FileName),"server.json",StringComparison.OrdinalIgnoreCase))throw new IOException("配置文件名必须为 server.json。");
                PlayerLink.WriteAtomic(dialog.FileName,data);
                MessageBox.Show(this,"已导出 "+dialog.FileName+"\n请把文件放在 DFOplayer.exe 旁并重开登录器。仅包含版本和服务器 IP。","外网登录器配置");
            }catch(Exception ex){Error(ex);}
        });
        AddButton(toolbar, connect, "连接 SSH", async (_, _) => await Connect());
        remoteButtons.Add(openGm);
        AddButton(toolbar, openGm, "云服 GM · 5051", (_, _) => OpenGmDashboard());
        var install=new Button{BackColor=Color.FromArgb(203,232,254)};
        remoteButtons.Add(install);
        AddButton(toolbar,install,"Ubuntu 首次部署",async (_,_)=>await Provision());
        var boot=new Button();remoteButtons.Add(boot);
        AddButton(toolbar,boot,"开启开机自启",async (_,_)=>await Run(async ()=>{
            var cfg=connectedConfig!;
            if(cfg.Services.Length==0)throw new IOException("请填写服务名。");
            if(MessageBox.Show(this,"设置 "+cfg.Host+" 以下服务开机自启？\n"+string.Join(", ",cfg.Services),"开机自启",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            Append(await Task.Run(()=>session!.Execute((cfg.UseSudo?"sudo -n ":"")+"systemctl enable -- "+string.Join(" ",cfg.Services.Select(Paths.Quote)))));
            status.Text="已设置服务开机自启";
        }));
        AddButton(toolbar, disconnect, "断开", (_, _) => Disconnect());
        foreach (var (title, action) in new[] { ("启动服务", "start"), ("停止服务", "stop"), ("重启服务", "restart"), ("查询状态", "status") })
        {
            var button = new Button(); remoteButtons.Add(button);
            AddButton(toolbar, button, title, async (_, _) => await ServiceAction(action));
        }
        toolbar.Controls.Add(sudo); layout.Controls.Add(toolbar);
        var gmPassword = new Button(); remoteButtons.Add(gmPassword);
        AddButton(toolbar, gmPassword, "修改 GM 密码", async (_, _) => await ChangeGmPassword());
        var machineStatus = new Button(); remoteButtons.Add(machineStatus);
        AddButton(toolbar, machineStatus, "服务器资源", async (_, _) => await Run(async () =>
        {
            if (session?.Connected != true) throw new IOException("请先连接SSH。");
            string report = await Task.Run(() => session.ServerStatus());
            using var dialog = new Form { Text = "服务器资源状态（点击按钮时实时读取）", Size = new Size(950, 650), StartPosition = FormStartPosition.CenterParent };
            dialog.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
                Dock = DockStyle.Fill, Font = new Font("Consolas", 10), Text = report.Replace("\n", "\r\n") });
            dialog.ShowDialog(this);
        }));

        var deployment = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Padding = new Padding(0, 0, 0, 10) };
        deployment.ColumnStyles.Add(new(SizeType.Absolute, 90)); deployment.ColumnStyles.Add(new(SizeType.Percent, 100)); deployment.ColumnStyles.Add(new(SizeType.Absolute, 130));
        deployment.Controls.Add(new Label { Text = "本地更新目录", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
        local.Dock = DockStyle.Fill; local.ReadOnly = true; deployment.Controls.Add(local, 1, 0);
        var browse = new Button(); AddButton(deployment, browse, "选择目录…", (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "选择更新包目录（内含 bin、configs 等相对结构）", UseDescriptionForTitle = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) local.Text = dialog.SelectedPath;
        });
        deployment.Controls.Add(stopForUpdate, 1, 1);
        AddButton(deployment, upload, "上传更新", async (_, _) => await Upload());
        deployment.SetCellPosition(upload, new TableLayoutPanelCellPosition(2, 1));
        var hint = new Label { Text = "更新会保留相对路径并备份被覆盖文件；存档、凭据、日志和符号链接不参与更新。不会删除远端多余文件。", AutoSize = true, MaximumSize = new Size(1000, 0), Padding = new Padding(0, 5, 0, 0) };
        deployment.Controls.Add(hint, 0, 2); deployment.SetColumnSpan(hint, 3);
        deployment.Controls.Add(new Label { Text = "仅更新 PVF", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 3);
        pvfFile.Dock = DockStyle.Fill; deployment.Controls.Add(pvfFile, 1, 3);
        var choosePvf = new Button(); AddButton(deployment, choosePvf, "选择 PVF…", (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "PVF 文件 (*.pvf)|*.pvf", Title = "选择新的客户端 Script.pvf", CheckFileExists = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) pvfFile.Text = dialog.FileName;
        });
        deployment.SetCellPosition(choosePvf, new TableLayoutPanelCellPosition(2, 3));
        var pvfHint = new Label { Text = "PVF专用：上传校验并解封 → 停服 → 替换外层/内层 → 启动。仅保留最新一套旧PVF备份。", AutoSize = true, Padding = new Padding(0, 5, 0, 5) };
        deployment.Controls.Add(pvfHint, 0, 4); deployment.SetColumnSpan(pvfHint, 2);
        AddButton(deployment, pvfUpload, "更新PVF并重启", async (_, _) => await UpdatePvf());
        deployment.SetCellPosition(pvfUpload, new TableLayoutPanelCellPosition(2, 4));
        layout.Controls.Add(deployment);

        var console = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 2, ColumnCount = 1 };
        console.RowStyles.Add(new(SizeType.Percent, 100)); console.RowStyles.Add(new(SizeType.Absolute, 40));
        console.Controls.Add(terminal);
        var input = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, Padding = new Padding(0, 5, 0, 0) };
        input.ColumnStyles.Add(new(SizeType.Percent, 100)); input.ColumnStyles.Add(new(SizeType.Absolute, 80)); input.ColumnStyles.Add(new(SizeType.Absolute, 80)); input.ColumnStyles.Add(new(SizeType.Absolute, 80));
        input.Controls.Add(command);
        var send = new Button(); AddButton(input, send, "发送", (_, _) => Send());
        var interrupt = new Button(); AddButton(input, interrupt, "Ctrl+C", (_, _) => { try { session?.Interrupt(); } catch (Exception e) { Error(e); } });
        var clear = new Button(); AddButton(input, clear, "清屏", (_, _) => terminal.Clear());
        command.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Send(); } };
        console.Controls.Add(input); layout.Controls.Add(console);
        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        footer.ColumnStyles.Add(new(SizeType.Percent, 100)); footer.ColumnStyles.Add(new(SizeType.Absolute, 110));
        footer.Controls.Add(progress); AddButton(footer, cancel, "取消上传", (_, _) => uploadCancel?.Cancel());
        layout.Controls.Add(footer); layout.Controls.Add(status);
        Shown += (_, _) => Home.RefreshListeners();
        FormClosing += (_, e) =>
        {
            if (busy) { e.Cancel = true; uploadCancel?.Cancel(); MessageBox.Show(this, "操作正在进行，已请求取消上传；请等待当前操作结束后关闭。", "请稍候"); return; }
            closing = true; session?.Dispose();
        };
        UpdateButtons();
    }

    static void AddButton(Control parent, Button button, string title, EventHandler action)
    { button.Text = title; button.AutoSize = true; button.MinimumSize = new Size(76, 28); button.Margin = new Padding(3); button.Click += action; parent.Controls.Add(button); }
    void AddPair(int row, string label1, Control field1, string label2, Control field2)
    {
        connection.Controls.Add(new Label { Text = label1, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        field1.Dock = DockStyle.Fill; field1.Margin = new Padding(3, 4, 10, 4); connection.Controls.Add(field1, 1, row);
        connection.Controls.Add(new Label { Text = label2, AutoSize = true, Anchor = AnchorStyles.Left }, 2, row);
        field2.Dock = DockStyle.Fill; connection.Controls.Add(field2, 3, row);
    }
    void AddWide(int row, string label, Control field)
    {
        connection.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left }, 0, row);
        field.Dock = DockStyle.Fill; field.Margin = new Padding(3, 4, 3, 4); connection.Controls.Add(field, 1, row); connection.SetColumnSpan(field, 3);
    }
    ServerConfig ReadSettings()
    {
        if (!int.TryParse(port.Text, out int sshPort)) throw new ArgumentException("SSH 端口必须是数字。");
        var cfg = new ServerConfig { Host = host.Text.Trim(), Port = sshPort, User = user.Text.Trim(), PrivateKeyPath = key.Text.Trim(),
            HostKeySha256 = fingerprint.Text.Trim(), RemoteDirectory = remote.Text.Trim(),
            Services = services.Text.Split([',', '，', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            UseSudo = sudo.Checked, PvfUnwrapTool = unwrapTool.Text.Trim(), EncryptedPassword = remember.Checked ? ConfigStore.Protect(password.Text) : "" };
        cfg.Validate(); return cfg;
    }
    void LoadSettings()
    {
        try
        {
            var c = ConfigStore.Load(configPath);
            if(!File.Exists(configPath)){
                c.RemoteDirectory="/home/dfo115/current";
                c.PvfUnwrapTool="/home/dfo115/current/bin/pvfunwrap";
                c.Services=["dfo115-api.service","dfo115-gm.service","dfo115.service"];
            }
            host.Text = c.Host; port.Text = c.Port.ToString(); user.Text = c.User; key.Text = c.PrivateKeyPath;
            fingerprint.Text = c.HostKeySha256; remote.Text = c.RemoteDirectory; services.Text = string.Join(", ", c.Services);
            sudo.Checked = c.UseSudo; encrypted = c.EncryptedPassword; remember.Checked = encrypted.Length > 0;
            unwrapTool.Text = c.PvfUnwrapTool;
            try { password.Text = ConfigStore.Unprotect(encrypted); }
            catch { remember.Checked = false; Append("保存的密码无法在当前 Windows 用户下解密，请重新输入。\r\n"); }
            Append("本地配置：" + configPath + "\r\n首次连接请核对服务器主机指纹。终端为文本输出，交互式全屏编辑器请另用专业终端。\r\n");
        }
        catch (Exception e) { Error(e); }
    }
    void SaveSettings()
    {
        try { ConfigStore.Save(configPath, ReadSettings()); status.Text = "已保存本地配置"; }
        catch (Exception e) { Error(e); }
    }
    void OpenGmDashboard()
    {
        try {
            var url=session!.GmUrl();
            Process.Start(new ProcessStartInfo(url){UseShellExecute=true});
            Append("已通过 SSH 转发到云服 5051。使用期间请保持 SSH 连接。\r\n");
        }catch(Exception e){Error(e);}
    }
    async Task Provision()=>await Run(async ()=>{
        var cfg=connectedConfig!;
        if(cfg.RemoteDirectory!="/home/dfo115/current")throw new IOException("首装路径固定为 /home/dfo115/current。");
        if(MessageBox.Show(this,"仅用于新 Ubuntu x64。将在 "+cfg.Host+" 创建 dfo115 用户、全新存档和 3 个开机自启服务，约上传 2.3 GB。已有部署会拒绝安装。\n请确认云防火墙已仅对可信玩家开放 5051、7001、7101–7146。","确认首次部署",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning)!=DialogResult.OK)return;
        var admin=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        if(MessageBox.Show(this,"请先安全保存此新服 GM 账号。\n账号  admin\n密码  "+admin+"\n\n仅本次显示。确认已保存后继续。","新服 GM",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        uploadCancel=new();cancel.Enabled=true;status.Text="正在核对部署包和远端环境…";
        var bar=new Progress<int>(n=>{progress.Value=n;status.Text=n<1000?$"上传 Ubuntu 部署包  {n/10.0:F1}%":"正在安装并等待频道监听…";if(n==1000)cancel.Enabled=false;});
        Append(await Task.Run(()=>session!.Install(admin,bar,uploadCancel.Token)));
        Append(await Task.Run(()=>session!.Service("status")));
        status.Text="服务已启动并监听，公网连通与进游戏仍需验证。";
    });
    async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true; UpdateButtons();
        try { await action(); }
        catch (OperationCanceledException) { Append("\r\n上传已取消；已完成文件保留，未完成临时文件已清理。若已停服，请核对后手动启动。\r\n"); status.Text = "上传已取消"; }
        catch (Exception e) { Error(e); }
        finally { busy = false; uploadCancel?.Dispose(); uploadCancel = null; UpdateButtons(); }
    }
    async Task Connect() => await Run(async () =>
    {
        var c = ReadSettings(); var auth = password.Text;
        session?.Dispose(); session = null;
        var next = new RemoteSession(c, auth, fp => (bool)Invoke(() => MessageBox.Show(this,
            "首次连接的服务器指纹：\n" + fp + "\n\n请与服务器控制台提供的指纹核对。是否信任并保存？", "确认服务器身份", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));
        next.Output += Append;
        try { status.Text = "正在连接…"; await Task.Run(() => next.Connect()); }
        catch { next.Dispose(); throw; }
        session = next; connectedConfig = c;
        if (next.LearnedFingerprint != null) { fingerprint.Text = next.LearnedFingerprint; c.HostKeySha256 = next.LearnedFingerprint; }
        ConfigStore.Save(configPath, c); status.Text = "已连接 " + c.Host + ":" + c.Port;
    });
    void Disconnect()
    { session?.Dispose(); session = null; connectedConfig = null; status.Text = "已断开"; Append("\r\nSSH 已断开，远程服务保持当前状态。\r\n"); UpdateButtons(); }
    async Task ChangeGmPassword() => await Run(async () =>
    {
        if (session?.Connected != true || connectedConfig == null) throw new IOException("请先连接 SSH。");
        using var dialog = new Form { Text = "修改 5051 主 GM（admin）密码", Size = new Size(660, 400),
            StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, MaximizeBox = false,
            FormBorderStyle = FormBorderStyle.FixedDialog };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 7 };
        layout.ColumnStyles.Add(new(SizeType.Absolute, 100)); layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        dialog.Controls.Add(layout);
        var unit = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        unit.Items.AddRange(connectedConfig.Services.Cast<object>().ToArray());
        if (unit.Items.Count == 0) throw new IOException("请在连接配置中填写 GM 后台的 systemd 服务名。");
        unit.SelectedIndex = 0;
        for (int i = 0; i < unit.Items.Count; i++)
            if (Regex.IsMatch(unit.Items[i]!.ToString()!, @"(?:^|[-_.])api(?:\.service)?$", RegexOptions.IgnoreCase)) { unit.SelectedIndex = i; break; }
        var first = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 128 };
        var second = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true, MaxLength = 128 };
        var restart = new CheckBox { Text = "保存后仅重启所选 GM 后台，使新密码生效", AutoSize = true, Checked = true };
        layout.Controls.Add(new Label { Text = "GM 后台服务", AutoSize = true }, 0, 0); layout.Controls.Add(unit, 1, 0);
        layout.Controls.Add(new Label { Text = "新密码", AutoSize = true }, 0, 1); layout.Controls.Add(first, 1, 1);
        layout.Controls.Add(new Label { Text = "确认新密码", AutoSize = true }, 0, 2); layout.Controls.Add(second, 1, 2);
        layout.Controls.Add(restart, 1, 3);
        var hint = new Label { Text = "账号：admin。密码 6～128 字符。连接 SSH 后可直接重置，无需旧 GM 密码。\n自动识别服务的密码配置文件；保存前备份，密码不写入终端或本机配置。\n取消勾选重启时，保存后需手动重启 GM 后台才能生效。", AutoSize = true, MaximumSize = new Size(590, 0) };
        layout.Controls.Add(hint, 0, 4); layout.SetColumnSpan(hint, 2);
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill };
        var ok = new Button { Text = "查看并确认保存", AutoSize = true };
        var cancelButton = new Button { Text = "取消", DialogResult = DialogResult.Cancel };
        buttons.Controls.Add(cancelButton); buttons.Controls.Add(ok); layout.Controls.Add(buttons, 1, 5);
        ok.Click += (_, _) =>
        {
            try { RemoteSession.ValidateGmPassword(first.Text, second.Text); dialog.DialogResult = DialogResult.OK; }
            catch (ArgumentException e) { MessageBox.Show(dialog, e.Message, "检查新密码"); }
        };
        dialog.AcceptButton = ok; dialog.CancelButton = cancelButton;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string secret = first.Text; first.Clear(); second.Clear();
        string service = unit.SelectedItem!.ToString()!;
        var source = await Task.Run(() => session.GmPasswordSettings(service));
        if (MessageBox.Show(this, "服务器：" + connectedConfig.Host + "\n账号：admin\n服务：" + source.Service
            + "\n密码配置：" + source.EnvironmentFile + "\n\n旧配置将备份后保存新密码。"
            + (restart.Checked ? "\n随后仅重启此 GM 后台，网页需用新密码重新登录。" : "\n本次仅保存；请手动重启此 GM 后台使密码生效。"),
            "确认修改 GM 密码", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        string backup = await Task.Run(() => session.SaveGmPassword(source, secret));
        Append("\r\nGM 新密码配置已保存，旧配置备份：" + backup + "\r\n");
        status.Text = "GM 密码已保存，等待 GM 后台重启生效";
        if (restart.Checked)
        {
            try
            {
                string result = await Task.Run(() => session.RestartGmService(service)); Append(result);
                status.Text = "GM 密码已保存并请求重启；请用 admin 和新密码登录 5051 验证";
                MessageBox.Show(this, "GM 密码已保存，GM 后台已请求重启。\n请退出后台旧登录，用 admin 和新密码登录验证。", "密码已更新");
            }
            catch
            {
                throw new IOException("新密码已保存，但 GM 后台重启或状态查询失败。请查询服务状态，必要时手动重启所选 GM 服务。旧配置备份：" + backup);
            }
        }
        else MessageBox.Show(this, "新密码已保存。请手动重启 " + service + " 后用 admin 和新密码登录。", "已保存，待生效");
    });
    async Task ServiceAction(string action) => await Run(async () =>
    {
        if (session?.Connected != true) throw new IOException("请先连接 SSH。");
        if (action is "stop" or "restart" && MessageBox.Show(this,
            "即将" + (action == "stop" ? "停止" : "重启") + "以下服务：\n" + string.Join(", ", connectedConfig!.Services),
            "服务操作", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        Append("\r\n[服务操作] " + action + "\r\n");
        string output = await Task.Run(() => session.Service(action)); Append(output);
        if (action != "status") Append(await Task.Run(() => session.Service("status")));
        status.Text = "服务操作完成；active 不代表游戏资源已预热完成，请查看状态和日志。";
    });
    async Task Upload() => await Run(async () =>
    {
        if (session?.Connected != true || connectedConfig == null) throw new IOException("请先连接 SSH。");
        string root = Paths.RemoteRoot(connectedConfig.RemoteDirectory);
        if (!Directory.Exists(local.Text)) throw new IOException("请选择本地更新目录。");
        status.Text = "扫描更新目录…";
        string source = local.Text; var plan = await Task.Run(() => UploadPlan.Scan(source));
        bool stop = stopForUpdate.Checked;
        if (stop && connectedConfig.Services.Length == 0) throw new ArgumentException("停止服务更新前必须填写服务名。");
        string preview = string.Join("\n", plan.Files.Take(8).Select(f => f.Relative));
        if (MessageBox.Show(this, "服务器：" + connectedConfig.Host + "\n目标：" + root + "\n文件：" + plan.Files.Count
            + "，总计 " + (plan.Bytes / 1048576d).ToString("F2") + " MiB；跳过保护项 " + plan.Skipped + "\n\n" + preview
            + (plan.Files.Count > 8 ? "\n…" : "") + "\n\n" + (stop ? "停止服务 → 上传 → 成功后启动。失败/取消时不会启动服务。" : "服务保持当前状态。正在运行的程序建议勾选停止服务后更新。")
            + "\n旧文件保留在远端 .ssh-manager-backups，本工具不自动清理备份。是否上传？", "确认更新", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        uploadCancel = new(); var token = uploadCancel.Token; cancel.Enabled = true;
        if (stop) { status.Text = "正在停止服务…"; Append(await Task.Run(() => session.Service("stop"))); }
        var reporter = new Progress<(long done, long total, string name)>(p =>
        { progress.Value = p.total == 0 ? 1000 : (int)Math.Clamp(p.done * 1000d / p.total, 0, 1000); status.Text = "上传并校验 " + p.name + "  " + (p.done / 1048576d).ToString("F1") + "/" + (p.total / 1048576d).ToString("F1") + " MiB"; });
        string backup = await Task.Run(() => session.Upload(plan, root, reporter, token));
        Append("\r\n更新完成（每文件 SHA256 已校验）。旧文件备份目录：" + backup + "\r\n");
        if (stop) { Append(await Task.Run(() => session.Service("start"))); Append(await Task.Run(() => session.Service("status"))); }
        status.Text = "更新完成"; progress.Value = 1000;
    });
    void Send()
    {
        try { if (session?.Connected != true) throw new IOException("请先连接 SSH。"); session.Send(command.Text); command.Clear(); }
        catch (Exception e) { Error(e); }
    }
    async Task UpdatePvf() => await Run(async () =>
    {
        if (session?.Connected != true || connectedConfig == null) throw new IOException("请先连接SSH。");
        if (!File.Exists(pvfFile.Text)) throw new IOException("请选择一个新的PVF文件。");
        if (string.IsNullOrWhiteSpace(connectedConfig.PvfUnwrapTool)) throw new IOException("请断开连接，在配置中填写远端PVF解封工具绝对路径后重新连接。");
        if (MessageBox.Show(this, "PVF：" + pvfFile.Text + "\n目标：" + connectedConfig.RemoteDirectory + "/data/Script.pvf\n服务："
            + string.Join(", ", connectedConfig.Services) + "\n\n上传并校验、生成内层后会停止以上服务，替换PVF，再启动。"
            + "\n只保留本工具最新一套旧PVF；成功后删除上一次PVF专用备份。失败/取消发生在停服后时保持停止。\n是否更新？",
            "PVF专用更新", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        uploadCancel = new(); cancel.Enabled = true; string file = pvfFile.Text;
        var reporter = new Progress<(long done, long total, string name)>(p =>
        { progress.Value = p.total == 0 ? 0 : (int)Math.Clamp(p.done * 1000d / p.total, 0, 1000); status.Text = p.name; });
        string backup = await Task.Run(() => session.UpdatePvf(file, reporter, uploadCancel.Token));
        Append("PVF更新成功。最新旧版本备份：" + backup + "\r\n首次索引可能需要数分钟，请等待频道资源预热。\r\n");
        status.Text = "PVF已更新，服务已请求启动；请等待资源预热并查询状态。";
    });
    void UpdateButtons()
    {
        bool online = session?.Connected == true;
        connection.Enabled = !busy && !online; sudo.Enabled = !busy && !online;
        connect.Enabled = !busy && !online; disconnect.Enabled = !busy && online; save.Enabled = !busy && !online;
        foreach (var b in remoteButtons) b.Enabled = !busy && online;
        upload.Enabled = !busy && online; cancel.Enabled = busy && uploadCancel != null;
        pvfUpload.Enabled = !busy && online;
        command.Enabled = online && !busy;
    }
    void Append(string text)
    {
        if (closing || IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(() => Append(text)); } catch (InvalidOperationException) { } return; }
        // Shells may emit CSI/OSC sequences; this is a text console, not a screen emulator.
        text = Regex.Replace(text, @"\x1B\][^\x07]*(?:\x07|\x1B\\)", "");
        text = Regex.Replace(text, @"\x1B\[[0-?]*[ -/]*[@-~]", "");
        if (terminal.TextLength > 200000) { terminal.Select(0, terminal.TextLength - 150000); terminal.SelectedText = ""; }
        terminal.AppendText(text); terminal.SelectionStart = terminal.TextLength; terminal.ScrollToCaret();
    }
    void Error(Exception error)
    { string message = error.Message; if (password.Text.Length > 0) message = message.Replace(password.Text, "[已隐藏]"); Append("\r\n错误：" + message + "\r\n"); status.Text = "操作失败，请查看终端信息"; MessageBox.Show(this, message, "SSH 管理器", MessageBoxButtons.OK, MessageBoxIcon.Error); }
}
