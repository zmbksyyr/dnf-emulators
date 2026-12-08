using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using GmTool.Core.Utils;
using MySql.Data.MySqlClient;
using MySql.Data.Types;
using Newtonsoft.Json;

namespace GmTool.Core.Services
{
    public sealed class CharBackupService
    {
        private readonly ConfigService _config;
        private readonly DbService _db;

        public sealed class TableSpec
        {
            public string Db;
            public string Table;
            public string KeyCol;
            public string Kind;   // character | account | account_risk
            public string Title;
            public bool Default;
            public string AutoIncCol;
            public string Key { get { return Db + "." + Table; } }
        }

        private static readonly List<TableSpec> Specs = new List<TableSpec>
        {
            new TableSpec { Db = "taiwan_cain", Table = "charac_stat", KeyCol = "charac_no", Kind = "character", Title = "角色属性", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "charac_info", KeyCol = "charac_no", Kind = "character", Title = "等级信息", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "new_charac_quest", KeyCol = "charac_no", Kind = "character", Title = "任务数据", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "charac_quest_shop", KeyCol = "charac_no", Kind = "character", Title = "QP商店", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "charac_titlebook", KeyCol = "charac_no", Kind = "character", Title = "称号簿", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "pvp_result", KeyCol = "charac_no", Kind = "character", Title = "PK段位", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "charac_dimension_inout", KeyCol = "charac_no", Kind = "character", Title = "副本限制", Default = true },
            new TableSpec { Db = "taiwan_cain", Table = "charac_blood_dungeon_reward", KeyCol = "charac_no", Kind = "character", Title = "无尽的祭坛", Default = true },
            new TableSpec { Db = "taiwan_cain_2nd", Table = "inventory", KeyCol = "charac_no", Kind = "character", Title = "背包", Default = true, AutoIncCol = "serial" },
            new TableSpec { Db = "taiwan_cain_2nd", Table = "charac_inven_expand", KeyCol = "charac_no", Kind = "character", Title = "仓库", Default = true },
            new TableSpec { Db = "taiwan_cain_2nd", Table = "skill", KeyCol = "charac_no", Kind = "character", Title = "技能", Default = true },
            new TableSpec { Db = "taiwan_cain_2nd", Table = "user_items", KeyCol = "charac_no", Kind = "character", Title = "时装", Default = true, AutoIncCol = "ui_id" },
            new TableSpec { Db = "taiwan_cain_2nd", Table = "creature_items", KeyCol = "charac_no", Kind = "character", Title = "宠物", Default = true, AutoIncCol = "ui_id" },

            new TableSpec { Db = "taiwan_cain", Table = "account_cargo", KeyCol = "m_id", Kind = "account", Title = "账号金库", Default = false },
            new TableSpec { Db = "taiwan_cain", Table = "member_dungeon", KeyCol = "m_id", Kind = "account", Title = "副本难度", Default = false },

            new TableSpec { Db = "taiwan_login", Table = "member_premium", KeyCol = "m_id", Kind = "account_risk", Title = "账号契约", Default = false },
            new TableSpec { Db = "taiwan_login_play", Table = "member_key_option", KeyCol = "m_id", Kind = "account_risk", Title = "按键设置", Default = false },
        };

        public CharBackupService(ConfigService config, DbService db)
        {
            _config = config;
            _db = db;
        }

        public List<Dictionary<string, object>> GetTableSpecsDto()
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var s in Specs)
            {
                list.Add(new Dictionary<string, object>
                {
                    { "key", s.Key },
                    { "db", s.Db },
                    { "table", s.Table },
                    { "key_col", s.KeyCol },
                    { "kind", s.Kind },
                    { "title", s.Title },
                    { "default", s.Default },
                });
            }
            return list;
        }

        public Dictionary<string, object> ListBackups()
        {
            Directory.CreateDirectory(_config.CharBakDir);
            var files = new List<Dictionary<string, object>>();
            foreach (string path in Directory.GetFiles(_config.CharBakDir, "*.zip"))
            {
                var fi = new FileInfo(path);
                files.Add(new Dictionary<string, object>
                {
                    { "name", fi.Name },
                    { "path", fi.FullName },
                    { "size", fi.Length },
                    { "is_safety", fi.Name.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase) || fi.Name.StartsWith("pre_clone_", StringComparison.OrdinalIgnoreCase) },
                    { "mtime_text", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss") },
                });
            }
            files.Sort((a, b) => string.Compare(StringHelper.AsText(b["mtime_text"]), StringHelper.AsText(a["mtime_text"]), StringComparison.Ordinal));
            return new Dictionary<string, object>
            {
                { "files", files },
                { "tables", GetTableSpecsDto() },
                { "dir", _config.CharBakDir },
            };
        }

        public Dictionary<string, object> GetCharacterBrief(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("无效的角色 ID");

            var rows = _db.Query("taiwan_cain",
                "SELECT m_id, charac_no, charac_name, lev, job, grow_type, delete_flag FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (rows.Count == 0)
                throw new InvalidOperationException("未找到角色: " + cno);

            var r = rows[0];
            int uid = StringHelper.AsInt(r["m_id"]);
            int lev = StringHelper.AsInt(r["lev"]);
            int job = StringHelper.AsInt(r["job"]);
            int grow = StringHelper.AsInt(r["grow_type"]);
            bool deleted = StringHelper.AsInt(r["delete_flag"]) == 1;
            string name = _db.DecodeDbText(r["charac_name"]);
            string account = "";
            if (uid > 0)
            {
                try
                {
                    var acct = _db.Query("d_taiwan", "SELECT accountname FROM accounts WHERE UID=@uid LIMIT 1", DbService.Param("uid", uid));
                    if (acct.Count > 0) account = _db.DecodeDbText(acct[0]["accountname"]);
                }
                catch { }
            }

            bool online = IsCharacterOnline(cno, uid);

            return new Dictionary<string, object>
            {
                { "cno", cno },
                { "uid", uid },
                { "account", account },
                { "name", name },
                { "lev", lev },
                { "job", job },
                { "grow_type", grow },
                { "job_name", _config.GetJobDisplayName(job, grow) },
                { "online", online },
                { "deleted", deleted },
            };
        }

        private bool IsCharacterOnline(int cno, int uid)
        {
            // 账号 login_status=1 才算在线（下线时服务端只清 login_status，m_channel_no 保留）；
            // 账号在线时整号视为占用，写入角色数据有被服务端回写覆盖的风险。
            try
            {
                if (uid <= 0)
                {
                    var cr = _db.Query("taiwan_cain",
                        "SELECT m_id FROM charac_info WHERE charac_no=@cno LIMIT 1",
                        DbService.Param("cno", cno));
                    if (cr.Count > 0) uid = StringHelper.AsInt(cr[0]["m_id"]);
                }
                if (uid > 0)
                {
                    var uRows = _db.Query("taiwan_login",
                        "SELECT m_id FROM login_account_3 WHERE m_id=@uid AND login_status=1 LIMIT 1",
                        DbService.Param("uid", uid));
                    if (uRows.Count > 0) return true;
                }
            }
            catch { }
            return false;
        }

        public sealed class BackupArchive
        {
            public int FormatVersion { get; set; }
            public int SourceCno { get; set; }
            public int SourceUid { get; set; }
            public string SourceName { get; set; }
            public int SourceLev { get; set; }
            public string SourceJob { get; set; }
            public string CreatedAt { get; set; }
            public List<BackedTableData> Tables { get; set; }
        }

        public sealed class BackedTableData
        {
            public string Key { get; set; }
            public string Db { get; set; }
            public string Table { get; set; }
            public string KeyCol { get; set; }
            public List<string> Columns { get; set; }
            public List<List<CellValue>> Rows { get; set; }
        }

        public sealed class CellValue
        {
            public string Kind { get; set; } // null | bytes | bool | int | long | double | string
            public string Value { get; set; }
        }

        public Dictionary<string, object> InspectBackup(string backupPath)
        {
            if (string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在");

            var archive = LoadArchiveFromZip(backupPath);
            if (archive == null || archive.Tables == null)
                throw new InvalidDataException("无法解析该角色备份包（仅支持本工具生成的 JSON ZIP 备份）");

            var tableRows = new List<Dictionary<string, object>>();
            int totalRows = 0;
            foreach (var tbl in archive.Tables)
            {
                int cnt = tbl.Rows != null ? tbl.Rows.Count : 0;
                totalRows += cnt;
                TableSpec spec = Specs.Find(s => string.Equals(s.Key, tbl.Key, StringComparison.OrdinalIgnoreCase));
                tableRows.Add(new Dictionary<string, object>
                {
                    { "key", tbl.Key },
                    { "title", spec != null ? spec.Title : tbl.Table },
                    { "kind", spec != null ? spec.Kind : "character" },
                    { "rows", cnt },
                });
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "path", backupPath },
                { "name", Path.GetFileName(backupPath) },
                { "source_cno", archive.SourceCno },
                { "source_uid", archive.SourceUid },
                { "source_name", archive.SourceName ?? "" },
                { "source_lev", archive.SourceLev },
                { "source_job", archive.SourceJob ?? "" },
                { "created_at", archive.CreatedAt ?? "" },
                { "table_count", tableRows.Count },
                { "total_rows", totalRows },
                { "tables", tableRows },
            };
        }

        public Dictionary<string, object> BackupNow(int cno, string namePrefix = "")
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");

            var charRows = _db.Query("taiwan_cain",
                "SELECT m_id, charac_name, lev, job, grow_type FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));
            if (charRows.Count == 0) throw new InvalidOperationException("角色不存在: " + cno);

            int uid = StringHelper.AsInt(charRows[0]["m_id"]);
            int lev = StringHelper.AsInt(charRows[0]["lev"]);
            int job = StringHelper.AsInt(charRows[0]["job"]);
            int grow = StringHelper.AsInt(charRows[0]["grow_type"]);
            string charName = _db.DecodeDbText(charRows[0]["charac_name"]);
            string safeName = StringHelper.SafeFileName(charName, "char_" + cno);

            var archive = CaptureArchive(cno, uid, charName, lev, _config.GetJobDisplayName(job, grow), null);

            Directory.CreateDirectory(_config.CharBakDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string fileName = string.Format("{0}{1}_{2}_{3}.zip", namePrefix ?? "", cno, safeName, stamp);
            string fullPath = Path.Combine(_config.CharBakDir, fileName);

            string jsonPayload = JsonConvert.SerializeObject(archive);
            ZipHelper.CreateSingleFileZip(fullPath, "backup.json", Encoding.UTF8.GetBytes(jsonPayload));

            LogService.Append(string.Format("角色备份完成: {0}（{1} 张表）", fileName, archive.Tables.Count), "info", "char_backup");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "name", fileName },
                { "path", fullPath },
                { "tables", archive.Tables.Count },
            };
        }

        public Dictionary<string, object> Restore(
            int targetCno, string backupPath, IEnumerable<string> selectedTableKeys = null,
            int? targetUidOverride = null, bool skipBackup = false, bool keepTargetName = false)
        {
            _db.NeedDb();
            if (targetCno <= 0) throw new ArgumentException("请先选择目标角色");
            if (string.IsNullOrEmpty(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在");

            var charRows = _db.Query("taiwan_cain",
                "SELECT m_id, charac_name FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", targetCno));
            if (charRows.Count == 0) throw new InvalidOperationException("目标角色不存在: " + targetCno);

            int targetUid = targetUidOverride.HasValue && targetUidOverride.Value > 0
                ? targetUidOverride.Value
                : StringHelper.AsInt(charRows[0]["m_id"]);
            object rawTargetName = charRows[0]["charac_name"];

            BackupArchive archive = LoadArchiveFromZip(backupPath);
            if (archive == null || archive.Tables == null)
                throw new InvalidDataException("无法解析该角色备份包（请确认是由本工具生成的 JSON ZIP 备份）");

            if (!skipBackup)
            {
                BackupNow(targetCno, "pre_restore_");
            }

            bool preserveName = keepTargetName && archive.SourceCno != targetCno;
            var writeResult = WriteArchiveInTransaction(
                archive, targetCno, targetUid, rawTargetName, selectedTableKeys, preserveName);

            string msg = string.Format("还原完成：共 {0} 张表，{1} 条记录{2}",
                writeResult.RestoredTables,
                writeResult.RestoredRows,
                string.IsNullOrEmpty(writeResult.FinalNameNote) ? "" : "（" + writeResult.FinalNameNote + "）");
            LogService.Append(msg + string.Format(" (目标 CNo={0})", targetCno), "info", "char_backup");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "tables", writeResult.RestoredTables },
                { "rows", writeResult.RestoredRows },
                { "message", msg },
            };
        }

        public Dictionary<string, object> CloneCharacter(
            int sourceCno,
            int targetCno,
            IEnumerable<string> selectedTableKeys = null,
            bool keepTargetName = true,
            bool createSafetyBackup = true)
        {
            _db.NeedDb();
            if (sourceCno <= 0) throw new ArgumentException("请先选择参照角色");
            if (targetCno <= 0) throw new ArgumentException("请先选择被覆盖角色");
            if (sourceCno == targetCno) throw new ArgumentException("参照角色和被覆盖角色不能是同一个角色");

            var srcRows = _db.Query("taiwan_cain",
                "SELECT m_id, charac_name, lev, job, grow_type FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", sourceCno));
            if (srcRows.Count == 0) throw new InvalidOperationException("参照角色不存在: " + sourceCno);

            var dstRows = _db.Query("taiwan_cain",
                "SELECT m_id, charac_name, lev, job, grow_type FROM charac_info WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", targetCno));
            if (dstRows.Count == 0) throw new InvalidOperationException("被覆盖角色不存在: " + targetCno);

            int srcUid = StringHelper.AsInt(srcRows[0]["m_id"]);
            string srcName = _db.DecodeDbText(srcRows[0]["charac_name"]);
            int srcLev = StringHelper.AsInt(srcRows[0]["lev"]);
            string srcJob = _config.GetJobDisplayName(StringHelper.AsInt(srcRows[0]["job"]), StringHelper.AsInt(srcRows[0]["grow_type"]));

            int dstUid = StringHelper.AsInt(dstRows[0]["m_id"]);
            string dstName = _db.DecodeDbText(dstRows[0]["charac_name"]);
            object rawDstName = dstRows[0]["charac_name"];

            if (IsCharacterOnline(targetCno, dstUid))
                throw new InvalidOperationException(string.Format("被覆盖角色 {0} ({1}) 当前在线，请先下线后再克隆", dstName, targetCno));

            string safetyBackupName = "";
            if (createSafetyBackup)
            {
                var bak = BackupNow(targetCno, "pre_clone_");
                safetyBackupName = StringHelper.AsText(bak["name"]);
            }

            var filterSet = BuildFilterSet(selectedTableKeys);
            var archive = CaptureArchive(sourceCno, srcUid, srcName, srcLev, srcJob, filterSet);
            var writeResult = WriteArchiveInTransaction(
                archive, targetCno, dstUid, rawDstName, selectedTableKeys, keepTargetName);

            string msg = string.Format("克隆完成：{0} ({1}) -> {2} ({3})，共 {4} 张表、{5} 条记录",
                srcName, sourceCno, dstName, targetCno, writeResult.RestoredTables, writeResult.RestoredRows);
            if (!string.IsNullOrEmpty(writeResult.FinalNameNote))
                msg += "（" + writeResult.FinalNameNote + "）";

            LogService.Append(msg, "info", "char_clone");
            return new Dictionary<string, object>
            {
                { "ok", true },
                { "tables", writeResult.RestoredTables },
                { "rows", writeResult.RestoredRows },
                { "safety_backup", safetyBackupName },
                { "message", msg },
            };
        }

        public Dictionary<string, object> DeleteBackup(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                throw new FileNotFoundException("文件不存在");
            File.Delete(path);
            return new Dictionary<string, object> { { "ok", true } };
        }

        private BackupArchive CaptureArchive(
            int cno, int uid, string charName, int lev, string jobName, HashSet<string> filterSet)
        {
            var archive = new BackupArchive
            {
                FormatVersion = 2,
                SourceCno = cno,
                SourceUid = uid,
                SourceName = charName,
                SourceLev = lev,
                SourceJob = jobName,
                CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                Tables = new List<BackedTableData>(),
            };

            using (var conn = _db.OpenDedicatedConnection("taiwan_cain", 20, 300, true, false))
            {
                foreach (var spec in Specs)
                {
                    if (filterSet != null && !filterSet.Contains(spec.Key)) continue;
                    int keyVal = spec.KeyCol == "m_id" ? uid : cno;
                    if (keyVal <= 0) continue;
                    var tableData = ReadTableRows(conn, spec, keyVal);
                    if (tableData != null)
                        archive.Tables.Add(tableData);
                }
            }
            return archive;
        }

        private sealed class RestoreWriteResult
        {
            public int RestoredTables;
            public int RestoredRows;
            public string FinalNameNote;
        }

        private RestoreWriteResult WriteArchiveInTransaction(
            BackupArchive archive,
            int targetCno,
            int targetUid,
            object rawTargetName,
            IEnumerable<string> selectedTableKeys,
            bool keepTargetName)
        {
            var filter = BuildFilterSet(selectedTableKeys);
            int restoredTables = 0;
            int restoredRows = 0;
            string nameNote = "";

            using (var conn = _db.OpenDedicatedConnection("taiwan_cain", 20, 300, true, false))
            {
                ExecuteSimple(conn, "SET SESSION sql_mode=''");
                ExecuteSimple(conn, "SET FOREIGN_KEY_CHECKS=0");

                using (var tx = conn.BeginTransaction())
                {
                    try
                    {
                        foreach (var tbl in archive.Tables)
                        {
                            if (filter != null && !filter.Contains(tbl.Key)) continue;
                            TableSpec spec = Specs.Find(s => string.Equals(s.Key, tbl.Key, StringComparison.OrdinalIgnoreCase));
                            if (spec == null) continue;

                            int targetKeyVal = spec.KeyCol == "m_id" ? targetUid : targetCno;
                            if (targetKeyVal <= 0) continue;

                            var liveCols = GetLiveTableColumns(conn, tx, spec.Db, spec.Table);
                            if (liveCols == null || liveCols.Count == 0) continue;

                            using (var del = conn.CreateCommand())
                            {
                                del.Transaction = tx;
                                del.CommandText = string.Format("DELETE FROM `{0}`.`{1}` WHERE `{2}`=@k",
                                    spec.Db, spec.Table, spec.KeyCol);
                                del.Parameters.AddWithValue("@k", targetKeyVal);
                                del.ExecuteNonQuery();
                            }

                            if (tbl.Rows == null || tbl.Rows.Count == 0)
                            {
                                restoredTables++;
                                continue;
                            }

                            var insertCols = new List<string>();
                            var keepIndices = new List<int>();
                            for (int i = 0; i < tbl.Columns.Count; i++)
                            {
                                string col = tbl.Columns[i];
                                if (!liveCols.Contains(col)) continue;
                                if (!string.IsNullOrEmpty(spec.AutoIncCol) &&
                                    string.Equals(col, spec.AutoIncCol, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                insertCols.Add(col);
                                keepIndices.Add(i);
                            }

                            if (insertCols.Count == 0)
                            {
                                restoredTables++;
                                continue;
                            }

                            var colSql = new List<string>(insertCols.Count);
                            foreach (string c in insertCols) colSql.Add("`" + c + "`");
                            string colSqlJoined = string.Join(",", colSql.ToArray());

                            const int batchSize = 100;
                            for (int start = 0; start < tbl.Rows.Count; start += batchSize)
                            {
                                int take = Math.Min(batchSize, tbl.Rows.Count - start);
                                var valueGroups = new List<string>(take);
                                using (var ins = conn.CreateCommand())
                                {
                                    ins.Transaction = tx;
                                    for (int rIdx = 0; rIdx < take; rIdx++)
                                    {
                                        var row = tbl.Rows[start + rIdx];
                                        var parSql = new List<string>(insertCols.Count);
                                        for (int j = 0; j < insertCols.Count; j++)
                                        {
                                            string c = insertCols[j];
                                            int srcIdx = keepIndices[j];
                                            CellValue cell = srcIdx < row.Count ? row[srcIdx] : null;
                                            object dbVal = ConvertBackCell(cell);

                                            if (string.Equals(c, "charac_no", StringComparison.OrdinalIgnoreCase))
                                                dbVal = targetCno;
                                            else if (string.Equals(c, "m_id", StringComparison.OrdinalIgnoreCase))
                                                dbVal = targetUid;
                                            else if (string.Equals(spec.Key, "taiwan_cain.charac_info", StringComparison.OrdinalIgnoreCase))
                                            {
                                                if (string.Equals(c, "delete_flag", StringComparison.OrdinalIgnoreCase))
                                                    dbVal = 0;
                                                else if (string.Equals(c, "charac_name", StringComparison.OrdinalIgnoreCase))
                                                {
                                                    if (keepTargetName && rawTargetName != null && rawTargetName != DBNull.Value)
                                                    {
                                                        dbVal = rawTargetName;
                                                    }
                                                    else
                                                    {
                                                        string rawStr = dbVal != null && dbVal != DBNull.Value ? dbVal.ToString() : "";
                                                        string uniqueName = EnsureUniqueCharacName(conn, tx, rawStr, targetCno);
                                                        if (!string.Equals(uniqueName, rawStr, StringComparison.Ordinal))
                                                        {
                                                            dbVal = uniqueName;
                                                            nameNote = "角色名重名已自动重命名";
                                                        }
                                                    }
                                                }
                                            }

                                            string pname = string.Format("@p{0}_{1}", rIdx, j);
                                            parSql.Add(pname);
                                            ins.Parameters.AddWithValue(pname, dbVal ?? DBNull.Value);
                                        }
                                        valueGroups.Add("(" + string.Join(",", parSql.ToArray()) + ")");
                                    }

                                    ins.CommandText = string.Format("INSERT INTO `{0}`.`{1}` ({2}) VALUES {3}",
                                        spec.Db, spec.Table, colSqlJoined, string.Join(",", valueGroups.ToArray()));
                                    ins.ExecuteNonQuery();
                                    restoredRows += take;
                                }
                            }
                            restoredTables++;
                        }

                        // Ensure target character is active regardless of whether charac_info was included
                        using (var rec = conn.CreateCommand())
                        {
                            rec.Transaction = tx;
                            rec.CommandText = "UPDATE `taiwan_cain`.`charac_info` SET `delete_flag`=0 WHERE `charac_no`=@cno";
                            rec.Parameters.AddWithValue("@cno", targetCno);
                            rec.ExecuteNonQuery();
                        }

                        tx.Commit();
                    }
                    catch
                    {
                        try { tx.Rollback(); } catch { }
                        throw;
                    }
                }

                ExecuteSimple(conn, "SET FOREIGN_KEY_CHECKS=1");
            }

            return new RestoreWriteResult
            {
                RestoredTables = restoredTables,
                RestoredRows = restoredRows,
                FinalNameNote = nameNote,
            };
        }

        private static HashSet<string> BuildFilterSet(IEnumerable<string> selectedTableKeys)
        {
            if (selectedTableKeys == null) return null;
            var set = new HashSet<string>(selectedTableKeys, StringComparer.OrdinalIgnoreCase);
            return set.Count == 0 ? null : set;
        }

        private static HashSet<string> GetLiveTableColumns(MySqlConnection conn, MySqlTransaction tx, string db, string table)
        {
            var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = string.Format("SHOW COLUMNS FROM `{0}`.`{1}`", db, table);
                    using (var r = cmd.ExecuteReader())
                    {
                        while (r.Read())
                        {
                            if (!r.IsDBNull(0)) cols.Add(Convert.ToString(r.GetValue(0)));
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
            return cols;
        }

        private static string EnsureUniqueCharacName(MySqlConnection conn, MySqlTransaction tx, string originalName, int excludeCno)
        {
            if (string.IsNullOrEmpty(originalName)) return originalName;
            Func<string, bool> exists = delegate(string candidate)
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT 1 FROM `taiwan_cain`.`charac_info` WHERE `charac_name`=@n AND `charac_no`<>@c LIMIT 1";
                    cmd.Parameters.AddWithValue("@n", candidate);
                    cmd.Parameters.AddWithValue("@c", excludeCno);
                    object v = cmd.ExecuteScalar();
                    return v != null && v != DBNull.Value;
                }
            };

            if (!exists(originalName)) return originalName;
            for (int i = 1; i <= 30; i++)
            {
                string c = originalName + i;
                if (!exists(c)) return c;
            }
            return originalName + "_" + DateTime.Now.ToString("HHmmss");
        }

        private static BackedTableData ReadTableRows(MySqlConnection conn, TableSpec spec, int keyVal)
        {
            try
            {
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = string.Format("SELECT * FROM `{0}`.`{1}` WHERE `{2}`=@k", spec.Db, spec.Table, spec.KeyCol);
                    cmd.Parameters.AddWithValue("@k", keyVal);
                    using (var r = cmd.ExecuteReader())
                    {
                        var cols = new List<string>(r.FieldCount);
                        for (int i = 0; i < r.FieldCount; i++) cols.Add(r.GetName(i));
                        var rows = new List<List<CellValue>>();
                        while (r.Read())
                        {
                            var row = new List<CellValue>(r.FieldCount);
                            for (int i = 0; i < r.FieldCount; i++)
                            {
                                object v = r.IsDBNull(i) ? null : r.GetValue(i);
                                row.Add(EncodeCell(v));
                            }
                            rows.Add(row);
                        }
                        return new BackedTableData
                        {
                            Key = spec.Key,
                            Db = spec.Db,
                            Table = spec.Table,
                            KeyCol = spec.KeyCol,
                            Columns = cols,
                            Rows = rows,
                        };
                    }
                }
            }
            catch (MySqlException ex)
            {
                // Ignore missing optional tables (1146 = Table doesn't exist), log others
                if (ex.Number != 1146)
                    LogService.Append(string.Format("读取表 {0} 失败: {1}", spec.Key, ex.Message), "warn", "char_backup");
                return null;
            }
            catch (Exception ex)
            {
                LogService.Append(string.Format("读取表 {0} 异常: {1}", spec.Key, ex.Message), "warn", "char_backup");
                return null;
            }
        }

        private static BackupArchive LoadArchiveFromZip(string zipPath)
        {
            byte[] entry = ZipHelper.ReadFirstMatchingEntry(zipPath, ".json");
            if (entry != null)
            {
                return JsonConvert.DeserializeObject<BackupArchive>(Encoding.UTF8.GetString(entry));
            }
            return null;
        }

        internal static CellValue EncodeCell(object v)
        {
            if (v == null || v is DBNull) return new CellValue { Kind = "null", Value = "" };
            if (v is byte[]) return new CellValue { Kind = "bytes", Value = Convert.ToBase64String((byte[])v) };
            if (v is bool) return new CellValue { Kind = "bool", Value = ((bool)v) ? "1" : "0" };
            if (v is MySqlDateTime)
            {
                var mdt = (MySqlDateTime)v;
                if (!mdt.IsValidDateTime)
                    return new CellValue { Kind = "string", Value = "0000-00-00 00:00:00" };
                return new CellValue { Kind = "string", Value = mdt.GetDateTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) };
            }
            if (v is DateTime)
                return new CellValue { Kind = "string", Value = ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) };
            if (v is sbyte || v is byte || v is short || v is ushort || v is int || v is uint || v is long || v is ulong)
                return new CellValue { Kind = "long", Value = Convert.ToString(v, CultureInfo.InvariantCulture) };
            if (v is float || v is double || v is decimal)
                return new CellValue { Kind = "double", Value = Convert.ToString(v, CultureInfo.InvariantCulture) };
            return new CellValue { Kind = "string", Value = v.ToString() };
        }

        internal static object ConvertBackCell(CellValue c)
        {
            if (c == null || c.Kind == "null") return DBNull.Value;
            if (c.Kind == "bytes") return Convert.FromBase64String(c.Value ?? "");
            if (c.Kind == "bool") return c.Value == "1" ? 1 : 0;
            if (c.Kind == "long")
            {
                long lv;
                if (long.TryParse(c.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out lv)) return lv;
                ulong uv;
                if (ulong.TryParse(c.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out uv)) return uv;
            }
            if (c.Kind == "double")
            {
                double dv;
                if (double.TryParse(c.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out dv)) return dv;
            }
            return c.Value ?? "";
        }

        private static void ExecuteSimple(MySqlConnection conn, string sql)
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }
    }
}
