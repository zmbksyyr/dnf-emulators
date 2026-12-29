using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Pipes;
using System.Security.Cryptography;
using P = System.IO.Path;
partial class Glass
{

    static JsonObject Read(string f) => JsonNode.Parse(File.ReadAllText(FileAt(f))).AsObject();
    static JsonNode Call(string op, object data = null)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FileAt("state/store.json").ToUpperInvariant())))[..24];
        using var pipe = new NamedPipeClientStream(".", "DNF100-GM-" + key, PipeDirection.InOut, PipeOptions.Asynchronous);
        pipe.Connect(950); using var cancel = new CancellationTokenSource(8000);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { operation = op, payload = data ?? new { } });
        using var writer = new BinaryWriter(pipe); writer.Write(bytes.Length); writer.Write(bytes); writer.Flush();
        var size = new byte[4]; pipe.ReadExactlyAsync(size, cancel.Token).AsTask().GetAwaiter().GetResult();
        int n = BitConverter.ToInt32(size); if (n < 1 || n > 8388608) throw new Exception("管道回复长度无效");
        var buffer = new byte[n]; pipe.ReadExactlyAsync(buffer, cancel.Token).AsTask().GetAwaiter().GetResult();
        var o = JsonNode.Parse(buffer); if (!(bool)o["success"]) throw new Exception(o["error"]?.ToString()); return o["data"];
    }
    const string normal = "src/FreshRoot/bin/Release/net10.0/FreshRoot.dll";
    static int Pid() => int.TryParse(File.Exists(FileAt("state/server.pid")) ? File.ReadAllText(FileAt("state/server.pid")) : "", out int id) ? id : 0;
    static int Running()
    {
        int pid = Pid(); if (pid < 1) return default;
        using var q = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[Text.Encoding]::UTF8;(Get-CimInstance Win32_Process -Filter 'ProcessId=" + pid + "').CommandLine\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 });
        var line = q.StandardOutput.ReadToEnd().Trim().Replace('/', '\\');
        if (!line.Contains("FreshRoot.dll", StringComparison.OrdinalIgnoreCase) || !line.Contains(" run")) return default;

        if (!line.Contains(FileAt(normal), StringComparison.OrdinalIgnoreCase) && !line.Contains(@" src\FreshRoot\bin\Release\net10.0\FreshRoot.dll run")) return default;
        return pid;
    }
    static void Offline()
    {
        if (Running() != 0 || System.Net.NetworkInformation.IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(p => p.Port == (int)Read("config.json")["channelPort"])) throw new Exception("请先停止服务端。");
    }
    static void Save(string file, JsonObject data, bool backup = false)
    {
        string path = FileAt(file), tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(tmp)) JsonSerializer.Serialize(stream, data, new JsonSerializerOptions { WriteIndented = !backup, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            if (backup) Offline();
            File.Replace(tmp, path, backup ? path + "." + DateTime.Now.ToString("yyyyMMddHHmmssfff") + ".bak" : null);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
    static string[] Tail(int count)
    {
        if (!File.Exists(FileAt("log/server.log"))) return [];
        using var f = new FileStream(FileAt("log/server.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        f.Position = Math.Max(0, f.Length - 196608); using var r = new StreamReader(f);
        return r.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(count).ToArray();
    }
    TextBlock status, sub, uptime, mode, online, accounts, characters, memory, ipLabel, logText;
    TextBox logBox, filter; CheckBox follow; Button launch, stop, restart;
    bool busy; int lastPid;
    async Task Control(string operation)
    {
        if (busy) return;
        busy = true;
        try
        {
            var proc = await Task.Run(Running);
            if (operation != "启动")
            {
                if (proc == 0 || proc != lastPid) throw new Exception("服务状态已变化，请刷新。");
                var users = await Task.Run(() => Call("characters").AsArray().Count(x => (bool)x["online"]));
                if (!Yes($"确定{operation}当前服务端？\n在线角色 {users} 个，连接会断开。")) return;
                using var p = Process.GetProcessById(proc);
                if (await Task.Run(Running) != proc) throw new Exception("进程已变更。");
                p.Kill(); await p.WaitForExitAsync();
            }
            if (operation != "停止")
            {
                await Task.Run(Offline);
                string ip = File.ReadAllText(FileAt("server-ip.txt")).Trim();
                if (!System.Net.IPAddress.TryParse(ip, out var addr)) throw new Exception("请先配置服务地址。");
                var dll = FileAt(normal); if (!File.Exists(dll)) throw new Exception("未找到已编译服务端。");
                var psi = new ProcessStartInfo("dotnet") { WorkingDirectory = Root, UseShellExecute = false, CreateNoWindow = true };
                foreach (var a in new[] { dll, "run", "--game-ip", addr.ToString() }) psi.ArgumentList.Add(a);
                psi.Environment["DNF100_AUTH_BIND"] = "0.0.0.0";
                using var process = Process.Start(psi); await Task.Delay(1600); if (process.HasExited) throw new Exception("启动失败，请查看运行日志。");
            }
        }
        finally { busy = false; await Refresh(); }
    }
    void Home()
    {
        var hero = Card(body, 0, 24);
        var split = Columns(hero, 3, 2);
        var left = Stack(split); mode = T(left, "FRESHROOT   /   V34", 13, blue, true, 10); status = T(left, "正在检测", 33, navy, true, 6);
        sub = T(left, "正在读取本机服务", 14, muted, false, 22);
        var row = Stack(left, true); launch = Btn(row, "启动服务", () => Control("启动"), true); restart = Btn(row, "重启", () => Control("重启")); stop = Btn(row, "停止", () => Control("停止"));
        var orb = Col(Put(split, new Grid { Height = 166 }), 1);
        foreach (int d in new[] { 164, 150, 133 })
        {
            var e = Put(orb, new System.Windows.Shapes.Ellipse { Width = d, Height = d, Stroke = Fade("#FFFFFFFF", "#4D669CF5"), StrokeThickness = d == 150 ? 6 : 2, Fill = d == 133 ? Fade("#FCFFFF", "#905DA1FA") : Fade("#3FCADEFF", "#68FFFFFF") });
        }
        var gleam = Put(orb, new System.Windows.Shapes.Ellipse { Width = 119, Height = 66, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 20, 0, 0), Fill = Fade("#F5FFFFFF", "#00FFFFFF", 85) });
        Put(orb, new System.Windows.Shapes.Ellipse { Width = 90, Height = 22, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 25), Fill = Fade("#00FFFFFF", "#8BE2FFFF", 85) });
        var center = Stack(orb); center.VerticalAlignment = VerticalAlignment.Center;
        uptime = T(center, "--:--:--", 22, navy, true, 3); uptime.HorizontalAlignment = HorizontalAlignment.Center;
        T(center, "运行时长", 12, muted).HorizontalAlignment = HorizontalAlignment.Center;
        var metrics = Columns(body, 1, 1, 1, 1);
        TextBlock Metric(int i, string title, string icon, string tone)
        {
            var c = Card(metrics, i, 17, i == 3 ? 0 : 12); var line = Stack(c, true);
            var sym = T(line, icon, 16, tone); sym.FontFamily = new FontFamily("Segoe MDL2 Assets"); T(line, "   " + title, 13, muted);
            var v = T(c, "—", 25, navy, true); v.Margin = new Thickness(0, 8, 0, 0); return v;
        }
        online = Metric(0, "在线角色", "\uE7EE", "#058C83"); accounts = Metric(1, "注册账号", "\uE77B", blue); characters = Metric(2, "角色总数", "\uE716", "#8353D7"); memory = Metric(3, "内存占用", "\uE950", "#386BD0");
        var lower = Columns(body, 1.6, 1);
        var latest = Card(lower, 0, 20, 14); var h = Columns(latest, 2, 1); T(h, "最近日志", 17, navy, true);
        Col(Act(h, "全部日志", () => ShowPage(6)), 1);
        logText = T(latest, "读取中…", 13, muted); logText.LineHeight = 29; logText.Margin = new Thickness(0, 10, 0, 0); logText.TextWrapping = TextWrapping.NoWrap;
        var link = Card(lower, 1, 20); T(link, "连接信息", 17, navy, true, 15);
        ipLabel = T(link, "", 14, muted, false, 12); ipLabel.LineHeight = 27;
        Act(link, "配置服务地址", () => ShowPage(7));
    }
    async Task Refresh()
    {
        if (working) return; working = true;
        try
        {
            clock.Text = DateTime.Now.ToString("MM 月 dd 日    HH:mm:ss");
            bool readRobots = page == 5;
            var snapshot = await Task.Run(() =>
            {
                var proc = Pid() == lastPid && lastPid != 0 && Process.GetProcessesByName("dotnet").Any(p => p.Id == lastPid) ? lastPid : Running(); JsonNode data = null, robots = null; int n = -1; long mem = 0; TimeSpan elapsed = default;
                try
                {
                    if (proc > 0)
                    {
                        using var p = Process.GetProcessById(proc);
                        mem = p.WorkingSet64 / 1048576;
                        elapsed = DateTime.Now - p.StartTime;
                        data = Call("status");
                        if (data?["online"] != null) n = (int)data["online"];
                        else if (!readRobots) n = Call("characters").AsArray().Count(c => (bool)c["online"]);
                        if (readRobots && data?["robotManagement"]?.GetValue<bool>() == true)
                            robots = Call("town-robots-status");
                    }
                }
                catch { }
                return (proc, data, n, mem, elapsed, robots);
            });
            lastPid = snapshot.proc;
            bool up = lastPid > 0; bool ready = snapshot.data != null;
            badge.Text = ready ? "●   服务已连接" : up ? "●   等待连接" : "○   服务已停止"; badge.Foreground = B(ready ? "#047766" : muted);
            if (page == 0)
            {
                mode.Text = "FRESHROOT    /    V34";
                status.Text = ready ? "服务运行中" : up ? "正在连接服务" : "服务已停止";
                sub.Text = up ? $"进程 {lastPid}     ·     {(snapshot.data?["backend"]?.ToString() == "file-fallback" ? "本地文件存档" : snapshot.data?["backend"]?.ToString() ?? "等待数据源")}" : "请确认服务地址后启动服务端";
                uptime.Text = up ? $"{(int)snapshot.elapsed.TotalHours:00}:{snapshot.elapsed.Minutes:00}:{snapshot.elapsed.Seconds:00}" : "--:--:--";
                launch.IsEnabled = !up && !busy; restart.IsEnabled = stop.IsEnabled = ready && !busy;
                accounts.Text = snapshot.data?["accounts"]?.ToString() ?? "—"; characters.Text = snapshot.data?["characters"]?.ToString() ?? "—"; online.Text = snapshot.n < 0 ? "—" : snapshot.n.ToString();
                memory.Text = up ? $"{snapshot.mem:N0} MB" : "—";
                var cfg = Read("config.json"); ipLabel.Text = $"地址    {File.ReadAllText(FileAt("server-ip.txt")).Trim()}\n频道    {cfg["channelPort"]}\n游戏    {cfg["gamePort"]}\n认证    5052";
                logText.Text = string.Join("\n", Tail(120).Where(l => !l.EndsWith("gm status ok") && !l.EndsWith("gm characters ok")).TakeLast(6).Reverse().Select(l => { var line = l.Length > 19 ? l[11..19] + "   " + l[20..] : l; return line.Length > 50 ? line[..48] + "…" : line; }));
            }
            if (page == 5 && readRobots && !robotSaving) robotRefresh?.Invoke(snapshot.robots, up, ready, snapshot.mem);
            if (page == 6 && follow.IsChecked == true) ReadLog();
        }
        catch (Exception ex) { badge.Text = "连接异常"; badge.ToolTip = ex.Message; }
        finally { working = false; }
    }
    void ReadLog() { var text = string.Join("\n", Tail(600).Where(x => x.Contains(filter.Text, StringComparison.OrdinalIgnoreCase))); if (text != logBox.Text) { logBox.Text = text; logBox.ScrollToEnd(); } }
    void Logs()
    {
        var p = Card(body); Head(p, "实时日志", "显示最近 600 行，按 10 MB 或日期分卷，归档保留 7 天。"); var row = Stack(p, true);
        filter = Input(row, "关键词", "", 230); follow = Put(row, new CheckBox { Content = "跟随最新", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 18, 0) });
        Act(row, "刷新", ReadLog); Act(row, "日志目录", () => Open(FileAt("log")));
        logBox = Put(p, new TextBox { Height = 435, Padding = new Thickness(14), IsReadOnly = true, Background = B("#EE172B4B"), Foreground = B("#EBFAFF"), FontFamily = new FontFamily("Consolas,Microsoft YaHei UI"), FontSize = 14, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        filter.TextChanged += (_, _) => ReadLog(); ReadLog();
    }
    void Settings()
    {
        var p = Card(body); Head(p, "服务端配置", "保存后重启生效。首次创建角色且账号余额为零时发放新号点券。");
        var config = Read("config.json"); var row = Stack(p, true);
        var ip = Input(row, "服务端 IP", File.ReadAllText(FileAt("server-ip.txt")).Trim(), 192);
        var cera = Input(row, "新号点券", config["newAccountCera"].ToString());
        var max = Input(row, "账号角色上限", config["maxCharactersPerAccount"].ToString());
        var r = Stack(p, true);
        Act(r, "保存配置", () =>
        {
            if (!System.Net.IPAddress.TryParse(ip.Text.Trim(), out var address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) throw new Exception("请输入 IPv4 地址。");
            var cfg = Read("config.json"); cfg["newAccountCera"] = Number(cera, 0); cfg["maxCharactersPerAccount"] = Number(max, 1, 255);
            if (!Yes("确认更新服务地址、初始点券及角色上限？")) return;
            Save("config.json", cfg); File.WriteAllText(FileAt("server-ip.txt"), address.ToString() + Environment.NewLine); Info("配置已保存，重启后生效。");
        }, true); Act(r, "打开服务目录", () => Open(Root));
        var growth = Card(body); Head(growth, "成长活动资源", "关闭服务端和游戏后才能切换，切换前将备份资源。");
        var gr = Stack(growth, true);
        foreach (var (key, label) in new[] { ("blade", "刃影之歌"), ("speed", "加速成长") }) Btn(gr, label, async () => { if (!Yes("确定切换到" + label + "？")) return; await Task.Run(Offline); var result = await Task.Run(() => SwitchGrowthMode(key)); Info(JsonSerializer.SerializeToNode(result)["message"].ToString()); });
    }
    static int Number(TextBox t, int min = 1, int max = int.MaxValue) => int.TryParse(t.Text, out int n) && n >= min && n <= max ? n : throw new Exception($"请输入 {min} 至 {max} 的整数。");
}
