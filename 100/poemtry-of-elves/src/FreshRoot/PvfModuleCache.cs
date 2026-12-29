using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Npgsql;

namespace FreshRoot;

// PVF 模块缓存：把从 PVF 解析出的各模块数据序列化为 gzip JSON 存入 PostgreSQL，
// 以 PVF 指纹 + 模块 schema 版本作为缓存键。重启时指纹一致直接读库，不打开 PVF 归档。
// 指纹判定优先复用库中记录的 size/mtime，避免每次启动都读取整份 300MB 文件做 SHA256。
public static class PvfModuleCache
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS pvf_cache_meta (
            id INTEGER PRIMARY KEY CHECK (id = 1),
            pvf_path TEXT NOT NULL,
            size_bytes BIGINT NOT NULL,
            mtime_ticks BIGINT NOT NULL,
            sha256 TEXT NOT NULL,
            updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
        );
        CREATE TABLE IF NOT EXISTS pvf_module_cache (
            module TEXT NOT NULL,
            schema_version INTEGER NOT NULL,
            fingerprint TEXT NOT NULL,
            payload BYTEA NOT NULL,
            payload_sha256 TEXT NOT NULL,
            payload_bytes BIGINT NOT NULL,
            created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
            PRIMARY KEY (module, schema_version, fingerprint)
        );
        CREATE INDEX IF NOT EXISTS pvf_module_cache_latest_idx
            ON pvf_module_cache (module, schema_version, created_at DESC);
        """;

    private static readonly JsonSerializerOptions DefaultJson = new() { PropertyNameCaseInsensitive = true };
    private static readonly object InitGate = new();
    private static readonly object FingerprintGate = new();
    private static readonly ConcurrentDictionary<string, object> ModuleGates = new();
    private static readonly ConcurrentDictionary<string, object> Memory = new();
    private static AppConfig? _cfg;
    private static FileLog? _log;
    private static bool _schemaReady;
    private static bool _schemaWarned;
    private static string? _fingerprint;
    private static bool _fingerprintChecked;

    public static bool Enabled => _cfg != null;

    public static string? Fingerprint
    {
        get
        {
            EnsureFingerprint();
            return _fingerprint;
        }
    }

    public static bool DbReady => _schemaReady;

    public static void Initialize(AppConfig cfg, FileLog? log)
    {
        lock (InitGate)
        {
            _cfg = cfg;
            _log = log;
            _schemaWarned = false;
            _schemaReady = false;
        }
        EnsureSchema();
    }

    // 测试用：清空进程内状态（不清库）；用于模拟重启后命中数据库缓存。
    public static void ResetMemory()
    {
        Memory.Clear();
        ModuleGates.Clear();
        lock (FingerprintGate)
        {
            _fingerprint = null;
            _fingerprintChecked = false;
        }
    }

    // 测试用：完全复位，包括数据库配置。
    public static void Reset()
    {
        ResetMemory();
        lock (InitGate)
        {
            _cfg = null;
            _log = null;
            _schemaReady = false;
            _schemaWarned = false;
        }
    }

    public static T? LoadOrBuild<T>(string module, int schemaVersion, Func<T?> build, JsonSerializerOptions? json = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(module);
        ArgumentNullException.ThrowIfNull(build);
        // Avoid importing unrelated caches for this PVF into a snapshot-based installation.
        if (PvfResources.CareerOnly && module is not ("all-job-skills" or "talisman-box-pool" or
            "saint-talisman-box-pool" or "rune-boxes" or "emblem-catalog")) return null;
        string key = module + "#" + schemaVersion;
        if (Memory.TryGetValue(key, out object? cached)) return (T)cached;
        object gate = ModuleGates.GetOrAdd(key, _ => new object());
        lock (gate)
        {
            if (Memory.TryGetValue(key, out cached)) return (T)cached;
            Stopwatch sw = Stopwatch.StartNew();
            string? fp = Fingerprint;
            T? value = null;
            bool hit = false;
            string source = "build";
            if (fp != null)
            {
                if (TryLoadCached(module, schemaVersion, fp, json, out value))
                {
                    hit = true;
                    source = "db";
                }
            }
            else if (TryLoadLatest(module, schemaVersion, null, json, out value, out string? fallbackFp))
            {
                hit = true;
                source = "fallback-latest";
                fp = fallbackFp;
            }
            if (!hit)
            {
                bool canWrite = _cfg != null && EnsureSchema();
                if (canWrite && TryAcquireModuleLock(module, schemaVersion, out NpgsqlConnection? lockConn, out long lockKey))
                {
                    try
                    {
                        if (fp != null && TryLoadCached(module, schemaVersion, fp, json, out value))
                        {
                            hit = true;
                            source = "db-after-lock";
                        }
                        else
                        {
                            value = build();
                            if (value != null && fp != null) SaveCached(module, schemaVersion, fp, value, json, sw);
                        }
                    }
                    finally
                    {
                        ReleaseModuleLock(lockConn, lockKey);
                    }
                }
                else
                {
                    value = build();
                    if (value != null && fp != null && canWrite && _schemaReady)
                        SaveCached(module, schemaVersion, fp, value, json, sw);
                }
            }
            if (value != null)
            {
                Memory[key] = value;
                if (hit)
                {
                    _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} hit=true source={source} fingerprint={ShortFp(fp)} ms={sw.ElapsedMilliseconds}");
                }
                else
                {
                    _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} hit=false fingerprint={ShortFp(fp)} ms={sw.ElapsedMilliseconds}");
                }
            }
            return value;
        }
    }

    private static void EnsureFingerprint()
    {
        if (Volatile.Read(ref _fingerprintChecked)) return;
        lock (FingerprintGate)
        {
            if (_fingerprintChecked) return;
            try
            {
                string? path = PvfResources.SourcePath;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    _log?.Write("DIAG pvf-cache fingerprint unavailable reason=pvf-missing");
                }
                else
                {
                    FileInfo fi = new FileInfo(path);
                    long size = fi.Length;
                    long mtime = fi.LastWriteTimeUtc.Ticks;
                    string? sha = null;
                    bool fromMeta = false;
                    if (TryReadMeta(size, mtime, out string metaSha))
                    {
                        sha = metaSha;
                        fromMeta = true;
                    }
                    if (string.IsNullOrEmpty(sha))
                    {
                        sha = ComputeFileSha256(path);
                        TrySaveMeta(path, size, mtime, sha);
                    }
                    string sidecar = ComputeSidecarSha256(path);
                    _fingerprint = sidecar.Length == 0 ? sha : sha + ":aux=" + sidecar;
                    _log?.Write($"DIAG pvf-cache fingerprint sha256={sha} aux={(sidecar.Length == 0 ? "none" : sidecar)} source={(fromMeta ? "metadata" : "hash")} size={size} mtime={mtime}");
                }
            }
            catch (Exception ex)
            {
                _log?.Write($"DIAG pvf-cache fingerprint-failed reason=\"{ex.Message}\"");
            }
            finally
            {
                _fingerprintChecked = true;
            }
        }
    }

    private static string ComputeFileSha256(string path)
    {
        using FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static string ComputeSidecarSha256(string pvfPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(pvfPath));
        if (string.IsNullOrEmpty(dir)) return "";
        foreach (string name in new[] { "sk.dat", "ResourceProfile.json" })
        {
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return ComputeFileSha256(p);
        }
        return "";
    }

    private static bool TryReadMeta(long size, long mtime, out string sha)
    {
        sha = "";
        if (_cfg == null || !EnsureSchema()) return false;
        try
        {
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new NpgsqlCommand("SELECT size_bytes, mtime_ticks, sha256 FROM pvf_cache_meta WHERE id = 1", conn);
            using var r = cmd.ExecuteReader();
            if (r.Read() && r.GetInt64(0) == size && r.GetInt64(1) == mtime)
            {
                string s = r.GetString(2);
                if (!string.IsNullOrEmpty(s))
                {
                    sha = s;
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            LogDbOnce("meta-read", ex);
        }
        return false;
    }

    private static void TrySaveMeta(string path, long size, long mtime, string sha)
    {
        if (_cfg == null || !EnsureSchema()) return;
        try
        {
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new NpgsqlCommand(
                "INSERT INTO pvf_cache_meta(id, pvf_path, size_bytes, mtime_ticks, sha256, updated_at) VALUES(1, @p, @s, @m, @h, now()) " +
                "ON CONFLICT (id) DO UPDATE SET pvf_path=EXCLUDED.pvf_path, size_bytes=EXCLUDED.size_bytes, mtime_ticks=EXCLUDED.mtime_ticks, sha256=EXCLUDED.sha256, updated_at=now()", conn);
            cmd.Parameters.AddWithValue("p", path);
            cmd.Parameters.AddWithValue("s", size);
            cmd.Parameters.AddWithValue("m", mtime);
            cmd.Parameters.AddWithValue("h", sha);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            LogDbOnce("meta-write", ex);
        }
    }

    private static bool EnsureSchema()
    {
        lock (InitGate)
        {
            if (_schemaReady) return true;
            if (_cfg == null) return false;
            try
            {
                using var conn = new NpgsqlConnection(_cfg.ConnectionString);
                conn.Open();
                using var cmd = new NpgsqlCommand(SchemaSql, conn);
                cmd.ExecuteNonQuery();
                _schemaReady = true;
                return true;
            }
            catch (Exception ex)
            {
                if (!_schemaWarned)
                {
                    _schemaWarned = true;
                    _log?.Write($"DIAG pvf-cache db-unavailable reason=\"{ex.Message}\"");
                }
                return false;
            }
        }
    }

    private static bool TryLoadCached<T>(string module, int schemaVersion, string fingerprint, JsonSerializerOptions? json, out T? value)
        where T : class
    {
        value = null;
        if (_cfg == null) return false;
        try
        {
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new NpgsqlCommand(
                "SELECT payload, payload_sha256 FROM pvf_module_cache WHERE module=@m AND schema_version=@v AND fingerprint=@f", conn);
            cmd.Parameters.AddWithValue("m", module);
            cmd.Parameters.AddWithValue("v", schemaVersion);
            cmd.Parameters.AddWithValue("f", fingerprint);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return false;
            byte[] payload = (byte[])r.GetValue(0);
            string sha = r.GetString(1);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(payload)), sha, StringComparison.OrdinalIgnoreCase))
            {
                r.Close();
                _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} corrupt=hash-mismatch action=rebuild");
                DeleteCached(module, schemaVersion, fingerprint);
                return false;
            }
            try
            {
                using var ms = new MemoryStream(payload, writable: false);
                using var gz = new GZipStream(ms, CompressionMode.Decompress);
                value = JsonSerializer.Deserialize<T>(gz, json ?? DefaultJson);
            }
            catch (Exception ex)
            {
                _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} corrupt=decode-error reason=\"{ex.Message}\" action=rebuild");
                DeleteCached(module, schemaVersion, fingerprint);
                return false;
            }
            return value != null;
        }
        catch (Exception ex)
        {
            LogDbOnce("cache-load", ex);
            return false;
        }
    }

    private static bool TryLoadLatest<T>(string module, int schemaVersion, string? desired, JsonSerializerOptions? json, out T? value, out string? fingerprint)
        where T : class
    {
        value = null;
        fingerprint = null;
        if (_cfg == null || !EnsureSchema()) return false;
        try
        {
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new NpgsqlCommand(
                "SELECT fingerprint, payload, payload_sha256 FROM pvf_module_cache WHERE module=@m AND schema_version=@v ORDER BY created_at DESC LIMIT 1", conn);
            cmd.Parameters.AddWithValue("m", module);
            cmd.Parameters.AddWithValue("v", schemaVersion);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return false;
            string fp = r.GetString(0);
            byte[] payload = (byte[])r.GetValue(1);
            string sha = r.GetString(2);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(payload)), sha, StringComparison.OrdinalIgnoreCase))
            {
                _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} corrupt=hash-mismatch source=fallback-latest");
                return false;
            }
            try
            {
                using var ms = new MemoryStream(payload, writable: false);
                using var gz = new GZipStream(ms, CompressionMode.Decompress);
                value = JsonSerializer.Deserialize<T>(gz, json ?? DefaultJson);
                fingerprint = fp;
            }
            catch (Exception ex)
            {
                _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} corrupt=decode-error source=fallback-latest reason=\"{ex.Message}\"");
                value = null;
                return false;
            }
            if (value != null)
            {
                _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} hit=true source=fallback-latest fingerprint={ShortFp(fp)} reason=pvf-unavailable");
                return true;
            }
        }
        catch (Exception ex)
        {
            LogDbOnce("cache-load-latest", ex);
        }
        return false;
    }

    private static void SaveCached<T>(string module, int schemaVersion, string fingerprint, T value, JsonSerializerOptions? json, Stopwatch sw)
        where T : class
    {
        try
        {
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(value, json ?? DefaultJson);
            using var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                gz.Write(plain, 0, plain.Length);
            byte[] payload = ms.ToArray();
            string sha = Convert.ToHexString(SHA256.HashData(payload));
            using var conn = new NpgsqlConnection(_cfg!.ConnectionString);
            conn.Open();
            using (var cmd = new NpgsqlCommand(
                "INSERT INTO pvf_module_cache(module, schema_version, fingerprint, payload, payload_sha256, payload_bytes, created_at) " +
                "VALUES(@m, @v, @f, @p, @h, @b, now()) " +
                "ON CONFLICT (module, schema_version, fingerprint) DO UPDATE SET payload=EXCLUDED.payload, payload_sha256=EXCLUDED.payload_sha256, payload_bytes=EXCLUDED.payload_bytes, created_at=now()", conn))
            {
                cmd.Parameters.AddWithValue("m", module);
                cmd.Parameters.AddWithValue("v", schemaVersion);
                cmd.Parameters.AddWithValue("f", fingerprint);
                cmd.Parameters.AddWithValue("p", payload);
                cmd.Parameters.AddWithValue("h", sha);
                cmd.Parameters.AddWithValue("b", (long)payload.Length);
                cmd.ExecuteNonQuery();
            }
            // 同一模块/版本保留当前 + 上一版指纹，便于回滚；更早的清理。
            using (var cleanup = new NpgsqlCommand(
                "DELETE FROM pvf_module_cache WHERE module=@m AND schema_version=@v AND fingerprint<>@f " +
                "AND fingerprint NOT IN (SELECT fingerprint FROM pvf_module_cache WHERE module=@m AND schema_version=@v AND fingerprint<>@f ORDER BY created_at DESC LIMIT 1)", conn))
            {
                cleanup.Parameters.AddWithValue("m", module);
                cleanup.Parameters.AddWithValue("v", schemaVersion);
                cleanup.Parameters.AddWithValue("f", fingerprint);
                cleanup.ExecuteNonQuery();
            }
            // 重建成功后只保留当前 schema 版本，清理该模块历史版本缓存。
            using (var prune = new NpgsqlCommand(
                "DELETE FROM pvf_module_cache WHERE module=@m AND schema_version<>@v", conn))
            {
                prune.Parameters.AddWithValue("m", module);
                prune.Parameters.AddWithValue("v", schemaVersion);
                int pruned = prune.ExecuteNonQuery();
                if (pruned > 0)
                    _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} pruned-old-schema={pruned}");
            }
            _log?.Write($"DIAG pvf-cache module={module} schema={schemaVersion} saved plain={plain.Length} gzip={payload.Length} fingerprint={ShortFp(fingerprint)} ms={sw.ElapsedMilliseconds}");
        }
        catch (Exception ex)
        {
            LogDbOnce("cache-save", ex);
        }
    }

    private static void DeleteCached(string module, int schemaVersion, string fingerprint)
    {
        if (_cfg == null) return;
        try
        {
            using var conn = new NpgsqlConnection(_cfg.ConnectionString);
            conn.Open();
            using var cmd = new NpgsqlCommand("DELETE FROM pvf_module_cache WHERE module=@m AND schema_version=@v AND fingerprint=@f", conn);
            cmd.Parameters.AddWithValue("m", module);
            cmd.Parameters.AddWithValue("v", schemaVersion);
            cmd.Parameters.AddWithValue("f", fingerprint);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            LogDbOnce("cache-delete", ex);
        }
    }

    private static bool TryAcquireModuleLock(string module, int schemaVersion, out NpgsqlConnection? conn, out long key)
    {
        conn = null;
        key = LockKey(module, schemaVersion);
        try
        {
            var c = new NpgsqlConnection(_cfg!.ConnectionString);
            c.Open();
            using var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@k)", c);
            cmd.Parameters.AddWithValue("k", key);
            cmd.ExecuteNonQuery();
            conn = c;
            return true;
        }
        catch (Exception ex)
        {
            conn?.Dispose();
            conn = null;
            LogDbOnce("module-lock", ex);
            return false;
        }
    }

    private static void ReleaseModuleLock(NpgsqlConnection? conn, long key)
    {
        if (conn == null) return;
        try
        {
            using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@k)", conn);
            cmd.Parameters.AddWithValue("k", key);
            cmd.ExecuteNonQuery();
        }
        catch
        {
        }
        finally
        {
            conn.Dispose();
        }
    }

    private static long LockKey(string module, int schemaVersion)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offset;
        foreach (byte b in Encoding.UTF8.GetBytes("pvf:" + module + "@" + schemaVersion))
        {
            hash ^= b;
            hash *= prime;
        }
        return unchecked((long)hash);
    }

    private static string ShortFp(string? fp)
    {
        if (string.IsNullOrEmpty(fp)) return "none";
        int idx = fp.IndexOf(':');
        string head = idx > 0 ? fp.Substring(0, idx) : fp;
        return head.Length > 16 ? head.Substring(0, 16) : head;
    }

    private static void LogDbOnce(string stage, Exception ex)
    {
        if (_schemaWarned) return;
        _schemaWarned = true;
        _log?.Write($"DIAG pvf-cache db-error stage={stage} reason=\"{ex.Message}\"");
    }
}
