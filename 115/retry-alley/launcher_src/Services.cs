using System.Diagnostics;
namespace Arad;

internal static class LocalPairPlan
{
    internal static async Task<(uint Main, uint Guest)> Open(string primary, string guest,
        Func<string, uint?> active, Func<int> running, Func<bool, Task<uint>> start,
        Func<Task> between, Func<uint, bool> alive)
    {
        if (string.IsNullOrWhiteSpace(primary) || string.IsNullOrWhiteSpace(guest) ||
            StringComparer.OrdinalIgnoreCase.Equals(primary.Trim(), guest.Trim()))
            throw new InvalidOperationException("请使用两个不同的游戏账号。");
        uint? main = active(primary);
        if (active(guest).HasValue)
            throw new InvalidOperationException("第二账号已经启动，请直接切换至游戏窗口。");
        if (running() != (main.HasValue ? 1 : 0))
            throw new InvalidOperationException("检测到其他游戏窗口。请先退出其他客户端，或在原启动器使用双开。");
        uint leader = main ?? await start(false);
        try
        {
            await between();
            if (!alive(leader) || active(primary) != leader || running() != 1)
                throw new InvalidOperationException("主客户端未就绪或窗口数有变化，已取消第二次启动。");
            uint member = await start(true);
            if (member == leader || member == 0 || !alive(member))
                throw new InvalidOperationException("未得到独立的第二客户端。");
            return (leader, member);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(alive(leader)
                ? "主客户端已保留。第二账号启动未完成，请核对账号、密码和客户端多开支持后重试。"
                : "主客户端已退出。请检查客户端运行状态。", ex);
        }
    }
}

internal sealed class Services(Action<string> notify, CancellationToken token)
{
    public readonly string root = LauncherOperations.PackageRoot;
    public string endpoint = LauncherOperations.Endpoint(LauncherOperations.PackageRoot).AbsoluteUri;
    public string client = "";
    Process? owned;
    readonly Dictionary<string, (uint Id, DateTime When)> launched = new(StringComparer.OrdinalIgnoreCase);
    static int GameCount()
    {
        var games = Process.GetProcessesByName("DNF");
        try
        {
            return games.Length;
        }
        finally { foreach (var game in games) game.Dispose(); }
    }
    static DateTime? LiveStart(uint id)
    {
        try
        {
            using var p = Process.GetProcessById(checked((int)id));
            return !p.HasExited && string.Equals(p.ProcessName, "DNF", StringComparison.OrdinalIgnoreCase) ? p.StartTime.ToUniversalTime() : null;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }
    uint? Active(string user)
    {
        if (!launched.TryGetValue(user, out var item))
            return null;
        if (LiveStart(item.Id) == item.When)
            return item.Id;
        launched.Remove(user);
        return null;
    }
    public async Task<uint> StartLocal(Credentials c)
    {
        token.ThrowIfCancellationRequested();
        AccountClient.Validate(c);
        if (Active(c.Account).HasValue)
            throw new InvalidOperationException("此账号已在运行。请切换至对应游戏窗口。");
        if (GameCount() >= 2)
            throw new InvalidOperationException("本地联机测试最多同时启动两个客户端。");
        using var api = new AccountClient(endpoint);
        var id = await LaunchFlow.Run(api, c, client, new NativeClientFactory(), token);
        var when = LiveStart(id) ?? throw new InvalidOperationException("客户端未能保持运行，请查看游戏启动日志。");
        launched[c.Account] = (id, when);
        return id;
    }
    public async Task StartPair(Credentials credentials, Credentials guest)
    {
        var main = credentials ?? throw new InvalidOperationException("请先登录主账号。");
        AccountClient.Validate(guest);
        await EnsureReady();
        notify("正在检查主客户端…");
        var result = await LocalPairPlan.Open(main.Account, guest.Account, Active, GameCount,
         second => StartLocal(second ? guest : main), async () =>
         {
             notify("主客户端已创建，正在准备第二账号…");
             await Task.Delay(3500, token);
             token.ThrowIfCancellationRequested();
             await EnsureReady();
         }, id => LiveStart(id) != null);
        await Task.Delay(1800, token);
        if (Active(main.Account) != result.Main || Active(guest.Account) != result.Guest)
            throw new InvalidOperationException("未检测到两个持续运行的客户端。请检查客户端提示，仍在运行的窗口不会被关闭。");
        notify($"两个客户端已启动   ·   {result.Main} / {result.Guest}");
    }
    Process? FindServer()
    {
        if (owned is not null && !owned.HasExited)
            return owned;
        var expected = Path.GetFullPath(Path.Combine(root, "server/DNF115CN.Server.exe"));
        foreach (var candidate in Process.GetProcessesByName("DNF115CN.Server"))
        {
            try
            {
                if (string.Equals(candidate.MainModule?.FileName, expected, StringComparison.OrdinalIgnoreCase))
                {
                    owned = candidate;
                    return owned;
                }
            }
            catch { }
            candidate.Dispose();
        }
        return null;
    }
    public async Task EnsureReady()
    {
        try
        {
            using var api = new AccountClient(endpoint);
            await api.EnsureNative(token);
            return;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { token.ThrowIfCancellationRequested(); }
        var process = FindServer();
        if (process is null)
            throw new InvalidOperationException("本目录服务尚未启动，请点击“启动服务端”；不会自动重复创建服务。");
        await WaitReady(process);
    }
    async Task WaitReady(Process process)
    {
        try
        {
            await ServerReadiness.Wait(endpoint, () => process.HasExited ? (int?)process.ExitCode : null,
         elapsed => { notify($"服务正在初始化数据（已等待 {elapsed.TotalSeconds:F0} 秒），就绪后自动继续；首次加载可能需要数分钟。"); return Task.CompletedTask; },
         TimeSpan.FromMinutes(6), token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { throw new InvalidOperationException($"服务未就绪，请查看 {Path.Combine(root, "server", "logs")}。{ex.Message}", ex); }
    }
    public async Task StopServer()
    {
        if (GameCount() != 0)
            throw new InvalidOperationException("请先退出游戏，再停止服务端。");
        var process = FindServer();
        if (process is null)
        {
            notify("本目录没有运行中的服务端");
            return;
        }
        await LauncherOperations.StopServer(process, root, token);
        owned = null;
        notify("本目录服务端已停止");
    }
    public async Task StartServer()
    {
        if (FindServer() is Process existing)
        {
            await WaitReady(existing);
            notify("服务在线 · 原生账号登录可用（已复用现有服务）");
            return;
        }
        var address = new Uri(endpoint);
        bool connected = false;
        using (var probe = new System.Net.Sockets.TcpClient())
        {
            try
            {
                await probe.ConnectAsync(address.Host, address.Port, token);
                connected = true;
            }
            catch (System.Net.Sockets.SocketException) { }
        }
        if (connected)
        {
            using var api = new AccountClient(endpoint);
            await api.EnsureNative(token);
            notify("服务已在线，无需重复启动");
            return;
        }
        var exe = Path.Combine(root, "server/DNF115CN.Server.exe");
        if (!File.Exists(exe))
            throw new Exception("找不到同级 server 服务端目录");
        LauncherOperations.NormalizeConfig(root, client);
        var p = new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false, CreateNoWindow = true };
        p.ArgumentList.Add("--config");
        p.ArgumentList.Add(Path.Combine(root, "server/config/server.json"));
        if (!string.IsNullOrWhiteSpace(client))
        {
            p.ArgumentList.Add("--client-directory");
            p.ArgumentList.Add(client);
        }
        ServerLaunchEnvironment.Configure(p);
        owned = Process.Start(p) ?? throw new Exception("服务进程创建失败");
        owned.EnableRaisingEvents = true;
        owned.Exited += (_, _) => { if (!token.IsCancellationRequested) notify("服务端已退出"); };
        await WaitReady(owned);
        notify("服务加载完成 · 可以注册、登录并启动游戏。关闭启动器不会停止服务。");
    }
}
