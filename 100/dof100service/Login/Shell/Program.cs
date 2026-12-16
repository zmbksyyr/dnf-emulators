using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

// 单文件外壳：解压内嵌的 DnfLoginCore 到 %LOCALAPPDATA%\DNF100Login\<哈希>\，用 dotnet 以 --login <exe目录> 拉起后退出。
// exe 放在客户端目录（DNF.exe 旁边）时，登录器自动使用该客户端；设置文件 dnflogin.local.json 也写在 exe 旁边。
static class Program
{
    static readonly string[] Files = ["DnfLoginCore.dll", "DnfLoginCore.runtimeconfig.json", "DnfLoginCore.deps.json"];

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    static int Fail(string text) { MessageBoxW(IntPtr.Zero, text, "DNF100 登录器", 0x10); return 1; }

    static int Main()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            var blobs = Files.ToDictionary(f => f, f =>
            {
                using var s = asm.GetManifestResourceStream("payload/" + f) ?? throw new InvalidOperationException("缺少内嵌文件 " + f);
                using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
            });
            string hash = Convert.ToHexString(SHA256.HashData(blobs["DnfLoginCore.dll"]))[..16];
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DNF100Login", hash);
            Directory.CreateDirectory(dir);
            foreach (var (name, bytes) in blobs)
            {
                string path = Path.Combine(dir, name);
                if (!File.Exists(path) || new FileInfo(path).Length != bytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                    File.WriteAllBytes(path, bytes);
            }

            string home = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = dir };
            psi.ArgumentList.Add(Path.Combine(dir, "DnfLoginCore.dll"));
            psi.ArgumentList.Add("--login");
            psi.ArgumentList.Add(home);
            using var p = Process.Start(psi);
            return 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return Fail("找不到 dotnet。请先安装 .NET 10 Desktop Runtime：\nhttps://dotnet.microsoft.com/download/dotnet/10.0");
        }
        catch (Exception e)
        {
            return Fail("启动失败：" + e.Message);
        }
    }
}
