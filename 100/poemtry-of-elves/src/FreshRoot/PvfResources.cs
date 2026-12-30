using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Serve100.GameWorld.NativePvf100;

namespace FreshRoot;

// 阶段 A 底座：按配置/环境变量打开客户端 Script.pvf，提供只读文本与列表查找。
// 指纹不作为启动门禁：PVF 缺失或损坏时只记录日志并保持 Available=false，旧数据仍可回退。
public static class PvfResources
{
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, string> TextCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Dictionary<uint, string>> ListCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex ListEntry = new(@"(?<id>\d+)\s+`(?<path>[^`]+)`", RegexOptions.Compiled);
    private const int MaxTextCache = 2048;
    private const int MaxListCache = 64;
    private static PvfArchive? _archive;
    private static FileLog? _log;
    private static string? _path;
    private static string? _error;
    private static int _attempted;
    private static bool _resolved;

    // Opt-in for installations that used embedded gameplay tables before adding the two careers.
    internal static bool CareerOnly { get; private set; }
    public static bool Available => !CareerOnly && CareerAvailable;
    internal static bool CareerAvailable
    {
        get { EnsureAttempted(); lock (Gate) return _archive != null || _resolved; }
    }

    public static bool ArchiveLoaded
    {
        get { lock (Gate) return _archive != null; }
    }

    private static void EnsureAttempted()
    {
        if (Volatile.Read(ref _attempted) != 0) return;
        if (Interlocked.CompareExchange(ref _attempted, 1, 0) != 0) return;
        try { Initialize(null, null, Directory.GetCurrentDirectory()); }
        catch { }
    }

    public static string? SourcePath
    {
        get { lock (Gate) return _path; }
    }

    public static string Status
    {
        get
        {
            lock (Gate)
            {
                if (_archive != null)
                    return $"path={_path} format={_archive.Format} files={_archive.FileCount} groups={_archive.GroupCount}";
                if (_resolved) return $"path={_path} state=lazy";
                return $"unavailable reason={_error ?? "not initialized"}";
            }
        }
    }

    public static string? LastError
    {
        get { lock (Gate) return _error; }
    }

    // 启动入口：优先环境变量 PVF_PATH，其次 config.pvfPath，再按部署目录探测常见位置。
    public static bool Initialize(AppConfig? cfg, FileLog? log, string? root = null)
    {
        Interlocked.Exchange(ref _attempted, 1);
        lock (Gate)
        {
            DisposeArchive();
            CareerOnly = false;
            _log = log;
            _error = null;
            _resolved = false;
            CareerOnly = cfg?.CareerPvfOnly == true;
            if (CareerOnly) log?.Write("DIAG PVF scope=career skills, runes, stones, emblems and explicit gift definitions");
            string? selected = null;
            string? env = Environment.GetEnvironmentVariable("PVF_PATH")?.Trim();
            if (!string.IsNullOrEmpty(env))
            {
                if (File.Exists(env)) selected = Path.GetFullPath(env);
                else log?.Write($"DIAG pvf-base env-path-missing path={env}");
            }
            if (selected == null && !string.IsNullOrWhiteSpace(cfg?.PvfPath))
            {
                string configured = ResolvePath(cfg.PvfPath!, root);
                if (configured != null) selected = configured;
                else log?.Write($"DIAG pvf-base config-path-missing path={cfg.PvfPath}");
            }
            if (selected == null)
            {
                foreach (string candidate in Candidates(root))
                {
                    if (File.Exists(candidate)) { selected = Path.GetFullPath(candidate); break; }
                }
            }
            if (selected == null)
            {
                _error = "Script.pvf not found (set PVF_PATH or config pvfPath)";
                log?.Write($"DIAG pvf-base unavailable reason=\"{_error}\" legacy-fallback=true");
                return false;
            }
            _path = selected;
            _resolved = true;
            long bytes = new FileInfo(selected).Length;
            log?.Write($"DIAG pvf-base configured path={selected} state=lazy bytes={bytes}");
            return true;
        }
    }

    // 测试/工具直接指定 PVF 路径。
    public static bool Load(string path, FileLog? log = null)
    {
        Interlocked.Exchange(ref _attempted, 1);
        lock (Gate)
        {
            DisposeArchive();
            CareerOnly = false;
            _log = log;
            _error = null;
            _resolved = false;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                _error = $"Script.pvf not found: {path}";
                log?.Write($"DIAG pvf-base unavailable reason=\"{_error}\"");
                return false;
            }
            _path = Path.GetFullPath(path);
            _resolved = true;
            long bytes = new FileInfo(_path).Length;
            log?.Write($"DIAG pvf-base configured path={_path} state=lazy bytes={bytes}");
            return true;
        }
    }

    // 首次需要真正读取条目时才打开归档；缓存命中路径不应触发，避免常驻大索引。
    public static bool EnsureOpen()
    {
        lock (Gate) return EnsureOpenLocked();
    }

    private static bool EnsureOpenLocked()
    {
        if (_archive != null) return true;
        if (!_resolved || string.IsNullOrEmpty(_path)) return false;
        return OpenSelectedLocked(_path, _log);
    }

    // 完成模块缓存生成后释放归档索引与分块/文本缓存；之后若再次需要读取会自动重开。
    public static void ReleaseArchive()
    {
        lock (Gate)
        {
            if (_archive == null) return;
            string? path = _path;
            DisposeArchive();
            _log?.Write($"DIAG pvf-base released path={path}");
        }
    }

    private static bool OpenSelectedLocked(string path, FileLog? log)
    {
        try
        {
            var archive = PvfArchive.Open(path);
            _archive = archive;
            _path = path;
            _resolved = true;
            TextCache.Clear();
            ListCache.Clear();
            long size = new FileInfo(path).Length;
            log?.Write($"DIAG pvf-base loaded path={path} format={archive.Format} files={archive.FileCount} groups={archive.GroupCount} bytes={size}");
            return true;
        }
        catch (Exception ex)
        {
            _archive = null;
            _path = path;
            _resolved = false;
            _error = ex.Message;
            log?.Write($"DIAG pvf-base unavailable path={path} reason=\"{ex.Message}\" legacy-fallback=true");
            return false;
        }
    }

    public static void Reset()
    {
        Interlocked.Exchange(ref _attempted, 0);
        lock (Gate)
        {
            DisposeArchive();
            CareerOnly = false;
            _path = null;
            _resolved = false;
            _error = null;
            _log = null;
        }
    }

    private static void DisposeArchive()
    {
        try { _archive?.Dispose(); } catch { }
        _archive = null;
        TextCache.Clear();
        ListCache.Clear();
    }

    private static string? ResolvePath(string configured, string? root)
    {
        string trimmed = configured.Trim();
        if (File.Exists(trimmed)) return Path.GetFullPath(trimmed);
        if (!Path.IsPathRooted(trimmed) && !string.IsNullOrWhiteSpace(root))
        {
            string joined = Path.Combine(root, trimmed);
            if (File.Exists(joined)) return Path.GetFullPath(joined);
        }
        return null;
    }

    private static IEnumerable<string> Candidates(string? root)
    {
        var bases = new List<string>();
        if (!string.IsNullOrWhiteSpace(root)) bases.Add(root!);
        bases.Add(Directory.GetCurrentDirectory());
        bases.Add(AppContext.BaseDirectory);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string b in bases)
        {
            foreach (string rel in new[] { "pvf/Script.pvf", "Script.pvf", "docker/deploy/pvf/Script.pvf", "../pvf/Script.pvf" })
            {
                string p = Path.GetFullPath(Path.Combine(b, rel));
                if (seen.Add(p)) yield return p;
            }
        }
    }

    public static bool TryRead(string relativePath, out string text)
    {
        if (CareerOnly) { text="";return false; }
        return CareerTryRead(relativePath,out text);
    }

    internal static bool CareerTryRead(string relativePath, out string text)
    {
        text = "";
        if (string.IsNullOrWhiteSpace(relativePath)) return false;
        string key = relativePath.Replace('\\', '/').TrimStart('/');
        EnsureAttempted();
        if (TextCache.TryGetValue(key, out string? cached))
        {
            text = cached;
            return true;
        }
        PvfArchive? archive;
        FileLog? log;
        lock (Gate)
        {
            if (_archive == null && !EnsureOpenLocked()) return false;
            archive = _archive;
            log = _log;
        }
        if (archive == null) return false;
        try
        {
            int idx = archive.Find(key);
            if (idx < 0) return false;
            string value = archive.ReadText(idx);
            if (TextCache.Count >= MaxTextCache) TextCache.Clear();
            TextCache[key] = value;
            text = value;
            return true;
        }
        catch (Exception ex)
        {
            lock (Gate) _error = ex.Message;
            log?.Write($"DIAG pvf-read-failed path={key} reason=\"{ex.Message}\"");
            return false;
        }
    }

    public static string? Read(string relativePath) => TryRead(relativePath, out string text) ? text : null;

    // 枚举归档中满足前缀/后缀的文件路径（供需要全量扫描 stackable 等目录的模块使用）。
    public static string[] FindPaths(string prefix, string suffix)
    {
        if (CareerOnly) { return Array.Empty<string>(); }
        return CareerFindPaths(prefix,suffix);
    }

    internal static string[] CareerFindPaths(string prefix, string suffix)
    {
        EnsureAttempted();
        lock (Gate)
        {
            if (_archive == null && !EnsureOpenLocked()) return Array.Empty<string>();
            var archive = _archive!;
            var list = new List<string>();
            for (int i = 0; i < archive.FileCount; i++)
            {
                string p = archive.GetPath(i);
                if (p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    list.Add(p.Replace('\\', '/'));
            }
            return list.ToArray();
        }
    }

    public static bool TryGetList(string listPath, out IReadOnlyDictionary<uint, string> entries)
    {
        if (CareerOnly) { entries=new Dictionary<uint,string>();return false; }
        return CareerTryGetList(listPath,out entries);
    }

    internal static bool CareerTryGetList(string listPath, out IReadOnlyDictionary<uint, string> entries)
    {
        entries = new Dictionary<uint, string>();
        if (!CareerTryRead(listPath, out string raw)) return false;
        lock (Gate)
        {
            if (ListCache.TryGetValue(listPath, out var cached))
            {
                entries = cached;
                return true;
            }
            var map = new Dictionary<uint, string>();
            foreach (Match m in ListEntry.Matches(raw))
            {
                if (!uint.TryParse(m.Groups["id"].Value, out uint id)) continue;
                string path = m.Groups["path"].Value.Replace('\\', '/');
                if (path.Length > 0) map.TryAdd(id, path);
            }
            if (ListCache.Count >= MaxListCache) ListCache.Clear();
            ListCache[listPath] = map;
            entries = map;
            return map.Count > 0;
        }
    }

    public static bool TryGetListPath(string listPath, uint id, out string path)
    {
        path = "";
        if (!TryGetList(listPath, out var entries)) return false;
        return entries.TryGetValue(id, out path!);
    }

    public static bool TryReadByListId(string listPath, uint id, out string path, out string text)
    {
        path = "";
        text = "";
        if (!TryGetListPath(listPath, id, out path)) return false;
        return TryRead(path, out text);
    }

    public static string? ReadByListId(string listPath, uint id) =>
        TryReadByListId(listPath, id, out _, out string text) ? text : null;
}
