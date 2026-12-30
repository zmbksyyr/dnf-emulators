using Microsoft.Win32;
using System.Windows.Shell;
namespace Arad;

public partial class Shell : Window
{
    readonly CancellationTokenSource lifetime = new();
    readonly Services service;
    readonly HttpClient http;
    readonly string pref = Path.Combine(AppContext.BaseDirectory, "preferences.json");
    readonly string background = Path.Combine(AppContext.BaseDirectory, "ui", "background.png");
    Credentials? credentials, saved;
    string user = "";
    bool online, registered;
    Grid? hero;
    TextBlock serverInfo = T("正在检查服务", 13, "Muted");
    Button power = null!;
    public Shell()
    {
        InitializeComponent();
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        service = new(s => Dispatcher.InvokeAsync(() => { if (s == "服务端已退出") Online(false); Status(s); }), lifetime.Token);
        http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(service.endpoint + "gm/"),
            Timeout = TimeSpan.FromSeconds(30)
        };
        var path = LauncherOperations.ConfigPath(service.root);
        if (File.Exists(path))
            service.client = JsonNode.Parse(File.ReadAllText(path))?["clientDirectory"]?.ToString() ?? "";
        try
        {
            if (File.Exists(pref))
                service.client = JsonNode.Parse(File.ReadAllText(pref))?["client"]?.ToString() ?? service.client;
        }
        catch (JsonException) { Status("无法读取启动偏好，使用服务端目录。", true); }
        Button WindowButton(string icon, string title, Action handler)
        {
            var b = ButtonCore(Icon(icon, 15, "Ink"), "Quiet");
            b.Padding = new(12, 5, 12, 5);
            b.ToolTip = title;
            b.Click += (_, _) => handler();
            return b;
        }
        var max = WindowButton("", "最大化 / 还原", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        StateChanged += (_, _) => { Frame.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0); max.Content = Icon(WindowState == WindowState.Maximized ? "" : "", 14, "Ink"); };
        max.Content = Icon("", 14, "Ink");
        Caption.Children.Add(Glyph("", "更换背景", ChooseArt));
        Caption.Children.Add(Glyph("", "设置与服务", Settings));
        Caption.Children.Add(Pad(new Border { Width = 1, Height = 16, Background = B("Edge") }, 9, 0, 9));
        Caption.Children.Add(WindowButton("", "最小化", () => WindowState = WindowState.Minimized));
        Caption.Children.Add(max);
        Caption.Children.Add(WindowButton("", "关闭", Close));
        Closed += (_, _) => { lifetime.Cancel(); http.Dispose(); };
        PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && Layer.IsVisible && !busy) { Dismiss(); e.Handled = true; } else if (e.Key == System.Windows.Input.Key.F5 && !busy && !Layer.IsVisible) { e.Handled = true; _ = Run(() => isGm ? RefreshGm() : Ping(true)); } };
        Loaded += async (_, _) =>
        {
#if UI_PREVIEW
            await Preview();
#else
            await Run(async () => { try { saved = CredentialStore.Load(); } catch (Exception) { Status("无法读取本机已保存账号，请重新登录。", true); } Lobby(); await Ping(false); });
#endif
        };
    }
    void Online(bool value)
    {
        online = value;
        Signal.Fill = B(value ? "Cool" : "Muted");
        serverInfo.Text = value ? "服务在线" : "服务未就绪";
        serverInfo.Foreground = B(value ? "Cool" : "Muted");
        if (power != null)
            power.Content = value ? "检查连接" : "启动服务端";
    }
    async Task Ping(bool report)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var api = new AccountClient(service.endpoint);
            await api.EnsureNative(timeout.Token);
            Online(true);
            if (report || !isGm)
                Status("本地服务已连接    ·    " + service.endpoint.TrimEnd('/').Replace("http://", ""));
        }
        catch (Exception ex) { Online(false); Status(report ? ex.GetBaseException().Message : "服务未就绪，请先启动本地服务端。", report); }
    }
    async Task Start()
    {
        Status("正在启动本地服务…");
        await service.StartServer();
        Online(true);
    }
    void Header(bool gm)
    {
        isGm = gm;
        Tabs.Children.Clear();
        if (credentials == null)
            return;
        Button Tab(string text, string icon, bool active, Func<Task> open)
        {
            var button = Go(Row(Icon(icon, 15, active ? "Gold" : "Muted"), Pad(T(text, 14, active ? "Gold" : "Muted", true), 8)), open, "Quiet");
            if (active)
                button.Background = B("Active");
            return button;
        }
        Tabs.Children.Add(Tab("游戏大厅", "", !gm, () => { Dismiss(); Lobby(); return Task.CompletedTask; }));
        Tabs.Children.Add(Pad(Tab("GM 管理", "", gm, OpenGm), 6));
        Tabs.Children.Add(Pad(Glyph("", "退出账号", () => { Dismiss(); credentials = null; user = ""; ResetGm(); Lobby(); Status("已退出账号，游戏进程不受影响。"); }), 10));
    }
    static BitmapSource Decode(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 25 * 1024 * 1024)
            throw new IOException("请选择小于 25 MB 的图片。");
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        if (image.PixelWidth > 10000 || image.PixelHeight > 10000 || image.PixelWidth * (long)image.PixelHeight > 45000000)
            throw new IOException("图片尺寸过大，请先缩小。");
        var source = new BitmapImage();
        stream.Position = 0;
        source.BeginInit();
        source.StreamSource = stream;
        source.CacheOption = BitmapCacheOption.OnLoad;
        source.DecodePixelWidth = Math.Min(image.PixelWidth, 3200);
        source.EndInit();
        source.Freeze();
        return source;
    }
    void Paint()
    {
        if (hero == null)
            return;
        ImageSource image = new BitmapImage(new Uri("pack://application:,,,/default.jpg"));
        try
        {
            if (File.Exists(background))
                image = Decode(background);
        }
        catch (Exception) { Status("自定义背景不可用，已显示默认图片。", true); }
        hero.Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Center };
    }
    void ChooseArt()
    {
        var f = new OpenFileDialog { Filter = "背景图片|*.png;*.jpg;*.jpeg;*.bmp" };
        if (f.ShowDialog(this) != true)
            return;
        var img = Decode(f.FileName);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(img));
        Directory.CreateDirectory(Path.GetDirectoryName(background)!);
        using (var file = File.Create(background + ".tmp"))
        {
            enc.Save(file);
            if (file.Length > 25 * 1024 * 1024)
                throw new IOException("请缩小图片后重试。");
        }
        File.Move(background + ".tmp", background, true);
        Paint();
        Status("已更新大厅背景。");
    }
    void ChooseClient()
    {
        var pick = new OpenFolderDialog { Title = "选择包含 DNF.exe 的 56.2.17.0 客户端目录", InitialDirectory = service.client };
        if (pick.ShowDialog(this) != true)
            return;
        var dir = pick.FolderName;
        if (!File.Exists(Path.Combine(dir, "DNF.exe")))
            throw new IOException("目录中没有 DNF.exe。");
        JsonObject settings;
        try
        {
            settings = File.Exists(pref) ? J.Parse(File.ReadAllText(pref))!.AsObject() : new JsonObject();
        }
        catch (JsonException) { File.Copy(pref, pref + ".previous", true); settings = new JsonObject(); }
        settings["client"] = dir;
        LauncherOperations.SaveClient(service.root, dir);
        File.WriteAllText(pref + ".new", settings.ToJsonString());
        File.Move(pref + ".new", pref, true);
        service.client = dir;
        Status("已保存客户端路径。");
        if (Layer.IsVisible)
            Settings();
    }
    void Settings()
    {
        var logs = Btn("查看日志", () => LauncherOperations.OpenLogs(service.root));
        var ports = T("", 13, "Muted");
        Modal("设置与服务", Stack(
        Card("本地服务", Pad(T(service.endpoint, 13, "Muted"), 0, 0, 0, 12), Flow(Go("启动服务端", Start), Go("检查连接", () => Ping(true)), Go("停止服务", async () => { if (!Confirm("停止服务", "确认停止本目录的服务端？有游戏连接时将不会停止。")) return; await service.StopServer(); await Ping(false); }), logs, Go("端口自检", async () => ports.Text = await LauncherOperations.PortSummary(service.root, lifetime.Token))), ports),
        Card("游戏客户端", Pad(T(string.IsNullOrEmpty(service.client) ? "尚未选择目录" : service.client, 13, "Muted"), 0, 0, 0, 12), Flow(Btn("选择客户端目录", ChooseClient), Btn("清理缓存", () => { if (Confirm("清理界面缓存", "仅清理所选客户端的界面缓存，不删除游戏存档。")) Status($"已清理 {LauncherOperations.ClearClientCache(service.client)} 个文件。"); }))),
        Card("大厅背景", Flow(Btn("选择本地图片", ChooseArt), Btn("恢复默认", () => { File.Delete(background); Paint(); Status("已恢复默认背景。"); })), T("PNG、JPG 或 BMP，最大 25 MB。", 13, "Muted"))), 658);
    }
    void Lobby()
    {
        Dismiss();
        Header(false);
        Stage.Children.Clear();
        hero = new Grid();
        Paint();
        var shade = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 0) };
        shade.GradientStops.Add(new(Color.FromArgb(12, 13, 16, 24), 0));
        shade.GradientStops.Add(new(Color.FromArgb(28, 13, 16, 24), 0.50));
        shade.GradientStops.Add(new(Color.FromArgb(226, 16, 20, 28), 0.92));
        hero.Children.Add(new Border { Background = shade });
        hero.Children.Add(new Border { Background = new LinearGradientBrush(Color.FromArgb(0, 12, 16, 25), Color.FromArgb(238, 12, 16, 25), 90), Height = 340, VerticalAlignment = VerticalAlignment.Bottom });
        var splash = Stack(Row(new Border { Background = B("Gold"), Height = 2, Width = 35, VerticalAlignment = VerticalAlignment.Center }, Pad(T("A R A D    /    1 1 5", 13, "Gold", true), 14)), Pad(T("阿拉德大陆", 44, "Ink", true), 0, 10, 0, 8), T("地下城与勇士    ·    本地冒险", 16, "Ink"));
        splash.VerticalAlignment = VerticalAlignment.Bottom;
        hero.Children.Add(Pad(splash, 50, 0, 0, 49));
        var panel = Stack();
        if (credentials == null)
        {
            var account = Input(registered ? "" : saved?.Account, double.NaN);
            account.MaxLength = 32;
            account.Height = 44;
            var pw = new PasswordBox { MaxLength = 64, Height = 44 };
            var twice = new PasswordBox { MaxLength = 64, Height = 44 };
            if (!registered && saved != null)
                pw.Password = saved.Password;
            var remember = Check("在这台电脑上记住账号和密码", saved != null && !registered);
            async Task Sign()
            {
                if (Layer.IsVisible)
                    return;
                var c = new Credentials(account.Text.Trim(), pw.Password);
                AccountClient.Validate(c);
                if (registered && pw.Password != twice.Password)
                    throw new ArgumentException("两次输入的密码不一致。");
                await service.EnsureReady();
                Online(true);
                using var api = new AccountClient(service.endpoint);
                if (registered)
                    await api.Register(c, lifetime.Token);
                var session = await api.Login(c, lifetime.Token);
                if (remember.IsChecked == true)
                {
                    CredentialStore.Save(c);
                    saved = c;
                }
                else
                {
                    CredentialStore.Delete();
                    saved = null;
                }
                credentials = c;
                user = session.Account;
                registered = false;
                pw.Clear();
                twice.Clear();
                Lobby();
                Status("登录成功，已进入游戏大厅。");
            }
            var login = ActionButton(Go(registered ? "注册并登录" : "登录大厅", Sign, "Primary"));
            login.IsDefault = true;
            var mode = Btn(registered ? "返回登录" : "注册账号", () => { registered = !registered; Lobby(); }, "Quiet");
            mode.Foreground = B("Gold");
            mode.Padding = new(5);
            panel.Children.Add(Split(T(registered ? "创建账号" : "欢迎回来", 28, "Ink", true), mode, 82, true));
            panel.Children.Add(Pad(T(registered ? "使用 3–32 位账号与 4–64 位密码。" : "使用本地游戏账号登录。", 14, "Muted"), 0, 8, 0, 26));
            panel.Children.Add(Field("游戏账号", account));
            panel.Children.Add(Pad(Field("登录密码", pw), 0, 15));
            if (registered)
                panel.Children.Add(Pad(Field("确认密码", twice), 0, 15));
            panel.Children.Add(Pad(remember, 0, 12, 0, 18));
            panel.Children.Add(login);
        }
        else
        {
            panel.Children.Add(T("当前账号", 14, "Gold", true));
            panel.Children.Add(Pad(T(user, 30, "Ink", true), 0, 5, 0, 22));
            panel.Children.Add(ActionButton(Go(Row(Icon("", 16, "Well"), Pad(T("开始游戏", 17, "Well", true), 10)), async () => { await service.EnsureReady(); var id = await service.StartLocal(credentials); Status($"游戏已启动    ·    PID {id}"); }, "Primary")));
            panel.Children.Add(Pad(ActionButton(Btn("双账号启动", Pair)), 0, 12));
            panel.Children.Add(Pad(ActionButton(Go("GM 管理", OpenGm)), 0, 12));
            panel.Children.Add(Pad(Btn("选择客户端目录", ChooseClient, "Quiet"), 0, 10));
        }
        panel.Children.Add(Pad(new Border { Height = 1, Background = B("Edge") }, 0, 24, 0, 17));
        serverInfo = T("", 14);
        power = Go("", async () => { if (online) await Ping(true); else await Start(); });
        Online(online);
        panel.Children.Add(Split(Row(Icon("", 16, "Muted"), Pad(serverInfo, 9)), power, 123, true));
        var pane = Pad(panel, 40, 30, 40, 30);
        pane.VerticalAlignment = VerticalAlignment.Center;
        var side = new Border { Child = Scroll(pane), Background = new SolidColorBrush(Color.FromRgb(22, 26, 35)) };
        Stage.Children.Add(Split(hero, side, 420, true));
    }
    void Pair()
    {
        var acc = Input(null, double.NaN);
        acc.MaxLength = 32;
        var pw = new PasswordBox { Height = 40, MaxLength = 64 };
        var launch = Go("启动两个客户端", async () => { var c = new Credentials(acc.Text.Trim(), pw.Password); AccountClient.Validate(c); pw.Clear(); Dismiss(); await service.StartPair(credentials!, c); }, "Primary");
        Modal("双账号启动", Stack(T("主账号   /   " + user, 16, "Gold"), Pad(T("请填写不同的本地账号。已启动的主客户端会被复用，第二账号不保存。", 14, "Muted"), 0, 10, 0, 22), Field("第二账号", acc), Pad(Field("第二账号密码", pw), 0, 16, 0, 24), ActionButton(launch)));
    }
}
