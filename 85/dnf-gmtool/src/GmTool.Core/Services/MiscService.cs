using System;
using System.Collections.Generic;
using System.Text;
using GmTool.Core.Utils;

namespace GmTool.Core.Services
{
    public sealed class MiscService
    {
        private readonly DbService _db;
        private readonly PvfService _pvf;

        private const string FallbackDungeons =
            "1|3,2|3,3|3,4|3,5|3,6|3,7|3,8|3,9|3,11|3,12|3,13|3,14|3,15|3,16|1,17|3,21|3,22|3,23|3,24|3,25|3,26|3,27|3,31|3,32|3,33|3,34|3,35|3,36|3,37|3,40|3,41|2,42|3,43|3,44|3,45|3,50|3,51|3,52|3,53|3,60|3,61|3,62|2,63|3,64|3,65|3,67|3,70|3,71|3,72|3,73|3,74|3,75|3,76|3,77|3,80|3,81|3,82|3,83|3,84|3,85|3,86|3,87|3,88|3,89|3,90|3,91|2,92|3,93|3,100|3,101|3,102|3,103|3,104|3,110|3,111|3,112|3,140|3,141|3,502|3,511|3,515|1,518|1,521|3,1000|3,1500|3,1501|3,1502|3,1507|1,3506|3,10000|3";

        private static readonly string[] PvpRankLabels =
        {
            "10级", "9级", "8级", "7级", "6级", "5级", "4级", "3级", "2级", "1级",
            "1段", "2段", "3段", "4段", "5段", "6段", "7段", "8段", "9段", "10段",
            "至尊1", "至尊2", "至尊3", "至尊4", "至尊5", "至尊6", "至尊7", "至尊8", "至尊9", "至尊10",
            "达人", "名人", "小霸王", "霸王", "斗神", "至尊"
        };

        public MiscService(DbService db, PvfService pvf)
        {
            _db = db;
            _pvf = pvf;
        }

        public Dictionary<string, object> PvpRanks()
        {
            var ranks = new List<Dictionary<string, object>>();
            for (int i = 0; i < PvpRankLabels.Length; i++)
            {
                ranks.Add(new Dictionary<string, object>
                {
                    { "grade", i },
                    { "label", i + " · " + PvpRankLabels[i] },
                });
            }
            return new Dictionary<string, object> { { "ranks", ranks } };
        }

        public Dictionary<string, object> GetPvp(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            var rows = _db.Query("taiwan_cain",
                "SELECT pvp_grade, win, pvp_point, win_point FROM pvp_result WHERE charac_no=@cno LIMIT 1",
                DbService.Param("cno", cno));

            int grade = 0, win = 0, pvpPoint = 0, winPoint = 0;
            if (rows.Count > 0)
            {
                grade = StringHelper.AsInt(rows[0]["pvp_grade"]);
                win = StringHelper.AsInt(rows[0]["win"]);
                pvpPoint = StringHelper.AsInt(rows[0]["pvp_point"]);
                winPoint = StringHelper.AsInt(rows[0]["win_point"]);
            }

            var res = new Dictionary<string, object>
            {
                { "cno", cno },
                { "grade", grade },
                { "win", win },
                { "pvp_point", pvpPoint },
                { "win_point", winPoint },
            };
            res["ranks"] = PvpRanks()["ranks"];
            return res;
        }

        public Dictionary<string, object> SetPvp(int cno, int grade, int win, int pvpPoint, int winPoint)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            int affected = _db.Execute("taiwan_cain",
                "UPDATE pvp_result SET pvp_grade=@g, win=@w, pvp_point=@pp, win_point=@wp WHERE charac_no=@cno",
                DbService.Param("g", grade),
                DbService.Param("w", win),
                DbService.Param("pp", pvpPoint),
                DbService.Param("wp", winPoint),
                DbService.Param("cno", cno));
            if (affected == 0)
            {
                _db.Execute("taiwan_cain",
                    "INSERT IGNORE INTO pvp_result (charac_no, pvp_grade, win, pvp_point, win_point) VALUES (@cno, @g, @w, @pp, @wp)",
                    DbService.Param("cno", cno),
                    DbService.Param("g", grade),
                    DbService.Param("w", win),
                    DbService.Param("pp", pvpPoint),
                    DbService.Param("wp", winPoint));
            }
            LogService.Append(string.Format("角色 {0} 已更新 PVP 数据", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "PVP 已保存" } };
        }

        public Dictionary<string, object> UnlockAccountLimit(int uid)
        {
            _db.NeedDb();
            if (uid <= 0) throw new ArgumentException("UID 无效");
            _db.Execute("d_taiwan", "UPDATE limit_create_character SET count=0 WHERE m_id=@uid", DbService.Param("uid", uid));
            try { _db.Execute("d_taiwan", "DELETE FROM member_punish_info WHERE m_id=@uid", DbService.Param("uid", uid)); } catch { }
            try { _db.Execute("d_taiwan", "INSERT IGNORE INTO member_white_account (m_id) VALUES (@uid)", DbService.Param("uid", uid)); } catch { }
            LogService.Append(string.Format("UID:{0} 已解除账号限制", uid), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已解除账号限制" } };
        }

        public Dictionary<string, object> EnableLrSlot(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain",
                "UPDATE charac_stat SET add_slot_flag=3 WHERE charac_no=@cno",
                DbService.Param("cno", cno));
            LogService.Append(string.Format("角色 {0} 已开启左右槽", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已开启左右槽" } };
        }

        public Dictionary<string, object> UnlockDungeon(int uid)
        {
            _db.NeedDb();
            if (uid <= 0) throw new ArgumentException("UID 无效");

            var dungeons = _pvf.GetDungeonsSnapshot();
            string dStr;
            if (dungeons.Count > 0)
            {
                var sb = new StringBuilder();
                var keys = new List<int>(dungeons.Keys);
                keys.Sort();
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(keys[i]).Append("|3");
                }
                dStr = sb.ToString();
            }
            else
            {
                dStr = FallbackDungeons;
            }

            int affected = _db.Execute("taiwan_cain",
                "UPDATE member_dungeon SET dungeon=@d WHERE m_id=@uid",
                DbService.Param("d", dStr),
                DbService.Param("uid", uid));
            if (affected == 0)
            {
                _db.Execute("taiwan_cain",
                    "INSERT IGNORE INTO member_dungeon (m_id, dungeon) VALUES (@uid, @d)",
                    DbService.Param("uid", uid),
                    DbService.Param("d", dStr));
            }
            LogService.Append(string.Format("UID:{0} 已开启全图全难度 ({1} 个副本)", uid, dungeons.Count), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已开启全图全难度" } };
        }

        public Dictionary<string, object> UnlockEquipLevel(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain", "DELETE FROM charac_manage_info WHERE charac_no=@cno", DbService.Param("cno", cno));
            _db.Execute("taiwan_cain", "INSERT INTO charac_manage_info (charac_no, max_equip_level) VALUES (@cno, 999)", DbService.Param("cno", cno));
            LogService.Append(string.Format("角色 {0} 已取消装备等级限制", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已解锁全部穿戴等级" } };
        }

        public Dictionary<string, object> ResetAltar(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain",
                "UPDATE charac_blood_dungeon_reward SET enter_count=0 WHERE charac_no=@cno",
                DbService.Param("cno", cno));
            LogService.Append(string.Format("角色 {0} 已重置无尽祭坛次数", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已重置祭坛入场次数" } };
        }

        public Dictionary<string, object> MaxExpert(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain",
                "UPDATE charac_stat SET expert_job_exp=2054 WHERE charac_no=@cno",
                DbService.Param("cno", cno));
            LogService.Append(string.Format("角色 {0} 已设置副职业满级", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已设副职业为满级" } };
        }

        public Dictionary<string, object> ResetDimension(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain",
                "UPDATE charac_dimension_inout SET dungeon1=6,dungeon2=6,dungeon3=6,dungeon4=6,dungeon5=6,dungeon6=6,dungeon7=6,dungeon8=6,dungeon9=6,dungeon10=6 WHERE charac_no=@cno",
                DbService.Param("cno", cno));
            LogService.Append(string.Format("角色 {0} 已重置异界次数", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已重置异界入场次数" } };
        }

        public Dictionary<string, object> UnlimitedWeight(int cno)
        {
            _db.NeedDb();
            if (cno <= 0) throw new ArgumentException("请先选择角色");
            _db.Execute("taiwan_cain",
                "UPDATE charac_info SET inven_weight=99999999 WHERE charac_no=@cno",
                DbService.Param("cno", cno));
            LogService.Append(string.Format("角色 {0} 已开启无限负重", cno), "info", "misc");
            return new Dictionary<string, object> { { "ok", true }, { "message", "已开启无限负重" } };
        }
    }
}
