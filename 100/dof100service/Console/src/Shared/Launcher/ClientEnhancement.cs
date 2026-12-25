using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

/// <summary>
/// 按成品服 native-notify 的做法加载 DNF100CN.ClientEnhancement.dll：
///   1. 在 0x1550B0000 安装“客户端增强单次引导桩”；
///   2. 把 DNF.exe+0x5029EE7 原来的 E8（call 0x14510ED10）改成 call 引导桩；
///   3. 引导桩在游戏线程上通过 DNF 自己的导入跳板 LoadLibraryW/GetProcAddress
///      加载 DLL 并调用 DNF100CN_InitializeEnhancement，然后尾跳回原目标。
/// 参数结构按 0x1550B0000 实测布局：
///   +0x00 uint32 abi = 1
///   +0x04 uint32 dllPathOffset = 0x818
///   +0x08 uint64 imageBase = 0x140000000
///   +0x10 uint32 flags = 0xF
///   +0x18 wchar_t shadersDir[0x200]
///   +0x418 wchar_t logPath[0x200]
///   +0x818 wchar_t dllPath[0x200]
/// 不修改磁盘上的 DLL 或客户端文件；DLL 不存在、哈希不符或调用点字节不符时只记日志并跳过。
/// 本地二改调试时设置 S9A1_CLIENT_ENHANCEMENT_ALLOW_MODIFIED=1，可跳过固定哈希校验；
/// 默认仍只接受成品原版，避免误加载被替换的 DLL。
/// </summary>
internal static partial class MiniLauncherHost
{
    private const string EnhancementDllName = "DNF100CN.ClientEnhancement.dll";
    private const string EnhancementSha256 = "484F14925504A86DB0AC1D64A9D97DB06A274DBE0FA8BB02CC1E718C3DE7686B";
    private const string EnhancementExportName = "DNF100CN_InitializeEnhancement";
    private const int EnhancementStubSize = 0x1000;
    private const int EnhancementStubAllocation = 0x2000; // 第二页放 lock cmpxchg 的一次性状态字（stub+0x1000）
    private const int EnhancementPathBytes = 0x400;
    private const long EnhancementStubAddress = 0x1550B0000L;
    private const int EnhancementCallSiteRva = 0x5029EE7;
    private static readonly byte[] EnhancementCallSiteOriginal = FromHex("E8244E0E00");
    // 0x00..0x5F 的代码与 0x1550B0000 成品服引导桩逐字节一致；0x60 起为数据区。
    private static readonly byte[] EnhancementStubCode = FromHex(
        "31C0BA01000000F00FB115F10F00007546534883EC204889CB488D0D98080000488B0541000000FF104885C074214889C1488D1540000000488B0531000000FF104885C07409488D0D53000000FFD04889D94883C4205BFF2503000000CCCCCC");

    internal static void TryLoadClientEnhancement(int pid, string clientDirectory)
    {
        try
        {
            string? dllPath = FindEnhancementDll(clientDirectory);
            if (dllPath is null)
            {
                Log("ClientEnhancement: not found; skipped (place ClientEnhancement\\" + EnhancementDllName +
                    " next to the launcher or under the client directory)");
                return;
            }
            byte[] binary = File.ReadAllBytes(dllPath);
            string hash = Sha256Hex(binary);
            bool allowModified = Environment.GetEnvironmentVariable("S9A1_CLIENT_ENHANCEMENT_ALLOW_MODIFIED") == "1";
            if (!string.Equals(hash, EnhancementSha256, StringComparison.OrdinalIgnoreCase))
            {
                if (!allowModified)
                {
                    Log($"ClientEnhancement: hash mismatch, skipped: {hash} path={dllPath}");
                    return;
                }
                Log($"ClientEnhancement: dev override, hash check skipped: {hash} path={dllPath}");
            }

            using Process game = Process.GetProcessById(pid);
            if (game.Modules.Cast<ProcessModule>().Any(m =>
                    m.ModuleName.Equals(EnhancementDllName, StringComparison.OrdinalIgnoreCase)))
            {
                Log("ClientEnhancement: already loaded in PID " + pid + "; skipped");
                return;
            }

            IntPtr handle = OpenProcess(0x1C38, false, pid);
            if (handle == IntPtr.Zero)
            {
                Log("ClientEnhancement: OpenProcess failed (Win32 " + Marshal.GetLastWin32Error() + ")");
                return;
            }
            try
            {
                long imageBase = GetMainModuleBase(handle, pid);
                if (imageBase != 0x140000000L)
                {
                    Log($"ClientEnhancement: unexpected DNF image base 0x{imageBase:X}; skipped");
                    return;
                }
                long site = imageBase + EnhancementCallSiteRva;
                byte[]? current = ReadBytes(handle, site, EnhancementCallSiteOriginal.Length);
                if (current is null || !current.SequenceEqual(EnhancementCallSiteOriginal))
                {
                    Log("ClientEnhancement: call-site bytes mismatch, skipped: " +
                        ToHex(current ?? Array.Empty<byte>()));
                    return;
                }

                byte[] stub = new byte[EnhancementStubSize];
                EnhancementStubCode.CopyTo(stub, 0);
                BitConverter.GetBytes(0x14510ED10UL).CopyTo(stub, 0x60);
                BitConverter.GetBytes(0x14717C500UL).CopyTo(stub, 0x68);
                BitConverter.GetBytes(0x14717C3F0UL).CopyTo(stub, 0x70);
                Encoding.ASCII.GetBytes(EnhancementExportName).CopyTo(stub, 0x78);
                BitConverter.GetBytes(1u).CopyTo(stub, 0xA0);
                BitConverter.GetBytes(0x818u).CopyTo(stub, 0xA4);
                BitConverter.GetBytes(0x140000000UL).CopyTo(stub, 0xA8);
                BitConverter.GetBytes(0xFu).CopyTo(stub, 0xB0);
                string shadersDir = Path.Combine(Path.GetDirectoryName(dllPath)!, "Shaders");
                string logPath = Path.Combine(Path.GetDirectoryName(_logPath) ?? AppContext.BaseDirectory, "client-enhancement.log");
                WriteWide(stub, 0xB8, shadersDir);
                WriteWide(stub, 0x4B8, logPath);
                WriteWide(stub, 0x8B8, dllPath);

                long stubAddress = VirtualAllocEx(handle, new IntPtr(EnhancementStubAddress), (UIntPtr)EnhancementStubAllocation, MemCommitReserve, PageExecuteReadWrite).ToInt64();
                if (stubAddress == 0)
                {
                    Log("ClientEnhancement: VirtualAllocEx(0x1550B0000) failed (Win32 " + Marshal.GetLastWin32Error() + ")");
                    return;
                }
                WriteRemote(handle, stubAddress, stub);
                if (!VirtualProtectEx(handle, (IntPtr)stubAddress, (UIntPtr)EnhancementStubSize, PageExecuteRead, out _) ||
                    !VirtualProtectEx(handle, (IntPtr)(stubAddress + EnhancementStubSize), (UIntPtr)EnhancementStubSize, 0x04, out _))
                {
                    Log("ClientEnhancement: VirtualProtectEx failed (Win32 " + Marshal.GetLastWin32Error() + ")");
                    return;
                }
                FlushInstructionCache(handle, (IntPtr)stubAddress, (UIntPtr)EnhancementStubAllocation);

                long relative = stubAddress - (site + 5);
                if (relative < int.MinValue || relative > int.MaxValue)
                {
                    Log("ClientEnhancement: bootstrap stub is out of rel32 range");
                    return;
                }
                byte[] patch = new byte[5];
                patch[0] = 0xE8;
                BitConverter.GetBytes((int)relative).CopyTo(patch, 1);
                WriteRemote(handle, site, patch);
                FlushInstructionCache(handle, (IntPtr)site, (UIntPtr)5);
                Log($"ClientEnhancement: bootstrap stub installed at 0x{stubAddress:X}; call site 0x{EnhancementCallSiteRva:X} patched");

                ProcessModule? module = null;
                for (int attempt = 0; attempt < 100 && module == null; attempt++)
                {
                    game.Refresh();
                    try
                    {
                        module = game.Modules.Cast<ProcessModule>().FirstOrDefault(m =>
                            m.ModuleName.Equals(EnhancementDllName, StringComparison.OrdinalIgnoreCase));
                    }
                    catch (Exception) { }
                    if (module == null) Thread.Sleep(100);
                }
                Log(module is null
                    ? "ClientEnhancement: bootstrap armed; module not loaded yet"
                    : $"ClientEnhancement: loaded module=0x{module.BaseAddress.ToInt64():X} path={dllPath}");
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        catch (Exception error)
        {
            Log("ClientEnhancement: skipped: " + error.Message);
        }
    }

    private static string? FindEnhancementDll(string clientDirectory)
    {
        string? explicitPath = Environment.GetEnvironmentVariable("S9A1_CLIENT_ENHANCEMENT");
        if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath))
            return Path.GetFullPath(explicitPath);
        var candidates = new List<string>
        {
            Path.Combine(clientDirectory, "ClientEnhancement", EnhancementDllName),
        };
        string baseDir = AppContext.BaseDirectory;
        for (int level = 0; level < 8 && !string.IsNullOrEmpty(baseDir); level++)
        {
            candidates.Add(Path.Combine(baseDir, "ClientEnhancement", EnhancementDllName));
            candidates.Add(Path.Combine(baseDir, "service100", "ClientEnhancement", EnhancementDllName));
            candidates.Add(Path.Combine(baseDir, "..", "service100", "ClientEnhancement", EnhancementDllName));
            string? parent = Path.GetDirectoryName(baseDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrEmpty(parent) || parent == baseDir) break;
            baseDir = parent;
        }
        foreach (string candidate in candidates)
        {
            string full = Path.GetFullPath(candidate);
            if (File.Exists(full)) return full;
        }
        return null;
    }

    private static void WriteWide(byte[] buffer, int offset, string value)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(value);
        if (bytes.Length + 2 > EnhancementPathBytes)
            throw new InvalidOperationException($"ClientEnhancement: path too long for slot 0x{offset:X}: {value}");
        bytes.CopyTo(buffer, offset);
        buffer[offset + bytes.Length] = 0;
        buffer[offset + bytes.Length + 1] = 0;
    }
}
