using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public sealed class AccountService
    {
        private readonly DbService _db;

        public AccountService(DbService db)
        {
            _db = db;
        }

        public Dictionary<string, object> SetPassword(int uid, string password, bool isMd5 = false)
        {
            _db.NeedDb();
            if (uid <= 0) throw new ArgumentException("UID 无效");
            if (string.IsNullOrEmpty(password)) throw new ArgumentException("密码不能为空");

            string pwd = isMd5 ? password.Trim().ToLowerInvariant() : ComputeMd5(password.Trim());
            _db.Execute("d_taiwan",
                "UPDATE accounts SET password=@pwd WHERE UID=@uid",
                DbService.Param("pwd", pwd),
                DbService.Param("uid", uid));
            LogService.Append(string.Format("已更新账号 UID:{0} 的密码", uid), "info", "account");
            return new Dictionary<string, object> { { "ok", true }, { "uid", uid }, { "password", pwd } };
        }

        public Dictionary<string, object> GetPassword(int uid)
        {
            _db.NeedDb();
            var rows = _db.Query("d_taiwan",
                "SELECT UID, accountname, password FROM accounts WHERE UID=@uid LIMIT 1",
                DbService.Param("uid", uid));
            if (rows.Count == 0) throw new InvalidOperationException("未找到账号 UID:" + uid);
            return new Dictionary<string, object>
            {
                { "uid", uid },
                { "account", _db.DecodeDbText(rows[0]["accountname"]) },
                { "password", StringHelper.AsText(rows[0]["password"]) },
            };
        }

        public Dictionary<string, object> SetGmAccount(int uid, int level = 7)
        {
            _db.NeedDb();
            var existing = _db.Query("taiwan_login",
                "SELECT m_id FROM gm_manifest WHERE m_id=@uid",
                DbService.Param("uid", uid));
            if (existing.Count > 0)
            {
                _db.Execute("taiwan_login",
                    "UPDATE gm_manifest SET level=@lvl WHERE m_id=@uid",
                    DbService.Param("lvl", level),
                    DbService.Param("uid", uid));
            }
            else
            {
                _db.Execute("taiwan_login",
                    "INSERT INTO gm_manifest (m_id, level) VALUES (@uid, @lvl)",
                    DbService.Param("uid", uid),
                    DbService.Param("lvl", level));
            }
            LogService.Append(string.Format("已将 UID:{0} 设为 GM (level={1})", uid, level), "info", "account");
            return new Dictionary<string, object> { { "ok", true }, { "uid", uid }, { "level", level } };
        }

        public Dictionary<string, object> RemoveGmAccount(int uid)
        {
            _db.NeedDb();
            _db.Execute("taiwan_login",
                "DELETE FROM gm_manifest WHERE m_id=@uid",
                DbService.Param("uid", uid));
            LogService.Append(string.Format("已取消 UID:{0} 的 GM 权限", uid), "info", "account");
            return new Dictionary<string, object> { { "ok", true }, { "uid", uid } };
        }

        public Dictionary<string, object> UnlockAllCharacterSlots(int uid, int slots = 24)
        {
            _db.NeedDb();
            if (slots <= 0) slots = 24;
            _db.Execute("d_taiwan",
                "INSERT IGNORE INTO limit_create_character (m_id) VALUES (@uid)",
                DbService.Param("uid", uid));
            _db.Execute("d_taiwan",
                "UPDATE limit_create_character SET slot_effect_count=@s, charac_slot_limit=@s WHERE m_id=@uid",
                DbService.Param("s", slots),
                DbService.Param("uid", uid));
            LogService.Append(string.Format("已开启 UID:{0} 全部角色栏 ({1})", uid, slots), "info", "account");
            return new Dictionary<string, object> { { "ok", true }, { "uid", uid }, { "slots", slots } };
        }

        public Dictionary<string, object> FixLogin6846(int uid)
        {
            _db.NeedDb();
            _db.Execute("taiwan_login",
                "INSERT IGNORE INTO allow_proxy_user (m_id) VALUES (@uid)",
                DbService.Param("uid", uid));
            LogService.Append(string.Format("已修复 UID:{0} 登录 6846", uid), "info", "account");
            return new Dictionary<string, object> { { "ok", true }, { "uid", uid } };
        }

        public Dictionary<string, object> ResetCreateCharacterCount(int uid)
        {
            _db.NeedDb();
            _db.Execute("d_taiwan",
                "INSERT IGNORE INTO limit_create_character (m_id) VALUES (@uid)",
                DbService.Param("uid", uid));
            _db.Execute("d_taiwan",
                "UPDATE limit_create_character SET count=0 WHERE m_id=@uid",
                DbService.Param("uid", uid));
            LogService.Append(string.Format("已重置 UID:{0} 今日创建角色次数", uid), "info", "account");
            return new Dictionary<string, object> { { "ok", true }, { "uid", uid } };
        }

        /// <summary>钱包 4 条一次发给服务器（1 次网络往返）；顺序和 GetWallet 里的逐条查询对应（pre[0]…pre[3]）。</summary>
        private static readonly string[] WalletBatchSql =
        {
            "SELECT cera FROM taiwan_billing.cash_cera WHERE account=@uid LIMIT 1",
            "SELECT cera_point FROM taiwan_billing.cash_cera_point WHERE account=@uid LIMIT 1",
            "SELECT remain_sp, remain_sp_2nd, remain_sfp_1st, remain_sfp_2nd FROM taiwan_cain_2nd.skill WHERE charac_no=@cno LIMIT 1",
            "SELECT qp FROM taiwan_cain.charac_quest_shop WHERE charac_no=@cno LIMIT 1",
        };

        /// <summary>只选了账号（没选角色）时只查点券两条。</summary>
        private static readonly string[] WalletAccountBatchSql = { WalletBatchSql[0], WalletBatchSql[1] };

        public Dictionary<string, object> GetWallet(int uid, int cno = 0)
        {
            _db.NeedDb();
            long cera = 0, ceraPoint = 0;
            int sp = 0, sp2 = 0, tp = 0, tp2 = 0, qp = 0;

            // 几条合成一次查（选中角色时以前 4 个来回、只选账号时 2 个）；合并不成（null）照下面原来的逐条查
            List<List<Dictionary<string, object>>> pre = null;
            if (uid > 0 && cno > 0)
                pre = _db.TryQueryBatch("钱包", "taiwan_billing", WalletBatchSql, DbService.Param("uid", uid), DbService.Param("cno", cno));
            else if (uid > 0)
                pre = _db.TryQueryBatch("钱包-账号", "taiwan_billing", WalletAccountBatchSql, DbService.Param("uid", uid));
            if (pre != null)
            {
                cera = FirstLong(pre[0], "cera");
                ceraPoint = FirstLong(pre[1], "cera_point");
                if (pre.Count > 2)
                {
                    if (pre[2].Count > 0)
                    {
                        sp = StringHelper.AsInt(pre[2][0]["remain_sp"]);
                        sp2 = StringHelper.AsInt(pre[2][0]["remain_sp_2nd"]);
                        tp = StringHelper.AsInt(pre[2][0]["remain_sfp_1st"]);
                        tp2 = StringHelper.AsInt(pre[2][0]["remain_sfp_2nd"]);
                    }
                    qp = (int)FirstLong(pre[3], "qp");
                }
                return WalletDto(uid, cno, cera, ceraPoint, sp, sp2, tp, tp2, qp);
            }

            if (uid > 0)
            {
                cera = ReadScalarLong("taiwan_billing", "SELECT cera FROM cash_cera WHERE account=@uid LIMIT 1", uid);
                ceraPoint = ReadScalarLong("taiwan_billing", "SELECT cera_point FROM cash_cera_point WHERE account=@uid LIMIT 1", uid);
            }

            if (cno > 0)
            {
                try
                {
                    var rows = _db.Query("taiwan_cain_2nd",
                        "SELECT remain_sp, remain_sp_2nd, remain_sfp_1st, remain_sfp_2nd FROM skill WHERE charac_no=@cno LIMIT 1",
                        DbService.Param("cno", cno));
                    if (rows.Count > 0)
                    {
                        sp = StringHelper.AsInt(rows[0]["remain_sp"]);
                        sp2 = StringHelper.AsInt(rows[0]["remain_sp_2nd"]);
                        tp = StringHelper.AsInt(rows[0]["remain_sfp_1st"]);
                        tp2 = StringHelper.AsInt(rows[0]["remain_sfp_2nd"]);
                    }
                }
                catch { }

                try
                {
                    qp = (int)ReadScalarLong("taiwan_cain",
                        "SELECT qp FROM charac_quest_shop WHERE charac_no=@cno LIMIT 1", cno);
                }
                catch { }
            }

            return WalletDto(uid, cno, cera, ceraPoint, sp, sp2, tp, tp2, qp);
        }

        private static Dictionary<string, object> WalletDto(int uid, int cno, long cera, long ceraPoint, int sp, int sp2, int tp, int tp2, int qp)
        {
            return new Dictionary<string, object>
            {
                { "uid", uid },
                { "cno", cno },
                { "cera", cera },
                { "cera_point", ceraPoint },
                { "sp", sp },
                { "sp2", sp2 },
                { "tp", tp },
                { "tp2", tp2 },
                { "qp", qp },
            };
        }

        /// <summary>结果第一行某列转 long（没有行 / 空值 → 0），和 ReadScalarLong 的取法一致。</summary>
        private static long FirstLong(List<Dictionary<string, object>> rows, string col)
        {
            if (rows == null || rows.Count == 0) return 0L;
            object v;
            return rows[0].TryGetValue(col, out v) ? StringHelper.AsLong(v, 0L) : 0L;
        }

        public Dictionary<string, object> ChargeWallet(int uid, int cno, string kind, long amount)
        {
            _db.NeedDb();
            if (amount == 0) return GetWallet(uid, cno);
            string k = (kind ?? "").Trim().ToLowerInvariant();

            if (k == "cera")
            {
                AddOrInsertBilling(uid, "cash_cera", "cera", amount);
            }
            else if (k == "cera_point" || k == "point")
            {
                AddOrInsertBilling(uid, "cash_cera_point", "cera_point", amount);
            }
            else if (k == "sp")
            {
                RequireCharacNo(cno);
                _db.Execute("taiwan_cain_2nd",
                    "UPDATE skill SET remain_sp = remain_sp + @amt, remain_sp_2nd = remain_sp_2nd + @amt WHERE charac_no=@cno",
                    DbService.Param("amt", amount),
                    DbService.Param("cno", cno));
            }
            else if (k == "tp")
            {
                RequireCharacNo(cno);
                _db.Execute("taiwan_cain_2nd",
                    "UPDATE skill SET remain_sfp_1st = remain_sfp_1st + @amt, remain_sfp_2nd = remain_sfp_2nd + @amt WHERE charac_no=@cno",
                    DbService.Param("amt", amount),
                    DbService.Param("cno", cno));
            }
            else if (k == "qp")
            {
                RequireCharacNo(cno);
                var exists = _db.Query("taiwan_cain",
                    "SELECT charac_no FROM charac_quest_shop WHERE charac_no=@cno",
                    DbService.Param("cno", cno));
                if (exists.Count > 0)
                {
                    _db.Execute("taiwan_cain",
                        "UPDATE charac_quest_shop SET qp = qp + @amt WHERE charac_no=@cno",
                        DbService.Param("amt", amount),
                        DbService.Param("cno", cno));
                }
                else
                {
                    _db.Execute("taiwan_cain",
                        "INSERT INTO charac_quest_shop (charac_no, qp) VALUES (@cno, @amt)",
                        DbService.Param("cno", cno),
                        DbService.Param("amt", amount));
                }
            }
            else
            {
                throw new ArgumentException("未知充值类型: " + kind);
            }

            LogService.Append(string.Format("充值 {0} +{1} (UID:{2}, CNo:{3})", kind, amount, uid, cno), "info", "account");
            return GetWallet(uid, cno);
        }

        public Dictionary<string, object> ClearWallet(int uid, int cno, string kind)
        {
            _db.NeedDb();
            string k = (kind ?? "").Trim().ToLowerInvariant();
            if (k == "cera")
            {
                _db.Execute("taiwan_billing", "UPDATE cash_cera SET cera=0 WHERE account=@uid", DbService.Param("uid", uid));
            }
            else if (k == "cera_point" || k == "point")
            {
                _db.Execute("taiwan_billing", "UPDATE cash_cera_point SET cera_point=0 WHERE account=@uid", DbService.Param("uid", uid));
            }
            else if (k == "sp")
            {
                RequireCharacNo(cno);
                _db.Execute("taiwan_cain_2nd",
                    "UPDATE skill SET remain_sp=0, remain_sp_2nd=0 WHERE charac_no=@cno",
                    DbService.Param("cno", cno));
            }
            else if (k == "tp")
            {
                RequireCharacNo(cno);
                _db.Execute("taiwan_cain_2nd",
                    "UPDATE skill SET remain_sfp_1st=0, remain_sfp_2nd=0 WHERE charac_no=@cno",
                    DbService.Param("cno", cno));
            }
            else if (k == "qp")
            {
                RequireCharacNo(cno);
                _db.Execute("taiwan_cain",
                    "UPDATE charac_quest_shop SET qp=0 WHERE charac_no=@cno",
                    DbService.Param("cno", cno));
            }
            else
            {
                throw new ArgumentException("未知清空类型: " + kind);
            }
            LogService.Append(string.Format("已清空 {0} (UID:{1}, CNo:{2})", kind, uid, cno), "info", "account");
            return GetWallet(uid, cno);
        }

        public void AddOrInsertBilling(int uid, string table, string col, long amount)
        {
            var rows = _db.Query("taiwan_billing",
                string.Format("SELECT account FROM {0} WHERE account=@uid", table),
                DbService.Param("uid", uid));
            if (rows.Count > 0)
            {
                _db.Execute("taiwan_billing",
                    string.Format("UPDATE {0} SET {1} = {1} + @amt WHERE account=@uid", table, col),
                    DbService.Param("amt", amount),
                    DbService.Param("uid", uid));
            }
            else
            {
                _db.Execute("taiwan_billing",
                    string.Format("INSERT INTO {0} (account, {1}) VALUES (@uid, @amt)", table, col),
                    DbService.Param("uid", uid),
                    DbService.Param("amt", Math.Max(0, amount)));
            }
        }

        private long ReadScalarLong(string db, string sql, int id)
        {
            try
            {
                object v = _db.Scalar(db, sql, DbService.Param("uid", id), DbService.Param("cno", id));
                return StringHelper.AsLong(v, 0L);
            }
            catch { return 0L; }
        }

        private static void RequireCharacNo(int cno)
        {
            if (cno <= 0) throw new InvalidOperationException("该操作需要先选择一个角色");
        }

        public static string ComputeMd5(string input)
        {
            using (var md5 = MD5.Create())
            {
                byte[] hash = md5.ComputeHash(Encoding.UTF8.GetBytes(input ?? ""));
                var sb = new StringBuilder(32);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
