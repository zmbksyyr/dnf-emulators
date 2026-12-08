using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using GmTool.Core.Models;
using GmTool.Core.Utils;
using MySql.Data.MySqlClient;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace GmTool.Core.Services
{
    /// <summary>
    /// 数据库备份：导出/导入交给官方 mysqldump / mysql 客户端，本类只做调度、校验和安全替换。
    ///
    /// 客户端：服务器 &lt; 5.5 用 tools\mysql55（支持老式密码），其余用 tools\mysql57。
    /// 字符集：一律 --default-character-set=binary，按原始字节导出导入（DNF 库 latin1/gbk/euckr/sjis/utf8 混用）。
    ///
    /// 备份集 sql_bak/yyyy-MM-dd_HH-mm-ss/：
    ///   库名.sql.gz        表结构 + 数据（不含触发器/过程/视图）
    ///   库名.objects.sql   触发器 / 存储过程 / 函数 / 视图
    ///   库名.json          元数据：服务器版本、建库语句、每张表行数（从导出流里数出来的）
    ///
    /// 还原：导入临时库 __gmrs_库名 → 核对表和行数 → 对象在临时库试建 → 删旧库/改名搬表 → 对象在目标库重建。
    /// 替换之前任何一步失败或取消，原库都不动。
    /// </summary>
    public sealed class BackupService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;
        private readonly BackgroundJob _job = new BackgroundJob();

        private static readonly HashSet<string> SystemDbs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "information_schema", "mysql", "performance_schema", "sys"
        };

        private const string TmpPrefix = "__gmrs_";
        private const string DataExt = ".sql.gz";
        private const string ObjExt = ".objects.sql";
        private const string MetaExt = ".json";

        public BackupService(ConfigService config, DbService db)
        {
            _config = config;
            _db = db;
        }

        // ================================================================
        // 列表
        // ================================================================

        public Dictionary<string, object> ListDatabases()
        {
            _db.NeedDb();
            var list = new List<Dictionary<string, object>>();
            foreach (string db in _db.ListDatabases())
            {
                if (SystemDbs.Contains(db) || db.StartsWith(TmpPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                list.Add(new Dictionary<string, object> { { "name", db } });
            }
            return new Dictionary<string, object> { { "databases", list } };
        }

        public Dictionary<string, object> ListSets()
        {
            Directory.CreateDirectory(_config.SqlBakDir);
            var sets = new List<Dictionary<string, object>>();
            foreach (string dir in Directory.GetDirectories(_config.SqlBakDir))
            {
                string[] files = Directory.GetFiles(dir, "*" + DataExt);
                if (files.Length == 0) continue;
                long size = 0;
                foreach (string f in Directory.GetFiles(dir)) size += new FileInfo(f).Length;
                var di = new DirectoryInfo(dir);
                sets.Add(new Dictionary<string, object>
                {
                    { "name", di.Name },
                    { "path", di.FullName },
                    { "count", files.Length },
                    { "size", size },
                    { "mtime_text", di.CreationTime.ToString("yyyy-MM-dd HH:mm:ss") },
                });
            }
            sets.Sort((a, b) => string.Compare(StringHelper.AsText(b["name"]), StringHelper.AsText(a["name"]), StringComparison.Ordinal));
            return new Dictionary<string, object> { { "sets", sets } };
        }

        public Dictionary<string, object> ListFiles(string setPath)
        {
            var files = new List<Dictionary<string, object>>();
            if (!string.IsNullOrEmpty(setPath) && Directory.Exists(setPath))
            {
                EnsureUnderBackupRoot(setPath);
                foreach (string path in Directory.GetFiles(setPath, "*" + DataExt))
                {
                    var fi = new FileInfo(path);
                    string db = DbNameFromDataFile(path);
                    var meta = ReadMeta(path);
                    long size = fi.Length;
                    string obj = ObjectsFileFor(path);
                    if (File.Exists(obj)) size += new FileInfo(obj).Length;
                    files.Add(new Dictionary<string, object>
                    {
                        { "db", db },
                        { "name", fi.Name },
                        { "path", fi.FullName },
                        { "size", size },
                        { "tables", meta != null && meta["tables"] is JObject ? ((JObject)meta["tables"]).Count : 0 },
                        { "rows", meta != null ? StringHelper.AsLong(meta["total_rows"]) : 0 },
                        { "server", meta != null ? StringHelper.AsText(meta["server_version"]) : "" },
                        { "mtime_text", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") },
                    });
                }
                files.Sort((a, b) => string.Compare(StringHelper.AsText(a["db"]), StringHelper.AsText(b["db"]), StringComparison.OrdinalIgnoreCase));
            }
            return new Dictionary<string, object> { { "folder", setPath ?? "" }, { "files", files } };
        }

        private static string DbNameFromDataFile(string path)
        {
            string name = Path.GetFileName(path);
            return name.EndsWith(DataExt, StringComparison.OrdinalIgnoreCase) ? name.Substring(0, name.Length - DataExt.Length) : name;
        }

        private static string ObjectsFileFor(string dataFile)
        {
            return Path.Combine(Path.GetDirectoryName(dataFile), DbNameFromDataFile(dataFile) + ObjExt);
        }

        private static string MetaFileFor(string dataFile)
        {
            return Path.Combine(Path.GetDirectoryName(dataFile), DbNameFromDataFile(dataFile) + MetaExt);
        }

        private static JObject ReadMeta(string dataFile)
        {
            try
            {
                string p = MetaFileFor(dataFile);
                return File.Exists(p) ? JObject.Parse(File.ReadAllText(p, Encoding.UTF8)) : null;
            }
            catch { return null; }
        }

        // ================================================================
        // 任务
        // ================================================================

        public Dictionary<string, object> Status() { return _job.Snapshot(); }
        public Dictionary<string, object> Cancel() { return _job.RequestCancel(); }

        private static bool IsLogBloatTable(string dbName, string tableName)
        {
            if (string.Equals(dbName, "taiwan_cain_log", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(dbName, "taiwan_billing", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(tableName, "log_point_history", StringComparison.OrdinalIgnoreCase)) return true;
            if (tableName.StartsWith("auction_history", StringComparison.OrdinalIgnoreCase)) return true;
            if (tableName.StartsWith("member_punish_info_history", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(tableName, "log_num_occupations", StringComparison.OrdinalIgnoreCase)) return true;   // 每分钟在线统计，taiwan_cain 里最大的表
            return false;
        }

        // ================================================================
        // 备份
        // ================================================================

        public Dictionary<string, object> StartBackup(IEnumerable<string> dbNames, bool skipLogTables)
        {
            _db.NeedDb();
            _job.EnsureIdle("备份/还原正在进行，请等待完成或先取消");
            var targets = CleanList(dbNames);
            if (targets.Count == 0) throw new ArgumentException("请选择要备份的数据库");

            var client = MysqlClient.For(this, _db);   // 先探测版本、确认客户端存在，出错直接抛给界面

            Directory.CreateDirectory(_config.SqlBakDir);
            string folderName = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string outDir = Path.Combine(_config.SqlBakDir, folderName);
            Directory.CreateDirectory(outDir);

            _job.Reset("backup", "db", targets.Count, "准备备份…");

            var master = new Thread((ThreadStart)delegate
            {
                object lk = new object();
                int done = 0, failed = 0;
                long totalRows = 0;
                var errors = new List<string>();
                var queue = new Queue<string>(targets);
                var workers = new List<Thread>();

                for (int i = 0; i < Math.Min(3, targets.Count); i++)
                {
                    var w = new Thread((ThreadStart)delegate
                    {
                        while (true)
                        {
                            if (_job.IsCancelled) return;
                            string db;
                            lock (lk)
                            {
                                if (queue.Count == 0) return;
                                db = queue.Dequeue();
                            }
                            lock (lk) _job.Update(true, "backup", string.Format("备份 {0}（已完成 {1}/{2}）", db, done, targets.Count), done, targets.Count);
                            try
                            {
                                long rows = BackupOne(client, db, outDir, skipLogTables);
                                Interlocked.Add(ref totalRows, rows);
                            }
                            catch (OperationCanceledException)
                            {
                                DeleteDbFiles(Path.Combine(outDir, db + DataExt));
                                return;
                            }
                            catch (Exception ex)
                            {
                                DeleteDbFiles(Path.Combine(outDir, db + DataExt));
                                Interlocked.Increment(ref failed);
                                lock (lk) errors.Add(db + "：" + ex.Message);
                                LogService.Append(string.Format("备份 {0} 失败: {1}", db, ex.Message), "error", "backup");
                            }
                            lock (lk)
                            {
                                done++;
                                _job.Update(true, "backup", string.Format("已完成 {0}/{1}", done, targets.Count), done, targets.Count);
                            }
                        }
                    }) { IsBackground = true, Name = "backup-worker" };
                    w.Start();
                    workers.Add(w);
                }
                foreach (var w in workers) w.Join();

                if (Directory.GetFiles(outDir, "*" + DataExt).Length == 0)
                {
                    try { Directory.Delete(outDir, true); } catch { }
                }

                if (_job.IsCancelled)
                {
                    _job.Update(false, "cancelled", "备份已取消", done, targets.Count, "cancelled");
                    return;
                }
                int ok = targets.Count - failed;
                string msg = failed == 0
                    ? string.Format("备份完成：{0} 个库，{1} 行", ok, totalRows)
                    : string.Format("备份结束：成功 {0}，失败 {1}\n{2}", ok, failed, string.Join("\n", errors.ToArray()));
                LogService.Append(msg, failed > 0 ? "warn" : "info", "backup");
                _job.Update(state: failed > 0 && ok == 0 ? "error" : "done", phase: "done",
                    current: targets.Count, total: targets.Count, message: msg,
                    error: failed > 0 ? msg : null, failed: failed);
            }) { IsBackground = true, Name = "backup-master" };
            master.Start();
            return _job.Snapshot();
        }

        private long BackupOne(MysqlClient client, string db, string outDir, bool skipLogTables)
        {
            string dataFile = Path.Combine(outDir, db + DataExt);
            string objFile = Path.Combine(outDir, db + ObjExt);
            string metaFile = Path.Combine(outDir, db + MetaExt);

            List<string> tables, views;
            string createDb;
            using (var conn = client.OpenAdmin(null))
            {
                tables = QueryList(conn, "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db AND TABLE_TYPE='BASE TABLE'", db);
                views = QueryList(conn, "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db AND TABLE_TYPE='VIEW'", db);
                createDb = QueryCell(conn, "SHOW CREATE DATABASE `" + db + "`", 1);
            }

            var skipped = new List<string>();
            if (skipLogTables)
                foreach (string t in tables) if (IsLogBloatTable(db, t)) skipped.Add(t);

            var counter = new DumpCounter();
            Func<bool> cancelled = () => _job.IsCancelled;

            // 1) 表结构 + 数据
            using (var fs = new FileStream(dataFile + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            using (var gz = new GZipStream(fs, CompressionMode.Compress))
            {
                var args = new List<string>(client.DumpBaseArgs());
                args.Add("--single-transaction");
                args.Add("--hex-blob");
                args.Add("--skip-triggers");
                foreach (string v in views) args.Add("--ignore-table=" + db + "." + v);
                foreach (string t in skipped) args.Add("--ignore-table=" + db + "." + t);
                args.Add(db);
                client.Dump(args, gz, counter, cancelled);

                if (skipped.Count > 0)
                {
                    // 跳过的日志表只留表结构
                    var a2 = new List<string>(client.DumpBaseArgs());
                    a2.Add("--no-data");
                    a2.Add("--skip-triggers");
                    a2.Add(db);
                    a2.AddRange(skipped);
                    client.Dump(a2, gz, counter, cancelled);
                }
            }

            foreach (string t in tables)
                if (!counter.Tables.ContainsKey(t)) throw new InvalidDataException("导出里缺少表 " + t);

            // 2) 触发器 / 过程 / 函数 / 视图
            using (var fs = new FileStream(objFile + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var a = new List<string>(client.DumpBaseArgs());
                a.AddRange(new[] { "--no-data", "--no-create-info", "--skip-opt", "--routines", "--triggers", db });
                client.Dump(a, fs, null, cancelled);
                if (views.Count > 0)
                {
                    var av = new List<string>(client.DumpBaseArgs());
                    av.AddRange(new[] { "--no-data", "--skip-triggers", "--skip-opt", db });
                    av.AddRange(views);
                    client.Dump(av, fs, null, cancelled);
                }
            }

            long total = 0;
            var tableRows = new JObject();
            foreach (var kv in counter.Tables)
            {
                tableRows[kv.Key] = kv.Value;
                total += kv.Value;
            }
            var meta = new JObject
            {
                { "database", db },
                { "created_at", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") },
                { "server_version", client.ServerVersion },
                { "client", client.Name },
                { "create_db_sql", createDb ?? "" },
                { "skipped_tables", new JArray(skipped.ToArray()) },
                { "views", new JArray(views.ToArray()) },
                { "tables", tableRows },
                { "total_rows", total },
            };

            ReplaceFile(dataFile + ".tmp", dataFile);
            ReplaceFile(objFile + ".tmp", objFile);
            File.WriteAllText(metaFile, meta.ToString(Formatting.Indented), new UTF8Encoding(false));

            // 回读校验：GZip 完整、结尾标记、行数一致
            var check = InspectData(dataFile);
            if (!check.Complete) throw new InvalidDataException("回读校验失败：" + check.Problem);
            if (check.Rows != total) throw new InvalidDataException(string.Format("回读行数不一致（导出 {0}，回读 {1}）", total, check.Rows));
            return total;
        }

        // ================================================================
        // 还原
        // ================================================================

        public Dictionary<string, object> StartRestore(JArray items)
        {
            _db.NeedDb();
            _job.EnsureIdle("备份/还原正在进行，请等待完成或先取消");

            var jobs = new List<KeyValuePair<string, string>>();
            if (items != null)
            {
                foreach (JToken tok in items)
                {
                    string p = tok is JObject ? StringHelper.AsText(tok["path"]) : tok.ToString();
                    string db = tok is JObject ? StringHelper.AsText(tok["db"]) : "";
                    if (string.IsNullOrEmpty(p)) continue;
                    if (!File.Exists(p)) throw new FileNotFoundException("备份文件不存在: " + p);
                    EnsureUnderBackupRoot(p);
                    if (string.IsNullOrEmpty(db)) db = DbNameFromDataFile(p);
                    jobs.Add(new KeyValuePair<string, string>(p, db));
                }
            }
            if (jobs.Count == 0) throw new ArgumentException("请先勾选要还原的备份");

            var client = MysqlClient.For(this, _db);
            _job.Reset("restore", "db", jobs.Count, "准备还原…");

            var t = new Thread((ThreadStart)delegate
            {
                int done = 0, failed = 0;
                var errors = new List<string>();
                for (int i = 0; i < jobs.Count; i++)
                {
                    if (_job.IsCancelled) break;
                    int idx = i;
                    string path = jobs[i].Key, db = jobs[i].Value;
                    try
                    {
                        RestoreOne(client, path, db, stage =>
                            _job.Update(true, "restore", string.Format("还原 {0} · {1}（库 {2}/{3}）", db, stage, idx + 1, jobs.Count), idx, jobs.Count));
                        done++;
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        errors.Add(db + "：" + ex.Message);
                        LogService.Append(string.Format("还原 {0} 失败: {1}", db, ex.Message), "error", "backup");
                    }
                }

                if (_job.IsCancelled)
                {
                    _job.Update(false, "cancelled", string.Format("还原已取消（完成 {0} 个，其余库未改动）", done), done, jobs.Count, "cancelled");
                    return;
                }
                string msg = failed == 0
                    ? string.Format("还原完成：{0} 个库", done)
                    : string.Format("还原结束：成功 {0}，失败 {1}\n{2}", done, failed, string.Join("\n", errors.ToArray()));
                LogService.Append(msg, failed > 0 ? "warn" : "info", "backup");
                _job.Update(state: failed > 0 && done == 0 ? "error" : "done", phase: "done",
                    current: jobs.Count, total: jobs.Count, message: msg, error: failed > 0 ? msg : null, failed: failed);
            }) { IsBackground = true, Name = "backup-restore" };
            t.Start();
            return _job.Snapshot();
        }

        private void RestoreOne(MysqlClient client, string dataFile, string target, Action<string> stage)
        {
            if (target.StartsWith(TmpPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("不能还原到临时库");
            Func<bool> cancelled = () => _job.IsCancelled;

            var meta = ReadMeta(dataFile);
            if (meta == null || !(meta["tables"] is JObject)) throw new InvalidDataException("缺少元数据文件 " + Path.GetFileName(MetaFileFor(dataFile)));
            var expected = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in (JObject)meta["tables"]) expected[p.Key] = StringHelper.AsLong(p.Value);

            string charset = "DEFAULT CHARACTER SET latin1";
            var m = Regex.Match(StringHelper.AsText(meta["create_db_sql"]), @"(DEFAULT CHARACTER SET\s+\w+(?:\s+COLLATE\s+\w+)?)", RegexOptions.IgnoreCase);
            if (m.Success) charset = m.Groups[1].Value;

            string tmp = TmpPrefix + target;
            if (tmp.Length > 64) tmp = tmp.Substring(0, 64);
            string objFile = ObjectsFileFor(dataFile);

            using (var conn = client.OpenAdmin(null))
            {
                try
                {
                    // 1) 导入临时库
                    stage("导入临时库");
                    Exec(conn, "DROP DATABASE IF EXISTS `" + tmp + "`");
                    Exec(conn, "CREATE DATABASE `" + tmp + "` " + charset);
                    using (var fs = File.OpenRead(dataFile))
                    using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                        client.Import(tmp, gz, null, cancelled);

                    // 2) 核对表和行数
                    stage("核对行数");
                    var bad = new List<string>();
                    var actualTables = new HashSet<string>(
                        QueryList(conn, "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db AND TABLE_TYPE='BASE TABLE'", tmp),
                        StringComparer.OrdinalIgnoreCase);
                    foreach (var kv in expected)
                    {
                        if (cancelled()) throw new OperationCanceledException();
                        if (!actualTables.Contains(kv.Key)) { bad.Add(kv.Key + "（缺表）"); continue; }
                        long got = Convert.ToInt64(QueryCell(conn, "SELECT COUNT(*) FROM `" + tmp + "`.`" + kv.Key + "`", 0));
                        if (got != kv.Value) bad.Add(string.Format("{0}（应 {1}，实 {2}）", kv.Key, kv.Value, got));
                    }
                    if (bad.Count > 0) throw new InvalidDataException("行数核对不通过，原库未改动：" + string.Join("、", bad.ToArray()));

                    // 3) 对象先在临时库试建，版本不兼容在这里就暴露
                    bool hasObjects = File.Exists(objFile) && new FileInfo(objFile).Length > 0;
                    if (hasObjects)
                    {
                        stage("校验触发器/过程");
                        using (var fs = File.OpenRead(objFile))
                            client.Import(tmp, fs, FixObjectSql, cancelled);
                        foreach (string trg in QueryList(conn, "SELECT TRIGGER_NAME FROM information_schema.TRIGGERS WHERE TRIGGER_SCHEMA=@db", tmp))
                            Exec(conn, "DROP TRIGGER `" + tmp + "`.`" + trg + "`");   // 带触发器的表不能跨库改名
                        foreach (string v in QueryList(conn, "SELECT TABLE_NAME FROM information_schema.TABLES WHERE TABLE_SCHEMA=@db AND TABLE_TYPE='VIEW'", tmp))
                            Exec(conn, "DROP VIEW `" + tmp + "`.`" + v + "`");
                    }
                    if (cancelled()) throw new OperationCanceledException();

                    // 4) 替换（从这里起不再响应取消）
                    stage("替换");
                    Exec(conn, "DROP DATABASE IF EXISTS `" + target + "`");
                    Exec(conn, "CREATE DATABASE `" + target + "` " + charset);
                    foreach (string tbl in actualTables)
                    {
                        try { Exec(conn, string.Format("RENAME TABLE `{0}`.`{2}` TO `{1}`.`{2}`", tmp, target, tbl)); }
                        catch
                        {
                            Exec(conn, string.Format("CREATE TABLE `{1}`.`{2}` LIKE `{0}`.`{2}`", tmp, target, tbl));
                            Exec(conn, string.Format("INSERT INTO `{1}`.`{2}` SELECT * FROM `{0}`.`{2}`", tmp, target, tbl));
                        }
                    }

                    // 5) 目标库重建对象
                    if (hasObjects)
                    {
                        stage("重建触发器/过程");
                        using (var fs = File.OpenRead(objFile))
                            client.Import(target, fs, FixObjectSql, () => false);
                    }
                }
                finally
                {
                    try { Exec(conn, "DROP DATABASE IF EXISTS `" + tmp + "`"); } catch { }
                }
            }
        }

        /// <summary>跨版本/跨服务器兼容：去掉 DEFINER（目标库可能没有该用户）和 8.0 已删除的 NO_AUTO_CREATE_USER。</summary>
        private static string FixObjectSql(string line)
        {
            line = Regex.Replace(line, @"DEFINER\s*=\s*(`[^`]*`|'[^']*'|[^\s@*]+)@(`[^`]*`|'[^']*'|[^\s*]+)\s*", "");
            if (line.IndexOf("NO_AUTO_CREATE_USER", StringComparison.Ordinal) >= 0)
            {
                line = line.Replace(",NO_AUTO_CREATE_USER", "").Replace("NO_AUTO_CREATE_USER,", "").Replace("NO_AUTO_CREATE_USER", "");
            }
            return line;
        }

        // ================================================================
        // 校验 / 删除
        // ================================================================

        public Dictionary<string, object> Verify(string dataFile)
        {
            var r = InspectData(dataFile);
            var meta = ReadMeta(dataFile);
            bool metaOk = meta != null && StringHelper.AsLong(meta["total_rows"]) == r.Rows;
            bool ok = r.Complete && metaOk;
            return new Dictionary<string, object>
            {
                { "ok", ok },
                { "tables", r.Tables },
                { "rows", r.Rows },
                { "message", !r.Complete ? r.Problem : (meta == null ? "缺少元数据文件" : (metaOk ? "" : "行数与元数据不符")) },
            };
        }

        public sealed class DataCheck
        {
            public bool Complete;
            public int Tables;
            public long Rows;
            public string Problem = "";
        }

        /// <summary>完整解压一遍并数行：每段 mysqldump 都要以 "-- Dump completed" 结束。</summary>
        public static DataCheck InspectData(string dataFile)
        {
            var r = new DataCheck();
            if (!File.Exists(dataFile)) { r.Problem = "文件不存在"; return r; }
            var counter = new DumpCounter();
            try
            {
                using (var fs = File.OpenRead(dataFile))
                using (var gz = new GZipStream(fs, CompressionMode.Decompress))
                {
                    var buf = new byte[1 << 16];
                    int n;
                    while ((n = gz.Read(buf, 0, buf.Length)) > 0) counter.Feed(buf, n);
                }
            }
            catch (Exception ex)
            {
                r.Problem = "文件损坏：" + ex.Message;
                return r;
            }
            r.Tables = counter.Tables.Count;
            foreach (var v in counter.Tables.Values) r.Rows += v;
            if (!counter.EndsCompleted) { r.Problem = "缺少结尾标记，备份没写完"; return r; }
            r.Complete = true;
            return r;
        }

        public Dictionary<string, object> DeleteFiles(IEnumerable<string> paths)
        {
            int n = 0;
            if (paths != null)
            {
                foreach (string p in paths)
                {
                    if (string.IsNullOrEmpty(p) || !File.Exists(p)) continue;
                    EnsureUnderBackupRoot(p);
                    DeleteDbFiles(p);
                    n++;
                }
            }
            return new Dictionary<string, object> { { "ok", true }, { "count", n } };
        }

        public Dictionary<string, object> DeleteSet(string setPath)
        {
            if (string.IsNullOrEmpty(setPath) || !Directory.Exists(setPath)) return new Dictionary<string, object> { { "ok", true } };
            EnsureUnderBackupRoot(setPath);
            string full = Path.GetFullPath(setPath).TrimEnd('\\', '/');
            if (string.Equals(full, Path.GetFullPath(_config.SqlBakDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("不能删除备份根目录");
            Directory.Delete(full, true);
            return new Dictionary<string, object> { { "ok", true } };
        }

        private static void DeleteDbFiles(string dataFile)
        {
            foreach (string f in new[] { dataFile, dataFile + ".tmp", ObjectsFileFor(dataFile), ObjectsFileFor(dataFile) + ".tmp", MetaFileFor(dataFile) })
            {
                try { if (File.Exists(f)) File.Delete(f); } catch { }
            }
        }

        private void EnsureUnderBackupRoot(string path)
        {
            string full = Path.GetFullPath(path) + Path.DirectorySeparatorChar;
            string root = Path.GetFullPath(_config.SqlBakDir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("只能操作备份目录内的文件");
        }

        // ================================================================
        // 小工具
        // ================================================================

        private static List<string> CleanList(IEnumerable<string> src)
        {
            var list = new List<string>();
            if (src != null)
                foreach (string s in src)
                    if (!StringHelper.IsNullOrWhiteSpace(s) && !list.Contains(s.Trim())) list.Add(s.Trim());
            return list;
        }

        private static void ReplaceFile(string tmp, string dst)
        {
            if (File.Exists(dst)) File.Delete(dst);
            File.Move(tmp, dst);
        }

        private static void Exec(MySqlConnection conn, string sql)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandTimeout = 0;
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        private static List<string> QueryList(MySqlConnection conn, string sql, string db)
        {
            var list = new List<string>();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.Parameters.AddWithValue("@db", db);
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) list.Add(Convert.ToString(r.GetValue(0)));
            }
            return list;
        }

        private static string QueryCell(MySqlConnection conn, string sql, int col)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandTimeout = 0;
                cmd.CommandText = sql;
                using (var r = cmd.ExecuteReader())
                {
                    if (!r.Read() || r.FieldCount <= col || r.IsDBNull(col)) return "";
                    object v = r.GetValue(col);
                    return v is byte[] ? Encoding.UTF8.GetString((byte[])v) : Convert.ToString(v);
                }
            }
        }

        // ================================================================
        // mysqldump 输出计数：CREATE TABLE 记表，INSERT ... VALUES 数元组，末行看是否 Dump completed
        // ================================================================

        public sealed class DumpCounter
        {
            public readonly Dictionary<string, long> Tables = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            public bool EndsCompleted { get; private set; }

            private static readonly byte[] InsertPrefix = Encoding.ASCII.GetBytes("INSERT INTO `");
            private static readonly byte[] CreatePrefix = Encoding.ASCII.GetBytes("CREATE TABLE `");
            private static readonly byte[] DonePrefix = Encoding.ASCII.GetBytes("-- Dump completed");
            private static readonly byte[] ValuesMark = Encoding.ASCII.GetBytes("` VALUES ");
            private static readonly byte[] CreateMark = Encoding.ASCII.GetBytes("` (");

            private readonly List<byte> _line = new List<byte>(256);
            private int _mode;          // 0 读行首  1 数元组  2 跳到行尾
            private string _table;
            private int _depth;
            private bool _quote, _escape;

            public void Feed(byte[] buf, int count)
            {
                for (int i = 0; i < count; i++)
                {
                    byte b = buf[i];
                    if (_mode == 1)
                    {
                        if (_quote)
                        {
                            if (_escape) _escape = false;
                            else if (b == (byte)'\\') _escape = true;
                            else if (b == (byte)'\'') _quote = false;
                            continue;
                        }
                        if (b == (byte)'\'') _quote = true;
                        else if (b == (byte)'(')
                        {
                            if (_depth == 0) Tables[_table] = Tables.ContainsKey(_table) ? Tables[_table] + 1 : 1;
                            _depth++;
                        }
                        else if (b == (byte)')') _depth--;
                        else if (b == (byte)'\n') ResetLine();
                        continue;
                    }
                    if (b == (byte)'\n')
                    {
                        if (_mode == 0) EndPrefixLine();
                        ResetLine();
                        continue;
                    }
                    if (_mode == 2) continue;

                    _line.Add(b);
                    if (StartsWith(_line, InsertPrefix) && EndsWith(_line, ValuesMark))
                    {
                        _table = Name(InsertPrefix.Length, ValuesMark.Length);
                        if (!Tables.ContainsKey(_table)) Tables[_table] = 0;
                        _mode = 1;
                        _depth = 0;
                        _quote = _escape = false;
                        EndsCompleted = false;
                    }
                    else if (StartsWith(_line, CreatePrefix) && EndsWith(_line, CreateMark))
                    {
                        string t = Name(CreatePrefix.Length, CreateMark.Length);
                        if (!Tables.ContainsKey(t)) Tables[t] = 0;
                        _mode = 2;
                        EndsCompleted = false;
                    }
                    else if (_line.Count >= 512 || !CouldMatch())
                    {
                        EndPrefixLine();
                        _mode = 2;
                    }
                }
            }

            private void EndPrefixLine()
            {
                if (_line.Count == 0) return;
                EndsCompleted = StartsWith(_line, DonePrefix);
            }

            private void ResetLine()
            {
                _line.Clear();
                _mode = 0;
            }

            private bool CouldMatch()
            {
                return PrefixCompatible(InsertPrefix) || PrefixCompatible(CreatePrefix) || PrefixCompatible(DonePrefix);
            }

            private bool PrefixCompatible(byte[] p)
            {
                int n = Math.Min(p.Length, _line.Count);
                for (int i = 0; i < n; i++) if (_line[i] != p[i]) return false;
                return _line.Count <= p.Length || p != DonePrefix;
            }

            private string Name(int start, int tail)
            {
                var bytes = _line.GetRange(start, _line.Count - start - tail).ToArray();
                return Encoding.UTF8.GetString(bytes).Replace("``", "`");
            }

            private static bool StartsWith(List<byte> l, byte[] p)
            {
                if (l.Count < p.Length) return false;
                for (int i = 0; i < p.Length; i++) if (l[i] != p[i]) return false;
                return true;
            }

            private static bool EndsWith(List<byte> l, byte[] p)
            {
                if (l.Count < p.Length) return false;
                int o = l.Count - p.Length;
                for (int i = 0; i < p.Length; i++) if (l[o + i] != p[i]) return false;
                return true;
            }
        }

        // ================================================================
        // 官方客户端调用
        // ================================================================

        private sealed class MysqlClient
        {
            public string Name;
            public string ServerVersion;
            private string _dir;
            private bool _old;          // 5.5 客户端
            private int _major, _minor;
            private DbService _db;

            public static MysqlClient For(BackupService owner, DbService db)
            {
                var c = new MysqlClient { _db = db };
                using (var conn = c.OpenAdmin(null))
                    c.ServerVersion = QueryCell(conn, "SELECT VERSION()", 0);
                var m = Regex.Match(c.ServerVersion ?? "", @"^(\d+)\.(\d+)");
                c._major = m.Success ? int.Parse(m.Groups[1].Value) : 5;
                c._minor = m.Success ? int.Parse(m.Groups[2].Value) : 6;
                c._old = c._major < 5 || (c._major == 5 && c._minor < 5);
                c.Name = c._old ? "mysql55" : "mysql57";
                c._dir = FindToolDir(owner._config, c.Name);
                if (c._dir == null) throw new FileNotFoundException("找不到 tools\\" + c.Name + "\\mysqldump.exe");
                return c;
            }

            private static string FindToolDir(ConfigService config, string name)
            {
                var roots = new List<string> { config.BaseRoot, AppDomain.CurrentDomain.BaseDirectory };
                foreach (string r in roots)
                {
                    if (string.IsNullOrEmpty(r)) continue;
                    foreach (string sub in new[] { Path.Combine("tools", name), Path.Combine("vendor", name) })
                    {
                        string d = Path.Combine(r, sub);
                        if (File.Exists(Path.Combine(d, "mysqldump.exe")) && File.Exists(Path.Combine(d, "mysql.exe"))) return d;
                    }
                }
                return null;
            }

            public MySqlConnection OpenAdmin(string database)
            {
                _db.NeedDb();
                var sb = new MySqlConnectionStringBuilder
                {
                    Server = _db.Host,
                    Port = (uint)_db.Port,
                    UserID = _db.User,
                    Password = _db.Password,
                    CharacterSet = "utf8",
                    ConnectionTimeout = 20,
                    DefaultCommandTimeout = 0,
                    Pooling = false,
                    AllowUserVariables = true,
                    SslMode = MySqlSslMode.None,
                };
                if (!string.IsNullOrEmpty(database)) sb.Database = database;
                var conn = new MySqlConnection(sb.ConnectionString);
                conn.Open();
                return conn;
            }

            private List<string> CommonArgs(string charset = "binary")
            {
                var a = new List<string>
                {
                    "--protocol=TCP",
                    "--default-character-set=" + charset,
                    "--max-allowed-packet=512M",
                };
                if (_old) a.Add("--skip-secure-auth");
                else if (_major >= 8) a.Add("--get-server-public-key");
                // 外网服务器瓶颈在带宽：实测云服务器 taiwan_cain 336s → 80s；局域网不开，省服务器 CPU
                if (IsRemoteHost(_db.Host)) a.Add("--compress");
                return a;
            }

            private static bool IsRemoteHost(string host)
            {
                host = (host ?? "").Trim().ToLowerInvariant();
                if (host.Length == 0 || host == "localhost" || host == "::1") return false;
                var m = Regex.Match(host, @"^(\d+)\.(\d+)\.\d+\.\d+$");
                if (!m.Success) return true;
                int a = int.Parse(m.Groups[1].Value), b = int.Parse(m.Groups[2].Value);
                if (a == 10 || a == 127) return false;
                if (a == 192 && b == 168) return false;
                if (a == 172 && b >= 16 && b <= 31) return false;
                if (a == 169 && b == 254) return false;
                return true;
            }

            public List<string> DumpBaseArgs()
            {
                var a = CommonArgs();
                a.Add("--no-tablespaces");
                if (!_old) a.Add("--set-gtid-purged=OFF");
                return a;
            }

            public void Dump(List<string> args, Stream output, DumpCounter counter, Func<bool> cancelled)
            {
                var segment = new DumpCounter();
                Run("mysqldump.exe", args, null, null, (buf, n) =>
                {
                    output.Write(buf, 0, n);
                    segment.Feed(buf, n);
                    if (counter != null) counter.Feed(buf, n);
                }, cancelled);
                if (!segment.EndsCompleted) throw new InvalidDataException("mysqldump 输出不完整");
            }

            /// <summary>
            /// 数据文件用 binary；对象文件含 DELIMITER，mysql 客户端在 binary 下解析不了 DELIMITER（老 bug），
            /// 改用 latin1（单字节、不改字节），文件里自带的 SET NAMES / character_set_client 照常在服务器端生效。
            /// </summary>
            public void Import(string database, Stream input, Func<string, string> lineFilter, Func<bool> cancelled)
            {
                var args = CommonArgs(lineFilter != null ? "latin1" : "binary");
                args.Add("--batch");
                args.Add(database);
                Run("mysql.exe", args, input, lineFilter, null, cancelled);
            }

            private void Run(string exe, List<string> args, Stream stdin, Func<string, string> lineFilter,
                Action<byte[], int> onStdout, Func<bool> cancelled)
            {
                string cnf = Path.Combine(Path.GetTempPath(), "gmtool_" + Guid.NewGuid().ToString("N") + ".cnf");
                File.WriteAllText(cnf, string.Format("[client]\nhost={0}\nport={1}\nuser={2}\npassword=\"{3}\"\n",
                    _db.Host, _db.Port, _db.User, (_db.Password ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"")), new UTF8Encoding(false));
                try
                {
                    var sb = new StringBuilder();
                    sb.Append("--defaults-extra-file=\"").Append(cnf).Append('"');
                    foreach (string a in args) sb.Append(' ').Append(Quote(a));

                    var psi = new ProcessStartInfo(Path.Combine(_dir, exe), sb.ToString())
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        RedirectStandardInput = stdin != null,
                        WorkingDirectory = _dir,
                        StandardErrorEncoding = Encoding.Default,
                    };

                    var err = new StringBuilder();
                    using (var p = new Process { StartInfo = psi })
                    {
                        p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (err) err.AppendLine(e.Data); };
                        p.Start();
                        p.BeginErrorReadLine();

                        Exception pumpError = null;
                        Thread pump = null;
                        if (stdin != null)
                        {
                            pump = new Thread((ThreadStart)delegate
                            {
                                try { PumpInput(stdin, p.StandardInput.BaseStream, lineFilter, cancelled); }
                                catch (Exception ex) { pumpError = ex; }
                                finally { try { p.StandardInput.Close(); } catch { } }
                            }) { IsBackground = true };
                            pump.Start();
                        }

                        var outStream = p.StandardOutput.BaseStream;
                        var buf = new byte[1 << 16];
                        bool killed = false;
                        int n;
                        while ((n = outStream.Read(buf, 0, buf.Length)) > 0)
                        {
                            if (onStdout != null) onStdout(buf, n);
                            if (!killed && cancelled != null && cancelled())
                            {
                                killed = true;
                                try { p.Kill(); } catch { }
                            }
                        }
                        if (pump != null)
                        {
                            while (!pump.Join(200))
                            {
                                if (!killed && cancelled != null && cancelled())
                                {
                                    killed = true;
                                    try { p.Kill(); } catch { }
                                }
                            }
                        }
                        p.WaitForExit();
                        if (killed || (pumpError is OperationCanceledException)) throw new OperationCanceledException();

                        string msg;
                        lock (err) msg = err.ToString().Trim();
                        msg = Regex.Replace(msg, @"^.*Using a password on the command line.*$\r?\n?", "", RegexOptions.Multiline).Trim();
                        if (p.ExitCode != 0)
                            throw new InvalidOperationException(exe + " 失败（" + p.ExitCode + "）：" + (msg.Length > 0 ? msg : "无错误输出"));
                        if (pumpError != null) throw new InvalidOperationException(exe + " 输入中断：" + pumpError.Message);
                    }
                }
                finally
                {
                    try { File.Delete(cnf); } catch { }
                }
            }

            /// <summary>逐行转发；数据行（INSERT）原样过，其余行按 latin1 字节等价做文本修正。</summary>
            private static void PumpInput(Stream src, Stream dst, Func<string, string> lineFilter, Func<bool> cancelled)
            {
                var buf = new byte[1 << 16];
                int n;
                if (lineFilter == null)
                {
                    while ((n = src.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (cancelled != null && cancelled()) throw new OperationCanceledException();
                        dst.Write(buf, 0, n);
                    }
                    return;
                }
                var latin1 = Encoding.GetEncoding(28591);
                var line = new MemoryStream();
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    if (cancelled != null && cancelled()) throw new OperationCanceledException();
                    int start = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (buf[i] != (byte)'\n') continue;
                        line.Write(buf, start, i - start + 1);
                        FlushLine(line, dst, lineFilter, latin1);
                        start = i + 1;
                    }
                    if (start < n) line.Write(buf, start, n - start);
                }
                FlushLine(line, dst, lineFilter, latin1);
            }

            private static void FlushLine(MemoryStream line, Stream dst, Func<string, string> filter, Encoding latin1)
            {
                if (line.Length == 0) return;
                byte[] bytes = line.ToArray();
                line.SetLength(0);
                bool isData = bytes.Length > 12 && bytes[0] == (byte)'I' && Encoding.ASCII.GetString(bytes, 0, 12) == "INSERT INTO ";
                if (!isData)
                {
                    string s = latin1.GetString(bytes);
                    string f = filter(s);
                    if (!ReferenceEquals(s, f) && s != f) bytes = latin1.GetBytes(f);
                }
                dst.Write(bytes, 0, bytes.Length);
            }

            private static string Quote(string a)
            {
                if (a.IndexOfAny(new[] { ' ', '"', '\t' }) < 0) return a;
                return "\"" + a.Replace("\"", "\\\"") + "\"";
            }
        }
    }
}
