using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ServerS5A3;

namespace Dnf90.Launcher;

// The upstream engine owns login, process creation and its eight-second startup
// observation. Only the in-memory assist grant is handed to the companion.
internal static class LaunchSession
{
    internal static void RequireAssets(string directory)
    {
        foreach (string relative in OpenProfile.PluginFiles)
        {
            var path = SafeFiles.Target(directory, relative);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new FileNotFoundException($"缺少 {relative}，请检查更新或选择配套的游戏目录。");
        }
    }

    internal static ProcessStartInfo GameStart(string image, string directory, PlayerProfile profile, LoginReply grant)
    {
        if (!Regex.IsMatch(grant.Token ?? "", @"\Ade509f65[a-f0-9]{24}\z") ||
            !Regex.IsMatch(grant.AssistToken ?? "", @"\A[a-f0-9]{64}\z"))
            throw new InvalidDataException("登录凭据不完整，请确认玩家网关版本。");
        var start = new ProcessStartInfo(image) { WorkingDirectory = directory, UseShellExecute = false };
        start.ArgumentList.Add(GameContract.Arguments(grant.Token!, profile.GameHost, profile.BootstrapPort));
        return start;
    }

    internal sealed class AssistFailure(string stage, int code, int phase, Exception? cause = null)
        : Exception($"游戏已启动。内辅{stage}（0x{unchecked((uint)code):X8}）。", cause)
    {
        internal int Code { get; } = code;
        internal int Phase { get; } = phase;
    }

    internal static string PhaseName(int code) => code switch {
        16 => "读取启动数据",
        17 => "关联游戏进程",
        18 => "建立本次游戏的单实例锁",
        19 => "初始化 Windows 界面",
        20 => "初始化服务端连接",
        21 => "创建内辅面板",
        22 => "等待游戏窗口并显示内辅",
        _ => "载入 .NET 8 桌面运行时"
    };

    private static AssistFailure EarlyExit(int code, int phase) => new(code switch {
        0 => "在窗口就绪前退出",
        2 => "未收到有效的启动数据",
        3 => "未能识别本次游戏进程",
        4 => "无法确认游戏进程状态",
        5 => "启动数据读取超时",
        6 => "初始化窗口失败",
        7 => "无法建立本次游戏的单实例锁",
        8 => "无法在本次游戏窗口内显示面板",
        unchecked((int)0x80008096) => "缺少 x64 的 .NET 8 桌面运行时",
        _ => $"在{PhaseName(phase)}时退出"
    }, code, phase);

    internal static async Task StartAssist(string directory, PlayerProfile profile, LoginReply grant, Process game)
    {
        Process? child = null;
        string stage = "进程创建失败";
        int phase = 0;
        try {
            var path = SafeFiles.Target(directory, "xkr32/xkr32.exe");
            // Standard GUI apphost, as in the 90 desktop launcher. Redirect all
            // three streams rather than inheriting the Flutter host's stderr.
            var start = new ProcessStartInfo(path) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)!,
                CreateNoWindow = false, RedirectStandardOutput = true, RedirectStandardError = true,
                RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false)
            };
            start.Environment["MO90_ASSIST_READY_PIPE"] = "1";
            if (game.HasExited) throw new AssistFailure("启动前游戏已退出", 3, phase);
            child = Process.Start(start) ?? throw new InvalidOperationException();
            // Drain runtime output without persisting or forwarding error text.
            _ = DrainErrors(child.StandardError.BaseStream);
            stage = "接收启动数据失败";
            using var input = child.StandardInput;
            await input.WriteLineAsync(JsonSerializer.Serialize(new {
                endpoint = new Uri(new Uri(profile.ApiUrl), "/api/assist"),
                certificateSha256 = profile.CertificateSha256,
                token = grant.AssistToken, gamePid = game.Id
            }));
            await input.FlushAsync();
            input.Close();
            stage = "未确认游戏内面板就绪";
            using var output = child.StandardOutput.BaseStream;
            var receipt = Task.Run(() => {
                while (true) {
                    int value = output.ReadByte();
                    if (value is < 16 or > 22) return value;
                    Volatile.Write(ref phase, value);
                }
            });
            int ready;
            try { ready = await receipt.WaitAsync(TimeSpan.FromSeconds(10)); }
            catch (TimeoutException) when (Volatile.Read(ref phase) == 22 && !game.HasExited && !child.HasExited)
            {
                // The authenticated helper is waiting for a usable game HWND.
                // A long loading screen is not a runtime startup failure.
                ready = await receipt;
            }
            if (ready == 1 && !child.HasExited) return;
            if (ready == 2) return; // Already running for this game PID.
            if (child.HasExited || child.WaitForExit(500)) throw EarlyExit(child.ExitCode, phase);
            throw new AssistFailure(stage, 13, phase);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or System.ComponentModel.Win32Exception
                                      or UnauthorizedAccessException or TimeoutException) {
            if (child != null && child.HasExited) throw EarlyExit(child.ExitCode, phase);
            throw new AssistFailure(stage, error is System.ComponentModel.Win32Exception w ? w.NativeErrorCode : error.HResult, phase, error);
        }
        finally { child?.Dispose(); }
    }

    private static async Task DrainErrors(Stream errors)
    {
        try { await errors.CopyToAsync(Stream.Null).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally { errors.Dispose(); }
    }
}
