using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ServerS5A3;

// Only these named profiles can select executable, configuration and protocol paths.
public sealed class ClientProfileSpec
{
    public string Id { get; }
    public string ExecutableName => IsS5A9 ? "ARAD.exe" : "DNF.exe";
    public string ProcessName => IsS5A9 ? "ARAD" : "DNF";
    public string ConfigSubdirectory => IsS5A9 ? "DNF95" : "DNF";
    public int DirectoryRowStride => IsS5A9 ? 64 : 48;
    public bool IsS5A9 => Id == "s5a9";
    private ClientProfileSpec(string id) => Id = id;
    private static readonly ClientProfileSpec S5A3 = new("s5a3"), S5A9 = new("s5a9");
    public static ClientProfileSpec Resolve(string? value) => value switch
    {
        null or "" or "s5a3" => S5A3,
        "s5a9" => S5A9,
        _ => throw new InvalidDataException("ServerProfile 必须为 s5a3 或 s5a9。")
    };

    public bool AllowsContent(string path)
    {
        var p = path.ToLowerInvariant();
        if (p == ExecutableName.ToLowerInvariant() || p is "script.pvf" or "dstr.dat") return true;
        if (p.StartsWith("imagepacks2/", StringComparison.Ordinal) && p.EndsWith(".npk", StringComparison.Ordinal)) return true;
        return OpenProfile.IsPluginPath(p);
    }

    public void VerifyIsolation(string directory)
    {
        if (!IsS5A9) return;
        var path = Path.Combine(directory, "D95Native.dll");
        if (!File.Exists(path) || new FileInfo(path).Length is < 1 or > 16 * 1024 * 1024 || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("缺少有效的 D95Native.dll，请检查更新以安装 DNF95 隔离组件。");
        var bytes = File.ReadAllBytes(path);
        bool Has(string marker) => bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(marker)) >= 0 ||
            bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(marker)) >= 0;
        if (!Has(@"Low\DNF95\") || !Has("D95 isolation:"))
            throw new InvalidDataException("D95Native.dll 未包含 DNF95 隔离标记，请检查更新。");
    }
}
