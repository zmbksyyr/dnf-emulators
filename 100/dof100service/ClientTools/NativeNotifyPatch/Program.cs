// 复刻成品登录器（DNF100CNLogin → Dnf100.Launcher.Core LocalClientLaunch）的"原生通知适配"注入。
// 成品服的所有抓包都是在打过这个补丁的客户端上录的：没有它，客户端收到 0/23(USER_AREA) 也不切区（传送门进不去），
// NPC/技能栏等也与成品不同。补丁本体在成品包 DNF100CN.Launcher.Kernel.dll（原生 AOT），这里只按成品登录器的
// 调用顺序驱动它：patch-open → patch-is-ready → patch-apply → patch-close（操作名用 decstr 从 Launcher.Core 解出）。
// 时机与成品一致：等 DNF.exe 与游戏端口 10019 建立 TCP 连接后再 apply。挂钩点 siteRva 应为 61206059(0x3A5EE2B)。
// 用法：dotnet NativeNotifyPatch.dll <成品包目录(100cn)> [证据目录] [超时秒] [游戏端口]
// 必须经 dotnet 宿主运行：直接运行 apphost exe 时只能枚举到少量进程，找不到 DNF.exe。
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

string root = args.Length > 0 ? args[0] : @"D:\BaiduNetdiskDownload\100banben\service100";
string evidence = args.Length > 1 ? args[1] : Path.Combine(AppContext.BaseDirectory, "evidence");
int timeout = args.Length > 2 ? int.Parse(args[2]) : 180;
// 第 4 个参数：游戏端口（我方服 20019，成品 10019）。
string gamePort = args.Length > 3 ? args[3] : "10019";
Directory.CreateDirectory(evidence);
// 内核优先用随工具输出的 vendor 副本，没有再用成品包目录里的。baseDirectory 仍传成品包目录：
// 补丁的"客户端增强"部分（ClientEnhancement、Plugins）从那里加载。
string kernel = Path.Combine(AppContext.BaseDirectory, "DNF100CN.Launcher.Kernel.dll");
if (!File.Exists(kernel)) kernel = Path.Combine(root, "DNF100CN.Launcher.Kernel.dll");
Console.WriteLine("kernel " + kernel);
var lib = NativeLibrary.Load(kernel);
var invoke = Marshal.GetDelegateForFunctionPointer<Invoke>(NativeLibrary.GetExport(lib, "dnf100_kernel_invoke"));
var free = Marshal.GetDelegateForFunctionPointer<Free>(NativeLibrary.GetExport(lib, "dnf100_kernel_free"));
JsonElement Call(object req)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(req, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    int rc = invoke(bytes, bytes.Length, out var ptr, out var len);
    string text = "";
    unsafe { text = len > 0 ? Encoding.UTF8.GetString((byte*)ptr, len) : ""; }
    if (ptr != 0) free(ptr);
    Console.WriteLine($"  rc={rc} {Trunc(text)}");
    if (rc != 0) throw new Exception("kernel rc=" + rc + " " + text);
    return JsonDocument.Parse(text).RootElement.Clone();
}
static string Trunc(string s) => s.Length > 400 ? s[..400] + "..." : s;

var deadline = DateTime.UtcNow.AddSeconds(timeout);
Process? dnf = null;
while (DateTime.UtcNow < deadline)
{

    var all = Process.GetProcesses();
    dnf = all.FirstOrDefault(p => string.Equals(p.ProcessName, "DNF", StringComparison.OrdinalIgnoreCase));
    if (dnf != null && GameConnected(dnf.Id)) break;
    dnf = null; Thread.Sleep(500);
}
if (dnf == null) { Console.WriteLine("RESULT no DNF.exe connected to " + gamePort); return 2; }
long ticks = dnf.StartTime.ToUniversalTime().Ticks;
string path = dnf.MainModule!.FileName;
Console.WriteLine($"DNF pid={dnf.Id} path={path}");
Console.WriteLine("patch-open");
var open = Call(new { version = 1, operation = "patch-open", processId = dnf.Id, startedUtcTicks = ticks, clientPath = path });
string session = open.GetProperty("sessionId").GetString()!;
try
{
    for (int i = 0; ; i++)
    {
        Console.WriteLine("patch-is-ready");
        var r = Call(new { version = 1, operation = "patch-is-ready", sessionId = session });
        if (r.TryGetProperty("ready", out var v) && v.ValueKind == JsonValueKind.True) break;
        if (i > 60) { Console.WriteLine("RESULT not ready"); return 3; }
        Thread.Sleep(500);
    }
    Console.WriteLine("patch-apply");
    var a = Call(new { version = 1, operation = "patch-apply", sessionId = session, evidenceDirectory = evidence, baseDirectory = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, hotkeyFlags = 0u });
    Console.WriteLine("RESULT applied " + a);
    return 0;
}
finally { try { Call(new { version = 1, operation = "patch-close", sessionId = session }); } catch { } }

bool GameConnected(int pid)
{
    // 成品条件：DNF.exe 有到游戏端口(10019)的 TCP 连接。.NET 无 owning pid，借 netstat -ano。
    var psi = new ProcessStartInfo("netstat", "-ano -p tcp") { RedirectStandardOutput = true, UseShellExecute = false };
    using var p = Process.Start(psi)!; var o = p.StandardOutput.ReadToEnd(); p.WaitForExit();
    foreach (var line in o.Split('\n'))
    {
        var c = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (c.Length >= 5 && c[3] == "ESTABLISHED" && c[2].EndsWith(":" + gamePort) && c[4] == pid.ToString()) return true;
    }
    return false;
}
delegate int Invoke(byte[] json, int len, out nint ptr, out int outLen);
delegate void Free(nint ptr);
