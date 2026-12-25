using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

#if NETFRAMEWORK
namespace System.Runtime.CompilerServices
{
    // net48 没有 C# 9 的 init 标记类型；补上后 record 才能在 Win7 的 .NET Framework 4.8 上编译。
    internal static class IsExternalInit { }
}
#endif

internal static partial class MiniLauncherHost
{
    // net48 没有 Convert.FromHexString / ToHexString / SHA256.HashData。
    // 用等价的本地实现，让同一份 MiniLauncher 能同时编译进 net10 控制台和 net48 外网登录器。
    private static byte[] FromHex(string hex)
    {
        if (hex == null) throw new ArgumentNullException(nameof(hex));
        if ((hex.Length & 1) != 0) throw new FormatException("hex length must be even");
        var bytes = new byte[hex.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = (byte)((HexNibble(hex[i * 2]) << 4) | HexNibble(hex[i * 2 + 1]));
        return bytes;
    }

    private static int HexNibble(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        if (c >= 'A' && c <= 'F') return c - 'A' + 10;
        throw new FormatException("invalid hex character: " + c);
    }

    private static string ToHex(byte[] bytes)
    {
        return ToHex(bytes, 0, bytes == null ? 0 : bytes.Length);
    }

    private static string ToHex(byte[] bytes, int offset, int count)
    {
        if (bytes == null) return "";
        var sb = new StringBuilder(count * 2);
        for (int i = 0; i < count; i++) sb.Append(bytes[offset + i].ToString("X2"));
        return sb.ToString();
    }

    private static bool BytesEqual(byte[] left, byte[] right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left == null || right == null || left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
            if (left[i] != right[i]) return false;
        return true;
    }

    private static bool SliceEquals(byte[] bytes, int offset, byte[] expected)
    {
        if (bytes == null || expected == null) return false;
        if (offset < 0 || offset + expected.Length > bytes.Length) return false;
        for (int i = 0; i < expected.Length; i++)
            if (bytes[offset + i] != expected[i]) return false;
        return true;
    }

    private static string Sha256Hex(Stream stream)
    {
        using (var sha = SHA256.Create()) return ToHex(sha.ComputeHash(stream));
    }

    private static string Sha256Hex(byte[] data)
    {
        using (var sha = SHA256.Create()) return ToHex(sha.ComputeHash(data));
    }

    private static string ProcessPathCompat
    {
        get
        {
#if NETFRAMEWORK
            return Process.GetCurrentProcess().MainModule.FileName;
#else
            string? path = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(path)) return path!;
            return Process.GetCurrentProcess().MainModule?.FileName ?? "";
#endif
        }
    }
}
