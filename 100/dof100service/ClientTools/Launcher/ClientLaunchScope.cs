using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

/// <summary>按进程映像路径判断某个进程是否属于所选客户端目录，用于限定登录器只操作本客户端进程。</summary>
internal static class ClientLaunchScope
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref uint size);

    internal static string? ReadImagePath(int processId)
    {
        if (processId <= 0) return null;
        using var handle = OpenProcess(0x1000, false, processId); // QUERY_LIMITED_INFORMATION only
        if (handle.IsInvalid) return null;
        var image = new StringBuilder(32768);
        uint size = (uint)image.Capacity;
        return QueryFullProcessImageNameW(handle, 0, image, ref size) ? image.ToString() : null;
    }

    internal static bool Matches(string? image, string clientRoot)
    {
        if (string.IsNullOrWhiteSpace(image) || !Path.IsPathFullyQualified(image)) return false;
        return string.Equals(Path.GetFullPath(image), Path.GetFullPath(Path.Combine(clientRoot, "DNF.exe")), StringComparison.OrdinalIgnoreCase);
    }
}
