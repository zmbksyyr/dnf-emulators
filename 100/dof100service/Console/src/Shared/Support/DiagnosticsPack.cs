using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Dnf100;

/// <summary>
/// 诊断包：把「用户遇到问题时要提供的信息」一次性打成 zip，
/// 免去让用户自己找日志、报环境、截图设置页。
/// 做法参考 GeZi-downloader 的 src/GeZi.Application/Diagnostics/DiagnosticsPack.cs（AGPL-3.0）。
///
/// 明确不包含：登录密码、记住密码的 DPAPI 密文、登录票据 ticket、
/// 存档、账号库和设置文件原文。所有写进包里的文本都先过 <see cref="PackRedactor"/>（最后一道防线）：
/// 盘符路径只留文件名，IPv4 / UNC / 邮箱 / 手机号 / 疑似令牌打码。
/// </summary>
internal static class DiagnosticsPack
{
    /// <summary>
    /// 生成诊断包，返回实际写出的 zip 路径。
    /// </summary>
    /// <param name="outZipPath">目标 zip 路径（目录不存在会自动创建）。</param>
    /// <param name="runtimeLog">运行日志文本（登录器的完整会话日志，含只有诊断包才有的 [诊断] 行）。</param>
    /// <param name="extraInfo">额外的键值信息（设置摘要、运行状态等）。</param>
    /// <param name="extraFiles">附加的文本条目（例如 minilauncher.log 的尾部、dnflogin-error.log 的尾部）。</param>
    /// <param name="literalSecrets">已知的敏感原文（密码、密文、票据），写包前先从所有文本里抹掉。</param>
    public static string Create(string outZipPath, string? appName, string? appVersion,
        string? runtimeLog = null,
        IEnumerable<KeyValuePair<string, string>>? extraInfo = null,
        IEnumerable<KeyValuePair<string, string>>? extraFiles = null,
        IEnumerable<string>? literalSecrets = null)
    {
        if (string.IsNullOrWhiteSpace(outZipPath))
            throw new ArgumentException("诊断包输出路径为空。", nameof(outZipPath));
        appName ??= "";
        appVersion ??= "";
        string safeName = appName;
        string safeVersion = appVersion;

        string full = Path.GetFullPath(outZipPath);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var infoList = new List<KeyValuePair<string, string>>();
        if (extraInfo != null) infoList.AddRange(extraInfo);
        var fileList = new List<KeyValuePair<string, string>>();
        if (extraFiles != null) fileList.AddRange(extraFiles);
        var secrets = new List<string>();
        if (literalSecrets != null)
            foreach (string s in literalSecrets)
                if (!string.IsNullOrEmpty(s) && !secrets.Contains(s)) secrets.Add(s);
        secrets.Sort((a, b) => b.Length.CompareTo(a.Length));

        // 先写临时文件再改名：中断也不会留下一个「看起来正常但打不开」的 zip。
        string tmp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var entries = new List<KeyValuePair<string, string>>
                {
                    new("info.txt", BuildInfo(safeName, safeVersion, infoList)),
                    new("runtime.log", string.IsNullOrEmpty(runtimeLog) ? "(无运行日志)" : runtimeLog!),
                };
                foreach (var kv in fileList) entries.Add(new KeyValuePair<string, string>(kv.Key, kv.Value ?? ""));
                entries.Add(new KeyValuePair<string, string>("summary.txt",
                    BuildSummary(safeName, safeVersion, infoList, entries)));

                var manifest = new StringBuilder();
                manifest.Append("{\"app\":\"").Append(JsonEscape(safeName)).Append("\",");
                manifest.Append("\"version\":\"").Append(JsonEscape(safeVersion)).Append("\",");
                manifest.Append("\"createdUtc\":\"").Append(
                    DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("\",");
                manifest.Append("\"entries\":[");

                bool firstEntry = true;
                foreach (var kv in entries)
                {
                    string text = PackRedactor.Redact(kv.Value ?? "", secrets);
                    WriteText(zip, kv.Key, text);
                    if (!firstEntry) manifest.Append(",");
                    firstEntry = false;
                    manifest.Append("{\"name\":\"").Append(JsonEscape(kv.Key)).Append("\",");
                    manifest.Append("\"bytes\":").Append(Encoding.UTF8.GetByteCount(text)).Append(",");
                    manifest.Append("\"sha256\":\"").Append(Sha256Hex(text)).Append("\"}");
                }
                manifest.Append("]}");

                WriteText(zip, "manifest.json", manifest.ToString());
                WriteText(zip, "README.txt", BuildReadme(safeName, safeVersion, fileList.Count));
            }

            if (File.Exists(full)) File.Delete(full);
            File.Move(tmp, full);
            return full;
        }
        catch
        {
            // 清理临时文件失败不能掩盖原始异常。
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    static string BuildReadme(string appName, string appVersion, int extraFileCount)
    {
        var sb = new StringBuilder();
        sb.Append(appName).Append(' ').Append(appVersion).Append(" 诊断包").Append('\n');
        sb.Append("本包包含：summary.txt（一屏摘要）、info.txt（环境与设置摘要）、runtime.log（本次运行日志，含 [诊断] 级条目）");
        if (extraFileCount > 0) sb.Append("、附加日志（只带最近若干行）");
        sb.Append("、manifest.json（每个文本条目的 SHA-256，用于校验是否被改过）。").Append('\n');
        sb.Append("本包不包含：登录密码、记住密码的 DPAPI 密文、登录票据 ticket、账号原文、存档、账号库和设置文件原文。").Append('\n');
        sb.Append("已脱敏：IPv4、盘符路径的中间目录（保留盘符和文件名）、UNC 路径、邮箱、手机号、key=value 形式的凭据、32 位及以上的十六进制令牌；账号在日志里显示为掩码。").Append('\n');
        sb.Append("诊断包含机器环境与运行状态，转发前请确认里面没有你不想公开的业务信息。").Append('\n');
        return sb.ToString();
    }

    /// <summary>一屏摘要：打开 zip 先看这一份，不用在 info.txt 里翻。</summary>
    static string BuildSummary(string appName, string appVersion,
        List<KeyValuePair<string, string>> info, List<KeyValuePair<string, string>> entries)
    {
        var sb = new StringBuilder();
        sb.Append(appName).Append(' ').Append(appVersion).Append('\n');
        sb.Append("生成: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("OS: ").Append(Environment.OSVersion).Append(" · 64 位系统 ").Append(Environment.Is64BitOperatingSystem)
          .Append(" · 核心 ").Append(Environment.ProcessorCount).Append('\n');
        sb.Append('\n').Append("--- 关键项 ---\n");
        string[] prefixes =
        {
            "登录阶段", "最后状态", "服务器", "登录服务器", "启动器退出码", "DNF 进程",
            "最近更新检查", "资源快照", "客户端目录", "附加日志",
        };
        foreach (var kv in info)
        {
            bool show = false;
            foreach (string prefix in prefixes)
                if (kv.Key.StartsWith(prefix, StringComparison.Ordinal)) { show = true; break; }
            if (show) sb.Append(kv.Key).Append(": ").Append(kv.Value ?? "").Append('\n');
        }
        sb.Append('\n').Append("--- 包内文件 ---\n");
        foreach (var kv in entries) sb.Append(kv.Key).Append('\n');
        sb.Append("summary.txt").Append('\n');
        sb.Append("manifest.json").Append('\n');
        sb.Append("README.txt").Append('\n');
        return sb.ToString();
    }

    static string Sha256Hex(string text)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
        var sb = new StringBuilder(hash.Length * 2);
        foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>最小 JSON 字符串转义（控制字符也转义，保证 manifest 永远是合法 JSON）。</summary>
    static string JsonEscape(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    static void WriteText(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var s = entry.Open();
        using var w = new StreamWriter(s, new UTF8Encoding(false));
        w.Write(content ?? "");
    }

    static string BuildInfo(string appName, string appVersion, List<KeyValuePair<string, string>> info)
    {
        var sb = new StringBuilder();
        sb.Append("应用: ").Append(appName).Append('\n');
        sb.Append("版本: ").Append(appVersion).Append('\n');
        sb.Append("生成时间: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
          .Append(" (本地) / ")
          .Append(DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
          .Append(" (UTC)\n");
        sb.Append('\n');

        sb.Append("--- 运行环境 ---\n");
        sb.Append("OS: ").Append(Environment.OSVersion).Append('\n');
        sb.Append("OS 版本: ").Append(Environment.OSVersion.Version).Append('\n');
        sb.Append("64 位系统: ").Append(Environment.Is64BitOperatingSystem).Append('\n');
        sb.Append("64 位进程: ").Append(Environment.Is64BitProcess).Append('\n');
        sb.Append("CLR: ").Append(Environment.Version).Append('\n');
        sb.Append("CPU 逻辑核心: ").Append(Environment.ProcessorCount).Append('\n');
        sb.Append("长路径(Early-longPaths): ").Append(IsLongPathEnabled() ? "已启用" : "未启用").Append('\n');
        sb.Append("系统目录: ").Append(Environment.SystemDirectory).Append('\n');

        try
        {
            using var p = Process.GetCurrentProcess();
            sb.Append("进程 PID: ").Append(p.Id).Append('\n');
            try { sb.Append("进程启动: ").Append(p.StartTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n'); } catch { }
            sb.Append("工作集: ").Append(p.WorkingSet64 / (1024 * 1024)).Append(" MB\n");
            sb.Append("私有内存: ").Append(p.PrivateMemorySize64 / (1024 * 1024)).Append(" MB\n");
            try { sb.Append("句柄数: ").Append(p.HandleCount).Append('\n'); } catch { }
            sb.Append("线程数: ").Append(p.Threads.Count).Append('\n');
        }
        catch { /* 取进程信息失败就跳过这几行，其余段落照常生成 */ }

        try { sb.Append("当前目录: ").Append(Environment.CurrentDirectory).Append('\n'); }
        catch { sb.Append("当前目录: (不可用)\n"); }

        AppendMemorySection(sb);

        sb.Append('\n').Append("--- 设置摘要（已脱敏） ---\n");
        var list = new List<KeyValuePair<string, string>>(info);
        list.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
        foreach (var kv in list) sb.Append(kv.Key).Append(": ").Append(kv.Value ?? "").Append('\n');
        return sb.ToString();
    }

    /// <summary>内存 / GC / 线程池分项：用户报「内存高 / 卡」时能直接定性。</summary>
    static void AppendMemorySection(StringBuilder sb)
    {
        sb.Append("GC 已用托管内存: ").Append(GC.GetTotalMemory(false) / (1024 * 1024)).Append(" MB\n");
        try
        {
            if (!AppDomain.MonitoringIsEnabled) AppDomain.MonitoringIsEnabled = true;
            sb.Append("累计分配: ").Append(AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize / (1024 * 1024)).Append(" MB\n");
            sb.Append("存活托管: ").Append(AppDomain.CurrentDomain.MonitoringSurvivedMemorySize / (1024 * 1024)).Append(" MB\n");
        }
        catch { /* 宿主不允许 MonitoringIsEnabled 就跳过，其余诊断项继续 */ }

        try
        {
            sb.Append("GC 回收次数: gen0=").Append(GC.CollectionCount(0))
              .Append(" gen1=").Append(GC.CollectionCount(1))
              .Append(" gen2=").Append(GC.CollectionCount(2)).Append('\n');
            sb.Append("GC 模式: ").Append(System.Runtime.GCSettings.IsServerGC ? "Server" : "Workstation").Append('\n');
        }
        catch { }

        try
        {
            ThreadPool.GetMinThreads(out int minW, out _);
            ThreadPool.GetMaxThreads(out int maxW, out _);
            ThreadPool.GetAvailableThreads(out int availW, out _);
            sb.Append("线程池: 活跃 worker≈").Append(maxW - availW).Append('/').Append(maxW)
              .Append("，最小保留 ").Append(minW).Append('\n');
        }
        catch { }
    }

    static bool IsLongPathEnabled()
    {
        try
        {
            object? v = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\FileSystem",
                "LongPathsEnabled", 0);
            return v is int i && i != 0;
        }
        catch { return false; }
    }
}

/// <summary>读日志文件的最后一段放进诊断包。文件正被写也能读。</summary>
internal static class Tail
{
    public static List<KeyValuePair<string, string>> Read(IEnumerable<string> paths, int maxBytes = 1 << 20)
    {
        var files = new List<KeyValuePair<string, string>>();
        foreach (string path in paths)
        {
            try
            {
                if (!File.Exists(path)) continue;
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                bool cut = fs.Length > maxBytes;
                if (cut) fs.Seek(-maxBytes, SeekOrigin.End);
                using var reader = new StreamReader(fs, Encoding.UTF8);
                if (cut) reader.ReadLine();
                files.Add(new(Path.GetFileName(path), (cut ? "（只带最后一段）\r\n" : "") + reader.ReadToEnd()));
            }
            catch (IOException) { }
        }
        return files;
    }
}
