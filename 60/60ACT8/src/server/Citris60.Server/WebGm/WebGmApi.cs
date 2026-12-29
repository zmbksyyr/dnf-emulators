using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Citris60.Server;

/// <summary>网页 GM 的 HTTP JSON API 实现（读：SQLite；网络写：服务端 GM 控制口；离线写：直写 SQLite，写前自动备份）。</summary>
internal sealed class WebGmApi
{
    private sealed class WebGmException(string message) : Exception(message);

    private static readonly JsonSerializerOptions JsonOut = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly WebGmContext _ctx;
    private readonly Dictionary<uint, WebGmItem> _byId;

    static WebGmApi()
    {
        try { SQLitePCL.Batteries_V2.Init(); } catch { /* 已初始化时忽略 */ }
    }

    public WebGmApi(WebGmContext ctx)
    {
        _ctx = ctx;
        _byId = ctx.Catalog.ToDictionary(i => i.Id, i => i);
        ctx.CatalogById = _byId;
        EnsureEventMasterTable();
        EnsureEventGiftTable();
        EnsureEventChannelTable();
        EnsureEventWindowTable();
#if !VANILLA
        EnsureEventPotTable();
        EnsureKnightDuelTables(); // s209：活动 66 骑士源助力（dnf_knight_duel*）
        EnsureEventQualityTable(); // s211：活动 64 副本夺宝 / 65 深渊燃魂 六品质装备爆率（dnf_event_quality_rates）
        EnsureEventGodStatsTable(); // s252：活动 67 天界的神力 14 项角色面板属性赋能（dnf_event_god_stats）
        EnsureEventOnlineTable(); // s253：活动 29 累计在线有奖活动 六套奖励（dnf_event_online_rewards）
        EnsureEventGrowthTables(); // s254：活动 30 升级成长有礼活动（dnf_event_growth + dnf_event_growth_milestones + s255 基线进度表）
        EnsureEventProtectionFeeTable(); // s255：活动 57 消费陷阱与拍卖行的保护费（dnf_event_protection_fee）
        EnsureEventPartyClearTable(); // s256：活动 16 一个人怕孤单（dnf_event_party_clear / progress）
        EnsureEventMentorTable(); // s257：活动 24 师徒情深与恩断义绝（dnf_event_mentor）
        EnsureEventStubbornTable(); // s258：活动 29 层层阻力，寸步难行（dnf_event_stubborn）
        EnsureEventThiefLevelTables(); // s258：活动 43 暗夜使者升级活动 / 越战越勇（dnf_event_thief_level / progress）
        EnsureEventLuckyTables(); // s259：活动 69 谁是幸运儿？（dnf_event_lucky / lucky_state）
        EnsureEventApcDollTables(); // s259：活动 70 来自阿拉德的先辈们（dnf_event_apc_dolls / dnf_event_apc_items / apc_state）
        EnsureEventCosPartyTables(); // s260：活动 71 COS装扮狂欢节（dnf_event_cos_party / cos_counts / cos_progress）
        EnsureEventFivePotsTables(); // s260：活动 72 五罐朝贺（dnf_event_five_pots / five_pots_progress）
        EnsureEventDiligentTables(); // s261：活动 73 勤劳的你（dnf_event_diligent / diligent_progress）
        EnsureEventSeriaCareTables(); // s262：活动 76 赛丽亚的呵护（dnf_event_seria_care / seria_care_progress）
        EnsureEventPowerCardsTables(); // s263：活动 56 为了变强（dnf_event_power_cards / power_cards_progress）
        EnsureEventDressUpTables(); // s263：活动 49 开始注重打扮（dnf_event_dress_up / dress_up_progress）
        EnsureEventAmazingBoxTables(); // s264：活动 52 炽星魔盒的挑衅（dnf_event_amazing_box / amazing_box_progress）
        EnsureModSwitchTable(); // s284：WebGM MOD 开关（dnf_mod_switch，服务端选图/入图实时读取）
#endif
    }

    private static string Json(object value) => JsonSerializer.Serialize(value, JsonOut);

    public string Handle(string method, string path, string query, string body)
    {
        try
        {
            Dictionary<string, string> q = ParseQuery(query);
            if (method == "GET")
            {
                return path switch
                {
                    "/api/overview" => GetOverview(),
                    "/api/accounts" => GetAccounts(q),
                    "/api/characters" => GetCharacters(q),
                    "/api/character" => GetCharacter(q),
                    "/api/inventory" => GetInventory(q),
                    "/api/mail" => GetMail(q),
                    "/api/catalog" => GetCatalog(q),
                    "/api/catalog/meta" => GetCatalogMeta(),
                    "/api/sets" => GetSetsIndex(),
                    "/api/sets/detail" => GetSetDetail(q),
                    "/api/online" => GetOnline(),
                    "/api/events" => GetEvents(),
#if !VANILLA
                    "/api/events-ui" => GetEventsUi(),
                    "/api/knight-duel" => GetKnightDuel(),
                    "/api/mods" => GetMods(),
#endif
                    _ => Json(new { ok = false, error = "未知接口: " + path }),
                };
            }
            if (method == "POST")
            {
                return path switch
                {
                    "/api/register" => PostRegister(body), // 2026-12-28：云服务器模式，一键登录器远程注册账号（可带 GM 权限 + 初始点券）
                    "/api/offline/account" => PostOfflineAccount(body),
                    "/api/offline/character" => PostOfflineCharacter(body),
                    "/api/grant-item" => PostGrantItem(body),
                    "/api/grant-set" => PostGrantSet(body),
                    "/api/mail/delete" => PostMailDelete(body),
                    "/api/gm-command" => PostGmCommand(body),
                    "/api/set-gm" => PostSetGm(body),
                    "/api/backup" => PostBackup(),
                    "/api/shutdown-request" => PostShutdownRequest(),
                    "/api/event-set" => PostEventSet(body),
                    "/api/events-bulk" => PostEventsBulk(body),
                    "/api/events-master" => PostEventsMaster(body),
                    "/api/event-window" => PostEventWindow(body),
#if !VANILLA
                    "/api/knight-duel" => PostKnightDuel(body),
                    "/api/qol-guard" => PostQolGuard(body),
                    "/api/mod-set" => PostModSet(body),
#endif
                    _ => Json(new { ok = false, error = "未知接口: " + path }),
                };
            }
            return Json(new { ok = false, error = "不支持的请求方法" });
        }
        catch (WebGmException ex)
        {
            return Json(new { ok = false, error = ex.Message });
        }
        catch (Exception ex)
        {
            return Json(new { ok = false, error = ex.GetBaseException().Message });
        }
    }

    // ---------------- 基础工具 ----------------

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(query)) return d;
        foreach (string part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = eq >= 0 ? part[..eq] : part;
            string v = eq >= 0 ? part[(eq + 1)..] : string.Empty;
            d[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' '));
        }
        return d;
    }

    private static string QStr(Dictionary<string, string> q, string key, string def = "")
        => q.TryGetValue(key, out string? v) ? v : def;

    private static long QLong(Dictionary<string, string> q, string key, long def = 0)
        => q.TryGetValue(key, out string? v) && long.TryParse(v, out long n) ? n : def;

    private static JsonDocument ParseJson(string body)
    {
        try
        {
            var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                doc.Dispose();
                throw new WebGmException("请求体必须是 JSON 对象");
            }
            return doc;
        }
        catch (JsonException)
        {
            throw new WebGmException("请求体不是合法 JSON");
        }
    }

    private static long JLong(JsonElement obj, string name, long def = 0)
    {
        if (!obj.TryGetProperty(name, out var el)) return def;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)) return v;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long s)) return s;
        return def;
    }

    private static bool JHas(JsonElement obj, string name) => obj.TryGetProperty(name, out _);

    private SqliteConnection OpenDb()
    {
        if (!File.Exists(_ctx.DbPath))
            throw new WebGmException($"找不到存档数据库: {_ctx.DbPath}");
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _ctx.DbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = 8,
        };
        var con = new SqliteConnection(csb.ToString());
        con.Open();
        using var pragma = con.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout=8000;";
        pragma.ExecuteNonQuery();
        return con;
    }

    private long Scalar(string sql, params (string Name, object? Value)[] ps)
    {
        using var con = OpenDb();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        object? r = cmd.ExecuteScalar();
        return r is null or DBNull ? 0 : Convert.ToInt64(r);
    }

    private int Exec(string sql, params (string Name, object? Value)[] ps)
    {
        using var con = OpenDb();
        return Exec(con, sql, ps);
    }

    private static int Exec(SqliteConnection con, string sql, params (string Name, object? Value)[] ps)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteNonQuery();
    }

    private List<Dictionary<string, object?>> Query(string sql, params (string Name, object? Value)[] ps)
    {
        using var con = OpenDb();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        using var r = cmd.ExecuteReader();
        var rows = new List<Dictionary<string, object?>>();
        while (r.Read())
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < r.FieldCount; i++)
            {
                object v;
                if (r.IsDBNull(i)) v = null;
                else if (r.GetValue(i) is byte[] bytes) v = Convert.ToHexString(bytes);
                else v = r.GetValue(i);
                row[r.GetName(i)] = v;
            }
            rows.Add(row);
        }
        return rows;
    }

    private bool IsServerOnline(out List<WebGmProxy.OnlineCharacter> chars, out string error)
        => WebGmProxy.TryListOnline(_ctx, out chars, out error);

    private bool IsServerOnline()
    {
        if (!IsServerOnline(out _, out _)) return false;
        return true;
    }

    private void RequireOffline()
    {
        if (IsServerOnline(out _, out string err))
            throw new WebGmException("游戏服务端正在运行：数值/账号类直写已禁用。请先用「停止服务端」停服，或改用「在线角色」页的 GM 指令。");
        _ = err;
    }

    private string CreateBackup()
    {
        string dir = Path.Combine(_ctx.DataDir, "webgm-backups");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"webgm-{DateTime.Now:yyyyMMdd-HHmmss-fff}.sqlite");
        using (var con = OpenDb())
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "VACUUM INTO '" + path.Replace("'", "''") + "';";
            cmd.ExecuteNonQuery();
        }
        try
        {
            var files = new DirectoryInfo(dir).GetFiles("webgm-*.sqlite").OrderByDescending(f => f.Name).ToList();
            foreach (var old in files.Skip(30)) old.Delete();
        }
        catch { /* 清理旧备份失败不影响本次 */ }
        return path;
    }

    // ---------------- GET 接口 ----------------

    private string GetOverview()
    {
        bool online = IsServerOnline(out List<WebGmProxy.OnlineCharacter> onlineList, out string onlineErr);
        long accounts = 0, characters = 0;
        string dbError = string.Empty;
        try
        {
            accounts = Scalar("SELECT COUNT(*) FROM accounts;");
            characters = Scalar("SELECT COUNT(*) FROM characters;");
        }
        catch (Exception ex)
        {
            dbError = ex.Message;
        }
        int backups = 0;
        try
        {
            string dir = Path.Combine(_ctx.DataDir, "webgm-backups");
            if (Directory.Exists(dir)) backups = Directory.GetFiles(dir, "webgm-*.sqlite").Length;
        }
        catch { }
        long dbSize = 0;
        try { if (File.Exists(_ctx.DbPath)) dbSize = new FileInfo(_ctx.DbPath).Length; } catch { }
        long pvfSize = 0;
        try { if (File.Exists(_ctx.PvfPath)) pvfSize = new FileInfo(_ctx.PvfPath).Length; } catch { }

        return Json(new
        {
            ok = true,
            online,
            online_error = onlineErr,
            online_count = onlineList.Count,
            accounts,
            characters,
            catalog_count = _ctx.Catalog.Count,
            db_error = dbError,
            db_path = _ctx.DbPath,
            db_exists = File.Exists(_ctx.DbPath),
            db_size = dbSize,
            data_dir = _ctx.DataDir,
            pvf_path = _ctx.PvfPath,
            pvf_size = pvfSize,
            client_dir = _ctx.ClientDir,
            core_port = _ctx.CorePort,
            gm_control_port = _ctx.GmControlPort,
            web_port = _ctx.WebPort,
            backup_count = backups,
        });
    }

    private string GetAccounts(Dictionary<string, string> q)
    {
        string search = QStr(q, "q").Trim();
        var rows = Query(
            "SELECT a.account_id, a.account_name, a.gm_enabled, a.cera, a.created_at, a.last_login_at, " +
            "(SELECT COUNT(*) FROM characters c WHERE c.account_id=a.account_id) AS char_count " +
            "FROM accounts a WHERE ($1='' OR a.account_name LIKE '%'||$1||'%' OR CAST(a.account_id AS TEXT)=$1) " +
            "ORDER BY a.account_id LIMIT 500;",
            ("$1", search));
        return Json(new { ok = true, accounts = rows });
    }

    // ---------------- 2026-12-28（6号DBDS1227 云服务器部署）：一键登录器远程注册账号 ----------------
    // POST /api/register {"account":"xxx","password":"yyy","gm":true,"cera":1000000}
    // 口令哈希与 AccountPassword 同格式（PBKDF2-SHA256 60 万轮，$citris$ 前缀），新号直接写 accounts 表；
    // 与玩家注册口（7003，仅普通玩家 0 点券）区分：这里是服主/GM 在自己的远程一键登录器里建号，可带 GM 权限 + 初始点券。
    private string PostRegister(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        string account = root.TryGetProperty("account", out var ael) && ael.ValueKind == JsonValueKind.String ? (ael.GetString() ?? string.Empty).Trim() : string.Empty;
        string password = root.TryGetProperty("password", out var pel) && pel.ValueKind == JsonValueKind.String ? (pel.GetString() ?? string.Empty) : string.Empty;
        bool gm = root.TryGetProperty("gm", out var gel) && (gel.ValueKind == JsonValueKind.True || (gel.ValueKind == JsonValueKind.Number && gel.GetRawText() != "0"));
        long cera = JLong(root, "cera", 1_000_000);
        if (cera < 0) cera = 0;

        if (!Regex.IsMatch(account, "^[A-Za-z0-9_]{2,20}$"))
            throw new WebGmException("账号需为 2~20 位字母、数字或下划线");
        if (password.Length < 1 || password.Length > 32 || password.IndexOf('?') >= 0 || password.IndexOf(' ') >= 0)
            throw new WebGmException("密码长度需为 1~32 位，且不能包含 ? 或空格");
        if (!AccountPassword.HashAccountPassword(password, out string hashed))
            throw new WebGmException("口令加密失败");

        using var con = OpenDb();
        using (var check = con.CreateCommand())
        {
            check.CommandText = "SELECT 1 FROM accounts WHERE account_name=$n LIMIT 1;";
            check.Parameters.AddWithValue("$n", account);
            if (check.ExecuteScalar() != null) throw new WebGmException("账号已存在：" + account);
        }
        using (var ins = con.CreateCommand())
        {
            ins.CommandText = "INSERT INTO accounts(account_name,password,gm_enabled,cera) VALUES($n,$p,$g,$c); SELECT last_insert_rowid();";
            ins.Parameters.AddWithValue("$n", account);
            ins.Parameters.AddWithValue("$p", hashed);
            ins.Parameters.AddWithValue("$g", gm ? 1 : 0);
            ins.Parameters.AddWithValue("$c", cera);
            object? idObj = ins.ExecuteScalar();
            long id = idObj == null || idObj == DBNull.Value ? 0 : Convert.ToInt64(idObj);
            if (id <= 0) throw new WebGmException("注册写入失败");
            return Json(new { ok = true, account_id = id, account, gm = gm ? 1 : 0, cera, message = "注册成功" });
        }
    }

    private string GetCharacters(Dictionary<string, string> q)
    {
        long accountId = QLong(q, "account_id");
        string search = QStr(q, "q").Trim();
        var rows = Query(
            "SELECT c.character_id, c.account_id, a.account_name, c.slot_index, c.name, c.job, c.grow_type, c.awakening_type, c.level, " +
            "c.exp, c.gold, c.revival_coins, c.win_points, c.pvp_grade, c.used_fatigue, c.max_fatigue, c.skill_points, " +
            "c.expert_job, c.updated_at " +
            "FROM characters c JOIN accounts a ON a.account_id=c.account_id " +
            "WHERE ($1=0 OR c.account_id=$1) AND ($2='' OR c.name LIKE '%'||$2||'%' OR CAST(c.character_id AS TEXT)=$2) " +
            "ORDER BY c.character_id LIMIT 500;",
            ("$1", accountId), ("$2", search));
#if !VANILLA
        HashSet<long> qolGuards = LoadQolGuards();
#endif
        foreach (var row in rows)
        {
            int jobNum = row.TryGetValue("job", out object? jv) && jv is not null ? Convert.ToInt32(jv) : -1;
            int growNum = row.TryGetValue("grow_type", out object? gv) && gv is not null ? Convert.ToInt32(gv) : 0;
            int awkNum = row.TryGetValue("awakening_type", out object? av) && av is not null ? Convert.ToInt32(av) : 0;
            row["job_code"] = jobNum >= 0 && jobNum < JobCodesByIndex.Length ? JobCodesByIndex[jobNum] : string.Empty;
            row["job_base_label"] = jobNum >= 0 && jobNum < JobCodesByIndex.Length ? JobLabel(JobCodesByIndex[jobNum]) : jobNum.ToString(CultureInfo.InvariantCulture);
            // 职业全称要带转职/觉醒：阿修罗(一次觉醒·大暗黑天) 不能只说“鬼剑士”
            row["job_label"] = ResolveJobLabel(jobNum, growNum, awkNum);
            row["job_line"] = ResolveJobLine(jobNum, growNum, awkNum);
#if !VANILLA
            // 2026-12-21 phase12 OP·105度游戏管家：该角色是否已开启管家（决定游戏内 ~ 能否呼出内辅）
            long cidGuard = row.TryGetValue("character_id", out object? gid) && gid is not null ? Convert.ToInt64(gid) : 0;
            row["qol_guard"] = qolGuards.Contains(cidGuard);
#endif
        }
        return Json(new { ok = true, characters = rows });
    }

#if !VANILLA
    // ---------------- 2026-12-21 phase12 OP·105度游戏管家（内辅授权） ----------------

    private string QolGuardPath => Path.Combine(_ctx.DataDir, "qol_guard.json");

    private HashSet<long> LoadQolGuards()
    {
        var set = new HashSet<long>();
        try
        {
            string path = QolGuardPath;
            if (!File.Exists(path)) return set;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                JsonElement arr = default;
                bool found = doc.RootElement.TryGetProperty("Chars", out arr) || doc.RootElement.TryGetProperty("chars", out arr);
                if (found && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var el in arr.EnumerateArray())
                        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long id) && id > 0) set.Add(id);
                }
            }
        }
        catch { }
        return set;
    }

    private void SaveQolGuards(HashSet<long> set)
    {
        string path = QolGuardPath;
        string json = Json(new { Chars = set.OrderBy(x => x).ToArray() });
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

    private string PostQolGuard(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long charId = JLong(root, "character_id");
        if (charId <= 0) throw new WebGmException("缺少角色 ID");
        bool enabled = root.TryGetProperty("enabled", out var en) &&
                       (en.ValueKind == JsonValueKind.True || (en.ValueKind == JsonValueKind.Number && en.TryGetInt32(out int ev) && ev != 0));
        var set = LoadQolGuards();
        if (enabled) set.Add(charId); else set.Remove(charId);
        SaveQolGuards(set);
        Console.WriteLine($"[webgm] qol-guard character={charId} enabled={(enabled ? 1 : 0)} total={set.Count}");
        return Json(new { ok = true, character_id = charId, enabled = set.Contains(charId), count = set.Count });
    }

#endif

#if !VANILLA
    // ---------------- MOD 开关（dnf_mod_switch，服务端实时读取） ----------------

    private static readonly (string Key, string Name, string Description)[] ModCatalog =
    [
        (ModSwitches.ExtremeAltar, "极限祭坛（亡者峡谷）",
            "打开后，亡者峡谷选图界面出现「极限祭坛」地图；关闭后只保留死亡之塔与迷妄之塔。默认关闭，保持 ACT8 原版行为。"),
        (ModSwitches.GoblinKingdom, "哥布林王国（异次元裂缝）",
            "打开后，阿法利亚·异次元裂缝选图界面出现「哥布林王国」（副本 62，60 级）；关闭后隐藏且服务端拒绝入图。默认关闭。"),
        (ModSwitches.ActiveSkyCastle, "蠕动之城（异次元裂缝）",
            "打开后，阿法利亚·异次元裂缝选图界面出现「蠕动之城」（副本 63，60 级）；关闭后隐藏且服务端拒绝入图。默认关闭。"),
        (ModSwitches.RanjerusDogs, "兰蒂卢斯的鹰犬（异次元裂缝）",
            "打开后，阿法利亚·异次元裂缝选图界面出现「兰蒂卢斯的鹰犬」（副本 64，60 级）；关闭后隐藏且服务端拒绝入图。默认关闭。"),
        (ModSwitches.Noirpera, "诺伊佩拉（阿法利亚）",
            "打开后，阿法利亚·诺伊佩拉选图界面出现「诺伊佩拉」（副本 1502，53 级）；关闭后隐藏且服务端拒绝入图。默认关闭。"),
        (ModSwitches.GblHatchery, "GBL教孵化场（GBL与暴戾搜捕团）",
            "打开后，GBL与暴戾搜捕团选图界面出现「GBL教孵化场」（副本 112，47 级）；关闭后隐藏且服务端拒绝入图。默认关闭。"),
        (ModSwitches.Southerndale, "南部溪谷（GBL与暴戾搜捕团）",
            "打开后，GBL与暴戾搜捕团选图界面出现「南部溪谷」（副本 100，1 级）；关闭后隐藏且服务端拒绝入图。默认关闭。"),
        (ModSwitches.GrimLow, "暴戾搜捕团隐藏副本（诺斯玛尔·废案 101~103）",
            "s304：打开后，游戏内 E活动「GM 活动一览」→ 副本玩法 出现 3 条「隐藏副本 · 暴戾搜捕团」活动（外围营地 101 / 地下通道 102 / 秘密金库 103，31~37 级，ACT8 废案 Grim02~04），活动详情页点「进入副本」可直接进图；内辅第 5 页签「隐藏副本」同步可点。关闭后活动条目变「未开启」、按钮置灰并收回入口，服务端拒绝入图。默认关闭。"),
        (ModSwitches.GrimCave, "吞噬之穴（旧版南部溪谷 104）",
            "s310：打开后，游戏内 E活动「GM 活动一览」→ 副本玩法 出现「隐藏副本 · 吞噬之穴」活动（副本 104，旧版南部溪谷 grim01，31 级起，可切换 普通/冒险/勇士/王者/噩梦），活动详情页点「进入副本」可直接进图；关闭后活动条目变「未开启」、入口收回，服务端拒绝入图。默认关闭。"),
        (ModSwitches.OldSkyCastle, "旧天空之城 6 图（亚蒙/塞帕/奥申 上下层 105~109、113）",
            "s310：打开后，游戏内 E活动「GM 活动一览」→ 副本玩法 出现 6 条「隐藏副本 · 旧天空之城」活动（亚蒙下层 105 / 亚蒙上层 106 / 塞帕下层 107 / 塞帕上层 108 / 奥申下层 109 / 奥申上层 113，11~28 级起，旧版 Act2 天空之城废案地图，可切换 普通/冒险/勇士/王者/噩梦）；关闭后活动条目变「未开启」、入口收回，服务端拒绝入图。默认关闭。"),
    ];

    private void EnsureModSwitchTable()
    {
        Exec("CREATE TABLE IF NOT EXISTS dnf_mod_switch(" +
             "switch_key TEXT PRIMARY KEY," +
             "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN(0,1))," +
             "updated_at INTEGER NOT NULL DEFAULT 0);");
    }

    private string GetMods()
    {
        var states = new Dictionary<string, (bool Enabled, long UpdatedAt)>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Query("SELECT switch_key,enabled,updated_at FROM dnf_mod_switch;"))
        {
            string key = Convert.ToString(row.TryGetValue("switch_key", out var kv) ? kv : null) ?? string.Empty;
            if (key.Length == 0)
                continue;
            bool on = row.TryGetValue("enabled", out var ev) && ev is not null && Convert.ToInt64(ev) != 0;
            long ts = row.TryGetValue("updated_at", out var tv) && tv is not null ? Convert.ToInt64(tv) : 0;
            states[key] = (on, ts);
        }

        var list = new List<object>();
        foreach (var def in ModCatalog)
        {
            states.TryGetValue(def.Key, out var cur);
            list.Add(new
            {
                key = def.Key,
                name = def.Name,
                description = def.Description,
                enabled = cur.Enabled,
                updated_at = cur.UpdatedAt,
            });
        }
        return Json(new { ok = true, mods = list });
    }

    private string PostModSet(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        string key = root.TryGetProperty("key", out var kv) && kv.ValueKind == JsonValueKind.String
            ? kv.GetString() ?? string.Empty
            : string.Empty;
        if (key.Length == 0)
            throw new WebGmException("缺少 MOD 开关 key");
        if (!ModSwitches.IsKnown(key))
            throw new WebGmException("未知 MOD 开关: " + key);

        bool enabled = false;
        if (root.TryGetProperty("enabled", out var en))
        {
            if (en.ValueKind == JsonValueKind.True) enabled = true;
            else if (en.ValueKind == JsonValueKind.Number && en.TryGetInt32(out int n)) enabled = n != 0;
        }

        Exec("INSERT INTO dnf_mod_switch(switch_key,enabled,updated_at) " +
             "VALUES($key,$en,CAST(strftime('%s','now') AS INTEGER)) " +
             "ON CONFLICT(switch_key) DO UPDATE SET enabled=excluded.enabled,updated_at=excluded.updated_at;",
             ("$key", key), ("$en", enabled ? 1 : 0));
        Console.WriteLine($"[webgm] mod-switch key={key} enabled={(enabled ? 1 : 0)}");
        return Json(new { ok = true, key, enabled });
    }
#endif

    private string GetCharacter(Dictionary<string, string> q)
    {
        long id = QLong(q, "id");
        if (id <= 0) throw new WebGmException("缺少角色 ID");
        var rows = Query(
            "SELECT c.character_id, c.account_id, a.account_name, a.gm_enabled, a.cera, c.slot_index, c.name, c.job, " +
            "c.grow_type, c.awakening_type, c.level, c.exp, c.gold, c.revival_coins, c.win_points, c.pvp_grade, c.pvp_exp, " +
            "c.pvp_wins, c.pvp_losses, c.used_fatigue, c.max_fatigue, c.cumulative_fatigue, c.skill_points, c.skill_points2, " +
            "c.expert_job, c.expert_exp, c.max_hp, c.max_mp, c.strength, c.vitality, c.intelligence, c.spirit, " +
            "c.town_id, c.area_id, c.pos_x, c.pos_y, c.tutorial_completed, c.created_at, c.updated_at " +
            "FROM characters c JOIN accounts a ON a.account_id=c.account_id WHERE c.character_id=$1;",
            ("$1", id));
        if (rows.Count == 0) throw new WebGmException("角色不存在: " + id);
        {
            var row = rows[0];
            int jobNum = row.TryGetValue("job", out object? jv) && jv is not null ? Convert.ToInt32(jv) : -1;
            int growNum = row.TryGetValue("grow_type", out object? gv) && gv is not null ? Convert.ToInt32(gv) : 0;
            int awkNum = row.TryGetValue("awakening_type", out object? av) && av is not null ? Convert.ToInt32(av) : 0;
            row["job_code"] = jobNum >= 0 && jobNum < JobCodesByIndex.Length ? JobCodesByIndex[jobNum] : string.Empty;
            row["job_base_label"] = jobNum >= 0 && jobNum < JobCodesByIndex.Length ? JobLabel(JobCodesByIndex[jobNum]) : jobNum.ToString(CultureInfo.InvariantCulture);
            row["job_label"] = ResolveJobLabel(jobNum, growNum, awkNum);
            row["job_line"] = ResolveJobLine(jobNum, growNum, awkNum);
#if !VANILLA
            row["qol_guard"] = LoadQolGuards().Contains(id);
#endif
        }
        return Json(new { ok = true, character = rows[0] });
    }

    private string GetInventory(Dictionary<string, string> q)
    {
        long charId = QLong(q, "character_id");
        if (charId <= 0) throw new WebGmException("缺少角色 ID");
        var rows = Query(
            "SELECT item_space, slot_index, item_key, item_count, durability, enhance_type, enhance_value, sealed, expires_at " +
            "FROM character_items WHERE character_id=$1 ORDER BY item_space, slot_index LIMIT 2000;",
            ("$1", charId));
        var list = new List<object>(rows.Count);
        foreach (var r in rows)
        {
            uint key = (uint)Convert.ToInt64(r["item_key"] ?? 0L);
            _byId.TryGetValue(key, out WebGmItem? item);
            list.Add(new
            {
                space = r["item_space"],
                slot = r["slot_index"],
                item_id = key,
                name = item?.Name ?? "(未知物品)",
                kind = item?.Kind ?? string.Empty,
                count = r["item_count"],
                durability = r["durability"],
                enhance_type = r["enhance_type"],
                enhance_value = r["enhance_value"],
                sealed_flag = r["sealed"],
                expires_at = r["expires_at"],
            });
        }
        return Json(new { ok = true, character_id = charId, items = list });
    }

    private static string CleanType(string type) => type.Trim('[', ']', '`');

    /// <summary>PVF [equipment type] / [stackable type] → 中文类型名（未收录的回退原值）。</summary>
    private static readonly Dictionary<string, string> TypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        // 装备
        ["weapon"] = "武器", ["coat"] = "上衣", ["pants"] = "下装", ["shoes"] = "鞋", ["shoulder"] = "护肩", ["waist"] = "腰带",
        ["ring"] = "戒指", ["amulet"] = "项链", ["wrist"] = "手镯", ["title name"] = "称号", ["creature"] = "宠物",
        ["artifact red"] = "宠物装备·红", ["artifact blue"] = "宠物装备·蓝", ["artifact green"] = "宠物装备·绿",
        ["coat avatar"] = "时装·上衣", ["pants avatar"] = "时装·下装", ["shoes avatar"] = "时装·鞋", ["hair avatar"] = "时装·头发",
        ["hat avatar"] = "时装·帽子", ["breast avatar"] = "时装·胸部", ["face avatar"] = "时装·脸部", ["waist avatar"] = "时装·腰部",
        ["skin avatar"] = "时装·皮肤",
        // 道具
        ["recipe"] = "设计图", ["waste"] = "消耗品", ["avatar emblem"] = "装扮徽章", ["cera package"] = "商城礼包", ["material"] = "材料",
        ["quest"] = "任务物品", ["booster"] = "增益道具", ["etc"] = "杂项", ["upgradable legacy"] = "可升级传承",
        ["material expert job"] = "副职材料", ["enchant waste"] = "附魔材料", ["cera booster"] = "商城增益", ["throw"] = "投掷物",
        ["disguise"] = "变身道具", ["unlimited waste"] = "无限消耗品", ["avatar gift"] = "装扮礼包", ["booster random"] = "随机增益",
        ["expert town potion"] = "副职药水", ["stackable legacy"] = "传承·堆叠", ["set"] = "套装", ["legacy"] = "传承",
        ["global effect"] = "全局效果", ["unlimited etc"] = "无限杂项", ["random upgradable legacy"] = "随机可升级传承",
        ["contract"] = "契约", ["feed"] = "宠物饲料", ["random ss upgradable legacy"] = "随机史诗传承",
        ["quest receive"] = "任务领取", ["random goblin upgradable legacy"] = "随机传承",
    };

    private static string TypeLabel(string rawType) => TypeLabels.TryGetValue(CleanType(rawType), out string? label) ? label : CleanType(rawType);

    /// <summary>PVF [rarity] 品质标签：0 普通 / 1 高级 / 2 稀有 / 3 神器 / 4 史诗 / 5 勇者（-1 = 脚本未写，客户端按默认白名）。</summary>
    private static string RarityLabel(int rarity) => rarity switch
    {
        0 => "普通",
        1 => "高级",
        2 => "稀有",
        3 => "神器",
        4 => "史诗",
        5 => "勇者",
        _ => "普通（默认）",
    };

    /// <summary>客户端名称颜色色档名（0 白 / 1 蓝 / 2 紫 / 3 粉 / 4 金 / 5 红），用于品质筛选与统计。</summary>
    private static string ColorNameLabel(int color) => color switch
    {
        0 => "白色",
        1 => "蓝色",
        2 => "紫色",
        3 => "粉色",
        4 => "金色",
        5 => "红色",
        _ => "白色",
    };

    /// <summary>
    /// 装扮（9 个 avatar 部位）与宠物（[creature] 装备）在客户端走专用名称配色（DNF_rebuilt.exe 0x48b0b0 / 0x48af80）：
    /// 仅 [rarity] == 2 显示紫色 0xFFFF6BB3，其余（含未写 [rarity]）一律金色 0xFF00B1FF（RGB 255,177,0）；
    /// 不走通用 0 白 / 1 蓝配色。因此 7,236 件未写 [rarity] 的装扮在客户端是金色名字，不是白色。
    /// </summary>
    private static bool UsesSpecialNameColor(WebGmItem i) => i.Kind == "装扮" || (i.Kind == "装备" && i.Class == "宠物");

    /// <summary>名称配色规则：avatar（装扮）/ creature（宠物）/ rarity（其余装备与道具按 [rarity] 通用配色）。</summary>
    private static string ColorRuleOf(WebGmItem i) => i.Kind == "装扮" ? "avatar" : (i.Kind == "装备" && i.Class == "宠物" ? "creature" : "rarity");

    /// <summary>显示品质 = 客户端实际名称颜色色档（0 白 / 1 蓝 / 2 紫 / 3 粉 / 4 金 / 5 红）。</summary>
    private static int QualityOf(WebGmItem i)
    {
        if (UsesSpecialNameColor(i)) return i.Rarity == 2 ? 2 : 4;
        return i.Rarity >= 0 ? i.Rarity : 0;
    }
    private static bool QualityIsDefault(WebGmItem i) => i.Rarity < 0;
    private static string QualityLabelOf(WebGmItem i)
    {
        if (UsesSpecialNameColor(i)) return i.Rarity == 2 ? "紫色" : "金色";
        return i.Rarity >= 0 ? RarityLabel(i.Rarity) : "普通（默认）";
    }

    /// <summary>装扮品级（PVF [grade]）：1 普通装扮 / 2 高级装扮 / 3 稀有装扮 / 0 活动·初始装扮。</summary>
    private static string AvatarGradeLabel(int grade) => grade switch
    {
        1 => "普通装扮",
        2 => "高级装扮",
        3 => "稀有装扮",
        0 => "活动/初始装扮",
        _ => string.Empty,
    };

    // ---------------- 分类排序（下拉选项按语义顺序，而不是按数量乱排） ----------------

    private static readonly string[] KindOrderList = ["装备", "装扮", "道具"];
    private static readonly string[] ArmorSlotOrderList = ["上衣", "下装", "鞋", "护肩", "腰带"];
    private static readonly string[] WeaponOrderList = ["太刀", "巨剑", "光剑", "短剑", "钝器", "双剑", "匕首", "臂铠", "拳套", "手套", "爪", "东方棍", "左轮枪", "自动手枪", "步枪", "手弩", "手炮", "法杖", "魔杖", "手杖", "十字架", "念珠", "图腾", "镰刀", "战斧", "长矛", "长棍", "扫把", "其他"];
    private static readonly string[] ArmorOrderList = ["布甲", "皮甲", "轻甲", "重甲", "板甲", "其他"];
    private static readonly string[] AccessoryOrderList = ["戒指", "项链", "手镯"];
    private static readonly string[] ArtifactOrderList = ["红色", "蓝色", "绿色"];
    private static readonly Dictionary<string, string[]> ClassOrderByKind = new(StringComparer.Ordinal)
    {
        ["装备"] = ["武器", "防具", "首饰", "称号", "宠物", "宠物装备", "其他"],
        ["装扮"] = ["上衣", "下装", "帽子", "头发", "脸部", "胸部", "腰部", "鞋", "皮肤", "其他部位"],
        ["道具"] = ["消耗品", "材料", "卡片", "袖珍罐/魔盒", "设计图", "任务物品", "礼包/箱子", "徽章", "其他"],
    };

    private static int KindOrder(string kind)
    {
        int i = Array.IndexOf(KindOrderList, kind);
        return i >= 0 ? i : 99;
    }

    private static int ClassOrder(string kind, string cls)
    {
        if (ClassOrderByKind.TryGetValue(kind, out string[]? order))
        {
            int i = Array.IndexOf(order, cls);
            if (i >= 0) return i;
        }
        return 98;
    }

    private static int GroupOrder(string kind, string cls, string group)
    {
        string[]? order = cls switch
        {
            "武器" => WeaponOrderList,
            "防具" => ArmorOrderList,
            "首饰" => AccessoryOrderList,
            "宠物装备" => ArtifactOrderList,
            _ => null,
        };
        if (order is null) return 0;
        int i = Array.IndexOf(order, group);
        return i >= 0 ? i : 97;
    }

    private static int SlotOrder(string slot)
    {
        int i = Array.IndexOf(ArmorSlotOrderList, slot);
        return i >= 0 ? i : 98;
    }

    // ---------------- 穿戴限制（[minimum level] 穿戴等级 / [usable job] 适用职业） ----------------

    /// <summary>PVF [usable job] 职业代码 → 中文名（all=全职业；其余按角色表 job 0..6 顺序）。</summary>
    private static readonly (string Code, string Label)[] JobOptions =
    [
        ("all", "全职业"),
        ("swordman", "鬼剑士"),
        ("fighter", "格斗家"),
        ("gunner", "男神枪手"),
        ("at gunner", "女神枪手"),
        ("mage", "魔法师"),
        ("priest", "圣职者"),
        ("thief", "盗贼"),
    ];

    /// <summary>角色表 job 字段（0..6）→ PVF 职业代码（与 skill/*skill.lst 顺序一致）。</summary>
    private static readonly string[] JobCodesByIndex = ["swordman", "fighter", "gunner", "mage", "priest", "at gunner", "thief"];

    private static string JobLabel(string code)
    {
        foreach (var j in JobOptions)
            if (string.Equals(j.Code, code, StringComparison.OrdinalIgnoreCase)) return j.Label;
        return code;
    }

    // ---------------- 角色职业全称（转职 / 一次觉醒 / 二次觉醒） ----------------

    /// <summary>
    /// 角色表 job(0..6) → PVF character/character.chn.str「growtype_name_*」表里该基础职业的段首号：
    ///   鬼剑士 75（80 剑魂/85 鬼泣/90 狂战士/95 阿修罗）、格斗家 0、神枪手 25、魔法师 50、圣职者 100、暗夜使者 140。
    /// </summary>
    private static readonly int[] GrowTypeBaseByJob = [75, 0, 25, 50, 100, 125, 140];

    private Dictionary<string, string>? _growTypeNames;

    /// <summary>.chn.str 是 GBK(CP936) 中文；PvfReader.ReadText 按 CP949 解码会把中文读成韩文乱码，这里按 936 解码原始字节。</summary>
    private static readonly Lazy<Encoding> Gbk936 = new(() => Encoding.GetEncoding(936, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback));

    /// <summary>growtype_name_N → 名称（读自 PVF character/character.chn.str；「((待定」「未定」这类占位过滤掉）。</summary>
    private Dictionary<string, string> GrowTypeNames()
    {
        if (_growTypeNames is not null) return _growTypeNames;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var reader = new PvfReader(_ctx.PvfPath);
            if (reader.Ok)
            {
                string text = Gbk936.Value.GetString(reader.Read("character/character.chn.str"));
                foreach (string rawLine in text.Split('\n'))
                {
                    string line = rawLine.Trim();
                    int gt = line.IndexOf('>');
                    if (gt <= 0) continue;
                    string key = line[..gt].Trim();
                    if (!key.StartsWith("growtype_name_", StringComparison.Ordinal)) continue;
                    string val = line[(gt + 1)..].Trim();
                    if (val.Length == 0 || val.StartsWith("((", StringComparison.Ordinal) || val == "未定") continue;
                    map[key] = val;
                }
            }
        }
        catch { /* PVF 读不到名字表时退回基础职业名 */ }
        _growTypeNames = map;
        return map;
    }

    /// <summary>
    /// 角色职业全称：表结构为 base + 5*grow_type = 转职名，+1 = 一次觉醒名，+2 = 二次觉醒名（ACT8 均为「((待定」）。
    /// 例：WBTest(job=0 鬼剑士, grow=4 阿修罗, awakening=1) → 大暗黑天；NecTest(job=6 盗贼, grow=2) → 死灵术士。
    /// 觉醒名缺失（占位/未收录）时回退上一级名称，绝不退回基础职业名。
    /// </summary>
    private string ResolveJobLabel(int job, int grow, int awakening)
    {
        string baseLabel = job >= 0 && job < JobCodesByIndex.Length ? JobLabel(JobCodesByIndex[job]) : job.ToString(CultureInfo.InvariantCulture);
        if (grow <= 0 || job < 0 || job >= GrowTypeBaseByJob.Length) return baseLabel;
        var names = GrowTypeNames();
        int baseNo = GrowTypeBaseByJob[job];
        string? Name(int idx) => names.TryGetValue("growtype_name_" + idx.ToString(CultureInfo.InvariantCulture), out string? v) ? v : null;
        string? label = null;
        if (awakening > 0) label = Name(baseNo + 5 * grow + Math.Min(awakening, 2));
        label ??= Name(baseNo + 5 * grow);
        return label ?? baseLabel;
    }

    /// <summary>职业链路文本：鬼剑士 → 阿修罗 → 大暗黑天（只列已到达的层级）。</summary>
    private string ResolveJobLine(int job, int grow, int awakening)
    {
        var parts = new List<string>(3);
        if (job >= 0 && job < JobCodesByIndex.Length) parts.Add(JobLabel(JobCodesByIndex[job]));
        if (grow > 0 && job >= 0 && job < GrowTypeBaseByJob.Length)
        {
            var names = GrowTypeNames();
            int baseNo = GrowTypeBaseByJob[job];
            string? Name(int idx) => names.TryGetValue("growtype_name_" + idx.ToString(CultureInfo.InvariantCulture), out string? v) ? v : null;
            string? growName = Name(baseNo + 5 * grow);
            if (growName is not null) parts.Add(growName);
            if (awakening > 0)
            {
                string? awkName = Name(baseNo + 5 * grow + Math.Min(awakening, 2));
                if (awkName is not null && awkName != growName) parts.Add(awkName);
            }
        }
        return parts.Count > 0 ? string.Join(" → ", parts) : job.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>是否全职业通用（无 [usable job] 或含 [all]）。</summary>
    private static bool IsAllJobs(WebGmItem i) => i.Jobs.Count == 0 || i.Jobs.Contains("all");

    /// <summary>适用职业中文展示：装备 / 装扮 → 全职业 / 鬼剑士 / 鬼剑士·盗贼 …；道具 → 空串。</summary>
    private static string JobText(WebGmItem i)
    {
        if (i.Kind == "道具") return string.Empty;
        if (IsAllJobs(i)) return "全职业";
        return string.Join("·", i.Jobs.Select(JobLabel));
    }

    private static bool JobAllowed(WebGmItem i, string code) =>
        IsAllJobs(i) || i.Jobs.Contains(code, StringComparer.OrdinalIgnoreCase);

    // ---------------- 装备投放属性元数据（强化 / 增幅 / 品级） ----------------

    private sealed class AmplifyMeta
    {
        public int Type { get; init; }
        public string Label { get; init; } = string.Empty;
        /// <summary>该属性在游戏内的实际加成效果（用于界面备注）</summary>
        public string Effect { get; init; } = string.Empty;
        public uint BaseValue { get; init; }
        public float[] RarityWeight { get; init; } = [1f, 1f, 1f, 1f, 1f, 1f];
    }

    private List<AmplifyMeta>? _amplifyMeta;

    /// <summary>
    /// 增幅属性（异次元属性）名称：PVF etc/amplifyitem.etc 的 [option mapping table] 用旧标签表示四维——
    /// `[HP MAX]`=体力（60 版本称“生命力”，基础 +300 HP 上限）、`[MP MAX]`=精神（“魔力”，+300 MP 上限）、
    /// `[physical attack]`=力量（+5 物理攻击）、`[magical attack]`=智力（+5 魔法攻击），对应增幅书 1186/1187/1184/1185。
    /// </summary>
    private static string AmplifyLabel(string tag)
    {
        string t = tag.Trim().Trim('`');
        return t switch
        {
            "[HP MAX]" => "体力",
            "[MP MAX]" => "精神",
            "[physical attack]" => "力量",
            "[magical attack]" => "智力",
            _ => t.Trim('[', ']'),
        };
    }

    /// <summary>增幅属性在游戏内的实际效果说明（界面备注用）。</summary>
    private static string AmplifyEffect(string tag)
    {
        string t = tag.Trim().Trim('`');
        return t switch
        {
            "[HP MAX]" => "HP 上限",
            "[MP MAX]" => "MP 上限",
            "[physical attack]" => "物理攻击",
            "[magical attack]" => "魔法攻击",
            _ => t.Trim('[', ']'),
        };
    }

    /// <summary>下拉展示顺序：力量(3) → 智力(4) → 体力(1) → 精神(2)。</summary>
    private static int AmplifyOrder(int type) => type switch { 3 => 0, 4 => 1, 1 => 2, 2 => 3, _ => 9 };

    /// <summary>读取 etc/amplifyitem.etc 的增幅属性类型（1~4）、基础值与稀有度权重（与 invest-amplify 处理器同一套规则）。</summary>
    private List<AmplifyMeta> GetAmplifyMeta()
    {
        if (_amplifyMeta is not null) return _amplifyMeta;
        var list = new List<AmplifyMeta>();
        try
        {
            if (File.Exists(_ctx.PvfPath))
            {
                var reader = new PvfReader(_ctx.PvfPath);
                if (reader.Ok)
                {
                    string text = reader.ReadText("etc/amplifyitem.etc");
                    AmplifyRules rules = ItemAmplifyRules.ReadAmplifyRules(text);
                    if (rules.Valid)
                    {
                        var fields = ItemScriptSectionHelpers.ReadQuestFields(text);
                        var mapping = ItemScriptSectionHelpers.QuestValues(fields, "[option mapping table]");
                        for (int i = 0; i + 1 < mapping.Count; i += 2)
                        {
                            if (!uint.TryParse(mapping[i + 1], out uint type) || type == 0 || type > 4) continue;
                            if (!rules.BaseValue.TryGetValue(type, out uint baseValue)) continue;
                            if (list.Any(x => x.Type == (int)type)) continue;
                            list.Add(new AmplifyMeta
                            {
                                Type = (int)type,
                                Label = AmplifyLabel(mapping[i]),
                                Effect = AmplifyEffect(mapping[i]),
                                BaseValue = baseValue,
                                RarityWeight = rules.RarityWeight,
                            });
                        }
                    }
                }
            }
        }
        catch { /* 读取失败返回空表：前端只显示「无」 */ }
        list.Sort((a, b) => AmplifyOrder(a.Type).CompareTo(AmplifyOrder(b.Type)));
        _amplifyMeta = list;
        return list;
    }

    /// <summary>增幅类型编号 → 属性名（力量/智力/体力/精神）；PVF 未提供时回退到固定表。</summary>
    private string AmplifyLabelByType(int type)
    {
        foreach (var a in GetAmplifyMeta())
            if (a.Type == type) return a.Label;
        return type switch { 1 => "体力", 2 => "精神", 3 => "力量", 4 => "智力", _ => "#" + type };
    }

    private static readonly (string Value, string Label)[] QualityOptions =
    [
        ("default", "默认"), ("random", "随机"), ("lowest", "最下级"), ("lower", "下级"), ("middle", "中级"), ("upper", "上级"), ("top", "最上级"),
    ];

    private static string QualityLabel(string value)
    {
        foreach (var o in QualityOptions) if (o.Value == value) return o.Label;
        return value;
    }

    /// <summary>品级种子（31 位）：按客户端品级分档取代表值——最下级10% / 下级30% / 中级50% / 上级70% / 最上级90% 处（种子均匀分布于 [0, 2^31)）。</summary>
    private static long QualitySeedFor(string quality)
    {
        return quality switch
        {
            "lowest" => (long)(0.10 * int.MaxValue),
            "lower" => (long)(0.30 * int.MaxValue),
            "middle" => (long)(0.50 * int.MaxValue),
            "upper" => (long)(0.70 * int.MaxValue),
            "top" => (long)(0.90 * int.MaxValue),
            _ => -1,
        };
    }

    private string GetCatalog(Dictionary<string, string> q)
    {
        string search = QStr(q, "q").Trim();
        string kind = QStr(q, "kind").Trim();
        string cls = QStr(q, "cls").Trim();
        string group = QStr(q, "group").Trim();
        string slot = QStr(q, "slot").Trim();
        string type = QStr(q, "type").Trim(); // 兼容旧参数：PVF 原始类型 token
        string rarityRaw = QStr(q, "rarity").Trim();
        string job = QStr(q, "job").Trim().ToLowerInvariant();
        string lvl = QStr(q, "lvl").Trim().ToLowerInvariant();
        int? rarityFilter = null;
        bool rarityMissingOnly = false;
        if (rarityRaw.Length > 0)
        {
            if (rarityRaw is "-1" or "none" or "未标注") rarityMissingOnly = true;
            else if (int.TryParse(rarityRaw, out int rv) && rv >= 0) rarityFilter = rv;
        }
        int page = (int)Math.Max(1, QLong(q, "page", 1));
        int size = (int)Math.Clamp(QLong(q, "size", 50), 1, 200);

        // 每个筛选维度一条谓词（null = 未启用）。统计某个下拉的候选件数（facet）时跳过该维度自身条件：
        // 数字始终表示「在当前其他筛选条件下，选这个选项会有多少件」。
        const int SkipNone = -1, SkipKind = 0, SkipClass = 1, SkipGroup = 2, SkipSlot = 3, SkipRarity = 4, SkipJob = 5, SkipLevel = 6, SkipSearch = 7, SkipType = 8;
        string cleanType = CleanType(type);

        // 穿戴等级：仅筛装备 / 装扮（道具没有穿戴概念）；none = 脚本未标注 [minimum level]；其余为 "lo-hi" 区间或单值
        bool lvlNone = false;
        int lvlLo = 1, lvlHi = 999;
        if (lvl.Length > 0)
        {
            if (lvl is "none" or "unlimited" or "无" or "未标注") lvlNone = true;
            else
            {
                int dash = lvl.IndexOf('-');
                if (dash >= 0)
                {
                    string a = lvl[..dash], b = lvl[(dash + 1)..];
                    lvlLo = 1; lvlHi = 999;
                    if (a.Length > 0) int.TryParse(a, out lvlLo);
                    if (b.Length > 0) int.TryParse(b, out lvlHi);
                    if (lvlLo < 1) lvlLo = 1;
                    if (lvlHi < lvlLo) lvlHi = 999;
                }
                else if (int.TryParse(lvl, out int exact)) { lvlLo = exact; lvlHi = exact; }
                else lvl = string.Empty; // 非法等级值直接忽略
            }
        }

        // 搜索词直接命中品质名（史诗 / 稀有…）时按显示品质过滤；命中职业名时按适用职业过滤（装备 / 装扮）
        int labelRarity = search switch { "普通" => 0, "高级" => 1, "稀有" => 2, "神器" => 3, "史诗" => 4, "勇者" => 5, _ => int.MinValue };
        bool labelMissing = search is "未标注" or "默认";
        string? labelJob = null;
        if (search.Length > 0)
        {
            foreach (var j in JobOptions)
            {
                if (j.Label != search) continue;
                labelJob = j.Code;
                break;
            }
        }
        bool numeric = uint.TryParse(search, out uint num);
        string lower = search.ToLowerInvariant();

        var dims = new (int Id, Func<WebGmItem, bool>? F)[]
        {
            (SkipKind, kind.Length > 0 ? i => i.Kind == kind : null),
            (SkipClass, cls.Length > 0 ? i => i.Class == cls : null),
            (SkipGroup, group.Length > 0 ? i => i.Group == group : null),
            (SkipSlot, slot.Length > 0 ? i => i.Slot == slot : null),
            // 品质按客户端名称颜色：脚本没写 [rarity] 的按默认白名（普通）参与「普通」筛选
            (SkipRarity, rarityMissingOnly
                ? i => i.Rarity < 0
                : rarityFilter is int rf
                    ? i => QualityOf(i) == rf
                    : null),
            // 适用职业 / 穿戴等级：对装备与装扮生效（道具无此概念）
            (SkipJob, job.Length > 0
                ? (job == "all"
                    ? i => i.Kind != "道具" && IsAllJobs(i)
                    : i => i.Kind != "道具" && JobAllowed(i, job))
                : null),
            (SkipLevel, lvl.Length > 0
                ? (lvlNone
                    ? i => i.Kind != "道具" && i.MinLevel <= 0
                    : i => i.Kind != "道具" && i.MinLevel > 0 && i.MinLevel >= lvlLo && i.MinLevel <= lvlHi)
                : null),
            (SkipSearch, search.Length > 0
                ? i => i.Name.ToLowerInvariant().Contains(lower)
                    || (numeric && i.Id == num)
                    || i.Id.ToString().Contains(search)
                    || (labelMissing && i.Rarity < 0)
                    || (labelRarity != int.MinValue && ColorRuleOf(i) == "rarity" && QualityOf(i) == labelRarity)
                    || ColorNameLabel(QualityOf(i)) == search
                    || QualityLabelOf(i) == search
                    || i.Class == search
                    || i.Group == search
                    || i.Slot == search
                    || TypeLabel(i.Type) == search
                    || (i.Kind == "装扮" && AvatarGradeLabel(i.Grade) == search)
                    || (labelJob != null && i.Kind != "道具" && (labelJob == "all" ? IsAllJobs(i) : JobAllowed(i, labelJob)))
                : null),
            (SkipType, type.Length > 0 ? i => i.Type == type || CleanType(i.Type) == cleanType : null),
        };

        bool Pass(WebGmItem i, int skipId)
        {
            foreach (var d in dims)
            {
                if (d.Id == skipId || d.F is null) continue;
                if (!d.F(i)) return false;
            }
            return true;
        }

        var filtered = new List<WebGmItem>();
        foreach (WebGmItem it in _ctx.Catalog)
            if (Pass(it, SkipNone)) filtered.Add(it);
        // s199：?lottery=1 筛「一切有随机性开启的消耗品」（activity 12 关键词下拉用：土罐的袖珍罐等袖珍罐 / 炽星魔盒等魔盒 / 随机盒）
        if (QStr(q, "lottery") == "1")
            filtered.RemoveAll(i => !IsRandomOpenLotteryType(i.Type));
        int total = filtered.Count;
        int pages = Math.Max(1, (total + size - 1) / size);
        if (page > pages) page = pages;
        var slice = filtered.Skip((page - 1) * size).Take(size).Select(i => new
        {
            id = i.Id,
            name = i.Name,
            kind = i.Kind,
            cls = i.Class,
            slot = i.Slot,
            group = i.Group,
            type = CleanType(i.Type),
            type_label = TypeLabel(i.Type),
            rarity = QualityOf(i),
            rarity_label = QualityLabelOf(i),
            color_label = ColorNameLabel(QualityOf(i)),
            color_rule = ColorRuleOf(i),
            rarity_raw = i.Rarity,
            rarity_default = QualityIsDefault(i),
            grade = i.Grade,
            avatar_grade_label = i.Kind == "装扮" ? AvatarGradeLabel(i.Grade) : string.Empty,
            min_level = i.MinLevel,
            jobs = i.Jobs,
            job_text = JobText(i),
            stackable = i.Stackable,
            stack_limit = i.StackLimit,
            space = i.Space,
            durability = i.Durability,
            lottery = IsRandomOpenLotteryType(i.Type),
        }).ToList();

        // ---- 分面（facet）计数：每个下拉各选项 = 其余条件全生效、仅忽略自身维度时的匹配件数（0 件由前端隐藏） ----
        var fKinds = _ctx.Catalog.Where(i => Pass(i, SkipKind))
            .GroupBy(i => i.Kind)
            .Select(g => new { kind = g.Key, count = g.Count() })
            .OrderBy(k => KindOrder(k.kind))
            .ToList();
        var fClasses = _ctx.Catalog.Where(i => Pass(i, SkipClass) && i.Class.Length > 0)
            .GroupBy(i => new { i.Kind, i.Class })
            .Select(g => new { kind = g.Key.Kind, cls = g.Key.Class, label = g.Key.Class, count = g.Count() })
            .OrderBy(x => KindOrder(x.kind)).ThenBy(x => ClassOrder(x.kind, x.cls))
            .ToList();
        var fGroups = _ctx.Catalog.Where(i => Pass(i, SkipGroup) && i.Group.Length > 0)
            .GroupBy(i => new { i.Kind, i.Class, i.Group })
            .Select(g => new { kind = g.Key.Kind, cls = g.Key.Class, group = g.Key.Group, label = g.Key.Group, count = g.Count() })
            .OrderBy(x => KindOrder(x.kind)).ThenBy(x => ClassOrder(x.kind, x.cls)).ThenBy(x => GroupOrder(x.kind, x.cls, x.group))
            .ToList();
        var fSlots = _ctx.Catalog.Where(i => Pass(i, SkipSlot) && i.Slot.Length > 0)
            .GroupBy(i => new { i.Kind, i.Class, i.Slot })
            .Select(g => new { kind = g.Key.Kind, cls = g.Key.Class, slot = g.Key.Slot, label = g.Key.Slot, count = g.Count() })
            .OrderBy(x => SlotOrder(x.slot))
            .ToList();
        var fRarityPool = new List<WebGmItem>();
        foreach (WebGmItem it in _ctx.Catalog)
            if (Pass(it, SkipRarity)) fRarityPool.Add(it);
        var fRarities = new List<object>();
        foreach (int rv in new[] { 0, 1, 2, 3, 4, 5 })
        {
            int cnt = fRarityPool.Count(i => QualityOf(i) == rv);
            fRarities.Add(new { value = rv, label = ColorNameLabel(rv), count = cnt });
        }
        var equipAll = _ctx.Catalog.Where(i => i.Kind != "道具").ToList();
        var fJobs = new List<object>();
        foreach (var j in JobOptions)
        {
            int cnt = j.Code == "all"
                ? equipAll.Count(i => Pass(i, SkipJob) && IsAllJobs(i))
                : equipAll.Count(i => Pass(i, SkipJob) && JobAllowed(i, j.Code));
            fJobs.Add(new { value = j.Code, label = j.Label, count = cnt });
        }
        int fMaxLevel = equipAll.Where(i => i.MinLevel > 0).Select(i => i.MinLevel).DefaultIfEmpty(0).Max();
        var fLevels = new List<object>();
        for (int lo = 1; lo <= fMaxLevel; lo += 10)
        {
            int hi = Math.Min(fMaxLevel, lo + 9);
            int cnt = equipAll.Count(i => Pass(i, SkipLevel) && i.MinLevel >= lo && i.MinLevel <= hi);
            fLevels.Add(new { value = $"{lo}-{hi}", label = lo == hi ? $"{lo} 级" : $"{lo}~{hi} 级", count = cnt });
        }
        int fNoLevel = equipAll.Count(i => Pass(i, SkipLevel) && i.MinLevel <= 0);
        fLevels.Add(new { value = "none", label = "未标注（无限制）", count = fNoLevel });

        var facets = new
        {
            kinds = fKinds,
            classes = fClasses,
            groups = fGroups,
            slots = fSlots,
            rarities = fRarities,
            jobs = fJobs,
            levels = fLevels,
        };

        return Json(new { ok = true, total, page, pages, size, items = slice, facets });
    }

    private string GetCatalogMeta()
    {
        var kinds = _ctx.Catalog.GroupBy(i => i.Kind)
            .Select(g => new { kind = g.Key, count = g.Count() })
            .OrderBy(k => KindOrder(k.kind))
            .ToList();
        var classes = _ctx.Catalog.Where(i => i.Class.Length > 0)
            .GroupBy(i => new { i.Kind, i.Class })
            .Select(g => new { kind = g.Key.Kind, cls = g.Key.Class, label = g.Key.Class, count = g.Count() })
            .OrderBy(x => KindOrder(x.kind)).ThenBy(x => ClassOrder(x.kind, x.cls))
            .ToList();
        var groups = _ctx.Catalog.Where(i => i.Group.Length > 0)
            .GroupBy(i => new { i.Kind, i.Class, i.Group })
            .Select(g => new { kind = g.Key.Kind, cls = g.Key.Class, group = g.Key.Group, label = g.Key.Group, count = g.Count() })
            .OrderBy(x => KindOrder(x.kind)).ThenBy(x => ClassOrder(x.kind, x.cls)).ThenBy(x => GroupOrder(x.kind, x.cls, x.group))
            .ToList();
        var slots = _ctx.Catalog.Where(i => i.Slot.Length > 0)
            .GroupBy(i => new { i.Kind, i.Class, i.Slot })
            .Select(g => new { kind = g.Key.Kind, cls = g.Key.Class, slot = g.Key.Slot, label = g.Key.Slot, count = g.Count() })
            .OrderBy(x => SlotOrder(x.slot))
            .ToList();
        var rarities = new List<object>();
        foreach (int rv in new[] { 0, 1, 2, 3, 4, 5 })
        {
            int count = _ctx.Catalog.Count(i => QualityOf(i) == rv);
            if (count > 0) rarities.Add(new { value = rv, label = ColorNameLabel(rv), count = count });
        }
        int rarityMissing = _ctx.Catalog.Count(i => i.Rarity < 0);
        // 适用职业（装备 + 装扮）：all=全职业通用数量；其余=该职业可用数量（含通用）
        var equip = _ctx.Catalog.Where(i => i.Kind != "道具").ToList();
        var jobs = new List<object>();
        foreach (var j in JobOptions)
        {
            int count = j.Code == "all"
                ? equip.Count(IsAllJobs)
                : equip.Count(i => JobAllowed(i, j.Code));
            if (count > 0) jobs.Add(new { value = j.Code, label = j.Label, count = count });
        }
        // 穿戴等级区间（装备 + 装扮：10 级一档 + 未标注）
        int maxLevel = equip.Where(i => i.MinLevel > 0).Select(i => i.MinLevel).DefaultIfEmpty(0).Max();
        var levels = new List<object>();
        for (int lo = 1; lo <= maxLevel; lo += 10)
        {
            int hi = Math.Min(maxLevel, lo + 9);
            int cnt = equip.Count(i => i.MinLevel >= lo && i.MinLevel <= hi);
            if (cnt > 0) levels.Add(new { value = $"{lo}-{hi}", label = lo == hi ? $"{lo} 级" : $"{lo}~{hi} 级", count = cnt });
        }
        int noLevel = equip.Count(i => i.MinLevel <= 0);
        if (noLevel > 0) levels.Add(new { value = "none", label = "未标注（无限制）", count = noLevel });
        var amplifyTypes = GetAmplifyMeta().Select(a => new { value = a.Type, label = a.Label, effect = a.Effect, base_value = a.BaseValue }).ToList();
        var qualities = QualityOptions.Select(o => new { value = o.Value, label = o.Label }).ToList();
        return Json(new
        {
            ok = true,
            total = _ctx.Catalog.Count,
            kinds,
            classes,
            groups,
            slots,
            rarities,
            rarity_missing = rarityMissing,
            jobs,
            levels,
            max_level = maxLevel,
            amplify_types = amplifyTypes,
            qualities,
            max_reinforce = 31,
            sets_count = GetSets().Count,
        });
    }

    // ---------------- 套装图鉴（PVF [set name] / [set item]） ----------------

    private sealed class WebGmSetInfo
    {
        public string Name { get; init; } = string.Empty;
        public List<WebGmItem> Items { get; } = [];
    }

    private List<WebGmSetInfo>? _sets;

    /// <summary>从物品目录聚合套装：按 [set name] 解析后的名称分组，成员取各脚本 [set item] 列表的并集（含自身）。</summary>
    private List<WebGmSetInfo> GetSets()
    {
        if (_sets is not null) return _sets;
        var map = new Dictionary<string, (WebGmSetInfo Info, HashSet<uint> Ids)>(StringComparer.Ordinal);
        foreach (var it in _ctx.Catalog)
        {
            if (it.Kind == "道具" || string.IsNullOrEmpty(it.SetName)) continue;
            if (!map.TryGetValue(it.SetName, out var entry))
            {
                entry = (new WebGmSetInfo { Name = it.SetName }, new HashSet<uint>());
                map[it.SetName] = entry;
            }
            entry.Ids.Add(it.Id);
            foreach (uint sid in it.SetItems) entry.Ids.Add(sid);
        }
        var list = new List<WebGmSetInfo>(map.Count);
        foreach (var entry in map.Values)
        {
            var set = entry.Info;
            foreach (uint sid in entry.Ids)
            {
                if (_byId.TryGetValue(sid, out WebGmItem? member) && member.Kind != "道具")
                    set.Items.Add(member);
            }
            set.Items.Sort((a, b) => a.Id.CompareTo(b.Id));
            if (set.Items.Count > 0) list.Add(set);
        }
        list.Sort((a, b) =>
        {
            int c = b.Items.Count.CompareTo(a.Items.Count);
            return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
        });
        _sets = list;
        return list;
    }

    /// <summary>套装内容摘要：如「防具 · 重甲 · 上衣/下装/鞋/护肩/腰带」「武器 · 太刀/巨剑」「装扮 · 帽子/上衣/…」「首饰 · 戒指/项链/手镯」。</summary>
    private static string SetPieceText(WebGmSetInfo s)
    {
        var items = s.Items;
        static string Join(IEnumerable<string> xs, int max)
        {
            var list = xs.Where(x => x.Length > 0).Distinct().ToList();
            return list.Count <= max ? string.Join("/", list) : string.Join("/", list.Take(max)) + "…";
        }
        bool allAvatar = items.All(i => i.Kind == "装扮");
        if (allAvatar) return "装扮 · " + Join(items.Select(i => i.Class), 9);
        var classes = items.Select(i => i.Class).Distinct().ToList();
        if (classes.Count == 1)
        {
            string c = classes[0];
            if (c is "武器" or "首饰" or "宠物装备") return c + " · " + Join(items.Select(i => i.Group), 6);
            if (c == "防具")
            {
                var mats = items.Select(i => i.Group).Distinct().ToList();
                return (mats.Count == 1 && mats[0].Length > 0 ? mats[0] + " · " : string.Empty) + Join(items.Select(i => i.Slot), 5);
            }
            return c;
        }
        return Join(items.Select(i => i.Class), 5);
    }

    /// <summary>套装适用职业摘要：全职业 / 鬼剑士 / 鬼剑士/盗贼（含通用装时忽略通用仅列专属职业）。</summary>
    private static string SetJobText(WebGmSetInfo s)
    {
        var labels = s.Items.Select(JobText).Where(t => t.Length > 0).Distinct().ToList();
        var specific = labels.Where(t => t != "全职业").ToList();
        if (specific.Count == 0) return labels.Count > 0 ? "全职业" : string.Empty;
        return string.Join("/", specific);
    }

    private string GetSetsIndex()
    {
        var list = GetSets();
        var sets = list.Select(s =>
        {
            int lvMin = int.MaxValue, lvMax = 0;
            int rarityMax = -2;
            foreach (var i in s.Items)
            {
                if (i.MinLevel > 0) { if (i.MinLevel < lvMin) lvMin = i.MinLevel; if (i.MinLevel > lvMax) lvMax = i.MinLevel; }
                if (i.Rarity > rarityMax) rarityMax = i.Rarity;
            }
            bool noLevel = lvMax == 0;
            string levelText = noLevel ? "无限制" : (lvMin == lvMax ? $"Lv.{lvMin}" : $"Lv.{lvMin}~{lvMax}");
            return new
            {
                name = s.Name,
                count = s.Items.Count,
                pieces = SetPieceText(s),
                jobs = SetJobText(s),
                level_text = levelText,
                lvl_min = noLevel ? 0 : lvMin,
                lvl_max = noLevel ? 0 : lvMax,
                rarity = rarityMax < 0 ? 0 : rarityMax,
                rarity_label = RarityLabel(rarityMax < 0 ? 0 : rarityMax),
                sample_id = s.Items[0].Id,
            };
        }).ToList();
        return Json(new { ok = true, total = sets.Count, sets });
    }

    private string GetSetDetail(Dictionary<string, string> q)
    {
        string name = QStr(q, "name").Trim();
        if (name.Length == 0) throw new WebGmException("缺少套装名");
        var set = GetSets().FirstOrDefault(s => s.Name == name);
        if (set is null) throw new WebGmException("套装不存在: " + name);
        var items = set.Items.Select(i => new
        {
            id = i.Id,
            name = i.Name,
            kind = i.Kind,
            cls = i.Class,
            slot = i.Slot,
            type = CleanType(i.Type),
            type_label = TypeLabel(i.Type),
            group = i.Group,
            rarity = QualityOf(i),
            rarity_label = QualityLabelOf(i),
            color_label = ColorNameLabel(QualityOf(i)),
            color_rule = ColorRuleOf(i),
            rarity_raw = i.Rarity,
            rarity_default = QualityIsDefault(i),
            grade = i.Grade,
            avatar_grade_label = i.Kind == "装扮" ? AvatarGradeLabel(i.Grade) : string.Empty,
            min_level = i.MinLevel,
            jobs = i.Jobs,
            job_text = JobText(i),
            stackable = i.Stackable,
            stack_limit = i.StackLimit,
            space = i.Space,
        });
        return Json(new
        {
            ok = true,
            name = set.Name,
            count = set.Items.Count,
            pieces = SetPieceText(set),
            jobs = SetJobText(set),
            items,
        });
    }

    private string GetOnline()
    {
        bool online = IsServerOnline(out List<WebGmProxy.OnlineCharacter> list, out string err);
        List<object> chars = online
            ? list.Select(c => (object)new { account_id = c.AccountId, character_id = c.CharacterId, name = c.Name, level = c.Level, session_id = c.SessionId, enabled = c.Enabled }).ToList()
            : new List<object>();
        return Json(new
        {
            ok = true,
            online,
            error = online ? string.Empty : err,
            port = _ctx.GmControlPort,
            characters = chars,
        });
    }

    // ---------------- POST 接口 ----------------

    private string PostOfflineAccount(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long accountId = JLong(root, "account_id");
        if (accountId <= 0) throw new WebGmException("缺少账号 ID");
        bool hasCera = JHas(root, "cera");
        bool hasGm = JHas(root, "gm_enabled");
        if (!hasCera && !hasGm) throw new WebGmException("没有要修改的字段");
        long cera = JLong(root, "cera");
        bool gm = root.TryGetProperty("gm_enabled", out var gmEl) && (gmEl.ValueKind == JsonValueKind.True || (gmEl.ValueKind == JsonValueKind.Number && gmEl.GetInt32() != 0));
        if (hasCera && (cera < 0 || cera > int.MaxValue)) throw new WebGmException("点券范围需为 0 ~ 2147483647");

        RequireOffline();
        long exists = Scalar("SELECT COUNT(*) FROM accounts WHERE account_id=$1;", ("$1", accountId));
        if (exists == 0) throw new WebGmException("账号不存在: " + accountId);
        string backup = CreateBackup();
        using (var con = OpenDb())
        using (var tx = con.BeginTransaction())
        {
            if (hasCera)
                Exec(con, "UPDATE accounts SET cera=$2 WHERE account_id=$1;", ("$1", accountId), ("$2", cera));
            if (hasGm)
                Exec(con, "UPDATE accounts SET gm_enabled=$2 WHERE account_id=$1;", ("$1", accountId), ("$2", gm ? 1 : 0));
            tx.Commit();
        }
        return Json(new { ok = true, account_id = accountId, backup, message = "账号数据已保存（服务端未运行时修改）；重新启动服务端后生效。" });
    }

    private string PostOfflineCharacter(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long charId = JLong(root, "character_id");
        if (charId <= 0) throw new WebGmException("缺少角色 ID");

        var sets = new List<string>();
        var ps = new List<(string, object?)> { ("$1", charId) };
        int idx = 2;
        void Add(string col, string jsonName, long max)
        {
            if (!JHas(root, jsonName)) return;
            long v = JLong(root, jsonName);
            if (v < 0 || v > max) throw new WebGmException($"{jsonName} 范围需为 0 ~ {max}");
            sets.Add($"{col}=${idx}");
            ps.Add(($"${idx}", v));
            idx++;
        }
        Add("gold", "gold", int.MaxValue);
        Add("revival_coins", "revival_coins", int.MaxValue);
        Add("win_points", "win_points", int.MaxValue);
        if (sets.Count == 0) throw new WebGmException("没有要修改的字段");

        RequireOffline();
        long exists = Scalar("SELECT COUNT(*) FROM characters WHERE character_id=$1;", ("$1", charId));
        if (exists == 0) throw new WebGmException("角色不存在: " + charId);
        string backup = CreateBackup();
        using (var con = OpenDb())
        using (var tx = con.BeginTransaction())
        {
            Exec(con, $"UPDATE characters SET {string.Join(", ", sets)}, updated_at=CURRENT_TIMESTAMP WHERE character_id=$1;", ps.ToArray());
            tx.Commit();
        }
        return Json(new { ok = true, character_id = charId, backup, message = "角色数值已保存（服务端未运行时修改）；启动服务端并选角后生效。" });
    }

    /// <summary>整套发放：把某个 [set name] 套装的全部成员各发 1 件到角色邮箱（不设强化/增幅/品级，纯装备原样）。</summary>
    private string PostGrantSet(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long charId = JLong(root, "character_id");
        string name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String ? (nEl.GetString() ?? string.Empty).Trim() : string.Empty;
        if (charId <= 0) throw new WebGmException("缺少角色 ID");
        if (name.Length == 0) throw new WebGmException("缺少套装名");
        var set = GetSets().FirstOrDefault(s => s.Name == name);
        if (set is null) throw new WebGmException("套装不存在: " + name);

        var chr = Query("SELECT c.character_id, c.name AS character_name FROM characters c WHERE c.character_id=$1;", ("$1", charId));
        if (chr.Count == 0) throw new WebGmException("角色不存在: " + charId);
        string charName = Convert.ToString(chr[0]["character_name"]) ?? string.Empty;

        var mailIds = new List<long>(set.Items.Count);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        using (var con = OpenDb())
        using (var tx = con.BeginTransaction())
        {
            int idx = 0;
            foreach (var item in set.Items)
            {
                idx++;
                string sourceKey = "webgm:" + Guid.NewGuid().ToString("N");
                using var cmd = con.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    "INSERT INTO character_mail(character_id,auction_id,reason,source_key,sender,subject,body,gold,item,count,space," +
                    "durability,enhance_type,enhance_value,sealed,attr,expires_at,creature_uid,enchant_card,quality_seed,avatar_sockets," +
                    "created_at,mail_group) VALUES($1,NULL,0,$2,$3,$4,$5,0,$6,$7,$8,$9,$10,$11,0,$12,0,0,0,$13,$14,$15,0); SELECT last_insert_rowid();";
                cmd.Parameters.AddWithValue("$1", charId);
                cmd.Parameters.AddWithValue("$2", sourceKey);
                cmd.Parameters.AddWithValue("$3", "WebGM");
                cmd.Parameters.AddWithValue("$4", $"GM 整套发放 {idx}/{set.Items.Count}");
                cmd.Parameters.AddWithValue("$5", $"网页 GM 整套发放：{set.Name}（{idx}/{set.Items.Count}）：{item.Name}");
                cmd.Parameters.AddWithValue("$6", (long)item.Id);
                cmd.Parameters.AddWithValue("$7", 1L);
                cmd.Parameters.AddWithValue("$8", (long)item.Space);
                cmd.Parameters.AddWithValue("$9", (long)item.Durability);
                cmd.Parameters.AddWithValue("$10", 0L);
                cmd.Parameters.AddWithValue("$11", 0L);
                cmd.Parameters.AddWithValue("$12", 0L);
                cmd.Parameters.AddWithValue("$13", -1L);
                cmd.Parameters.AddWithValue("$14", new byte[30]);
                cmd.Parameters.AddWithValue("$15", now);
                mailIds.Add(Convert.ToInt64(cmd.ExecuteScalar()));
            }
            tx.Commit();
        }
        string range = mailIds.Count == 1 ? $"#{mailIds[0]}" : $"#{mailIds[0]} ~ #{mailIds[^1]}";
        return Json(new
        {
            ok = true,
            set_name = set.Name,
            count = set.Items.Count,
            mail_ids = mailIds,
            character_id = charId,
            character_name = charName,
            message = $"已将套装「{set.Name}」共 {set.Items.Count} 件投入 {charName} 的邮箱（邮件 {range}）。回到游戏打开邮箱领取（列表未刷新可关闭重开邮箱或重新选角）。",
        });
    }

    private string PostGrantItem(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long charId = JLong(root, "character_id");
        long itemId = JLong(root, "item_id");
        long count = JLong(root, "count", 1);
        long reinforceRaw = JLong(root, "reinforce", 0);
        long amplifyType = JLong(root, "amplify_type", 0);
        string quality = "default";
        if (root.TryGetProperty("quality", out var qEl) && qEl.ValueKind == JsonValueKind.String)
            quality = (qEl.GetString() ?? "default").Trim().ToLowerInvariant();
        if (charId <= 0) throw new WebGmException("缺少角色 ID");
        if (itemId <= 0 || itemId > uint.MaxValue) throw new WebGmException("物品 ID 无效");
        if (!_byId.TryGetValue((uint)itemId, out WebGmItem? item)) throw new WebGmException($"物品目录中没有 ID {itemId}");
        if (count <= 0) throw new WebGmException("数量必须大于 0");
        if (!item.Stackable && count != 1) throw new WebGmException("非堆叠物品（装备/时装等）一次只能发放 1 件");
        if (item.Stackable && count > item.StackLimit) throw new WebGmException($"数量超过叠加上限 {item.StackLimit}");

        // ---- 装备投放属性：强化(+0~+31) / 增幅属性(1~4) / 品级 ----
        if (reinforceRaw < 0 || reinforceRaw > 31) throw new WebGmException("强化等级范围需为 0 ~ 31（0 = 无）");
        if (amplifyType < 0 || amplifyType > 4) throw new WebGmException("增幅属性无效（0 无 / 1~4）");
        if (!QualityOptions.Any(o => o.Value == quality)) throw new WebGmException("品级参数无效");
        bool hasEquipOptions = reinforceRaw != 0 || amplifyType != 0 || quality != "default";
        // 可强化/增幅/调品级的装备：武器、防具、首饰（装扮 / 称号 / 宠物 / 宠物装备 / 道具均不参与）
        bool upgradable = item.Kind == "装备" && item.Class is "武器" or "防具" or "首饰";
        if (hasEquipOptions && !upgradable)
            throw new WebGmException("强化 / 增幅 / 品级只能用于武器、防具、首饰类装备");

        List<AmplifyMeta> amplifyMeta = [];
        int enhanceType = 0;
        long enhanceValue = 0;
        int attr = 0;
        long qualitySeed = -1;
        string optionText = string.Empty;
        if (upgradable && hasEquipOptions)
        {
            attr = (int)reinforceRaw; // ItemAttr 低 5 位 = 强化/增幅等级（高位 封装次数=0）
            if (amplifyType > 0)
            {
                amplifyMeta = GetAmplifyMeta();
                AmplifyMeta? opt = amplifyMeta.FirstOrDefault(a => a.Type == amplifyType);
                if (opt is null) throw new WebGmException("当前 PVF 的增幅规则中没有该属性类型");
                float weight = item.Rarity >= 0 && item.Rarity < opt.RarityWeight.Length ? opt.RarityWeight[item.Rarity] : 1f;
                float val = opt.BaseValue * weight;
                if (!float.IsFinite(val) || val < 0 || val > ushort.MaxValue) throw new WebGmException("增幅属性数值超出范围");
                enhanceType = (int)amplifyType;
                enhanceValue = (ushort)val;
            }
            qualitySeed = quality == "random" ? ItemQualityRules.NewEquipmentQualitySeed() : QualitySeedFor(quality);

            var parts = new List<string>();
            if (reinforceRaw > 0) parts.Add($"{(amplifyType > 0 ? "增幅" : "强化")} +{reinforceRaw}");
            if (amplifyType > 0)
            {
                AmplifyMeta? opt = amplifyMeta.FirstOrDefault(a => a.Type == amplifyType);
                parts.Add($"增幅属性 {opt?.Label ?? AmplifyLabelByType((int)amplifyType)}（+{enhanceValue}）");
            }
            if (quality != "default") parts.Add($"品级 {QualityLabel(quality)}");
            optionText = parts.Count > 0 ? "（" + string.Join(" · ", parts) + "）" : string.Empty;
        }

        var chr = Query("SELECT c.character_id, c.name AS character_name, c.account_id FROM characters c WHERE c.character_id=$1;", ("$1", charId));
        if (chr.Count == 0) throw new WebGmException("角色不存在: " + charId);
        string charName = Convert.ToString(chr[0]["character_name"]) ?? string.Empty;

        string sourceKey = "webgm:" + Guid.NewGuid().ToString("N");
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long mailId;
        using (var con = OpenDb())
        {
            using var tx = con.BeginTransaction();
            using var cmd = con.CreateCommand();
            cmd.CommandText =
                "INSERT INTO character_mail(character_id,auction_id,reason,source_key,sender,subject,body,gold,item,count,space," +
                "durability,enhance_type,enhance_value,sealed,attr,expires_at,creature_uid,enchant_card,quality_seed,avatar_sockets," +
                "created_at,mail_group) VALUES($1,NULL,0,$2,$3,$4,$5,0,$6,$7,$8,$9,$10,$11,0,$12,0,0,0,$13,$14,$15,0); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$1", charId);
            cmd.Parameters.AddWithValue("$2", sourceKey);
            cmd.Parameters.AddWithValue("$3", "WebGM");
            cmd.Parameters.AddWithValue("$4", "GM 发放");
            cmd.Parameters.AddWithValue("$5", $"网页 GM 发放：{item.Name} ×{count}{optionText}");
            cmd.Parameters.AddWithValue("$6", (long)item.Id);
            cmd.Parameters.AddWithValue("$7", count);
            cmd.Parameters.AddWithValue("$8", (long)item.Space);
            cmd.Parameters.AddWithValue("$9", (long)item.Durability);
            cmd.Parameters.AddWithValue("$10", (long)enhanceType);
            cmd.Parameters.AddWithValue("$11", enhanceValue);
            cmd.Parameters.AddWithValue("$12", (long)attr);
            cmd.Parameters.AddWithValue("$13", qualitySeed);
            cmd.Parameters.AddWithValue("$14", new byte[30]);
            cmd.Parameters.AddWithValue("$15", now);
            mailId = Convert.ToInt64(cmd.ExecuteScalar());
            tx.Commit();
        }
        return Json(new
        {
            ok = true,
            mail_id = mailId,
            character_id = charId,
            character_name = charName,
            item_id = item.Id,
            item_name = item.Name,
            count,
            reinforce = attr,
            amplify_type = enhanceType,
            amplify_value = enhanceValue,
            quality,
            quality_seed = qualitySeed,
            message = $"已投入 {charName} 的邮箱（邮件 #{mailId}）。{optionText}回到游戏打开邮箱领取（列表未刷新可关闭重开邮箱或重新选角）。",
        });
    }

    // ---------------- 邮箱管理（查看 / 删除误发邮件） ----------------

    private string GetMail(Dictionary<string, string> q)
    {
        long charId = QLong(q, "character_id");
        if (charId <= 0) throw new WebGmException("缺少角色 ID");
        string search = QStr(q, "q").Trim();
        var rows = Query(
            "SELECT id,claimed,kept,sender,subject,body,gold,cera,item,count,space,durability,enhance_type,enhance_value,sealed,attr," +
            "quality_seed,enchant_card,created_at,mail_group FROM character_mail " +
            "WHERE character_id=$1 AND deleted=0 ORDER BY claimed ASC, id DESC LIMIT 300;", ("$1", charId));
        var list = new List<object>(rows.Count);
        foreach (var r in rows)
        {
            long itemKey = Convert.ToInt64(r["item"] ?? 0L);
            WebGmItem? it = itemKey > 0 && _byId.TryGetValue((uint)itemKey, out WebGmItem? found) ? found : null;
            string name = it?.Name ?? (itemKey == 0 ? string.Empty : "(未知物品)");
            string subject = Convert.ToString(r["subject"]) ?? string.Empty;
            if (search.Length > 0)
            {
                bool num = long.TryParse(search, out long sn);
                long idVal = Convert.ToInt64(r["id"]);
                if (!name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !subject.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !(num && (sn == idVal || sn == itemKey)))
                    continue;
            }
            int attr = Convert.ToInt32(r["attr"] ?? 0);
            list.Add(new
            {
                id = Convert.ToInt64(r["id"]),
                claimed = Convert.ToInt32(r["claimed"] ?? 0) != 0,
                kept = Convert.ToInt32(r["kept"] ?? 0) != 0,
                sender = Convert.ToString(r["sender"]) ?? string.Empty,
                subject,
                item_id = itemKey,
                item_name = name,
                item_kind = it?.Kind ?? string.Empty,
                item_group = it?.Group ?? string.Empty,
                item_type_label = it is null ? string.Empty : TypeLabel(it.Type),
                count = Convert.ToInt64(r["count"] ?? 0L),
                gold = Convert.ToInt64(r["gold"] ?? 0L),
                cera = Convert.ToInt64(r["cera"] ?? 0L),
                durability = Convert.ToInt32(r["durability"] ?? 0),
                reinforce = attr & 31,
                amplify_type = Convert.ToInt32(r["enhance_type"] ?? 0),
                amplify_label = Convert.ToInt32(r["enhance_type"] ?? 0) > 0 ? AmplifyLabelByType(Convert.ToInt32(r["enhance_type"] ?? 0)) : string.Empty,
                amplify_value = Convert.ToInt32(r["enhance_value"] ?? 0),
                quality_seed = Convert.ToInt64(r["quality_seed"] ?? -1L),
                created_at = Convert.ToInt64(r["created_at"] ?? 0L),
                mail_group = Convert.ToInt64(r["mail_group"] ?? 0L),
            });
        }
        return Json(new { ok = true, character_id = charId, mails = list });
    }

    private string PostMailDelete(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long charId = JLong(root, "character_id");
        long mailId = JLong(root, "mail_id");
        if (charId <= 0) throw new WebGmException("缺少角色 ID");
        if (mailId <= 0) throw new WebGmException("缺少邮件 ID");
        var rows = Query("SELECT id,claimed,deleted,subject FROM character_mail WHERE id=$1 AND character_id=$2;", ("$1", mailId), ("$2", charId));
        if (rows.Count == 0) throw new WebGmException($"邮件不存在：#{mailId}（角色 {charId}）");
        if (Convert.ToInt32(rows[0]["deleted"] ?? 0) != 0) throw new WebGmException($"邮件 #{mailId} 已被删除");
        string subject = Convert.ToString(rows[0]["subject"]) ?? string.Empty;
        string backup = CreateBackup();
        int n = Exec("UPDATE character_mail SET deleted=1 WHERE id=$1 AND character_id=$2 AND deleted=0;", ("$1", mailId), ("$2", charId));
        if (n != 1) throw new WebGmException("删除失败（邮件可能已被处理，请刷新列表）");
        return Json(new
        {
            ok = true,
            mail_id = mailId,
            character_id = charId,
            backup,
            message = $"已删除邮件 #{mailId}（{subject}）。游戏中关闭并重新打开邮箱（或重新选角）后列表刷新。",
        });
    }

    private string PostGmCommand(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long accountId = JLong(root, "account_id");
        long charId = JLong(root, "character_id");
        string raw = root.TryGetProperty("command", out var c) ? c.GetString() ?? string.Empty : string.Empty;
        if (accountId <= 0 || charId <= 0) throw new WebGmException("请先在线角色列表中选择角色");
        if (!WebGmProxy.NormalizeGmCommand(raw, out string command))
            throw new WebGmException("GM 指令无效（示例：//gold 10000、//level 60、//item 27501 5）");

        string line = JsonSerializer.Serialize(new { account_id = accountId, character_id = charId, command });
        if (!WebGmProxy.TryRequest(_ctx, line, out string reply, out string error))
            throw new WebGmException(error);
        try
        {
            using var rdoc = JsonDocument.Parse(reply);
            bool ok = rdoc.RootElement.TryGetProperty("ok", out var okEl) && okEl.ValueKind == JsonValueKind.True;
            string msg = rdoc.RootElement.TryGetProperty("error", out var errEl) ? errEl.GetString() ?? string.Empty : string.Empty;
            if (!ok) throw new WebGmException(msg.Length > 0 ? msg : "服务端拒绝该指令");
        }
        catch (JsonException)
        {
            throw new WebGmException("GM 控制口返回无法识别: " + reply);
        }
        return Json(new { ok = true, command, reply, message = "指令已进入在线角色执行队列（执行结果以游戏内与服务端日志为准）。" });
    }

    private string PostSetGm(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long accountId = JLong(root, "account_id");
        long charId = JLong(root, "character_id");
        bool enabled = root.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
        if (accountId <= 0 || charId <= 0) throw new WebGmException("请先在线角色列表中选择角色");
        string line = JsonSerializer.Serialize(new { op = "set_gm", account_id = accountId, character_id = charId, enabled });
        if (!WebGmProxy.TryRequest(_ctx, line, out string reply, out string error))
            throw new WebGmException(error);
        bool ok = reply.Contains("\"ok\":true", StringComparison.Ordinal);
        if (!ok) throw new WebGmException("服务端拒绝: " + reply);
        return Json(new { ok = true, enabled, message = $"账号 {accountId} 的 GM 权限已{(enabled ? "开启" : "关闭")}。" });
    }

    // ---------------- 运营活动（dnf_event_log）----------------
    // 服务端 EventRuntime 每 1 秒重读 dnf_event_log（start_time<=now AND end_time=0），因此这里直接改表即可热生效：
    // 开启 = 写入 (event_type, parameter1, 0, now-5, 0)；关闭 = 删除该行。在线角色会在 ≤1 秒内收到新的 NOTI 120 活动列表。

#if !VANILLA
    /// <summary>s260：给游戏内 E活动 弹窗（act8qol 玩家活动窗）的纯文本活动表。
    /// 格式：EVT1\n{total}\x1f{active}\n，随后每个活动一行：id\x1fstate(2进行中/1未生效/0未开启)\x1f名称\x1f简介\x1f详情\n
    /// s304：末尾追加 3 条「隐藏副本 · 暴戾搜捕团」条目（id 9101/9102/9103 = 9000+副本号 101/102/103），
    ///       状态实时取 WebGM「MOD 开关」→ grim_low（开 = 进行中 / 关 = 未开启）；act8qol 活动页据 id 区间渲染「进入副本」按钮。
    /// s310：再追加 7 条（9104 吞噬之穴 = grim_cave；9105~9109、9113 旧天空之城 6 图 = old_skycastle），各自状态取自己的 MOD 开关。</summary>
    private static readonly (int Id, string ModKey, string Name, string Summary, string Desc)[] GrimEventsUi =
    [
        (9101, ModSwitches.GrimLow, "隐藏副本 · 暴戾搜捕团外围营地",
            "诺斯玛尔郊外的暗夜营地重现人间！暗之传道师与黄昏之传道师在此把守，达到 Lv.31 的勇士可从活动页直接进入讨伐，揭开 ACT8 废案副本的神秘面纱！",
            "副本编号 101（Grim02.dgn）· 诺斯玛尔·暴戾搜捕团外围营地。进入条件：角色等级 Lv.31 以上（基准等级 Lv.34），怪物等级 Lv.34，暗之传道师 / 黄昏之传道师把守。开放方式：GM 在 WebGM「MOD 开关」开启「暴戾搜捕团隐藏副本」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9102, ModSwitches.GrimLow, "隐藏副本 · 暴戾搜捕团地下通道",
            "营地地底的砖砌暗道幽深曲折！等级达到 Lv.34 的勇士可从活动页直接进入，沿着通道式房间一路清剿，直捣暴戾搜捕团的地下据点！",
            "副本编号 102（Grim03.dgn）· 诺斯玛尔·暴戾搜捕团地下通道。进入条件：角色等级 Lv.34 以上（基准等级 Lv.37），怪物等级 Lv.37，通道式房间逐间推进。开放方式：GM 在 WebGM「MOD 开关」开启「暴戾搜捕团隐藏副本」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9103, ModSwitches.GrimLow, "隐藏副本 · 暴戾搜捕团秘密金库",
            "搜捕团囤积物资的秘密金库终于暴露！猎犬群在库内日夜巡逻，等级达到 Lv.34 的勇士可从活动页直接进入，把暴戾搜捕团的不义之财一扫而空！",
            "副本编号 103（Grim04.dgn）· 诺斯玛尔·暴戾搜捕团秘密金库。进入条件：角色等级 Lv.34 以上（基准等级 Lv.37），怪物等级 Lv.37，猎犬群巡逻。开放方式：GM 在 WebGM「MOD 开关」开启「暴戾搜捕团隐藏副本」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9104, ModSwitches.GrimCave, "隐藏副本 · 吞噬之穴",
            "旧版南部溪谷的暗渠重见天日！潮湿的洞窟里游荡着被黑暗侵蚀的野兽与劫掠者，达到 Lv.31 的勇士可从活动页直接进入，一探被吞噬的地底世界！",
            "副本编号 104（grim01.dgn）· 吞噬之穴（旧版南部溪谷）。进入条件：角色等级 Lv.31 以上（基准等级 Lv.34），怪物等级 Lv.34 起，沿用南部溪谷的迷宫结构。开放方式：GM 在 WebGM「MOD 开关」开启「吞噬之穴」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9105, ModSwitches.OldSkyCastle, "隐藏副本 · 旧天空之城 亚蒙下层",
            "亚蒙一族盘踞的天空之城下层重现阿拉德上空！残破的庭院与回廊中游荡着亚蒙的守卫，达到 Lv.11 的勇士可从活动页直接进入探索。",
            "副本编号 105（amonlow.dgn）· 旧天空之城·亚蒙下层。进入条件：角色等级 Lv.11 以上（基准等级 Lv.16），怪物等级 Lv.16 起。开放方式：GM 在 WebGM「MOD 开关」开启「旧天空之城 6 图」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9106, ModSwitches.OldSkyCastle, "隐藏副本 · 旧天空之城 亚蒙上层",
            "石像与龙人守着通往顶层的回廊！达到 Lv.13 的勇士可从活动页直接进入，击败盘踞此处的领主，继续向天空之城的更深处进发！",
            "副本编号 106（amonhigh.dgn）· 旧天空之城·亚蒙上层。进入条件：角色等级 Lv.13 以上（基准等级 Lv.18），怪物等级 Lv.18 起。开放方式：GM 在 WebGM「MOD 开关」开启「旧天空之城 6 图」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9107, ModSwitches.OldSkyCastle, "隐藏副本 · 旧天空之城 塞帕下层",
            "被风化的石柱与残骸诉说着千年前那场战争！达到 Lv.15 的勇士可从活动页直接进入，沿下层回廊一路直上墓道。",
            "副本编号 107（sepalow.dgn）· 旧天空之城·塞帕下层。进入条件：角色等级 Lv.15 以上（基准等级 Lv.20），怪物等级 Lv.20 起。开放方式：GM 在 WebGM「MOD 开关」开启「旧天空之城 6 图」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9108, ModSwitches.OldSkyCastle, "隐藏副本 · 旧天空之城 塞帕上层",
            "风化的骨骸与巴尔卡的信徒在墓道间游荡！达到 Lv.18 的勇士可从活动页直接进入，挑战盘踞上层的神殿守卫。",
            "副本编号 108（sepahigh.dgn）· 旧天空之城·塞帕上层。进入条件：角色等级 Lv.18 以上（基准等级 Lv.23），怪物等级 Lv.23 起。开放方式：GM 在 WebGM「MOD 开关」开启「旧天空之城 6 图」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9109, ModSwitches.OldSkyCastle, "隐藏副本 · 旧天空之城 奥申下层",
            "海浪声中潜伏着上古天空之城的守卫！达到 Lv.20 的勇士可从活动页直接进入，探索这片被遗忘的殿阁水道。",
            "副本编号 109（oceanlow.dgn）· 旧天空之城·奥申下层。进入条件：角色等级 Lv.20 以上（基准等级 Lv.25），怪物等级 Lv.25 起。开放方式：GM 在 WebGM「MOD 开关」开启「旧天空之城 6 图」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9113, ModSwitches.OldSkyCastle, "隐藏副本 · 旧天空之城 奥申上层",
            "奥申区域的上层殿阁，海魔的眷属与鱼人守卫在潮湿的廊柱间巡逻！达到 Lv.23 的勇士可从活动页直接进入，直面镇守顶层的领主！",
            "副本编号 113（oceanhigh.dgn）· 旧天空之城·奥申上层。进入条件：角色等级 Lv.23 以上（基准等级 Lv.28），怪物等级 Lv.28 起。开放方式：GM 在 WebGM「MOD 开关」开启「旧天空之城 6 图」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
    ];

    /// <summary>s329：异次元裂缝 3 图（62 哥布林王国 / 63 蠕动之城 / 64 兰蒂卢斯的鹰犬）也搬上 E活动页 ——
    /// id 9062/9063/9064（= 9000+副本号），state 实时取各自 WebGM MOD 开关（goblin_kingdom / active_skycastle / ranjerus_dogs）。</summary>
    private static readonly (int Id, string ModKey, string Name, string Summary, string Desc)[] OuterWorldEventsUi =
    [
        (9062, ModSwitches.GoblinKingdom, "异次元裂缝 · 哥布林王国",
            "异次元裂缝的另一侧，哥布林们建立起自己的王国！成群结队的哥布林守军与哥布林王盘踞在高塔之上，达到 Lv.60 的勇士可从活动页直接进入讨伐！",
            "副本编号 62（dungeon/impossible/goblinkingdom.dgn）· 异次元裂缝·哥布林王国。进入条件：角色等级 Lv.60 以上（基准等级 Lv.60）。开放方式：GM 在 WebGM「MOD 开关」开启「哥布林王国（异次元裂缝）」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9063, ModSwitches.ActiveSkyCastle, "异次元裂缝 · 蠕动之城",
            "悬在异次元虚空中的蠕动之城，怪物与陷阱无处不在！达到 Lv.60 的勇士可从活动页直接进入，向盘踞在城深处的领主发起挑战！",
            "副本编号 63（dungeon/impossible/activeskycastle.dgn）· 异次元裂缝·蠕动之城。进入条件：角色等级 Lv.60 以上（基准等级 Lv.60）。开放方式：GM 在 WebGM「MOD 开关」开启「蠕动之城（异次元裂缝）」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
        (9064, ModSwitches.RanjerusDogs, "异次元裂缝 · 兰蒂卢斯的鹰犬",
            "兰蒂卢斯麾下的鹰犬部队盘踞在此，凶猛的猎犬与守卫在废墟间巡逻！达到 Lv.60 的勇士可从活动页直接进入，直捣其巢穴！",
            "副本编号 64（dungeon/impossible/ranjerusdogs.dgn）· 异次元裂缝·兰蒂卢斯的鹰犬。进入条件：角色等级 Lv.60 以上（基准等级 Lv.60）。开放方式：GM 在 WebGM「MOD 开关」开启「兰蒂卢斯的鹰犬（异次元裂缝）」后，点下方「进入副本」即可直接进入；关闭后入口收回、服务端拒绝入图。"),
    ];

    private bool ReadModSwitchEnabled(string key)
    {
        try
        {
            foreach (var r in Query("SELECT enabled FROM dnf_mod_switch WHERE switch_key=$k;", ("$k", key)))
            {
                if (r.TryGetValue("enabled", out object? v) && v is not null)
                    return Convert.ToInt64(v) != 0;
            }
        }
        catch { /* 表不存在时按关闭处理 */ }
        return false;
    }

    private string GetEventsUi()
    {
        string json = GetEvents();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        int total = root.TryGetProperty("total", out var tp) ? tp.GetInt32() : 0;
        int active = root.TryGetProperty("active_count", out var ap) ? ap.GetInt32() : 0;
        bool grimOn = ReadModSwitchEnabled(ModSwitches.GrimLow);
        bool caveOn = ReadModSwitchEnabled(ModSwitches.GrimCave);
        bool skyOn = ReadModSwitchEnabled(ModSwitches.OldSkyCastle);
        // s329：异次元裂缝 3 图（62/63/64）各自的 MOD 开关
        bool gobOn = ReadModSwitchEnabled(ModSwitches.GoblinKingdom);
        bool casOn = ReadModSwitchEnabled(ModSwitches.ActiveSkyCastle);
        bool dogsOn = ReadModSwitchEnabled(ModSwitches.RanjerusDogs);
        int HiddenEventState(string key) =>
            key == ModSwitches.GrimLow ? (grimOn ? 2 : 0) :
            key == ModSwitches.GrimCave ? (caveOn ? 2 : 0) :
            key == ModSwitches.OldSkyCastle ? (skyOn ? 2 : 0) :
            key == ModSwitches.GoblinKingdom ? (gobOn ? 2 : 0) :
            key == ModSwitches.ActiveSkyCastle ? (casOn ? 2 : 0) : (dogsOn ? 2 : 0);
        total += GrimEventsUi.Length + OuterWorldEventsUi.Length;
        foreach (var g in GrimEventsUi)
            if (HiddenEventState(g.ModKey) == 2) active++;
        foreach (var g in OuterWorldEventsUi)
            if (HiddenEventState(g.ModKey) == 2) active++;
        var sb = new StringBuilder();
        sb.Append("EVT1\n").Append(total).Append('\x1f').Append(active).Append('\n');
        if (root.TryGetProperty("events", out var evs) && evs.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in evs.EnumerateArray())
            {
                int id = e.TryGetProperty("id", out var p) ? p.GetInt32() : 0;
                string name = CleanUiText(e.TryGetProperty("name", out var pn) ? pn.GetString() : null);
                bool chk = e.TryGetProperty("checked", out var pc) && pc.GetBoolean();
                bool act = e.TryGetProperty("active", out var pa) && pa.GetBoolean();
                string desc = CleanUiText(e.TryGetProperty("effect_text", out var pd) ? pd.GetString() : null);
                if (desc.StartsWith("自定义模拟：", StringComparison.Ordinal)) desc = desc.Substring(6);
                string summary = CleanUiText(EventUiSummary(id));
                int state = act ? 2 : (chk ? 1 : 0);
                sb.Append(id).Append('\x1f').Append(state).Append('\x1f').Append(name).Append('\x1f').Append(summary).Append('\x1f').Append(desc).Append('\n');
            }
        }
        // s304：隐藏副本 3 条（E活动 → 副本玩法）；state 随 grim_low 实时变化（2 进行中 / 0 未开启）
        // s310：再追加 7 条（9104 吞噬之穴→grim_cave；9105~9109、9113 旧天空之城→old_skycastle）
        foreach (var g in GrimEventsUi)
            sb.Append(g.Id).Append('\x1f').Append(HiddenEventState(g.ModKey)).Append('\x1f').Append(g.Name).Append('\x1f').Append(g.Summary).Append('\x1f').Append(g.Desc).Append('\n');
        // s329：异次元裂缝 3 图（9062 哥布林王国 / 9063 蠕动之城 / 9064 兰蒂卢斯的鹰犬）
        foreach (var g in OuterWorldEventsUi)
            sb.Append(g.Id).Append('\x1f').Append(HiddenEventState(g.ModKey)).Append('\x1f').Append(g.Name).Append('\x1f').Append(g.Summary).Append('\x1f').Append(g.Desc).Append('\n');
        return sb.ToString();
    }

    /// <summary>s261：给玩家看的活动简介（游戏内「GM 活动一览」上方摘要）；详细数值仍取 effect_text。</summary>
    private static string EventUiSummary(int id)
    {
        switch (id)
        {
            case 1: return "无限疲劳，畅爽刷图！活动期间勇士们进入副本不消耗疲劳值，经验与掉落照常结算，尽情挑战阿拉德！";
            case 2: return "疲劳上限全面突破！活动期间全角色最大疲劳值提升，黑钻角色在 188 点基础上继续叠加，刷图更尽兴！";
            case 3: return "升级加速正当时！活动期间击杀怪物与通关结算均可获得额外经验，勇士们快来冲刺更高等级！";
            case 4: return "战斗无畏，原地再起！活动期间每天可免费领取复活币，角色倒下时可使用复活币原地复活，继续征战！";
            case 5: return "初入阿拉德，好礼相伴！活动期间新建角色将自动收到新人礼包，复活币、金币或 GM 准备的赠礼等你来拿！";
            case 6: return "频道集结，经验飙升！活动期间在指定频道通关副本可获得额外经验加成，新手角色同样享有引导福利！";
            case 7: return "欧气爆棚时刻！活动期间怪物掉落物品的概率提升，装备、材料与消耗品都更容易掉落，惊喜连连！";
            case 8: return "决斗场的热血对决！活动期间在决斗场取得胜利，可在原有胜点之外额外获得胜点奖励，向更高排名进发！";
            case 10: return "深渊之门再度开启！活动期间洛兰、格兰之森共 10 张地下城开放深渊派对，每次进入消耗 20 万金币，史诗等你来爆！";
            case 12: return "开启惊喜翻倍！活动期间开启袖珍罐、魔盒等随机消耗品时可额外多抽奖励，双倍快乐一次到手！";
            case 13: return "每日上线领点券！活动期间每天进入赛丽亚房间，即可通过邮件领取点券奖励，每个角色每天一次，切勿错过！";
            case 15: return "疲劳燃烧，经验狂飙！活动期间疲劳值燃烧阶段触发额外经验加成，刷图越快经验越多，升级势不可挡！";
            case 16: return "结伴同行更精彩！活动期间与好友或公会伙伴组队通关指定副本，达到次数即可通过邮件领取丰厚奖励！";
            case 17: return "消费就有回馈！活动期间在点券商城消费，可按消费比例获得点券返还，好礼返不停！";
            case 19: return "翻牌不花金币！活动期间通关结算时的黄金翻牌免费，奖励照常领取，每一次结算都是惊喜！";
            case 24: return "师徒同行，福利共享！活动期间结为师徒，徒弟可得装备、师父可得金币点券；解除师徒需支付金币，谨慎选择！";
            case 25: return "组队出击，经验加倍！活动期间 2 人及以上组队通关副本，即可获得额外经验加成，叫上伙伴一起冲级！";
            case 29: return "言行需谨慎！被其他玩家拉黑会累计阻力层数，每层降低多项属性并提高商城手续费，请珍惜每一次相遇。";
            case 30: return "升级成长，好礼相随！活动期间角色升级、完成转职或觉醒，即可按等级阶段通过邮件领取奖励，助你一路变强！";
            case 32: return "以武会友，胜者为王！活动期间在决斗场获胜可额外获得胜点奖励，展现格斗家的真正实力！";
            case 33: return "公会成长加速！活动期间通关副本发放的公会经验提升，帮助公会快速升级，凝聚伙伴力量！";
            case 36: return "黄金哥布林出没！活动期间副本房间内会随机乱入黄金哥布林，击败它有机会获得额外财宝，眼疾手快别错过！";
            case 38: return "召集伙伴，建立公会！活动期间创建公会免收金币手续费，快和志同道合的勇士们组建自己的家园！";
            case 39: return "勇闯亡者峡谷！活动期间挑战死亡之塔、迷妄之塔可获得额外胜点，塔顶的荣耀等你登顶！";
            case 40: return "组队带新更划算！活动期间 COF 指数造成的经验惩罚降低，组队与带新人的经验收益更高！";
            case 41: return "角色专属好礼！活动期间当日指定职业角色进入地下城每消耗 30 点疲劳，即可分阶段领取饮料与抽奖券！";
            case 42: return "决斗场再掀风云！活动期间在决斗场获胜可获得额外决斗经验，快速提升决斗等级，问鼎巅峰！";
            case 43: return "暗夜使者专属福利！活动期间暗夜使者升级达到指定阶段，即可通过邮件领取金币、点券与随机装备！";
            case 49: return "装扮焕新正当时！活动期间每购买 2 件高级时装，即随机赠送 1 张装扮兑换券，稀有装扮也有机会收入囊中！";
            case 52: return "魔锤的献礼！活动期间每消耗一定数量的魔锤，即可通过邮件获得炽星魔盒，可重复触发，惊喜不断！";
            case 53: return "与圣光同行！活动期间与圣职者组队通关，全队均可获得额外经验加成，并肩作战更快升级！";
            case 54: return "巾帼不让须眉！活动期间队伍中有女性职业（格斗家、魔法师、暗夜使者）时，全队可获得额外经验加成！";
            case 56: return "变强之路有你相伴！活动期间获得神器品质怪物卡片时，有概率通过邮件获得 +5 至 +12 装备强化券，每角色限次！";
            case 57: return "交易需留意！活动期间拍卖行上架需支付押金，成交时还会收取一定比例的手续费，精打细算才能稳赚不赔！";
            case 58: return "神秘宝库现世！活动期间在指定频道、指定副本击杀怪物，有机会额外掉落 GM 准备的宝库物品！";
            case 59: return "天空之梦触手可及！活动期间装扮合成产出稀有装扮（天空套）的概率由 GM 设定，好运时可直接合成天空！";
            case 60: return "强化大师的舞台！活动期间凯丽装备强化成功率由 GM 设定，活动开启时管家强化模块会同步锁定，全服同台拼运气！";
            case 64: return "副本宝物大放送！活动期间所有普通副本的装备掉落品质按 GM 设定的六档概率重新分配，极品装备等你爆出！";
            case 65: return "深渊赐福，毕业可期！活动期间深渊派对掉落的装备品质按 GM 设定的六档概率重新分配，高品阶装备掉率飙升！";
            case 66: return "为看好的骑士助威！活动期间在凯莉商店购买骑士币支持心仪骑士，获胜骑士的骑士币每枚可兑换 285,000 金币！";
            case 67: return "神力觉醒，实力暴涨！活动期间角色可获得多项天界神力属性加成，部分属性仅在指定频道生效，出战前记得留意！";
            case 69: return "幸运女神降临！活动期间每隔一段时间，从全服在线角色中随机抽取幸运儿，通过邮件发放金币与点券，下一个也许就是你！";
            case 70: return "致敬阿拉德先辈！活动期间每隔一段时间，全服在线玩家都会收到来自先辈的 APC 人偶消耗品礼包，好礼准时送达！";
            case 71: return "装扮派对开始啦！活动期间累计在线达到指定时长，即可随机抽取多种 COS 变装消耗品奖励，变身阿拉德最靓的仔！";
            case 72: return "五罐齐聚，好礼朝贺！活动期间每消耗一定疲劳值，即可通过邮件获得金、木、水、火、土五色袖珍罐各若干！";
            case 73: return "勤劳的勇士有回报！活动期间完成指定数量的主线、支线、每日等任务，即可领取金币与点券奖励！";
            case 74: return "金币翻倍乐开花！活动期间通关黄金翻牌有概率触发双倍金币奖励，翻牌收益更加丰厚！";
            case 75: return "浪漫冒险，双人同行！活动期间男女角色组队通关，全队可获得额外经验加成，和 TA 一起升级更快！";
            case 76: return "赛丽亚的温暖守护！活动期间在赛丽亚房间累计在线满指定时长，即可获赠黑、白、红、蓝、无、金六色小晶块！";
            case 77: return "全服狂欢，夺宝进行时！活动期间全服物品掉落率提升，与各类掉率加成叠加，最多提升至上限，爆装停不下来！";
            case 102: return "稳扎稳打，掌控节奏！活动期间通关结算时，抑制经验道具（如 1.5 倍经验）的加成效果会被禁用。";
            default: return string.Empty;
        }
    }

    private static string CleanUiText(string? s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        return s.Replace('\x1f', ' ').Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
    }

#endif

    private string GetEvents()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        EventMasterState master = ReadEventMaster(now, out string masterPhase, out _);
        bool masterOn = master.ActiveAt(now);
        // s208：活动独立时间段（dnf_event_windows）—— 例如活动 12「土罐改版」可单独设一个时间段开关
        Dictionary<int, EventWindowState> ownWindows = ReadEventWindows(now);

        var rows = Query("SELECT event_type,parameter1,parameter2,start_time,end_time FROM dnf_event_log ORDER BY event_type;");
        var byId = new Dictionary<long, Dictionary<string, object?>>();
        foreach (var r in rows) byId[Convert.ToInt64(r["event_type"])] = r;

        // s195：id=5 新建角色赠送物品的自选清单（dnf_event_gift_items，最多 3 条）
        var giftItems = new List<object>();
        try
        {
            foreach (var gr in Query("SELECT slot,item_id,item_count FROM dnf_event_gift_items WHERE event_type=5 ORDER BY slot;"))
            {
                long giftId = Convert.ToInt64(gr["item_id"]);
                long giftCount = Convert.ToInt64(gr["item_count"]);
                _byId.TryGetValue((uint)giftId, out WebGmItem? giftItem);
                giftItems.Add(new
                {
                    slot = Convert.ToInt32(gr["slot"]),
                    item_id = giftId,
                    item_name = giftItem?.Name ?? $"未知物品 #{giftId}",
                    count = giftCount,
                    stackable = giftItem?.Stackable ?? true,
                    stack_limit = giftItem?.StackLimit ?? 0,
                });
            }
        }
        catch { /* 表不存在时按空清单处理 */ }

        // s253：id=29「累计在线有奖活动」六套奖励（dnf_event_online_rewards，slot 1..6）
        var onlineRewards = new List<object>();
        try
        {
            foreach (var oren in Query("SELECT slot,item_id,item_count FROM dnf_event_online_rewards WHERE event_type=29 ORDER BY slot;"))
            {
                long rid = Convert.ToInt64(oren["item_id"]);
                long rcount = Convert.ToInt64(oren["item_count"]);
                _byId.TryGetValue((uint)rid, out WebGmItem? rItem);
                onlineRewards.Add(new
                {
                    slot = Convert.ToInt32(oren["slot"]),
                    item_id = rid,
                    item_name = rItem?.Name ?? $"未知物品 #{rid}",
                    count = rcount,
                    stackable = rItem?.Stackable ?? true,
                    stack_limit = rItem?.StackLimit ?? 0,
                });
            }
        }
        catch { /* 表不存在时按空清单处理 */ }

        // s196：id=6 引导频道 —— GM 指定的频道列表（dnf_event_channels，1 个或多个）
        var guideChannelList = new List<object>();
        try
        {
            foreach (var cr in Query("SELECT slot,channel_id FROM dnf_event_channels WHERE event_type=6 ORDER BY slot;"))
            {
                int chId = Convert.ToInt32(cr["channel_id"]);
                string chName = ChannelNameOf(chId);
                guideChannelList.Add(new
                {
                    slot = Convert.ToInt32(cr["slot"]),
                    channel_id = chId,
                    name = chName,
                    label = $"{chId:00} {chName}",
                });
            }
        }
        catch { /* 表不存在时按未指定频道处理 */ }
        var channelOptions = AvailableChannels().Select(a => new { id = a.Id, name = a.Name, label = a.Label }).ToList();

        // s199：id=12 土罐改版 —— GM 填写的道具名称关键词清单（dnf_event_pot_keywords，1~16 个；名称包含任一关键词的随机开启类消耗品生效）
        var potItemsList = new List<object>();
        try
        {
            foreach (var pr in Query("SELECT slot,keyword FROM dnf_event_pot_keywords WHERE event_type=12 ORDER BY slot;"))
            {
                string keyword = Convert.ToString(pr["keyword"]) ?? string.Empty;
                List<WebGmItem> matched = PotCatalogMatch(keyword);
                potItemsList.Add(new
                {
                    slot = Convert.ToInt32(pr["slot"]),
                    keyword,
                    match_count = matched.Count,
                    names = matched.Take(4).Select(m => m.Name).ToList(),
                });
            }
        }
        catch { /* 表不存在时按未配置关键词处理 */ }

        // s211：活动 64「副本夺宝」/ 65「深渊燃魂」—— 六品质装备爆率（dnf_event_quality_rates，slot 0..5 = 普通/高级/稀有/神器/史诗/勇者，rate 万分比）
        object BuildQualityRates(int eventType)
        {
            var vals = new int[EventQualityRateRules.QualityCount];
            var seen = new bool[EventQualityRateRules.QualityCount];
            try
            {
                foreach (var qr in Query("SELECT slot,rate FROM dnf_event_quality_rates WHERE event_type=$1 ORDER BY slot;", ("$1", eventType)))
                {
                    int slot = Convert.ToInt32(qr["slot"]);
                    int rate = Convert.ToInt32(qr["rate"]);
                    if (slot < 0 || slot >= EventQualityRateRules.QualityCount) continue;
                    vals[slot] = rate;
                    seen[slot] = true;
                }
            }
            catch { /* 表不存在按未配置处理 */ }
            bool full = true;
            for (int i = 0; i < seen.Length; i++) if (!seen[i]) full = false;
            bool valid = full && EventQualityRateRules.ValidRates(vals);
            var qdef = QrateDefaults(eventType); // s228：未配置时回填的 PVF 原版默认爆率 + 各来源差异说明
            return new
            {
                configured = valid,
                names = EventQualityRateRules.QualityNames,
                values_bp = valid ? vals : null,
                percents = valid ? vals.Select(EventQualityRateRules.FormatPercent).ToArray() : null,
                total_percent = valid ? EventQualityRateRules.FormatPercent(vals.Sum()) : null,
                default_percents = qdef.Pcts,
                default_note = qdef.Note,
            };
        }
        object qrObj64 = BuildQualityRates(EventQualityRateRules.EventNormalDrops);
        object qrObj65 = BuildQualityRates(EventQualityRateRules.EventHellDrops);
        object vaultObj = BuildVaultJson();
#if !VANILLA
        object godStatsObj = BuildGodStatsJson();
#else
        object? godStatsObj = null;
#endif
        object growthObj = BuildGrowthJson(); // s254：活动 30「升级成长有礼活动」配置
        object protectionFeeObj = BuildProtectionFeeJson(); // s255：活动 57「消费陷阱与拍卖行的保护费」配置
        object partyClearObj = BuildPartyClearJson(); // s256：活动 16「一个人怕孤单」配置
        object mentorObj = BuildMentorJson(); // s257：活动 24「师徒情深与恩断义绝」配置
        object stubbornObj = BuildStubbornJson(); // s258：活动 29「层层阻力，寸步难行」配置
        object thiefLevelObj = BuildThiefLevelJson(); // s258：活动 43「暗夜使者升级活动 / 越战越勇」配置
        object luckyObj = BuildLuckyJson(); // s259：活动 69「谁是幸运儿？」配置
        object apcDollObj = BuildApcDollJson(); // s259：活动 70「来自阿拉德的先辈们」配置
        object cosPartyObj = BuildCosPartyJson(); // s260：活动 71「COS装扮狂欢节」配置
        object fivePotsObj = BuildFivePotsJson(); // s260：活动 72「五罐朝贺」配置
        object diligentObj = BuildDiligentJson(); // s261：活动 73「勤劳的你」配置
        object seriaCareObj = BuildSeriaCareJson(); // s262：活动 76「赛丽亚的呵护」配置
        object powerCardsObj = BuildPowerCardsJson(); // s263：活动 56「为了变强」配置
        object dressUpObj = BuildDressUpJson(); // s263：活动 49「开始注重打扮」配置
        object amazingBoxObj = BuildAmazingBoxJson(); // s264：活动 52「炽星魔盒的挑衅」配置

        var known = new HashSet<long>();
        var list = new List<object>();
        int checkedCount = 0, activeCount = 0, serverActive = 0, serverTotal = 0, displayTotal = 0, serverChecked = 0;
        // s238：活动 60 / 59「免金币免材料」复选框状态（dnf_event_free_flags）
        var freeFlagMap = new Dictionary<int, bool>();
        try
        {
            foreach (var fr in Query("SELECT event_type,free_cost FROM dnf_event_free_flags;"))
                freeFlagMap[Convert.ToInt32(fr["event_type"])] = Convert.ToInt32(fr["free_cost"]) != 0;
        }
        catch { /* 表不存在按未勾选处理 */ }

        object MakeItem(ushort id, string name, bool serverEffect, string effectText, bool paramEnabled,
            int defaultParam, string paramText, Dictionary<string, object?>? row, object? giftList = null, object? channelList = null, object? potList = null, object? windowObj = null,
            object? knightDuelObj = null, bool? checkedOverride = null, bool? activeOverride = null, object? qualityRatesObj = null, object? vaultInfoObj = null,
            object? godStatsInfoObj = null, object? onlineRewardsObj = null, object? growthInfoObj = null, object? protectionFeeInfoObj = null, object? partyClearInfoObj = null, object? mentorInfoObj = null,
            object? stubbornInfoObj = null, object? thiefLevelInfoObj = null, object? luckyInfoObj = null, object? apcDollInfoObj = null, object? cosPartyInfoObj = null, object? fivePotsInfoObj = null, object? diligentInfoObj = null, object? seriaCareInfoObj = null, object? powerCardsInfoObj = null, object? dressUpInfoObj = null, object? amazingBoxInfoObj = null)
        {
            bool inDb = row is not null;
            long start = inDb ? Convert.ToInt64(row!["start_time"]) : 0;
            long end = inDb ? Convert.ToInt64(row!["end_time"]) : 0;
            int p1 = inDb ? Convert.ToInt32(row!["parameter1"]) : -1;
            int p2 = inDb ? Convert.ToInt32(row!["parameter2"]) : 0;
            // checked = dnf_event_log 里已勾选（备选）；active = 已勾选且此刻放行（真正生效）：
            // s208：设了「单独时间段」的活动只看自己的时段（不受总开关影响）；没设的沿用活动总开关判定。
            bool isChecked = inDb && start <= now && end == 0;
            bool hasOwnWindow = ownWindows.TryGetValue((int)id, out EventWindowState? ownWin) && ownWin!.OwnWindowActive;
            bool active = isChecked && (hasOwnWindow ? ownWin!.ActiveAt(now) : masterOn);
            // s209：活动 66「骑士源助力活动」不走 dnf_event_log / 总开关，状态由 dnf_knight_duel 专属配置决定（enabled + 时段 + 16 频道）
            if (checkedOverride.HasValue) isChecked = checkedOverride.Value;
            if (activeOverride.HasValue) active = activeOverride.Value;
            if (isChecked)
            {
                checkedCount++;
                if (serverEffect) serverChecked++;
            }
            if (active)
            {
                activeCount++;
                if (serverEffect) serverActive++;
            }
            return new
            {
                id = (int)id,
                name,
                server_effect = serverEffect,
                effect_text = effectText,
                parameter_enabled = paramEnabled,
                default_parameter = defaultParam,
                parameter_text = paramText,
                parameter1 = p1,
                parameter2 = p2,
                in_db = inDb,
                start_time = start,
                end_time = end,
                @checked = isChecked,
                active,
                gift_items = giftList,
                channels = channelList,
                pot_items = potList,
                own_window = windowObj,
#if !VANILLA
                knight_duel = knightDuelObj,
#endif
                quality_rates = qualityRatesObj,
                vault = vaultInfoObj,
                god_stats = godStatsInfoObj,
                online_rewards = onlineRewardsObj,
                growth = growthInfoObj,
                protection_fee = protectionFeeInfoObj,
                party_clear = partyClearInfoObj,
                mentor = mentorInfoObj,
                stubborn = stubbornInfoObj,
                thief_level = thiefLevelInfoObj,
                lucky = luckyInfoObj,
                apc_dolls = apcDollInfoObj,
                cos_party = cosPartyInfoObj,
                five_pots = fivePotsInfoObj,
                diligent = diligentInfoObj,
                seria_care = seriaCareInfoObj,
                power_cards = powerCardsInfoObj,
                dress_up = dressUpInfoObj,
                amazing_box = amazingBoxInfoObj,
                free_cost = freeFlagMap.TryGetValue((int)id, out bool freeFlagVal) && freeFlagVal,
            };
        }

        foreach (var c in EventRuntime.Catalog)
        {
            known.Add(c.Id);
            byId.TryGetValue(c.Id, out var row);
            if (c.ServerEffect) serverTotal++; else displayTotal++;
            // s209：活动 66「骑士源助力活动」—— 专属配置对象（dnf_knight_duel）+ 覆盖勾选/生效状态
            object? kdObj = null;
            bool? kdChecked = null, kdActive = null;
#if !VANILLA
            if (c.Id == 66)
            {
                KnightDuelState kdState = ReadKnightDuelWebState();
                kdObj = BuildKnightDuelJson(kdState, now, out bool kdC, out bool kdA);
                kdChecked = kdC;
                kdActive = kdA;
            }
#endif
            list.Add(MakeItem(c.Id, c.Name, c.ServerEffect, c.EffectText,
                EventRuntime.SupportsParameter(c.Id), c.DefaultParameter, c.ParameterText, row,
                c.Id == 5 ? giftItems : null, c.Id == 6 ? guideChannelList : null, c.Id == 12 ? potItemsList : null,
                c.Id == 12 || c.Id == 29 || c.Id == EventDressUpRules.EventId || c.Id == EventPowerCardsRules.EventId || c.Id == EventAmazingBoxRules.EventId || c.Id == EventGrowthRewardRules.EventId || c.Id == EventProtectionFeeRules.EventId || c.Id == EventPartyClearRules.EventId || c.Id == EventMentorRules.EventId || c.Id == EventStubbornRules.EventId || c.Id == EventThiefLevelRules.EventId || c.Id == EventLuckyRules.EventId || c.Id == EventApcDollRules.EventId || c.Id == EventCosPartyRules.EventId || c.Id == EventFivePotsRules.EventId || c.Id == EventDiligentRules.EventId || c.Id == EventSeriaCareRules.EventId ? BuildEventWindowJson(ownWindows, c.Id, now) : null,
                kdObj, kdChecked, kdActive,
                c.Id == EventQualityRateRules.EventNormalDrops ? qrObj64 : c.Id == EventQualityRateRules.EventHellDrops ? qrObj65 : null,
                c.Id == 58 ? vaultObj : null,
#if !VANILLA
                c.Id == EventGodConfig.EventId ? godStatsObj : null,
#else
                null,
#endif
                c.Id == 29 ? onlineRewards : null,
                c.Id == EventGrowthRewardRules.EventId ? growthObj : null,
                c.Id == EventProtectionFeeRules.EventId ? protectionFeeObj : null,
                c.Id == EventPartyClearRules.EventId ? partyClearObj : null,
                c.Id == EventMentorRules.EventId ? mentorObj : null,
                c.Id == 29 ? stubbornObj : null,
                c.Id == EventThiefLevelRules.EventId ? thiefLevelObj : null,
                c.Id == EventLuckyRules.EventId ? luckyObj : null,
                c.Id == EventApcDollRules.EventId ? apcDollObj : null,
                c.Id == EventCosPartyRules.EventId ? cosPartyObj : null,
                c.Id == EventFivePotsRules.EventId ? fivePotsObj : null,
                c.Id == EventDiligentRules.EventId ? diligentObj : null,
                c.Id == EventSeriaCareRules.EventId ? seriaCareObj : null,
                c.Id == EventPowerCardsRules.EventId ? powerCardsObj : null,
                c.Id == EventDressUpRules.EventId ? dressUpObj : null,
                c.Id == EventAmazingBoxRules.EventId ? amazingBoxObj : null));
        }
        foreach (var kv in byId)
        {
            if (known.Contains(kv.Key)) continue;
            list.Add(MakeItem((ushort)kv.Key, $"未知活动（{kv.Key}）", false, "不在 ACT8 活动目录中的 DB 记录", false, 0, "", kv.Value));
        }

        return Json(new
        {
            ok = true,
            now,
            total = list.Count,
            catalog_total = EventRuntime.Catalog.Length,
            master = BuildEventMasterJson(master, masterPhase, now, checkedCount),
            checked_count = checkedCount,
            server_checked = serverChecked,
            active_count = activeCount,
            server_active = serverActive,
            server_total = serverTotal,
            display_total = displayTotal,
            server_online = IsServerOnline(out _, out _),
            channel_options = channelOptions,
            vault_region_options = EventVaultRules.RegionOptions,
            events = list,
        });
    }

#if !VANILLA
    // s252：读取活动 67「天界的神力」已保存配置（dnf_event_god_stats → EventGodConfig）。
    private EventGodConfig LoadEventGodConfigFromDb()
    {
        var cfg = new EventGodConfig();
        try
        {
            foreach (var r in Query("SELECT slot,value,channels FROM dnf_event_god_stats WHERE event_type=67 ORDER BY slot;"))
            {
                int slot = Convert.ToInt32(r["slot"]);
                if (slot < 0 || slot >= QolGodStats.Count || !EventGodConfig.IsAllowed(slot)) continue;
                int value = Convert.ToInt32(r["value"]);
                cfg.Values[slot] = Math.Clamp(value, -QolGodStats.MaxAbsValue, QolGodStats.MaxAbsValue);
                foreach (string s in (Convert.ToString(r["channels"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (byte.TryParse(s, out byte ch) && ch >= 1 && !cfg.Channels[slot].Contains(ch) &&
                        cfg.Channels[slot].Count < EventGodConfig.MaxChannelsPerStat)
                    {
                        cfg.Channels[slot].Add(ch);
                    }
                }
                cfg.Channels[slot].Sort();
            }
        }
        catch { /* 表不存在按未配置处理 */ }
        return cfg;
    }

    // s252：活动 67「天界的神力」前端回显对象（14 项，顺序与内辅「上帝模式」两列 7+7 完全一致）。
    private object BuildGodStatsJson()
    {
        EventGodConfig cfg = LoadEventGodConfigFromDb();
        var list = new List<object>();
        foreach (int idx in EventGodConfig.UiOrder)
        {
            var chIds = new List<int>();
            var chLabels = new List<string>();
            foreach (byte ch in cfg.Channels[idx])
            {
                chIds.Add(ch);
                chLabels.Add($"{ch:00} {ChannelNameOf(ch)}");
            }
            list.Add(new
            {
                index = idx,
                name = QolGodStats.Names[idx],
                unit = QolGodStats.IsPercent[idx] ? "%" : string.Empty,
                limit_cap = Math.Min(QolGodStats.LimitCap[idx], QolGodStats.MaxAbsValue),
                limit_kind = QolGodStats.LimitKind[idx],
                value = cfg.Values[idx],
                channels = chIds,
                channels_text = string.Join(" / ", chLabels),
            });
        }
        return list;
    }

    // s252：解析 WebGM 提交的 god_stats（14 项全部提交；每项 {index, value, channels}，channels 可空=全频道，可数组或逗号/斜杠分隔字符串）。
    private EventGodConfig ParseGodStats(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Array)
            throw new WebGmException("god_stats 必须是包含 14 项属性配置的数组（每项 {index, value, channels}）");
        var cfg = new EventGodConfig();
        var seen = new bool[QolGodStats.Count];
        var avail = AvailableChannels();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                throw new WebGmException("god_stats 的每一项必须是对象 {index, value, channels}");
            int index = -1;
            if (item.TryGetProperty("index", out var ie))
            {
                if (ie.ValueKind == JsonValueKind.Number) { if (!ie.TryGetInt32(out index)) index = -1; }
                else if (ie.ValueKind == JsonValueKind.String) { if (!int.TryParse((ie.GetString() ?? string.Empty).Trim(), out index)) index = -1; }
            }
            if (index < 0 || index >= QolGodStats.Count || !EventGodConfig.IsAllowed(index))
                throw new WebGmException($"god_stats 中的属性索引无效：{index}（仅支持 14 项角色面板属性）");
            string statName = QolGodStats.Names[index];
            if (seen[index])
                throw new WebGmException($"god_stats 中属性「{statName}」重复提交");
            seen[index] = true;

            int cap = Math.Min(QolGodStats.LimitCap[index], QolGodStats.MaxAbsValue);
            int value = 0;
            if (item.TryGetProperty("value", out var ve) && ve.ValueKind != JsonValueKind.Null)
            {
                if (ve.ValueKind == JsonValueKind.Number)
                {
                    if (!ve.TryGetInt32(out value))
                        throw new WebGmException($"「{statName}」数值无效：{ve.GetRawText()}（需为整数）");
                }
                else if (ve.ValueKind == JsonValueKind.String)
                {
                    string vs = (ve.GetString() ?? string.Empty).Trim();
                    if (vs.Length == 0) value = 0;
                    else
                    {
                        if (vs.StartsWith('+')) vs = vs[1..];
                        if (!int.TryParse(vs, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                            throw new WebGmException($"「{statName}」数值无效：「{ve.GetString()}」（需为整数）");
                    }
                }
                else
                {
                    throw new WebGmException($"「{statName}」数值无效：请填整数（如 4000 或 -500）");
                }
            }
            if (value < -cap || value > cap)
                throw new WebGmException($"「{statName}」数值超出范围：-{cap} ~ +{cap}（当前 {value}）");
            cfg.Values[index] = value;

            if (item.TryGetProperty("channels", out var ce) && ce.ValueKind != JsonValueKind.Null)
            {
                void AddChannelToken(string token)
                {
                    string s = (token ?? string.Empty).Trim();
                    if (s.Length == 0) return;
                    int cp = 0;
                    while (cp < s.Length && char.IsDigit(s[cp])) cp++;
                    if (cp == 0 || !int.TryParse(s[..cp], out int chId) || chId < 1 || chId > 255)
                        throw new WebGmException($"「{statName}」的可生效频道无效：「{token}」（需填频道编号 1..255，如 06 或 06,23；留空 = 全频道）");
                    if (avail.Count > 0 && !avail.Any(a => a.Id == chId))
                        throw new WebGmException($"「{statName}」的频道 {chId:00} 不存在（可用频道：{string.Join("、", avail.Select(a => a.Label))}）");
                    if (!cfg.Channels[index].Contains((byte)chId))
                    {
                        if (cfg.Channels[index].Count >= EventGodConfig.MaxChannelsPerStat)
                            throw new WebGmException($"「{statName}」的可生效频道最多设置 {EventGodConfig.MaxChannelsPerStat} 个");
                        cfg.Channels[index].Add((byte)chId);
                    }
                }
                if (ce.ValueKind == JsonValueKind.Array)
                {
                    foreach (var che in ce.EnumerateArray())
                    {
                        if (che.ValueKind == JsonValueKind.Number)
                        {
                            if (!che.TryGetInt32(out int chNum)) chNum = 0;
                            AddChannelToken(chNum.ToString(CultureInfo.InvariantCulture));
                        }
                        else if (che.ValueKind == JsonValueKind.String)
                        {
                            foreach (string p in (che.GetString() ?? string.Empty).Split([',', '，', ';', '；', '、', '/', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                                AddChannelToken(p);
                        }
                        else
                        {
                            throw new WebGmException($"「{statName}」的可生效频道格式无效：请填频道编号数组，如 [6,23]");
                        }
                    }
                }
                else if (ce.ValueKind == JsonValueKind.String)
                {
                    foreach (string p in (ce.GetString() ?? string.Empty).Split([',', '，', ';', '；', '、', '/', '\n', '\r', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        AddChannelToken(p);
                }
                else if (ce.ValueKind == JsonValueKind.Number)
                {
                    if (!ce.TryGetInt32(out int chNum)) chNum = 0;
                    AddChannelToken(chNum.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    throw new WebGmException($"「{statName}」的可生效频道格式无效：留空=全频道，或填频道编号数组 [6,23]");
                }
                cfg.Channels[index].Sort();
            }
        }
        foreach (int idx in EventGodConfig.UiOrder)
        {
            if (!seen[idx])
                throw new WebGmException($"god_stats 缺少属性「{QolGodStats.Names[idx]}」的配置，14 项必须全部提交（数值 0 表示该项不调整）");
        }
        return cfg;
    }

    private string GodConfigSummary(EventGodConfig cfg)
    {
        var parts = new List<string>();
        foreach (int idx in EventGodConfig.UiOrder)
        {
            int value = cfg.Values[idx];
            if (value == 0) continue;
            string chText = cfg.Channels[idx].Count > 0
                ? string.Join(" / ", cfg.Channels[idx].Select(c => $"{c:00} {ChannelNameOf(c)}"))
                : "全频道";
            string unit = QolGodStats.IsPercent[idx] ? "%" : string.Empty;
            parts.Add($"{QolGodStats.Names[idx]} {(value > 0 ? "+" : "")}{value}{unit}（{chText}）");
        }
        return parts.Count == 0
            ? "天界的神力=未配置（14 项全 0，开启也不会改变角色面板）"
            : $"天界的神力：已配置 {parts.Count} 项 —— {string.Join("、", parts)}";
    }

#endif

    // s244：读取活动 58「105度的宝库」已保存配置（dnf_event_vault），供 WebGM 回显。
    private object BuildVaultJson()
    {
        bool allCh = true, allD = true;
        var chIds = new List<int>();
        var regions = new List<string>();
        var itemIds = new List<int>();
        var monsters = new List<int>();
        var hells = new List<int>();
        try
        {
            var rows = Query("SELECT all_channels,all_dungeons,channels,regions,items,monsters,hells FROM dnf_event_vault WHERE event_type=58 LIMIT 1;");
            if (rows.Count > 0)
            {
                var r = rows[0];
                allCh = Convert.ToInt32(r["all_channels"]) != 0;
                allD = Convert.ToInt32(r["all_dungeons"]) != 0;
                foreach (string s in (Convert.ToString(r["channels"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (int.TryParse(s, out int ch) && ch >= 1 && ch <= 255 && !chIds.Contains(ch)) chIds.Add(ch);
                foreach (string s in (Convert.ToString(r["regions"]) ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (s.Length > 0 && !regions.Contains(s) && regions.Count < EventVaultConfig.MaxRegions) regions.Add(s);
                foreach (string s in (Convert.ToString(r["items"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (int.TryParse(s, out int it) && it >= 1 && it <= ushort.MaxValue && !itemIds.Contains(it) && itemIds.Count < EventVaultConfig.MaxItems) itemIds.Add(it);
                foreach (string s in (Convert.ToString(r["monsters"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (int.TryParse(s, out int mk) && mk >= 0 && mk <= 3 && !monsters.Contains(mk)) monsters.Add(mk);
                foreach (string s in (Convert.ToString(r["hells"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (int.TryParse(s, out int hd) && hd >= 0 && hd <= 3 && !hells.Contains(hd)) hells.Add(hd);
            }
        }
        catch { /* 表不存在按默认空配置处理 */ }
        if (chIds.Count > 0) allCh = false;
        if (regions.Count > 0) allD = false;
        chIds.Sort(); monsters.Sort(); hells.Sort();

        var avail = AvailableChannels();
        var chObjs = new List<object>();
        var chLabels = new List<string>();
        foreach (int chId in chIds)
        {
            var hit = avail.Find(x => x.Id == chId);
            string name = hit.Name ?? ChannelNameOf(chId);
            string label = hit.Label ?? $"{chId:00} {name}";
            chLabels.Add(label);
            chObjs.Add(new { channel_id = chId, name, label });
        }
        var itemObjs = new List<object>();
        foreach (int itemId in itemIds)
        {
            string itemName = _byId.TryGetValue((uint)itemId, out WebGmItem? it) ? it.Name : $"#{itemId}";
            itemObjs.Add(new { item_id = itemId, item_name = itemName });
        }
        string channelsText = string.Join("/", chLabels);
        return new
        {
            all_channels = allCh,
            all_dungeons = allD,
            channels = chObjs,
            channels_text = channelsText,
            regions,
            items = itemObjs,
            item_ids = itemIds,
            normal_monsters = monsters,
            normal_monsters_text = string.Join("/", monsters.Where(m => m >= 0 && m < EventVaultRules.MonsterNames.Length).Select(m => EventVaultRules.MonsterNames[m])),
            hell_difficulties = hells,
            hell_difficulties_text = string.Join("/", hells.Where(h => h >= 0 && h < EventVaultRules.HellNames.Length).Select(h => EventVaultRules.HellNames[h])),
        };
    }

    private static string VaultSummary(EventVaultConfig cfg, int probability)
    {
        string ch = cfg.Channels.Count > 0
            ? "指定频道 " + string.Join("、", cfg.Channels.Select(c => $"{c:00}"))
            : (cfg.AllChannels ? "全频道" : "未选频道（不生效）");
        string scope = cfg.Regions.Count > 0
            ? "地区 " + string.Join("、", cfg.Regions)
            : (cfg.AllDungeons ? "全地下城" : "未选地区（不生效）");
        string items = cfg.ItemIds.Count > 0
            ? $"物品 {cfg.ItemIds.Count} 件（{string.Join(",", cfg.ItemIds)}）"
            : "未配置物品（不生效）";
        string mon = cfg.MonsterKinds.Count > 0
            ? string.Join("/", cfg.MonsterKinds.Where(m => m < EventVaultRules.MonsterNames.Length).Select(m => EventVaultRules.MonsterNames[m]))
            : "全部普通怪（不含深渊）";
        string hell = cfg.HellDifficulties.Count > 0
            ? string.Join("/", cfg.HellDifficulties.Where(h => h < EventVaultRules.HellNames.Length).Select(h => EventVaultRules.HellNames[h]))
            : "全部深渊";
        return $"掉落概率={probability}%；{ch}；{scope}；{items}（每件独立判定）；击杀普通怪={mon}；击杀深渊={hell}";
    }

    // s254：解析活动 30「升级成长有礼活动」请求体里的 growth 配置（职业过滤 / 6 组升至等级奖励 / 每升 N 级 / 初次转职 / 一次觉醒）。
    private EventGrowthConfig ParseGrowthConfig(JsonElement el, bool enabled)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("growth 必须是对象（包含 classes / milestones / recurring_step 等）");
        var cfg = new EventGrowthConfig();

        string classesText = string.Empty;
        if (el.TryGetProperty("classes", out var ce) && ce.ValueKind != JsonValueKind.Null)
        {
            if (ce.ValueKind == JsonValueKind.Array)
                classesText = string.Join(",", ce.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? string.Empty));
            else if (ce.ValueKind == JsonValueKind.String)
                classesText = ce.GetString() ?? string.Empty;
            else
                throw new WebGmException("growth.classes 必须是职业名数组或逗号分隔字符串");
        }
        else if (el.TryGetProperty("classes_text", out var cte) && cte.ValueKind == JsonValueKind.String)
        {
            classesText = cte.GetString() ?? string.Empty;
        }
        cfg.Classes = EventGrowthRewardRules.SplitTokens(classesText);
        if (enabled && cfg.Classes.Count == 0)
            throw new WebGmException("活动 30「升级成长有礼活动」必须填写职业过滤（可填 全职业 / 鬼剑士 / 神枪手 / 圣职者 / 剑魂 / 阿修罗 / 剑圣 等，多个用逗号分隔；填入有效职业后灯亮生效）");
        List<string> unknown = EventGrowthRewardRules.UnknownTokens(cfg.Classes, EventPvfReader(), new ServerConfig { PvfPath = _ctx.PvfPath });
        if (unknown.Count > 0)
            throw new WebGmException($"职业过滤中有未识别的职业：{string.Join("、", unknown)}（可填：全职业 / 鬼剑士 / 格斗家 / 神枪手 / 魔法师 / 圣职者 / 女神枪手 / 暗夜使者，或具体转职名如 剑魂 / 阿修罗，一次觉醒名如 剑圣 / 大暗黑天；多个用逗号分隔）");

        void ResolveGrowthReward(long rawId, long rawCount, string label, out ushort itemId, out ushort count)
        {
            itemId = 0;
            count = 0;
            if (rawCount < 0 || rawCount > ushort.MaxValue)
                throw new WebGmException($"{label}数量必须在 0..65535 之间（留空或 0 = 0 参数不发放）");
            if (rawId <= 0)
            {
                if (rawCount > 0)
                    throw new WebGmException($"{label}填了数量但没填物品，请在物品名称下拉里选择");
                return;
            }
            if (rawId > ushort.MaxValue || !_byId.TryGetValue((uint)rawId, out WebGmItem? ritem))
                throw new WebGmException($"{label}物品无效：目录中没有该物品（id={rawId}），请从物品名称下拉里选择");
            itemId = (ushort)rawId;
            if (rawCount == 0)
                return;
            int rc = (int)rawCount;
            if (!ritem.Stackable) rc = 1;
            else if (ritem.StackLimit > 0 && (uint)rc > ritem.StackLimit)
                rc = (int)Math.Min(ritem.StackLimit, (uint)ushort.MaxValue);
            count = (ushort)rc;
        }

        // 六组升至 X 级奖励（始终展开为 slot 1..6，空组保留 level 方便 WebGM 回显）
        var milestones = new Dictionary<int, EventGrowthMilestone>();
        if (el.TryGetProperty("milestones", out var msEl) && msEl.ValueKind != JsonValueKind.Null)
        {
            if (msEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("growth.milestones 必须是数组（最多 6 组 {slot, level, item_id, count}）");
            foreach (var me in msEl.EnumerateArray())
            {
                if (me.ValueKind != JsonValueKind.Object)
                    throw new WebGmException("growth.milestones 的每一项必须是对象 {slot, level, item_id, count}");
                int slot = (int)JLong(me, "slot", 0);
                if (slot < 1 || slot > EventGrowthRewardRules.MaxMilestones)
                    throw new WebGmException("growth.milestones 的 slot 必须在 1..6 之间");
                if (milestones.ContainsKey(slot))
                    throw new WebGmException($"growth.milestones 第 {slot} 组重复提交");
                long levelRaw = JLong(me, "level", 0);
                if (levelRaw < 0 || levelRaw > EventGrowthRewardRules.MaxLevel)
                    throw new WebGmException($"第 {slot} 组「升至 X 级」等级必须在 0..{EventGrowthRewardRules.MaxLevel} 之间（留空 = 0 = 不触发）");
                long rid = JLong(me, "item_id", 0);
                if (rid <= 0 && me.TryGetProperty("name", out var rne) && rne.ValueKind == JsonValueKind.String)
                    rid = ResolveCatalogIdByName(rne.GetString() ?? string.Empty);
                long rcount = JLong(me, "count", 0);
                ResolveGrowthReward(rid, rcount, $"第 {slot} 组升至等级奖励", out ushort itemId, out ushort count);
                if (levelRaw == 0 && count > 0)
                    throw new WebGmException($"第 {slot} 组填了奖励但没填等级，请填写「升至 X 级」的等级（1..60）");
                milestones[slot] = new EventGrowthMilestone(slot, (int)levelRaw, itemId, count);
            }
        }
        for (int slot = 1; slot <= EventGrowthRewardRules.MaxMilestones; slot++)
        {
            cfg.Milestones.Add(milestones.TryGetValue(slot, out EventGrowthMilestone m)
                ? m
                : new EventGrowthMilestone(slot, 0, 0, 0));
        }

        long recStep = JLong(el, "recurring_step", 0);
        if (recStep < 0 || recStep > EventGrowthRewardRules.MaxLevel)
            throw new WebGmException($"「每升 X 级」的等级间隔必须在 0..{EventGrowthRewardRules.MaxLevel} 之间（留空 = 0 = 不触发）");
        long recId = JLong(el, "recurring_item_id", 0);
        if (recId <= 0 && el.TryGetProperty("recurring_name", out var rne2) && rne2.ValueKind == JsonValueKind.String)
            recId = ResolveCatalogIdByName(rne2.GetString() ?? string.Empty);
        long recCount = JLong(el, "recurring_item_count", 0);
        ResolveGrowthReward(recId, recCount, "「每升 X 级」奖励", out ushort recItem, out ushort recCnt);
        if (recStep == 0 && recCnt > 0)
            throw new WebGmException("填了「每升 X 级」奖励但没填等级间隔「每升多少级」，请填写每升 X 级的 X（1..60）");
        cfg.RecurringStep = (int)recStep;
        cfg.RecurringItemId = recItem;
        cfg.RecurringItemCount = recCnt;

        long jobId = JLong(el, "jobchange_item_id", 0);
        if (jobId <= 0 && el.TryGetProperty("jobchange_name", out var jne) && jne.ValueKind == JsonValueKind.String)
            jobId = ResolveCatalogIdByName(jne.GetString() ?? string.Empty);
        long jobCount = JLong(el, "jobchange_item_count", 0);
        ResolveGrowthReward(jobId, jobCount, "完成初次转职奖励", out ushort jobItem, out ushort jobCnt);
        cfg.JobChangeItemId = jobItem;
        cfg.JobChangeItemCount = jobCnt;

        long awkId = JLong(el, "awaken_item_id", 0);
        if (awkId <= 0 && el.TryGetProperty("awaken_name", out var ane) && ane.ValueKind == JsonValueKind.String)
            awkId = ResolveCatalogIdByName(ane.GetString() ?? string.Empty);
        long awkCount = JLong(el, "awaken_item_count", 0);
        ResolveGrowthReward(awkId, awkCount, "完成一次觉醒奖励", out ushort awkItem, out ushort awkCnt);
        cfg.AwakenItemId = awkItem;
        cfg.AwakenItemCount = awkCnt;

        return cfg;
    }

    // s244：解析活动 58 请求体里的 vault 配置对象（频道/地区/物品/怪物条件）；非法时抛 WebGmException。
    private EventVaultConfig ParseVaultConfig(JsonElement vaultEl)
    {
        if (vaultEl.ValueKind != JsonValueKind.Object)
            throw new WebGmException("vault 必须是对象（包含 all_channels / all_dungeons / channels / regions / item_ids / monster_kinds / hell_difficulties）");

        var cfg = new EventVaultConfig();
        cfg.AllChannels = !(vaultEl.TryGetProperty("all_channels", out var acEl) &&
                            (acEl.ValueKind == JsonValueKind.False || (acEl.ValueKind == JsonValueKind.Number && acEl.TryGetInt32(out int acNum) && acNum == 0)));
        cfg.AllDungeons = !(vaultEl.TryGetProperty("all_dungeons", out var adEl) &&
                            (adEl.ValueKind == JsonValueKind.False || (adEl.ValueKind == JsonValueKind.Number && adEl.TryGetInt32(out int adNum) && adNum == 0)));

        var avail = AvailableChannels();
        if (vaultEl.TryGetProperty("channels", out var chEl) && chEl.ValueKind != JsonValueKind.Null)
        {
            if (chEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("vault.channels 必须是数组，如 [\"格兰之森 A\",\"天帷巨兽 B\"] 或 [10,20]");
            foreach (var ce in chEl.EnumerateArray())
            {
                if (ce.ValueKind == JsonValueKind.Number)
                {
                    if (!ce.TryGetInt32(out int num) || num < 1 || num > 255)
                        throw new WebGmException($"频道无效：{ce.GetRawText()}（需填频道编号 1..255 或频道名称）");
                    if (avail.Count > 0 && !avail.Exists(a => a.Id == num))
                        throw new WebGmException($"频道 {num:00} 不存在（可用频道：{string.Join("、", avail.Select(a => a.Label))}）");
                    if (!cfg.Channels.Contains((byte)num))
                    {
                        if (cfg.Channels.Count >= 64) throw new WebGmException("指定频道最多 64 个");
                        cfg.Channels.Add((byte)num);
                    }
                    continue;
                }
                if (ce.ValueKind != JsonValueKind.String) continue;
                string tokenText = (ce.GetString() ?? string.Empty).Trim();
                if (tokenText.Length == 0) continue;
                foreach (string rawPart in tokenText.Split(['/', ',', '，', ';', '；', '、', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
                {
                    string part = rawPart.Trim();
                    if (part.Length == 0) continue;
                    var matches = new List<int>();
                    int p = 0;
                    while (p < part.Length && char.IsDigit(part[p])) p++;
                    if (p > 0 && (p == part.Length || char.IsWhiteSpace(part[p])))
                    {
                        if (!int.TryParse(part[..p], out int id) || id < 1 || id > 255 || (avail.Count > 0 && !avail.Exists(a => a.Id == id)))
                            throw new WebGmException($"频道无效：「{part}」——请填频道编号（如 10）或频道名称（如 格兰之森 A）");
                        matches.Add(id);
                    }
                    if (matches.Count == 0 && avail.Count > 0)
                    {
                        foreach (var a in avail)
                        {
                            if (string.Equals(a.Label, part, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(a.Name, part, StringComparison.OrdinalIgnoreCase) ||
                                (a.Name.Length > part.Length && a.Name.StartsWith(part, StringComparison.OrdinalIgnoreCase) &&
                                 (a.Name[part.Length] == ' ' || a.Name[part.Length] == '-')))
                            {
                                if (!matches.Contains(a.Id)) matches.Add(a.Id);
                            }
                        }
                    }
                    if (matches.Count == 0)
                        throw new WebGmException($"找不到频道「{part}」；可填频道编号（如 10）或频道名称（如 格兰之森 A；也可只填 格兰之森 = 该地区全部频道）");
                    foreach (int id in matches)
                    {
                        if (cfg.Channels.Contains((byte)id)) continue;
                        if (cfg.Channels.Count >= 64) throw new WebGmException("指定频道最多 64 个");
                        cfg.Channels.Add((byte)id);
                    }
                }
            }
            cfg.Channels.Sort();
            if (cfg.Channels.Count > 0) cfg.AllChannels = false;
        }

        if (vaultEl.TryGetProperty("regions", out var rgEl) && rgEl.ValueKind != JsonValueKind.Null)
        {
            if (rgEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("vault.regions 必须是数组，最多 3 个地区名");
            foreach (var re in rgEl.EnumerateArray())
            {
                if (re.ValueKind != JsonValueKind.String) continue;
                string raw = (re.GetString() ?? string.Empty).Trim();
                if (raw.Length == 0) continue;
                if (!EventVaultRules.IsKnownRegion(raw))
                    throw new WebGmException($"未知地区「{raw}」；可用地区：{string.Join("、", EventVaultRules.RegionOptions)}");
                string canonical = EventVaultRules.CanonicalRegion(raw);
                if (!cfg.Regions.Contains(canonical))
                {
                    if (cfg.Regions.Count >= EventVaultConfig.MaxRegions)
                        throw new WebGmException("指定地区最多 3 个");
                    cfg.Regions.Add(canonical);
                }
            }
            if (cfg.Regions.Count > 0) cfg.AllDungeons = false;
        }

        bool hasItemIds = vaultEl.TryGetProperty("item_ids", out var itemEl);
        if (!hasItemIds) hasItemIds = vaultEl.TryGetProperty("items", out itemEl);
        if (hasItemIds && itemEl.ValueKind != JsonValueKind.Null)
        {
            if (itemEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("vault.item_ids 必须是物品 ID 数组（最多 5 件）");
            foreach (var ie in itemEl.EnumerateArray())
            {
                long itemId = 0;
                if (ie.ValueKind == JsonValueKind.Number)
                {
                    if (!ie.TryGetInt64(out itemId)) itemId = 0;
                }
                else if (ie.ValueKind == JsonValueKind.String)
                {
                    string s = (ie.GetString() ?? string.Empty).Trim();
                    if (long.TryParse(s, out long parsed)) itemId = parsed;
                    else
                    {
                        WebGmItem? byName = _byId.Values.FirstOrDefault(x => string.Equals(x.Name, s, StringComparison.OrdinalIgnoreCase));
                        if (byName is not null) itemId = byName.Id;
                    }
                }
                else if (ie.ValueKind == JsonValueKind.Object)
                {
                    itemId = JLong(ie, "item_id", 0);
                    if (itemId <= 0 && ie.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                        itemId = ResolveCatalogIdByName(nEl.GetString() ?? string.Empty);
                }
                if (itemId <= 0 || itemId > ushort.MaxValue || !_byId.ContainsKey((uint)itemId))
                    throw new WebGmException($"掉落物品无效：{ie.GetRawText()}（请从物品目录下拉里选择）");
                if (!cfg.ItemIds.Contains((ushort)itemId))
                {
                    if (cfg.ItemIds.Count >= EventVaultConfig.MaxItems)
                        throw new WebGmException("掉落物品最多 5 件");
                    cfg.ItemIds.Add((ushort)itemId);
                }
            }
        }

        if (vaultEl.TryGetProperty("monster_kinds", out var mkEl) && mkEl.ValueKind != JsonValueKind.Null)
        {
            if (mkEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("vault.monster_kinds 必须是数组：0普通怪 / 1精英怪 / 2将领 / 3领主");
            foreach (var me in mkEl.EnumerateArray())
            {
                byte role = ParseVaultIndex(me, EventVaultRules.MonsterNames, "普通怪类别");
                if (!cfg.MonsterKinds.Contains(role)) cfg.MonsterKinds.Add(role);
            }
            cfg.MonsterKinds.Sort();
        }

        if (vaultEl.TryGetProperty("hell_difficulties", out var hdEl) && hdEl.ValueKind != JsonValueKind.Null)
        {
            if (hdEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("vault.hell_difficulties 必须是数组：0普通级深渊 / 1冒险级深渊 / 2勇士级深渊 / 3王者级深渊");
            foreach (var he in hdEl.EnumerateArray())
            {
                byte tier = ParseVaultIndex(he, EventVaultRules.HellNames, "深渊难度");
                if (!cfg.HellDifficulties.Contains(tier)) cfg.HellDifficulties.Add(tier);
            }
            cfg.HellDifficulties.Sort();
        }
        return cfg;
    }

    private static byte ParseVaultIndex(JsonElement el, string[] names, string what)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt32(out int v) && v >= 0 && v < names.Length)
                return (byte)v;
        }
        else if (el.ValueKind == JsonValueKind.String)
        {
            string s = (el.GetString() ?? string.Empty).Trim();
            for (int i = 0; i < names.Length; i++)
                if (string.Equals(names[i], s, StringComparison.OrdinalIgnoreCase))
                    return (byte)i;
        }
        throw new WebGmException($"{what}无效：{el.GetRawText()}（可选：{string.Join("、", names)}）");
    }

    // s244：从 dnf_event_vault 读回配置供保存结果摘要使用（无记录/表不存在返回默认）。
    private EventVaultConfig LoadVaultConfigFromDb()
    {
        var cfg = new EventVaultConfig();
        try
        {
            var rows = Query("SELECT all_channels,all_dungeons,channels,regions,items,monsters,hells FROM dnf_event_vault WHERE event_type=58 LIMIT 1;");
            if (rows.Count == 0) return cfg;
            var r = rows[0];
            cfg.AllChannels = Convert.ToInt32(r["all_channels"]) != 0;
            cfg.AllDungeons = Convert.ToInt32(r["all_dungeons"]) != 0;
            foreach (string s in (Convert.ToString(r["channels"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (byte.TryParse(s, out byte ch) && ch >= 1 && !cfg.Channels.Contains(ch) && cfg.Channels.Count < 64) cfg.Channels.Add(ch);
            foreach (string s in (Convert.ToString(r["regions"]) ?? string.Empty).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (s.Length > 0 && !cfg.Regions.Contains(s) && cfg.Regions.Count < EventVaultConfig.MaxRegions) cfg.Regions.Add(s);
            foreach (string s in (Convert.ToString(r["items"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (ushort.TryParse(s, out ushort it) && it > 0 && !cfg.ItemIds.Contains(it) && cfg.ItemIds.Count < EventVaultConfig.MaxItems) cfg.ItemIds.Add(it);
            foreach (string s in (Convert.ToString(r["monsters"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (byte.TryParse(s, out byte mk) && mk <= 3 && !cfg.MonsterKinds.Contains(mk)) cfg.MonsterKinds.Add(mk);
            foreach (string s in (Convert.ToString(r["hells"]) ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (byte.TryParse(s, out byte hd) && hd <= 3 && !cfg.HellDifficulties.Contains(hd)) cfg.HellDifficulties.Add(hd);
        }
        catch { /* ignore */ }
        if (cfg.Channels.Count > 0) cfg.AllChannels = false;
        if (cfg.Regions.Count > 0) cfg.AllDungeons = false;
        cfg.Channels.Sort(); cfg.MonsterKinds.Sort(); cfg.HellDifficulties.Sort();
        return cfg;
    }

    private bool TryValidateEventState(ushort id, int parameter1, out string error)
    {
        error = string.Empty;
        var probe = new EventRuntime();
        var records = new List<EventState>();
        // Replace 要求 id 严格递增；单条校验时直接传该 id。
        records.Add(new EventState(id, parameter1, 0));
        var def = EventRuntime.Find(id);
        if (def is null)
        {
#if VANILLA
            error = $"未知活动 id={id}（不在 ACT8 活动目录中）";
            return false;
#else
            if (!EventRuntime.HasClientHandler(id))
            {
                error = $"未知活动 id={id}（不在 ACT8 活动目录中）";
                return false;
            }
            return true; // 仅客户端展示的活动：参数不参与服务端效果
#endif
        }
        if (!probe.Replace(records))
        {
            error = $"参数不合法：id={id} parameter={parameter1}";
            return false;
        }
        return true;
    }

    private string PostEventSet(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long idRaw = JLong(root, "id");
        if (idRaw < 1 || idRaw > ushort.MaxValue) throw new WebGmException("活动 id 无效");
        ushort id = (ushort)idRaw;

        var catalog = EventRuntime.FindCatalogEntry(id);
#if VANILLA
        if (catalog is null)
            throw new WebGmException($"未知活动 id={id}（不在 ACT8 原版活动目录中）");
#else
        if (catalog is null && !EventRuntime.HasClientHandler(id))
            throw new WebGmException($"未知活动 id={id}（不在 ACT8 活动目录中）");
        // s209：活动 66「骑士源助力活动」由专属配置（dnf_knight_duel：开关 + 时段 + 8 骑士×2 据点频道）控制，不走 dnf_event_log 勾选
        if (id == 66)
            throw new WebGmException("活动 66「骑士源助力活动」由该行右侧的专属面板控制（开关 / 活动时段 / 8 位骑士据点频道），不走普通勾选，也不受活动总开关约束");
#endif

        bool enabled = root.TryGetProperty("enabled", out var en) &&
                       (en.ValueKind == JsonValueKind.True ||
                        (en.ValueKind == JsonValueKind.Number && en.TryGetInt64(out long enNum) && enNum != 0));
        string name = catalog?.Name ?? $"未知活动（{id}）";
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var existing = Query("SELECT parameter1 FROM dnf_event_log WHERE event_type=$1 LIMIT 1;", ("$1", id));
        int existingParam = existing.Count > 0 ? Convert.ToInt32(existing[0]["parameter1"]) : -1;

        int parameter1 = existingParam;
        bool hasParameter = root.TryGetProperty("parameter", out var pel) && pel.ValueKind == JsonValueKind.Number &&
                            pel.TryGetInt32(out parameter1);
        if (!hasParameter)
            parameter1 = existing.Count > 0 ? existingParam : -1; // -1 = 使用目录默认参数
        // s263：活动 49「开始注重打扮」不走普通活动参数（原掉率加成已废弃，统一清零；配置走 dress_up）
        if (id == EventDressUpRules.EventId)
            parameter1 = 0;
        // s263：活动 56「为了变强」配置（power_cards: 5 项概率 + 每角色每周期最多触发次数）；不走普通活动参数（原掉率加成已废弃，统一清零）
        if (id == EventPowerCardsRules.EventId)
            parameter1 = 0;
        // s264：活动 52「炽星魔盒的挑衅」不走普通活动参数（原掉率加成已废弃，统一清零；配置走 amazing_box）
        if (id == EventAmazingBoxRules.EventId)
            parameter1 = 0;
#if !VANILLA
        // s252：活动 67「天界的神力」不走普通活动参数（原掉率加成参数已废弃，统一清零；14 项属性与频道走 god_stats）
        if (id == EventGodConfig.EventId)
            parameter1 = 0;
#endif
        // s254：活动 30「升级成长有礼活动」不走普通活动参数（原势力战胜点加成参数已废弃，统一清零；配置走 growth）
        if (id == EventGrowthRewardRules.EventId)
            parameter1 = 0;
        // s255：活动 57「消费陷阱与拍卖行的保护费」不走普通活动参数（原掉率加成参数已废弃，统一清零；配置走 protection_fee）
        if (id == EventProtectionFeeRules.EventId)
            parameter1 = 0;
        // s256：活动 16「一个人怕孤单」不走普通活动参数（原补发金卡张数已废弃，统一清零；配置走 party_clear）
        if (id == EventPartyClearRules.EventId)
            parameter1 = 0;
        // s257：活动 24「师徒情深与恩断义绝」不走普通活动参数（原组队经验加成已废弃，统一清零；配置走 mentor）
        if (id == EventMentorRules.EventId)
            parameter1 = 0;
        // s258：活动 29「层层阻力，寸步难行」不走普通活动参数（配置走 stubborn）
        if (id == EventStubbornRules.EventId)
            parameter1 = 0;
        // s258：活动 43「暗夜使者升级活动 / 越战越勇」不走普通活动参数（原通关经验加成已废弃，配置走 thief_level）
        if (id == EventThiefLevelRules.EventId)
            parameter1 = 0;
        // s259：活动 69「谁是幸运儿？」不走普通活动参数（原掉率加成已废弃，配置走 lucky）
        if (id == EventLuckyRules.EventId)
            parameter1 = 0;
        // s259：活动 70「来自阿拉德的先辈们」不走普通活动参数（原掉率加成已废弃，配置走 apc_dolls）
        if (id == EventApcDollRules.EventId)
            parameter1 = 0;
        // s260：活动 71「COS装扮狂欢节」不走普通活动参数（原掉率加成已废弃，配置走 cos_party）
        if (id == EventCosPartyRules.EventId)
            parameter1 = 0;
        // s260：活动 72「五罐朝贺」不走普通活动参数（原掉率加成已废弃，配置走 five_pots）
        if (id == EventFivePotsRules.EventId)
            parameter1 = 0;
        // s261：活动 73「勤劳的你」不走普通活动参数（原掉率加成已废弃，配置走 diligent）
        if (id == EventDiligentRules.EventId)
            parameter1 = 0;
        // s262：活动 76「赛丽亚的呵护」不走普通活动参数（原赛丽亚房间装饰已废弃，配置走 seria_care）
        if (id == EventSeriaCareRules.EventId)
            parameter1 = 0;

        // s195：id=5 新建角色赠送物品 —— 自选最多 3 种物品（gift_items: [{item_id|name, count}]）；不传则保留原清单。
        List<(uint ItemId, ushort Count)>? giftItems = null;
        if (id == 5 && enabled && root.TryGetProperty("gift_items", out var giftsEl))
        {
            if (giftsEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("gift_items 必须是数组");
            giftItems = new List<(uint, ushort)>();
            foreach (var ge in giftsEl.EnumerateArray())
            {
                if (giftItems.Count >= 3) throw new WebGmException("新建角色赠送物品最多设置 3 种");
                if (ge.ValueKind != JsonValueKind.Object) throw new WebGmException("gift_items 的每一项必须是对象 {item_id, count}");
                long giftId = JLong(ge, "item_id", 0);
                if (giftId <= 0 && ge.TryGetProperty("name", out var gname) && gname.ValueKind == JsonValueKind.String)
                    giftId = ResolveCatalogIdByName(gname.GetString() ?? string.Empty);
                if (giftId <= 0 || giftId > ushort.MaxValue || !_byId.TryGetValue((uint)giftId, out WebGmItem? giftItem))
                    throw new WebGmException($"赠送物品无效：目录中没有该物品（id={giftId}），请从物品名称下拉里选择");
                long giftCount = JLong(ge, "count", 1);
                if (!giftItem.Stackable)
                {
                    giftCount = 1; // 非堆叠物品（装备/时装等）只能 1 件，与「发放物品」页一致
                }
                else
                {
                    long maxCount = Math.Min((long)giftItem.StackLimit, ushort.MaxValue);
                    if (giftCount < 1 || giftCount > maxCount)
                        throw new WebGmException($"「{giftItem.Name}」数量需在 1 ~ {maxCount} 之间（叠加上限）");
                }
                giftItems.Add(((uint)giftId, (ushort)giftCount));
            }
        }

        // s196：id=6 引导频道 —— 固定指定 1 个或多个频道（channels: [6] 或 [6,23,24]，元素可为编号或 "06 交易-拍卖行" 字符串）；不传则保留原频道清单。
        List<byte>? guideChannels = null;
        if (id == 6 && enabled && root.TryGetProperty("channels", out var chansEl))
        {
            if (chansEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("channels 必须是数组，例如 [6] 或 [6,23,24]");
            guideChannels = new List<byte>();
            var availChannels = AvailableChannels();
            foreach (var ce in chansEl.EnumerateArray())
            {
                int chId = 0;
                if (ce.ValueKind == JsonValueKind.Number)
                {
                    if (!ce.TryGetInt32(out chId)) chId = 0;
                }
                else if (ce.ValueKind == JsonValueKind.String)
                {
                    string cs = (ce.GetString() ?? string.Empty).Trim();
                    int cp = 0;
                    while (cp < cs.Length && char.IsDigit(cs[cp])) cp++;
                    if (cp == 0 || !int.TryParse(cs[..cp], out chId)) chId = 0;
                }
                if (chId < 1 || chId > 255)
                    throw new WebGmException($"频道无效：{ce.GetRawText()}（需填频道编号 1..255，如 06 = 交易-拍卖行）");
                if (availChannels.Count > 0 && !availChannels.Any(a => a.Id == chId))
                    throw new WebGmException($"频道 {chId:00} 不存在（可用频道：{string.Join("、", availChannels.Select(a => a.Label))}）");
                if (!guideChannels.Contains((byte)chId))
                {
                    if (guideChannels.Count >= 64) throw new WebGmException("指定频道最多 64 个");
                    guideChannels.Add((byte)chId);
                }
            }
        }

        // s199：id=12 土罐改版 —— pot_items = GM 填写的「道具名称关键词」数组（如 ["土罐的袖珍罐"] 或 ["土罐的袖珍罐", "魔盒"]）：
        // 名称包含任一关键词的随机开启类消耗品（袖珍罐 / 魔盒 / 随机盒 …）开启时生效；一个关键词也不必是完整名称（子串匹配）。
        // 全角括号（）与半角 () 等价（归一化后再匹配/存库）；不传 pot_items 则保留原关键词清单；传 [] 清空。
        List<string>? potKeywords = null;
        if (id == 12 && enabled && root.TryGetProperty("pot_items", out var potsEl))
        {
            if (potsEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("pot_items 必须是数组，例如 [\"土罐的袖珍罐\"] 或 [\"土罐的袖珍罐\", \"魔盒\"]");
            potKeywords = new List<string>();
            foreach (var pe in potsEl.EnumerateArray())
            {
                if (pe.ValueKind != JsonValueKind.String)
                    throw new WebGmException("pot_items 里每一项都必须是道具名称关键词（字符串），例如 \"土罐的袖珍罐\"、\"魔盒\"");
                string keyword = EventPotKeywordRules.NormalizeKeyword(pe.GetString() ?? string.Empty);
                if (keyword.Length == 0) continue;
                List<WebGmItem> matched = PotCatalogMatch(keyword);
                if (matched.Count == 0)
                    throw new WebGmException($"关键词「{keyword}」没有匹配到任何可随机开启的消耗品（支持 袖珍罐 / 魔盒 / 随机盒 等，如 土罐的袖珍罐、天空之海的神秘罐、105度燃魂袖珍罐、炽星魔盒；填名称的一部分即可，如 土罐的袖珍罐 = 全部土罐的袖珍罐）");
                if (!potKeywords.Contains(keyword))
                {
                    if (potKeywords.Count >= EventPotKeywordRules.MaxKeywords) throw new WebGmException($"关键词最多设置 {EventPotKeywordRules.MaxKeywords} 个");
                    potKeywords.Add(keyword);
                }
            }
        }

        // s211：活动 64「副本夺宝」/ 65「深渊燃魂」—— quality_rates = 六品质爆率数组（按 普通/高级/稀有/神器/史诗/勇者 顺序），单位 %，每项最多 2 位小数，六项合计必须 = 100%。
        // 不传则保留库里已保存的六档；传了必须合法（合计 = 100%）。
        int[]? qualityRates = null;
        if (EventQualityRateRules.IsQualityRateEvent(id) && root.TryGetProperty("quality_rates", out var qrEl))
        {
            if (qrEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("quality_rates 必须是数组：按【普通, 高级, 稀有, 神器, 史诗, 勇者】顺序填 6 个百分比，如 [50, 30, 15, 4, 0.9, 0.1]（合计必须 = 100）");
            var qArr = new int[EventQualityRateRules.QualityCount];
            int qk = 0;
            foreach (var qv in qrEl.EnumerateArray())
            {
                if (qk >= EventQualityRateRules.QualityCount)
                    throw new WebGmException("quality_rates 只能填 6 个值：普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者");
                int bp;
                if (qv.ValueKind == JsonValueKind.Number)
                {
                    if (!qv.TryGetDecimal(out decimal pct) || pct < 0m || pct > 100m || pct * 100m != decimal.Truncate(pct * 100m))
                        throw new WebGmException($"「{EventQualityRateRules.QualityNames[qk]}」爆率无效：{qv.GetRawText()}（需 0~100 的百分比，最多 2 位小数）");
                    bp = (int)(pct * 100m);
                }
                else if (qv.ValueKind == JsonValueKind.String)
                {
                    bp = EventQualityRateRules.ParsePercentBp(qv.GetString());
                    if (bp < 0)
                        throw new WebGmException($"「{EventQualityRateRules.QualityNames[qk]}」爆率无效：「{qv.GetString()}」（需 0~100 的百分比，最多 2 位小数，如 50 或 0.9）");
                }
                else
                {
                    throw new WebGmException($"「{EventQualityRateRules.QualityNames[qk]}」爆率无效：请填数字（百分比）");
                }
                qArr[qk++] = bp;
            }
            if (qk != EventQualityRateRules.QualityCount)
                throw new WebGmException($"quality_rates 需要 6 个值（普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者），当前只有 {qk} 个");
            int qSum = 0;
            foreach (int qx in qArr) qSum += qx;
            if (!EventQualityRateRules.ValidRates(qArr))
                throw new WebGmException($"六品质爆率合计必须 = 100%，当前合计 {EventQualityRateRules.FormatPercent(qSum)}%");
            qualityRates = qArr;
        }

        // s238：活动 60 / 59「免金币免材料」复选框 —— free_cost（bool）；不传沿用库里已保存值；取消勾选时配置保留（下次勾选沿用）
        bool? freeCost = null;
        if ((id == EventEnhanceRateRules.EventId || id == EventComposeRateRules.EventId) &&
            root.TryGetProperty("free_cost", out var freeEl) &&
            (freeEl.ValueKind == JsonValueKind.True || freeEl.ValueKind == JsonValueKind.False))
        {
            freeCost = freeEl.GetBoolean();
        }

        // s244：活动 58「105度的宝库」配置对象（频道/地区/物品/怪物条件）；不传则保留已保存配置
        EventVaultConfig? vaultCfg = null;
        if (id == EventVaultRules.EventId && root.TryGetProperty("vault", out var vaultEl) && vaultEl.ValueKind != JsonValueKind.Null)
            vaultCfg = ParseVaultConfig(vaultEl);

#if !VANILLA
        // s252：活动 67「天界的神力」14 项属性赋能 + 每项可生效频道；不传则保留已保存配置
        EventGodConfig? godStats = null;
        if (id == EventGodConfig.EventId && root.TryGetProperty("god_stats", out var godEl) && godEl.ValueKind != JsonValueKind.Null)
            godStats = ParseGodStats(godEl);
#endif

        // s253：活动 29「累计在线有奖活动」六套奖励（online_rewards: [{item_id|name, count}]，最多 6 套；数量 0/留空 = 不发放该套）
        List<(uint ItemId, ushort Count)>? onlineRewards = null;
        if (id == 29 && root.TryGetProperty("online_rewards", out var onlineEl) && onlineEl.ValueKind != JsonValueKind.Null)
        {
            if (onlineEl.ValueKind != JsonValueKind.Array)
                throw new WebGmException("online_rewards 必须是数组");
            onlineRewards = new List<(uint, ushort)>();
            foreach (var oe in onlineEl.EnumerateArray())
            {
                if (onlineRewards.Count >= 6) throw new WebGmException("累计在线奖励最多设置 6 套");
                if (oe.ValueKind != JsonValueKind.Object) throw new WebGmException("online_rewards 的每一项必须是对象 {item_id, count}");
                long rid = JLong(oe, "item_id", 0);
                if (rid <= 0 && oe.TryGetProperty("name", out var rname) && rname.ValueKind == JsonValueKind.String)
                    rid = ResolveCatalogIdByName(rname.GetString() ?? string.Empty);
                long rcount = JLong(oe, "count", 0);
                if (rcount < 0 || rcount > ushort.MaxValue)
                    throw new WebGmException("累计在线奖励数量必须在 0..65535 之间（0 = 不发放该套）");
                if (rid <= 0)
                {
                    if (rcount > 0) throw new WebGmException("累计在线奖励填了数量但没填物品，请在物品名称下拉里选择");
                    continue;
                }
                if (rid > ushort.MaxValue || !_byId.TryGetValue((uint)rid, out WebGmItem? ritem))
                    throw new WebGmException($"累计在线奖励物品无效：目录中没有该物品（id={rid}），请从物品名称下拉里选择");
                if (rcount == 0) continue; // 留空 / 0 = 不发放该套
                int rc = (int)rcount;
                if (!ritem.Stackable) rc = 1;
                else if (ritem.StackLimit > 0 && (uint)rc > ritem.StackLimit) rc = (int)Math.Min(ritem.StackLimit, (uint)ushort.MaxValue);
                onlineRewards.Add(((uint)rid, (ushort)rc));
            }
        }

        // s254：活动 30「升级成长有礼活动」配置（growth: 职业过滤 + 6 组升至等级奖励 + 每升 N 级 + 初次转职/一次觉醒奖励）
        EventGrowthConfig? growthCfg = null;
        if (id == EventGrowthRewardRules.EventId && root.TryGetProperty("growth", out var growthEl) && growthEl.ValueKind != JsonValueKind.Null)
            growthCfg = ParseGrowthConfig(growthEl, enabled);
        if (id == EventGrowthRewardRules.EventId && enabled && growthCfg is null)
        {
            growthCfg = LoadEventGrowthConfigFromDb();
            List<string> unknownGrowth = EventGrowthRewardRules.UnknownTokens(growthCfg.Classes, EventPvfReader(), new ServerConfig { PvfPath = _ctx.PvfPath });
            if (growthCfg.Classes.Count == 0 || unknownGrowth.Count > 0)
                throw new WebGmException("活动 30「升级成长有礼活动」还没有有效的职业过滤：请先在职业过滤框填写 全职业 / 剑魂 / 阿修罗 / 剑圣 等职业并点【保存并启用】（填入有效职业灯亮生效，留空不生效）");
        }

        // s255：活动 57「消费陷阱与拍卖行的保护费」配置（protection_fee: 押金 / 手续费 / 商城折扣或上涨）
        EventProtectionFeeConfig? protectionCfg = null;
        if (id == EventProtectionFeeRules.EventId)
        {
            if (root.TryGetProperty("protection_fee", out var protectionEl) && protectionEl.ValueKind != JsonValueKind.Null)
                protectionCfg = ParseProtectionFeeConfig(protectionEl);
            else
                protectionCfg = LoadEventProtectionFeeConfigFromDb(); // 未传配置（如单纯启用/关闭或页面只改时段）：沿用库内已保存配置
        }

        // s256：活动 16「一个人怕孤单」配置（party_clear: 好友/公会人数、地区、累计次数、物品、金币、点券）
        EventPartyClearConfig? partyClearCfg = null;
        if (id == EventPartyClearRules.EventId)
        {
            if (root.TryGetProperty("party_clear", out var partyEl) && partyEl.ValueKind != JsonValueKind.Null)
                partyClearCfg = ParseEventPartyClearConfig(partyEl);
            else
                partyClearCfg = LoadEventPartyClearConfigFromDb();
            if (enabled && !partyClearCfg.IsUsable)
                throw new WebGmException("活动 16「一个人怕孤单」还没有有效配置：请填写好友/公会成员人数、地区、累计次数与赠送物品后再启用");
        }

        // s257：活动 24「师徒情深与恩断义绝」配置（mentor: 徒弟 3 件装备、师父金币/点券、解除双方各付金币）
        EventMentorConfig? mentorCfg = null;
        if (id == EventMentorRules.EventId)
        {
            if (root.TryGetProperty("mentor", out var mentorEl) && mentorEl.ValueKind != JsonValueKind.Null)
                mentorCfg = ParseEventMentorConfig(mentorEl);
            else
                mentorCfg = LoadEventMentorConfigFromDb();
            if (enabled && !mentorCfg.IsUsable)
                throw new WebGmException("活动 24「师徒情深与恩断义绝」还没有有效配置：徒弟的三个装备框都必填、只能选装备（不能留空）后再启用");
        }

        // s258：活动 29「层层阻力，寸步难行」配置（stubborn: 7 项属性每层扣减 + 商城点券手续费 + 交易手续费）
        EventStubbornConfig? stubbornCfg = null;
        if (id == EventStubbornRules.EventId)
        {
            if (root.TryGetProperty("stubborn", out var stubbornEl) && stubbornEl.ValueKind != JsonValueKind.Null)
                stubbornCfg = ParseEventStubbornConfig(stubbornEl);
            else
                stubbornCfg = LoadEventStubbornConfigFromDb();
            if (enabled && !stubbornCfg.HasAnyPenalty)
                throw new WebGmException("活动 29「层层阻力，寸步难行」还没有有效配置：7 项属性扣减与商城/交易手续费至少填写一项后再启用");
        }

        // s258：活动 43「暗夜使者升级活动 / 越战越勇」配置（thief_level: 每升 N 级 / 金币 / 点券 / 装备品质）
        EventThiefLevelConfig? thiefLevelCfg = null;
        if (id == EventThiefLevelRules.EventId)
        {
            if (root.TryGetProperty("thief_level", out var thiefEl) && thiefEl.ValueKind != JsonValueKind.Null)
                thiefLevelCfg = ParseEventThiefLevelConfig(thiefEl);
            else
                thiefLevelCfg = LoadEventThiefLevelConfigFromDb();
            if (enabled && !thiefLevelCfg.IsUsable)
                throw new WebGmException("活动 43「暗夜使者升级活动 / 越战越勇」还没有有效配置：请填写每升 N 级（1~60），并至少填写金币、点券或装备品质之一后再启用");
        }

        // s259：活动 69「谁是幸运儿？」配置（lucky: 每隔 N 分钟 / 抽取 N 人 / 金币 / 点券）
        EventLuckyConfig? luckyCfg = null;
        if (id == EventLuckyRules.EventId)
        {
            if (root.TryGetProperty("lucky", out var luckyEl) && luckyEl.ValueKind != JsonValueKind.Null)
                luckyCfg = ParseEventLuckyConfig(luckyEl);
            else
                luckyCfg = LoadEventLuckyConfigFromDb();
            if (enabled && !luckyCfg.IsUsable)
                throw new WebGmException("活动 69「谁是幸运儿？」还没有有效配置：请填写「每隔多少分钟」（1~65535）、抽取人数（1~999），并至少填写金币或点券之一后再启用");
        }

        // s259：活动 70「来自阿拉德的先辈们」配置（apc_dolls: 每隔 N 分钟 / 1~10 种 APC 人偶及各自数量）
        EventApcDollConfig? apcDollCfg = null;
        if (id == EventApcDollRules.EventId)
        {
            if (root.TryGetProperty("apc_dolls", out var apcEl) && apcEl.ValueKind != JsonValueKind.Null)
                apcDollCfg = ParseEventApcDollConfig(apcEl);
            else
                apcDollCfg = LoadEventApcDollConfigFromDb();
            if (enabled && !apcDollCfg.IsUsable)
                throw new WebGmException("活动 70「来自阿拉德的先辈们」还没有有效配置：请填写「每隔多少分钟」（1~65535），并至少选择 1 种 APC 人偶、填写每种数量（1~1000）后再启用");
        }

        // s260：活动 71「COS装扮狂欢节」配置（cos_party: 累计在线 N 分钟 / 随机发 K 种 COS 消耗品 / 第 1~K 种各自数量）
        EventCosPartyConfig? cosPartyCfg = null;
        if (id == EventCosPartyRules.EventId)
        {
            if (root.TryGetProperty("cos_party", out var cosEl) && cosEl.ValueKind != JsonValueKind.Null)
                cosPartyCfg = ParseEventCosPartyConfig(cosEl);
            else
                cosPartyCfg = LoadEventCosPartyConfigFromDb();
            if (enabled && !cosPartyCfg.IsUsable)
                throw new WebGmException("活动 71「COS装扮狂欢节」还没有有效配置：请填写累计在线分钟数（1~65535）、随机发放种数（1~10），并把每一种的数量（1~100）全部填好后再启用");
        }

        // s260：活动 72「五罐朝贺」配置（five_pots: 每消耗多少疲劳值 / 每种袖珍罐数量）
        EventFivePotsConfig? fivePotsCfg = null;
        if (id == EventFivePotsRules.EventId)
        {
            if (root.TryGetProperty("five_pots", out var fiveEl) && fiveEl.ValueKind != JsonValueKind.Null)
                fivePotsCfg = ParseEventFivePotsConfig(fiveEl);
            else
                fivePotsCfg = LoadEventFivePotsConfigFromDb();
            if (enabled && !fivePotsCfg.IsUsable)
                throw new WebGmException("活动 72「五罐朝贺」还没有有效配置：请填写每消耗多少疲劳值（1~65535）以及每种袖珍罐数量（1~1000）后再启用");
        }

        // s261：活动 73「勤劳的你」配置（diligent: 需完成任务数 / 任务类型（主线/支线/重复/成就/每日，可多选） / 金币 / 点券）
        EventDiligentConfig? diligentCfg = null;
        if (id == EventDiligentRules.EventId)
        {
            if (root.TryGetProperty("diligent", out var diligentEl) && diligentEl.ValueKind != JsonValueKind.Null)
                diligentCfg = ParseEventDiligentConfig(diligentEl);
            else
                diligentCfg = LoadEventDiligentConfigFromDb();
            if (enabled && !diligentCfg.IsUsable)
                throw new WebGmException("活动 73「勤劳的你」还没有有效配置：请填写需完成的任务数（1~65535）、至少勾选 1 种任务类型（主线/支线/重复/成就/每日），并且金币与点券至少一项大于 0（均 ≤ 999999999）后再启用");
        }

        // s262：活动 76「赛丽亚的呵护」配置（seria_care: 赛丽亚房间累计在线分钟数 + 黑/白/红/蓝/无/金小晶块各数量）
        EventSeriaCareConfig? seriaCareCfg = null;
        if (id == EventSeriaCareRules.EventId)
        {
            if (root.TryGetProperty("seria_care", out var seriaEl) && seriaEl.ValueKind != JsonValueKind.Null)
                seriaCareCfg = ParseEventSeriaCareConfig(seriaEl);
            else
                seriaCareCfg = LoadEventSeriaCareConfigFromDb();
            if (enabled && !seriaCareCfg.IsUsable)
                throw new WebGmException("活动 76「赛丽亚的呵护」还没有有效配置：请填写在赛丽亚的房间累计在线分钟数（1~65535），并填写 黑/白/红/蓝/无/金 色小晶块各自数量（1~1000）后再启用");
        }

        // s263：活动 56「为了变强」配置（power_cards: 5 项强化券概率（最多 3 位小数、合计 1）+ 每角色每周期最多触发次数）
        EventPowerCardsConfig? powerCardsCfg = null;
        if (id == EventPowerCardsRules.EventId)
        {
            if (root.TryGetProperty("power_cards", out var powerEl) && powerEl.ValueKind != JsonValueKind.Null)
                powerCardsCfg = ParseEventPowerCardsConfig(powerEl);
            else
                powerCardsCfg = LoadEventPowerCardsConfigFromDb();
            if (enabled && !powerCardsCfg.IsUsable)
                throw new WebGmException("活动 56「为了变强」还没有有效配置：请填写 +5 / +7 / +8 / +10 / +12 共 5 项强化券概率（每项 0~1、最多 3 位小数、合计必须为 1），并填写每名角色每周期最多触发次数（1~9999）后再启用");
        }

        // s263：活动 49「开始注重打扮」配置（dress_up: 7 项装扮兑换券概率（最多 3 位小数、合计 1））
        EventDressUpConfig? dressUpCfg = null;
        if (id == EventDressUpRules.EventId)
        {
            if (root.TryGetProperty("dress_up", out var dressEl) && dressEl.ValueKind != JsonValueKind.Null)
                dressUpCfg = ParseEventDressUpConfig(dressEl);
            else
                dressUpCfg = LoadEventDressUpConfigFromDb();
            if (enabled && !dressUpCfg.IsUsable)
                throw new WebGmException("活动 49「开始注重打扮」还没有有效配置：请填写普通(7天/30天/无期限)、高级(7天/30天/无期限)、稀有装扮兑换券共 7 项概率（每项 0~1、最多 3 位小数、合计必须为 1）后再启用");
        }

        // s264：活动 52「炽星魔盒的挑衅」配置（amazing_box: 每消耗多少个魔锤 / 获得多少个炽星魔盒）
        EventAmazingBoxConfig? amazingBoxCfg = null;
        if (id == EventAmazingBoxRules.EventId)
        {
            if (root.TryGetProperty("amazing_box", out var amazingEl) && amazingEl.ValueKind != JsonValueKind.Null)
                amazingBoxCfg = ParseEventAmazingBoxConfig(amazingEl);
            else
                amazingBoxCfg = LoadEventAmazingBoxConfigFromDb();
            if (enabled && !amazingBoxCfg.IsUsable)
                throw new WebGmException("活动 52「炽星魔盒的挑衅」还没有有效配置：请填写每消耗多少个魔锤（1~65535）以及获得多少个炽星魔盒（1~1000）后再启用");
        }

        if (enabled)
        {
            // s202：id=13 点券狂欢活动的参数上限 65535 → 9,999,999（其它活动仍守 16 位参数 0..65535）。
            int parameterUpper = id == 13 ? EventCeraPartyRules.MaxDailyCera : (id == EventVaultRules.EventId ? 100 : ushort.MaxValue);
            if (parameter1 < -1 || parameter1 > parameterUpper)
                throw new WebGmException(id == 13
                    ? $"parameter 必须在 0..{EventCeraPartyRules.MaxDailyCera} 之间（-1 表示用默认值）"
                    : id == EventVaultRules.EventId
                        ? "活动 58「105度的宝库」的掉落概率必须在 0~100 之间（-1 表示用默认值 100）"
                        : "parameter 必须在 0..65535 之间（-1 表示用默认值）");
            // s229：活动 60「装备强化乐翻天」—— 强化成功率 0..100 整数（0 = 必定失败，100 = 必定成功）；留空 / -1 / 65535 = 系统强化率（不干预）
            if (id == EventEnhanceRateRules.EventId && !EventEnhanceRateRules.IsSystemRate(parameter1) &&
                parameter1 > EventEnhanceRateRules.MaxPercent)
                throw new WebGmException("活动 60「装备强化乐翻天」的强化成功率必须在 0~100 之间（0 = 必定失败，100 = 必定成功）；留空 / 65535 = 系统强化率（不干预）；每次保存都会清空全服内辅管家 巅峰模式 模块4 的强化效果，活动开启期间管家模块4 锁定（修改无法保存也不生效）");
            // s232：活动 59「天空套的合同旅途」—— 天空套（稀有装扮）合成率 0..100 整数（0 = 永不出稀有，100 = 必中稀有）；留空 / -1 / 65535 = 系统合成率（不干预）
            if (id == EventComposeRateRules.EventId && !EventComposeRateRules.IsSystemRate(parameter1) &&
                parameter1 > EventComposeRateRules.MaxPercent)
                throw new WebGmException("活动 59「天空套的合同旅途」的天空套合成率必须在 0~100 之间（0 = 永不出稀有，100 = 必中稀有）；留空 / 65535 = 系统合成率（不干预）；每次保存都会清空全服内辅管家 巅峰模式 模块5 的合成必中率，活动开启期间管家模块5 锁定（修改无法保存也不生效）");
            if (!TryValidateEventState(id, parameter1, out string verr))
                throw new WebGmException(verr);

            Exec(
                "INSERT INTO dnf_event_log(event_type,parameter1,parameter2,start_time,end_time) VALUES($1,$2,0,$3,0) " +
                "ON CONFLICT(event_type) DO UPDATE SET parameter1=excluded.parameter1,parameter2=0," +
                "start_time=excluded.start_time,end_time=0;",
                ("$1", id), ("$2", parameter1), ("$3", now - 5));

            if (id == 5 && giftItems is not null)
            {
                EnsureEventGiftTable();
                Exec("DELETE FROM dnf_event_gift_items WHERE event_type=5;");
                for (int slot = 0; slot < giftItems.Count; slot++)
                {
                    Exec("INSERT INTO dnf_event_gift_items(event_type,slot,item_id,item_count) VALUES(5,$1,$2,$3);",
                        ("$1", slot + 1), ("$2", (long)giftItems[slot].ItemId), ("$3", (long)giftItems[slot].Count));
                }
            }

            // s196：id=6 引导频道 —— 写 dnf_event_channels（slot 1..N，按请求顺序）
            if (id == 6 && guideChannels is not null)
            {
                EnsureEventChannelTable();
                Exec("DELETE FROM dnf_event_channels WHERE event_type=6;");
                for (int slot = 0; slot < guideChannels.Count; slot++)
                {
                    Exec("INSERT INTO dnf_event_channels(event_type,slot,channel_id) VALUES(6,$1,$2);",
                        ("$1", slot + 1), ("$2", (long)guideChannels[slot]));
                }
            }

            // s199：id=12 土罐改版 —— 写 dnf_event_pot_keywords（slot 1..N，按请求顺序，最多 16 个名称关键词）
            if (id == 12 && potKeywords is not null)
            {
                EnsureEventPotTable();
                Exec("DELETE FROM dnf_event_pot_keywords WHERE event_type=12;");
                for (int slot = 0; slot < potKeywords.Count; slot++)
                {
                    Exec("INSERT INTO dnf_event_pot_keywords(event_type,slot,keyword) VALUES(12,$1,$2);",
                        ("$1", slot + 1), ("$2", potKeywords[slot]));
                }
            }

            // s211：活动 64/65 六品质爆率 —— 写 dnf_event_quality_rates（slot 0..5，rate 万分比）
            if (EventQualityRateRules.IsQualityRateEvent(id) && qualityRates is not null)
            {
                EnsureEventQualityTable();
                Exec("DELETE FROM dnf_event_quality_rates WHERE event_type=$1;", ("$1", id));
                for (int slot = 0; slot < EventQualityRateRules.QualityCount; slot++)
                {
                    Exec("INSERT INTO dnf_event_quality_rates(event_type,slot,rate) VALUES($1,$2,$3);",
                        ("$1", id), ("$2", slot), ("$3", qualityRates[slot]));
                }
            }

            // s253：活动 29「累计在线有奖活动」—— 写 dnf_event_online_rewards（slot 1..6，只存非 0 的奖励套；空 = 清空奖励）
            if (id == 29 && onlineRewards is not null)
            {
                EnsureEventOnlineTable();
                Exec("DELETE FROM dnf_event_online_rewards WHERE event_type=29;");
                for (int slot = 0; slot < onlineRewards.Count && slot < 6; slot++)
                {
                    Exec("INSERT INTO dnf_event_online_rewards(event_type,slot,item_id,item_count) VALUES(29,$1,$2,$3);",
                        ("$1", slot + 1), ("$2", (long)onlineRewards[slot].ItemId), ("$3", (long)onlineRewards[slot].Count));
                }
            }
        }
        else
        {
            // 取消勾选只删 dnf_event_log 行；dnf_event_gift_items / dnf_event_channels / dnf_event_pot_keywords 里的配置保留，下次勾选自动沿用。
            Exec("DELETE FROM dnf_event_log WHERE event_type=$1;", ("$1", id));
        }

        // s238：活动 60 / 59「免金币免材料」—— 写 dnf_event_free_flags（开启/关闭状态都写，配置保留）
        if ((id == EventEnhanceRateRules.EventId || id == EventComposeRateRules.EventId) && freeCost.HasValue)
        {
            EnsureEventFreeTable();
            Exec("INSERT INTO dnf_event_free_flags(event_type,free_cost) VALUES($1,$2) " +
                 "ON CONFLICT(event_type) DO UPDATE SET free_cost=excluded.free_cost;",
                ("$1", id), ("$2", freeCost.Value ? 1 : 0));
        }

        // s244：活动 58「105度的宝库」—— 写 dnf_event_vault（开启/关闭状态都可保存配置）
        if (id == EventVaultRules.EventId && vaultCfg is not null)
        {
            EnsureEventVaultTable();
            Exec("INSERT INTO dnf_event_vault(event_type,all_channels,all_dungeons,channels,regions,items,monsters,hells) " +
                 "VALUES(58,$1,$2,$3,$4,$5,$6,$7) ON CONFLICT(event_type) DO UPDATE SET " +
                 "all_channels=excluded.all_channels,all_dungeons=excluded.all_dungeons,channels=excluded.channels," +
                 "regions=excluded.regions,items=excluded.items,monsters=excluded.monsters,hells=excluded.hells;",
                ("$1", vaultCfg.AllChannels ? 1 : 0), ("$2", vaultCfg.AllDungeons ? 1 : 0),
                ("$3", string.Join(",", vaultCfg.Channels)), ("$4", string.Join("|", vaultCfg.Regions)),
                ("$5", string.Join(",", vaultCfg.ItemIds)), ("$6", string.Join(",", vaultCfg.MonsterKinds)),
                ("$7", string.Join(",", vaultCfg.HellDifficulties)));
        }

#if !VANILLA
        // s252：活动 67「天界的神力」—— 写 dnf_event_god_stats（开启/关闭状态都可保存配置；14 项全部落库）
        if (id == EventGodConfig.EventId && godStats is not null)
        {
            EnsureEventGodStatsTable();
            Exec("DELETE FROM dnf_event_god_stats WHERE event_type=67;");
            foreach (int idx in EventGodConfig.UiOrder)
            {
                Exec("INSERT INTO dnf_event_god_stats(event_type,slot,value,channels) VALUES(67,$1,$2,$3);",
                    ("$1", idx), ("$2", godStats.Values[idx]), ("$3", string.Join(",", godStats.Channels[idx])));
            }
        }
#endif

        // s254：活动 30「升级成长有礼活动」—— 写 dnf_event_growth + dnf_event_growth_milestones（开启/关闭状态都可保存配置）
        if (id == EventGrowthRewardRules.EventId && growthCfg is not null)
        {
            EnsureEventGrowthTables();
            Exec("INSERT INTO dnf_event_growth(event_type,classes,recurring_step,recurring_item_id,recurring_item_count," +
                 "jobchange_item_id,jobchange_item_count,awaken_item_id,awaken_item_count,updated_at) " +
                 "VALUES(30,$1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT(event_type) DO UPDATE SET " +
                 "classes=excluded.classes,recurring_step=excluded.recurring_step,recurring_item_id=excluded.recurring_item_id," +
                 "recurring_item_count=excluded.recurring_item_count,jobchange_item_id=excluded.jobchange_item_id," +
                 "jobchange_item_count=excluded.jobchange_item_count,awaken_item_id=excluded.awaken_item_id," +
                 "awaken_item_count=excluded.awaken_item_count,updated_at=excluded.updated_at;",
                ("$1", string.Join(",", growthCfg.Classes)), ("$2", (long)growthCfg.RecurringStep),
                ("$3", (long)growthCfg.RecurringItemId), ("$4", (long)growthCfg.RecurringItemCount),
                ("$5", (long)growthCfg.JobChangeItemId), ("$6", (long)growthCfg.JobChangeItemCount),
                ("$7", (long)growthCfg.AwakenItemId), ("$8", (long)growthCfg.AwakenItemCount), ("$9", now));
            Exec("DELETE FROM dnf_event_growth_milestones WHERE event_type=30;");
            foreach (EventGrowthMilestone m in growthCfg.Milestones)
            {
                Exec("INSERT INTO dnf_event_growth_milestones(event_type,slot,level,item_id,item_count) VALUES(30,$1,$2,$3,$4);",
                    ("$1", (long)m.Slot), ("$2", (long)m.Level), ("$3", (long)m.ItemId), ("$4", (long)m.Count));
            }
            // s255：重置本轮基线进度 —— 之后角色首次被核对时只记录当前等级/转职/觉醒，不补发活动开始前已存在的状态
            Exec("DELETE FROM dnf_event_growth_progress WHERE event_type=30;");
        }

        // s255：活动 57「消费陷阱与拍卖行的保护费」—— 写 dnf_event_protection_fee（开启/关闭状态都可保存配置）
        if (id == EventProtectionFeeRules.EventId && protectionCfg is not null)
        {
            EnsureEventProtectionFeeTable();
            SaveProtectionFeeConfig(protectionCfg);
        }

        // s256：活动 16「一个人怕孤单」—— 写 dnf_event_party_clear 并重置本轮累计进度（开启/关闭状态都可保存配置）
        if (id == EventPartyClearRules.EventId && partyClearCfg is not null)
        {
            EnsureEventPartyClearTable();
            SaveEventPartyClearConfig(partyClearCfg);
        }

        // s257：活动 24「师徒情深与恩断义绝」—— 写 dnf_event_mentor（开启/关闭状态都可保存配置）
        if (id == EventMentorRules.EventId && mentorCfg is not null)
        {
            EnsureEventMentorTable();
            SaveEventMentorConfig(mentorCfg);
        }

        // s258：活动 29「层层阻力，寸步难行」—— 写 dnf_event_stubborn（开启/关闭状态都可保存配置）
        if (id == EventStubbornRules.EventId && stubbornCfg is not null)
        {
            EnsureEventStubbornTable();
            SaveEventStubbornConfig(stubbornCfg);
        }

        // s258：活动 43「暗夜使者升级活动 / 越战越勇」—— 写 dnf_event_thief_level 并重置本轮等级基线
        if (id == EventThiefLevelRules.EventId && thiefLevelCfg is not null)
        {
            EnsureEventThiefLevelTables();
            SaveEventThiefLevelConfig(thiefLevelCfg);
        }

        // s259：活动 69「谁是幸运儿？」—— 写 dnf_event_lucky 并重置本轮整点结算进度（活动开启时间会刷新为新的 stamp）
        if (id == EventLuckyRules.EventId && luckyCfg is not null)
        {
            EnsureEventLuckyTables();
            SaveEventLuckyConfig(luckyCfg);
        }

        // s259：活动 70「来自阿拉德的先辈们」—— 写 dnf_event_apc_dolls / dnf_event_apc_items 并重置本轮整点发放进度
        if (id == EventApcDollRules.EventId && apcDollCfg is not null)
        {
            EnsureEventApcDollTables();
            SaveEventApcDollConfig(apcDollCfg);
        }

        // s260：活动 71「COS装扮狂欢节」—— 写 dnf_event_cos_party / dnf_event_cos_counts 并重置本轮角色累计在线进度
        if (id == EventCosPartyRules.EventId && cosPartyCfg is not null)
        {
            EnsureEventCosPartyTables();
            SaveEventCosPartyConfig(cosPartyCfg);
        }

        // s260：活动 72「五罐朝贺」—— 写 dnf_event_five_pots 并重置本轮角色累计消耗疲劳进度
        if (id == EventFivePotsRules.EventId && fivePotsCfg is not null)
        {
            EnsureEventFivePotsTables();
            SaveEventFivePotsConfig(fivePotsCfg);
        }

        // s261：活动 73「勤劳的你」—— 写 dnf_event_diligent 并重置本轮角色累计完成任务进度
        if (id == EventDiligentRules.EventId && diligentCfg is not null)
        {
            EnsureEventDiligentTables();
            SaveEventDiligentConfig(diligentCfg);
        }

        // s262：活动 76「赛丽亚的呵护」—— 写 dnf_event_seria_care 并重置本轮角色在赛丽亚房间累计在线进度
        if (id == EventSeriaCareRules.EventId && seriaCareCfg is not null)
        {
            EnsureEventSeriaCareTables();
            SaveEventSeriaCareConfig(seriaCareCfg);
        }

        // s263：活动 56「为了变强」—— 写 dnf_event_power_cards 并重置本轮触发次数
        if (id == EventPowerCardsRules.EventId && powerCardsCfg is not null)
        {
            EnsureEventPowerCardsTables();
            SaveEventPowerCardsConfig(powerCardsCfg);
        }

        // s263：活动 49「开始注重打扮」—— 写 dnf_event_dress_up 并重置本轮购买高级时装进度
        if (id == EventDressUpRules.EventId && dressUpCfg is not null)
        {
            EnsureEventDressUpTables();
            SaveEventDressUpConfig(dressUpCfg);
        }

        // s264：活动 52「炽星魔盒的挑衅」—— 写 dnf_event_amazing_box 并重置本轮累计消耗魔锤进度
        if (id == EventAmazingBoxRules.EventId && amazingBoxCfg is not null)
        {
            EnsureEventAmazingBoxTables();
            SaveEventAmazingBoxConfig(amazingBoxCfg);
        }

        int effectiveParam = parameter1 >= 0 ? parameter1 : (int)(catalog?.DefaultParameter ?? 0);
        string effective = parameter1 >= 0
            ? $"参数={effectiveParam}"
            : $"参数=默认（{effectiveParam}）";
        // s229：活动 60「装备强化乐翻天」—— 强化成功率摘要（留空 / -1 / 65535 = 系统强化率不干预）
        // s231：GM 每次保存/调整（含取消勾选）全服清空内辅管家巅峰模式 模块4 的强化成功率
        // s234：活动 60 开启期间管家模块4 锁定（修改无法保存也不生效），活动关闭后管家才可使用
        if (id == EventEnhanceRateRules.EventId)
            effective = (EventEnhanceRateRules.IsSystemRate(parameter1)
                ? "强化成功率=系统强化率（不干预，走原版成功率）"
                : $"强化成功率={parameter1}%（0 = 必定失败，100 = 必定成功）")
                + (enabled
                    ? "；已通知全服清空内辅管家巅峰模式 模块4 的强化效果，且活动开启期间管家模块4 锁定（修改无法保存也不生效，活动关闭后才可使用）"
                    : "；已通知全服清空内辅管家巅峰模式 模块4 的强化效果（活动关闭，恢复系统强化率，管家模块4 解锁）");
        // s232：活动 59「天空套的合同旅途」—— 天空套（稀有装扮）合成率摘要（留空 / -1 / 65535 = 系统合成率不干预）
        // GM 每次保存/调整（含取消勾选）全服清空内辅管家巅峰模式 模块5 的合成必中率；s234：活动 59 开启期间管家模块5 锁定
        if (id == EventComposeRateRules.EventId)
            effective = (EventComposeRateRules.IsSystemRate(parameter1)
                ? "天空套合成率=系统合成率（不干预，走原版装扮合成概率）"
                : $"天空套合成率={parameter1}%（0 = 永不出稀有，100 = 必中稀有）")
                + (enabled
                    ? "；已通知全服清空内辅管家巅峰模式 模块5 的合成必中率，且活动开启期间管家模块5 锁定（修改无法保存也不生效，活动关闭后才可使用）"
                    : "；已通知全服清空内辅管家巅峰模式 模块5 的合成必中率（活动关闭，恢复系统合成率，管家模块5 解锁）");
        // s238：活动 60 / 59 免金币免材料摘要（本次传了用新值，否则读库里已保存值）
        if (id == EventEnhanceRateRules.EventId || id == EventComposeRateRules.EventId)
        {
            if (!freeCost.HasValue)
            {
                bool savedFree = false;
                try
                {
                    foreach (var fr in Query("SELECT free_cost FROM dnf_event_free_flags WHERE event_type=$1;", ("$1", id)))
                        savedFree = Convert.ToInt32(fr["free_cost"]) != 0;
                }
                catch { /* 表不存在按关处理 */ }
                freeCost = savedFree;
            }
            effective += $"；免金币免材料={(freeCost.Value ? "开（" + (id == EventEnhanceRateRules.EventId ? "普通强化不扣金币、不扣炉岩炭等材料，材料槽可空" : "装扮合成不扣金币、不扣装扮合成器，合成器槽可空") + "）" : "关")}";
        }
        if (id == EventVaultRules.EventId)
        {
            EventVaultConfig summaryCfg = vaultCfg ?? LoadVaultConfigFromDb();
            effective = VaultSummary(summaryCfg, parameter1 < 0 ? 100 : parameter1);
            if (!enabled) effective += "；活动已关闭（配置保留，下次勾选沿用）";
        }
#if !VANILLA
        // s252：活动 67「天界的神力」摘要（本次传了 god_stats 用新值，否则读库里已保存的 14 项）
        if (id == 67)
        {
            EventGodConfig summaryCfg = godStats ?? LoadEventGodConfigFromDb();
            effective = GodConfigSummary(summaryCfg);
            effective += enabled
                ? "；已通知全服清空内辅管家「上帝模式」属性调整，且活动开启期间管家上帝模式锁定（修改无法保存也不生效，活动关闭后才可使用）"
                : "；已通知全服清空内辅管家「上帝模式」属性调整（活动关闭，管家上帝模式解锁，管家属性恢复为全 0）";
        }
#endif
        // s253：活动 29「累计在线有奖活动」摘要（本次传了 online_rewards 用新值，否则读库里已保存的六套奖励）
        if (id == 29)
        {
            List<(uint ItemId, ushort Count)> summaryRewards = onlineRewards;
            if (summaryRewards is null)
            {
                summaryRewards = new List<(uint, ushort)>();
                try
                {
                    foreach (var rr in Query("SELECT item_id,item_count FROM dnf_event_online_rewards WHERE event_type=29 ORDER BY slot;"))
                        summaryRewards.Add(((uint)Convert.ToInt64(rr["item_id"]), (ushort)Convert.ToInt64(rr["item_count"])));
                }
                catch { /* 表不存在按未配置处理 */ }
            }
            int onlineMinutes = parameter1 >= 0 ? parameter1 : 0;
            string rewardText = summaryRewards.Count > 0
                ? string.Join("、", summaryRewards.Select(r => $"{(_byId.TryGetValue(r.ItemId, out WebGmItem? it) ? it.Name : r.ItemId.ToString())}×{r.Count}"))
                : "未配置（不发放）";
            effective = $"累计在线 {onlineMinutes} 分钟 → 奖励 {summaryRewards.Count} 套{(summaryRewards.Count > 0 ? "：" + rewardText : "")}"
                + (onlineMinutes <= 0 ? "；累计在线分钟数为 0（留空），不会发奖" : "")
                + (summaryRewards.Count == 0 ? "；奖励未配置，不会发奖" : "")
                + (enabled
                    ? "；角色在活动期间（设了单独时间段则只在时段内）累计在线达到该分钟数后，每次保存仅发一次六套奖励系统邮件"
                    : "；活动已关闭（配置保留，下次勾选沿用；重新保存会重置全服累计在线进度）");
        }
        // s254：活动 30「升级成长有礼活动」摘要（本次传了 growth 用新值，否则读库里已保存的配置）
        if (id == EventGrowthRewardRules.EventId)
        {
            EventGrowthConfig summaryGrowth = growthCfg ?? LoadEventGrowthConfigFromDb();
            effective = EventGrowthRewardRules.FormatSummary(summaryGrowth,
                itemId => _byId.TryGetValue(itemId, out WebGmItem? it) ? it.Name : $"#{itemId}");
            if (summaryGrowth.Classes.Count == 0)
                effective += "；职业过滤为空，灯灭不生效，请先在职业框填写职业";
            effective += enabled
                ? "；必须是本轮活动生效期间（设了单独时间段则只在时段内）实际达成才发奖：升级跨过目标等级 / 每升 N 级整数倍、由未转职变为已转职、由未觉醒变为已一次觉醒；活动开始前已存在的等级/转职/觉醒不补发（首次核对只记基线）；GM 保存刷新轮次并重置基线"
                : "；活动已关闭（配置保留，下次勾选沿用）";
        }
        // s255：活动 57「消费陷阱与拍卖行的保护费」摘要（本次传了 protection_fee 用新值，否则读库里已保存配置）
        if (id == EventProtectionFeeRules.EventId)
        {
            EventProtectionFeeConfig summaryProtection = protectionCfg ?? LoadEventProtectionFeeConfigFromDb();
            effective = summaryProtection.FormatSummary();
            if (!summaryProtection.HasAnyOverride)
                effective += "；尚未填写任何覆盖项（全部按系统默认，开启也不会改变押金/手续费/商城价格）";
            effective += enabled
                ? "；仅在活动生效期间（设了单独时间段则只在时段内）生效：拍卖行按填写的押金/手续费收取并逐笔记录；商城中售商品按填写折扣/上涨结算（客户端标价仍显示原价，购买后聊天栏提示实付）"
                : "；活动已关闭（配置保留，下次勾选沿用）";
        }
        // s256：活动 16「一个人怕孤单」摘要
        if (id == EventPartyClearRules.EventId)
        {
            EventPartyClearConfig summaryParty = partyClearCfg ?? LoadEventPartyClearConfigFromDb();
            effective = EventPartyClearRules.FormatSummary(summaryParty,
                itemId => _byId.TryGetValue(itemId, out WebGmItem? it) ? it.Name : $"#{itemId}");
            effective += enabled
                ? "；仅在活动生效期间（设了单独时间段则只在时段内）实际组队通关才累计：每名玩家单独计数，需队伍中有不少于 N 名自己的好友或同公会成员且副本地图属于指定地区；达到次数后一次性系统邮件发放物品，每次通关金币/点券直接到账；保存会重置本轮累计进度"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会重置全服累计进度）";
        }
        // s257：活动 24「师徒情深与恩断义绝」摘要
        if (id == EventMentorRules.EventId)
        {
            EventMentorConfig summaryMentor = mentorCfg ?? LoadEventMentorConfigFromDb();
            effective = EventMentorRules.FormatSummary(summaryMentor,
                itemId => _byId.TryGetValue(itemId, out WebGmItem? it) ? it.Name : $"#{itemId}");
            effective += enabled
                ? "；只在活动生效期间（设了单独时间段则只在时段内）新形成的师徒关系才发奖（活动开始前已是师徒的不补发；同一轮同一对师徒仅发一次，解除后再结不重复发）；活动生效期间解除师徒关系时师徒双方各自向系统支付设定金币，任一方金币不足则无法解除；时段外解除不收费、不惩罚"
                : "；活动已关闭（配置保留，下次勾选沿用；关闭后解除师徒不收费）";
        }
        // s258：活动 29「层层阻力，寸步难行」摘要
        if (id == EventStubbornRules.EventId)
        {
            EventStubbornConfig summaryStubborn = stubbornCfg ?? LoadEventStubbornConfigFromDb();
            effective = EventStubbornRules.FormatSummary(summaryStubborn);
            effective += enabled
                ? "；仅在活动生效期间（设了单独时间段则只在时段内）生效：玩家每被其他玩家列入黑名单 1 次 = 累计 1 层（按累计被拉黑次数计算，只增不减；解除拉黑 / 自动衰减都不扣层数），7 项属性与手续费按层数叠加；在线角色约 1 秒内自动重新下发面板"
                : "；活动已关闭（配置保留，下次勾选沿用）";
        }
        // s258：活动 43「暗夜使者升级活动 / 越战越勇」摘要
        if (id == EventThiefLevelRules.EventId)
        {
            EventThiefLevelConfig summaryThief = thiefLevelCfg ?? LoadEventThiefLevelConfigFromDb();
            effective = EventThiefLevelRules.FormatSummary(summaryThief);
            effective += enabled
                ? "；仅暗夜使者（职业 6，含转职/一次觉醒）在活动生效期间（设了单独时间段则只在时段内）实际升级跨过每升 N 级档位（N、2N…不超过 60 级）才发奖；首次核对只记录当前等级基线、不补发旧等级；保存会刷新活动时间并重置基线"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会重置基线）";
        }
        // s259：活动 69「谁是幸运儿？」摘要
        if (id == EventLuckyRules.EventId)
        {
            EventLuckyConfig summaryLucky = luckyCfg ?? LoadEventLuckyConfigFromDb();
            effective = EventLuckyRules.FormatSummary(summaryLucky);
            effective += enabled
                ? "；仅在活动生效期间（设了单独时间段则只在时段内）的每隔 N 分钟整点从全服当前在线角色中抽取，整点当秒活动仍生效才结算；提前关闭/时段提前结束则到点不结算、不补抽；中奖奖励通过系统邮件发放（金币与点券分开发送）"
                : "；活动已关闭（配置保留，下次勾选沿用；重新开启会按新的开启时间重新起算，不补抽之前错过的整点）";
        }
        // s259：活动 70「来自阿拉德的先辈们」摘要
        if (id == EventApcDollRules.EventId)
        {
            EventApcDollConfig summaryApc = apcDollCfg ?? LoadEventApcDollConfigFromDb();
            effective = EventApcDollRules.FormatSummary(summaryApc);
            effective += enabled
                ? "；仅在活动生效期间（设了单独时间段则只在时段内）的每隔 N 分钟整点向全服当前在线玩家发放，整点当秒活动仍生效才结算；提前关闭/时段提前结束则到点不结算、不补发；每种人偶按各自数量由系统邮件发放；仅可选择本服 PVF 的 APC 人偶（stackable/professional/puppet 下的 26 种），本版本 PVF 中没有名为「遗迹少女」「28号」的物品，请从可选人偶中选择"
                : "；活动已关闭（配置保留，下次勾选沿用；重新开启会按新的开启时间重新起算，不补发之前错过的整点）";
        }
        // s260：活动 71「COS装扮狂欢节」摘要
        if (id == EventCosPartyRules.EventId)
        {
            EventCosPartyConfig summaryCos = cosPartyCfg ?? LoadEventCosPartyConfigFromDb();
            effective = EventCosPartyRules.FormatSummary(summaryCos);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）累计在线，达到设定分钟数的当秒活动仍生效才发放；从本服 PVF 的 17 种 [disguise] COS 消耗品中随机抽 K 种不同物品，每种数量按配置分别发放（系统邮件，每角色本轮仅一次）；活动开始前 / 时段外在线不计入，时段结束仍未达到不发放"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会刷新活动时间并重置本轮累计进度）";
        }
        // s260：活动 72「五罐朝贺」摘要
        if (id == EventFivePotsRules.EventId)
        {
            EventFivePotsConfig summaryFive = fivePotsCfg ?? LoadEventFivePotsConfigFromDb();
            effective = EventFivePotsRules.FormatSummary(summaryFive);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）实际消耗的疲劳值才累计，每累计满设定值发一轮（金/木/水/火/土 袖珍罐各 N 个，系统邮件，可重复触发）；活动开始前 / 时段外 / 关闭后消耗的不计入，时段结束仍未满额部分不发放"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会刷新活动时间并重置本轮累计进度）";
        }
        // s261：活动 73「勤劳的你」摘要
        if (id == EventDiligentRules.EventId)
        {
            EventDiligentConfig summaryDiligent = diligentCfg ?? LoadEventDiligentConfigFromDb();
            effective = EventDiligentRules.FormatSummary(summaryDiligent);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）实际完成选定类型的任务才累计，达到设定任务数的当次活动仍生效才发放（系统邮件发金币+点券，每角色本轮一次）；活动开始前 / 时段外完成的不计入，时段结束仍未达到不发放，GM 一键完成不计入"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会刷新活动时间并重置本轮累计进度）";
        }
        // s263：活动 56「为了变强」摘要（5 项手动概率 + 每角色上限）
        if (id == EventPowerCardsRules.EventId)
        {
            EventPowerCardsConfig summaryPower = powerCardsCfg ?? LoadEventPowerCardsConfigFromDb();
            effective = EventPowerCardsRules.FormatSummary(summaryPower);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）实际拾取入包才触发；活动开始前 / 时段外获得的不计入；一次拾取多张按剩余次数依次触发，达到填写次数后不再触发；GM 每次保存/调整活动（含取消勾选）会刷新活动时间并重置本轮次数"
                : "；活动已关闭（配置保留，下次勾选沿用；重新开启会刷新活动时间并重置本轮次数；活动开始前已持有的卡片不补触发）";
        }
        // s263：活动 49「开始注重打扮」摘要（7 项手动概率）
        if (id == EventDressUpRules.EventId)
        {
            EventDressUpConfig summaryDress = dressUpCfg ?? LoadEventDressUpConfigFromDb();
            effective = EventDressUpRules.FormatSummary(summaryDress);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）成功购买高级时装（点券商城高级装扮入包）才累计件数，每满 2 件随机发 1 张（系统邮件）；活动开始前 / 时段外购买的不计入；GM 每次保存/调整活动（含取消勾选）会刷新活动时间并重置本轮购买件数"
                : "；活动已关闭（配置保留，下次勾选沿用；重新开启会刷新活动时间并重置本轮购买件数）";
        }
        // s264：活动 52「炽星魔盒的挑衅」摘要
        if (id == EventAmazingBoxRules.EventId)
        {
            EventAmazingBoxConfig summaryBox = amazingBoxCfg ?? LoadEventAmazingBoxConfigFromDb();
            effective = EventAmazingBoxRules.FormatSummary(summaryBox);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）实际用魔锤开盒并成功扣除魔锤才累计，每累计满设定数量发一轮（炽星魔盒，系统邮件，可重复触发）；活动开始前 / 时段外 / 关闭后消耗的魔锤不计入，时段结束仍未满额部分不发放"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会刷新活动时间并重置本轮累计进度）";
        }
        // s262：活动 76「赛丽亚的呵护」摘要
        if (id == EventSeriaCareRules.EventId)
        {
            EventSeriaCareConfig summarySeria = seriaCareCfg ?? LoadEventSeriaCareConfigFromDb();
            effective = EventSeriaCareRules.FormatSummary(summarySeria);
            effective += enabled
                ? "；仅在本轮活动生效期间（设了单独时间段则只在时段内）且角色实际在赛丽亚的房间（艾尔文防线城镇 1 主区域 0）的在线时间才累计，累计满设定分钟数的当秒活动仍生效且在房间内才发放（系统邮件发六色小晶块，每角色本轮一次）；活动开始前 / 时段外 / 不在赛丽亚房间的在线时间均不计入，时段结束仍未达到不发放"
                : "；活动已关闭（配置保留，下次勾选沿用；重新保存会刷新活动时间并重置本轮累计进度）";
        }
        if (id == 5 && enabled)
        {
            // 读回当前生效的赠送清单（本次传了 gift_items 用新值，否则读库里的旧值）
            if (giftItems is null)
            {
                giftItems = new List<(uint, ushort)>();
                try
                {
                    foreach (var gr in Query("SELECT item_id,item_count FROM dnf_event_gift_items WHERE event_type=5 ORDER BY slot;"))
                        giftItems.Add(((uint)Convert.ToInt64(gr["item_id"]), (ushort)Convert.ToInt64(gr["item_count"])));
                }
                catch { /* 表不存在按空处理 */ }
            }
            effective += giftItems.Count > 0
                ? "；赠送物品=" + string.Join("、", giftItems.Select(g => $"{(_byId.TryGetValue(g.ItemId, out WebGmItem? it) ? it.Name : g.ItemId.ToString())}×{g.Count}"))
                : "；赠送物品=未配置（沿用旧默认 复活币×参数 + 10,000 金币）";
        }
        if (id == 6 && enabled)
        {
            // 读回当前生效的频道清单（本次传了 channels 用新值，否则读库里的旧值）
            if (guideChannels is null)
            {
                guideChannels = new List<byte>();
                try
                {
                    foreach (var cr in Query("SELECT channel_id FROM dnf_event_channels WHERE event_type=6 ORDER BY slot;"))
                        guideChannels.Add((byte)Convert.ToInt32(cr["channel_id"]));
                }
                catch { /* 表不存在按未指定处理 */ }
            }
            effective += guideChannels.Count > 0
                ? "；指定频道=" + string.Join("、", guideChannels.Select(c => $"{c:00} {ChannelNameOf(c)}"))
                : "；指定频道=未指定（沿用旧规则 Lv≤18 新手全频道）";
        }
        if (id == 12 && enabled)
        {
            // s199：读回当前生效的关键词清单（本次传了 pot_items 用新值，否则读库里的旧值）
            if (potKeywords is null)
            {
                potKeywords = new List<string>();
                try
                {
                    foreach (var pr in Query("SELECT keyword FROM dnf_event_pot_keywords WHERE event_type=12 ORDER BY slot;"))
                        potKeywords.Add(Convert.ToString(pr["keyword"]) ?? string.Empty);
                }
                catch { /* 表不存在按未配置处理 */ }
            }
            effective += potKeywords.Count > 0
                ? $"；关键词={string.Join("、", potKeywords)}（名称包含关键词的道具都生效：每次开启额外多抽 {effectiveParam} 次 → 共 {1 + effectiveParam} 份，主奖励直接进背包、多抽出的 {effectiveParam} 份由 GM 邮件发送）"
                : "；关键词=未配置（本活动暂不作用于任何道具，请在右侧填入道具名称或名称片段，如 土罐的袖珍罐 / 魔盒 / 天空之海的神秘罐）";
        }
        // s211：活动 64/65 六品质爆率 —— 读回当前生效的六档（本次传了 quality_rates 用新值，否则读库里的旧值）
        if (EventQualityRateRules.IsQualityRateEvent(id) && enabled)
        {
            if (qualityRates is null)
            {
                var saved = new int[EventQualityRateRules.QualityCount];
                var got = new bool[EventQualityRateRules.QualityCount];
                try
                {
                    foreach (var qrow in Query("SELECT slot,rate FROM dnf_event_quality_rates WHERE event_type=$1;", ("$1", id)))
                    {
                        int sl = Convert.ToInt32(qrow["slot"]);
                        if (sl >= 0 && sl < EventQualityRateRules.QualityCount)
                        {
                            saved[sl] = Convert.ToInt32(qrow["rate"]);
                            got[sl] = true;
                        }
                    }
                }
                catch { /* 表不存在按未配置处理 */ }
                bool gotAll = true;
                for (int i = 0; i < got.Length; i++) if (!got[i]) gotAll = false;
                if (gotAll && EventQualityRateRules.ValidRates(saved))
                    qualityRates = saved;
            }
            if (qualityRates is not null)
            {
                var qparts = new List<string>();
                for (int i = 0; i < EventQualityRateRules.QualityCount; i++)
                    qparts.Add($"{EventQualityRateRules.QualityNames[i]} {EventQualityRateRules.FormatPercent(qualityRates[i])}%");
                effective += $"；六品质爆率={string.Join(" / ", qparts)}（合计 100%）";
            }
            else
            {
                effective += "；六品质爆率=未配置（本活动开启也不会改变爆率，请在右侧六个品质下方分别填入百分比，合计必须 = 100%）";
            }
        }
        return Json(new
        {
            ok = true,
            id = (int)id,
            name,
            enabled,
            parameter1,
            message = $"活动 #{id}「{name}」已{(enabled ? "勾选" : "取消勾选")}（{effective}）。" + ((id == 12 || id == 29 || id == EventGrowthRewardRules.EventId || id == EventProtectionFeeRules.EventId || id == EventPartyClearRules.EventId || id == EventMentorRules.EventId)
                ? "若已设本活动单独时间段，则只在所设时段内生效（不受活动总开关影响）；未设单独时间段时需活动总开关开启才生效；服务端将在 1 秒内热加载并同步给在线角色。"
                : "需活动总开关开启才生效；服务端将在 1 秒内热加载并同步给在线角色。"),
        });
    }

    /// <summary>s195：把「物品名称」或「名称 #ID」解析成目录里的物品 ID；找不到返回 0（同名取 ID 最小项）。</summary>
    private long ResolveCatalogIdByName(string name)
    {
        string want = (name ?? string.Empty).Trim();
        if (want.Length == 0) return 0;
        int hash = want.LastIndexOf('#');
        if (hash > 0 && long.TryParse(want[(hash + 1)..].Trim(), out long inlineId) && _byId.ContainsKey((uint)inlineId))
            return inlineId;
        foreach (WebGmItem it in _ctx.Catalog)
            if (string.Equals(it.Name, want, StringComparison.OrdinalIgnoreCase))
                return it.Id;
        return 0;
    }

    private string PostEventsBulk(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        bool enabled = root.TryGetProperty("enabled", out var en) &&
                       (en.ValueKind == JsonValueKind.True ||
                        (en.ValueKind == JsonValueKind.Number && en.TryGetInt64(out long enNum) && enNum != 0));
        string scope = root.TryGetProperty("scope", out var sc) ? sc.GetString() ?? "all" : "all";

        var ids = new List<ushort>();
        foreach (var c in EventRuntime.Catalog)
        {
            if (scope == "server" && !c.ServerEffect) continue;
            if (scope == "display" && c.ServerEffect) continue;
            if (c.Id == 66) continue; // s209：活动 66 骑士源助力由专属面板控制，不参与批量勾选
            ids.Add(c.Id);
        }
        if (ids.Count == 0) throw new WebGmException("没有匹配的活动");

        string backup = CreateBackup();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int changed = 0;
        foreach (ushort id in ids)
        {
            if (enabled)
            {
                var existing = Query("SELECT parameter1 FROM dnf_event_log WHERE event_type=$1 LIMIT 1;", ("$1", id));
                int p1 = existing.Count > 0 ? Convert.ToInt32(existing[0]["parameter1"]) : -1;
                if (p1 < -1) p1 = -1;
                if (!TryValidateEventState(id, p1, out _)) p1 = -1;
                changed += Exec(
                    "INSERT INTO dnf_event_log(event_type,parameter1,parameter2,start_time,end_time) VALUES($1,$2,0,$3,0) " +
                    "ON CONFLICT(event_type) DO UPDATE SET parameter1=excluded.parameter1,parameter2=0," +
                    "start_time=excluded.start_time,end_time=0;",
                    ("$1", id), ("$2", p1), ("$3", now - 5));
            }
            else
            {
                changed += Exec("DELETE FROM dnf_event_log WHERE event_type=$1;", ("$1", id));
            }
        }

        string scopeText = scope switch { "server" => "仅服务端生效活动", "display" => "仅客户端展示活动", _ => "全部活动" };
        return Json(new
        {
            ok = true,
            enabled,
            scope,
            count = ids.Count,
            changed,
            backup,
            message = $"已{(enabled ? "勾选" : "取消勾选")}{scopeText}（{ids.Count} 个）。需活动总开关开启才生效；服务端将在 1 秒内热加载并同步给在线角色。",
        });
    }

    // ---------------- 活动总开关 + 时间段启用（dnf_event_master，s177）----------------
    // 规则：下方 dnf_event_log 的勾选只是「备选」；只有总开关 enabled=1 且（未设时段 或 now∈[start_time,end_time)）时才真正生效。
    // 超出结束时间：活动结束，自动回关（enabled 写 0）；未设时段：保留上一次总开关状态，直到手动关闭。

    // ---------------- s196：id=6 引导频道 —— 指定频道表（dnf_event_channels）+ data 目录 channel_info.etc 频道解析 ----------------

private List<(int Id, string Name, string Label)>? _channelOptionsCache;

/// <summary>解析 data 目录 channel_info.etc 的 [server] 段（如 "6  &lt;4::channel_info_cname_6&gt;  3  `[none]`  0" → 06 交易-拍卖行）。</summary>
private List<(int Id, string Name, string Label)> AvailableChannels()
{
    if (_channelOptionsCache is not null) return _channelOptionsCache;
    var list = new List<(int Id, string Name, string Label)>();
    try
    {
        string path = Path.Combine(_ctx.DataDir, "channel_info.etc");
        if (!string.IsNullOrEmpty(_ctx.DataDir) && File.Exists(path))
        {
            string text = Encoding.Latin1.GetString(File.ReadAllBytes(path));
            bool inServer = false;
            foreach (string rawLine in text.Split('\n'))
            {
                int cmt = rawLine.IndexOf("//", StringComparison.Ordinal);
                string line = (cmt >= 0 ? rawLine[..cmt] : rawLine).Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith('['))
                {
                    if (inServer) break;
                    inServer = line.StartsWith("[server]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inServer) continue;
                int sp = 0;
                while (sp < line.Length && char.IsDigit(line[sp])) sp++;
                if (sp == 0 || !int.TryParse(line[..sp], out int chId) || chId < 1 || chId > 255) continue;
                const string token = "<4::channel_info_cname_";
                int lt = line.IndexOf(token, StringComparison.Ordinal);
                if (lt < 0) continue;
                int p = lt + token.Length;
                int q = p;
                while (q < line.Length && char.IsDigit(line[q])) q++;
                if (q == p || !int.TryParse(line[p..q], out int cname)) continue;
                if (list.Exists(x => x.Id == chId)) continue;
                string nm = ChannelDisplayName(cname);
                list.Add((chId, nm, $"{chId:00} {nm}"));
            }
        }
    }
    catch { /* 解析失败按空表处理：此时不校验频道是否在表内，直接接受 1..255 */ }
    _channelOptionsCache = list;
    return list;
}

/// <summary>频道编号 → 中文频道名（优先取 channel_info.etc 解析结果，其次内置兜底）。</summary>
private string ChannelNameOf(int channelId)
{
    foreach (var a in AvailableChannels())
        if (a.Id == channelId)
            return a.Name;
    return $"频道{channelId}";
}

/// <summary>channel_info_cname 索引 → 频道名（1-5 洛兰 / 6-10 交易-拍卖行 / 11-110 各区域 A-J / 501.. 修练场等）。</summary>
private static string ChannelDisplayName(int cname)
{
    if (cname >= 1 && cname <= 5) return "洛兰";
    if (cname >= 6 && cname <= 10) return "交易-拍卖行";
    if (cname >= 11 && cname <= 110)
    {
        string[] areas = ["格兰之森", "天空之城", "天帷巨兽", "阿法莉雅", "诺斯玛尔", "斯顿雪域", "海岸三番街", "堕落之殿", "安特贝鲁峡谷", "异界地下城"];
        return areas[(cname - 11) / 10] + " " + (char)('A' + (cname - 11) % 10);
    }
    return cname switch
    {
        501 => "初级修练场",
        502 => "低级修练场",
        503 => "中级斗技场",
        504 => "至尊决斗场",
        505 => "自由练习场",
        506 => "公会赛场",
        507 => "广播赛场",
        508 => "亡者峡谷",
        509 => "远古地下城",
        1000 => "内部测试",
        _ => $"频道{cname}",
    };
}

private void EnsureEventChannelTable()
{
    if (!File.Exists(_ctx.DbPath)) return;
    try
    {
        Exec("CREATE TABLE IF NOT EXISTS dnf_event_channels(" +
             "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 64)," +
             "channel_id INTEGER NOT NULL CHECK(channel_id BETWEEN 1 AND 255)," +
             "PRIMARY KEY(event_type,slot));");
    }
    catch { /* 库暂不可写时忽略：服务端结算时按未指定频道（旧规则 Lv≤18 全频道）处理 */ }
}

/// <summary>s199：id=12「土罐改版」道具名称关键词表（1~16 个，dnf_event_pot_keywords）；并把 s197 旧版罐类 ID 清单（dnf_event_pot_items）迁移成名称关键词后清空旧表。</summary>
private void EnsureEventPotTable()
{
    if (!File.Exists(_ctx.DbPath)) return;
    try
    {
        Exec("CREATE TABLE IF NOT EXISTS dnf_event_pot_items(" +
             "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 16)," +
             "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
             "PRIMARY KEY(event_type,slot));");
        Exec("CREATE TABLE IF NOT EXISTS dnf_event_pot_keywords(" +
             "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 16)," +
             "keyword TEXT NOT NULL CHECK(length(keyword) BETWEEN 1 AND 64)," +
             "PRIMARY KEY(event_type,slot));");

        long keywordCount = Scalar("SELECT COUNT(*) FROM dnf_event_pot_keywords WHERE event_type=12;");
        long legacyCount = Scalar("SELECT COUNT(*) FROM dnf_event_pot_items WHERE event_type=12;");
        if (keywordCount == 0 && legacyCount > 0)
        {
            var migrated = new List<string>();
            foreach (var pr in Query("SELECT item_id FROM dnf_event_pot_items WHERE event_type=12 ORDER BY slot;"))
            {
                long itemId = Convert.ToInt64(pr["item_id"]);
                if (itemId <= 0 || itemId > ushort.MaxValue || !_byId.TryGetValue((uint)itemId, out WebGmItem? old)) continue;
                string keyword = EventPotKeywordRules.NormalizeKeyword(old.Name);
                if (keyword.Length == 0 || migrated.Contains(keyword)) continue;
                if (migrated.Count >= EventPotKeywordRules.MaxKeywords) break;
                migrated.Add(keyword);
            }
            Exec("DELETE FROM dnf_event_pot_keywords WHERE event_type=12;");
            for (int slot = 0; slot < migrated.Count; slot++)
            {
                Exec("INSERT INTO dnf_event_pot_keywords(event_type,slot,keyword) VALUES(12,$1,$2);",
                    ("$1", slot + 1), ("$2", migrated[slot]));
            }
            Exec("DELETE FROM dnf_event_pot_items WHERE event_type=12;");
        }
    }
    catch { /* 库暂不可写时忽略：服务端开道具时按未配置关键词（不生效）处理 */ }
}

/// <summary>s211：活动 64「副本夺宝」/ 65「深渊燃魂」六品质装备爆率表（slot 0..5 = 普通/高级/稀有/神器/史诗/勇者，rate = 万分比 0..10000，六档合计 10000）。</summary>
private void EnsureEventQualityTable()
{
    if (!File.Exists(_ctx.DbPath)) return;
    try
    {
        Exec("CREATE TABLE IF NOT EXISTS dnf_event_quality_rates(" +
             "event_type INTEGER NOT NULL CHECK(event_type IN (64,65))," +
             "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 5)," +
             "rate INTEGER NOT NULL CHECK(rate BETWEEN 0 AND 10000)," +
             "PRIMARY KEY(event_type,slot));");
    }
    catch { /* 库暂不可写时忽略：服务端读到未配置即不覆盖原爆率 */ }
}

/// <summary>s197：是否是「开启随机物品类的消耗品」类型标记（PVF [stackable type] 为 [legacy] / [upgradable legacy] / [stackable legacy]）。</summary>
private static bool IsLegacyLotteryType(string type) =>
    type is "[legacy]" or "[upgradable legacy]" or "[stackable legacy]";

/// <summary>s199：一切「有随机性开启」的消耗品类型标记 —— 袖珍罐（legacy / upgradable legacy / stackable legacy）+ 魔盒 / 随机盒（random upgradable legacy / random ss upgradable legacy / random goblin upgradable legacy）。</summary>
private static bool IsRandomOpenLotteryType(string type) =>
    type is "[legacy]" or "[upgradable legacy]" or "[stackable legacy]" or
            "[random upgradable legacy]" or "[random ss upgradable legacy]" or "[random goblin upgradable legacy]";

private List<(WebGmItem Item, string NormName)>? _potOpenCatalog;

/// <summary>s199：目录里全部可随机开启消耗品（含归一化名称），按 ID 升序；首次调用时构建并缓存。</summary>
private List<(WebGmItem Item, string NormName)> PotOpenCatalog()
{
    if (_potOpenCatalog is not null) return _potOpenCatalog;
    var list = new List<(WebGmItem Item, string NormName)>();
    foreach (WebGmItem it in _ctx.Catalog)
    {
        if (!it.Stackable || !IsRandomOpenLotteryType(it.Type)) continue;
        list.Add((it, EventPotKeywordRules.Normalize(it.Name)));
    }
    list.Sort((a, b) => a.Item.Id.CompareTo(b.Item.Id));
    _potOpenCatalog = list;
    return list;
}

/// <summary>s199：目录里「名称包含关键词」的所有可随机开启消耗品（关键词与名称都做全角/半角 + 空白归一化后再做子串匹配，「土罐的袖珍罐（首饰）」与「土罐的袖珍罐 (首饰)」等价）。</summary>
private List<WebGmItem> PotCatalogMatch(string keyword)
{
    var matched = new List<WebGmItem>();
    string kw = EventPotKeywordRules.MatchKey(keyword);
    if (kw.Length == 0) return matched;
    foreach (var (item, normName) in PotOpenCatalog())
    {
        string key = EventPotKeywordRules.MatchKey(normName);
        if (key.Length > 0 && key.Contains(kw, StringComparison.Ordinal))
            matched.Add(item);
    }
    return matched;
}

private PvfReader? _eventPvfReader;
private bool _eventPvfTried;

/// <summary>s197：按需建一个常驻 PvfReader 读物品脚本（读不到 PVF 时返回 null）。</summary>
private PvfReader? EventPvfReader()
{
    if (_eventPvfTried) return _eventPvfReader;
    _eventPvfTried = true;
    try
    {
        var reader = new PvfReader(_ctx.PvfPath);
        if (reader.Ok) _eventPvfReader = reader;
    }
    catch { _eventPvfReader = null; }
    return _eventPvfReader;
}

// ===== s228：活动 64/65「PVF 原版默认六品质爆率」——活动未配置（关闭）时 WebGM 回填这些默认值 =====
private readonly Dictionary<int, (string[]? Pcts, string? Note)> _qrateDefaults = new();

private (string[]? Pcts, string? Note) QrateDefaults(int eventType)
{
    lock (_qrateDefaults)
    {
        if (_qrateDefaults.TryGetValue(eventType, out var cached)) return cached;
        (string[]? Pcts, string? Note) val = (null, null);
        try
        {
            var pvf = EventPvfReader();
            if (pvf is not null)
                val = eventType == EventQualityRateRules.EventHellDrops ? HellQrateDefaults(pvf) : NormalQrateDefaults(pvf);
        }
        catch { }
        _qrateDefaults[eventType] = val;
        return val;
    }
}

private static string QrateRowText(int[] widths) => string.Join("/", widths.Select(EventQualityRateRules.FormatPercent));

/// <summary>6 段累计阈值（万分比，上限 10000）→ 六档万分比宽度；bonusPercent &gt; 0 时先套 HellRarityRules 的稀有度加成。</summary>
private static int[] QrateWidths(IReadOnlyList<double> row, int offset, double bonusPercent)
{
    var th = new uint[6];
    for (int i = 0; i < 6; i++)
        th[i] = (uint)Math.Max(0, Math.Min(10000, row[offset + i]));
    if (bonusPercent > 0) th = HellRarityRules.HellRarityThresholds(th, bonusPercent);
    var r = new int[6];
    uint prev = 0;
    for (int i = 0; i < 6; i++)
    {
        uint cur = Math.Min(th[i], 10000u);
        if (cur < prev) cur = prev;
        r[i] = (int)(cur - prev);
        prev = cur;
    }
    if (prev < 10000u) r[5] += (int)(10000u - prev);
    return r;
}

/// <summary>64 副本夺宝：回填 PVF 原版默认 = 怪物掉落·装备行（etc/itemdropinfo_monseter.etc 第 2 行）；物件 / 翻牌行略有差异，写入说明。</summary>
private static (string[]?, string?) NormalQrateDefaults(PvfReader pvf)
{
    var mon = DropRules.DropNumbers(DropRules.ReadDropSections(pvf.ReadText("etc/itemdropinfo_monseter.etc")), "[basis of rarity dicision]");
    if (mon.Count != 24) return (null, null);
    int[] main = QrateWidths(mon, 6, 0); // 4 行顺序：消耗品 / 装备 / 设计图 / 神器；装备 = 第 2 行
    var parts = new List<string> { "怪物掉落·装备 " + QrateRowText(main) + "（上方回填）" };
    try
    {
        var obj = DropRules.DropNumbers(DropRules.ReadDropSections(pvf.ReadText("etc/itemdropinfo_object.etc")), "[basis of rarity dicision]");
        if (obj.Count == 24) parts.Add("物件 " + QrateRowText(QrateWidths(obj, 6, 0)));
    }
    catch { }
    try
    {
        var cr = DropRules.DropNumbers(DropRules.ReadDropSections(pvf.ReadText("etc/itemdropinfo_clearreward.etc")), "[basis of rarity dicision]");
        if (cr.Count == 6) parts.Add("翻牌 " + QrateRowText(QrateWidths(cr, 0, 0)));
    }
    catch { }
    return (main.Select(EventQualityRateRules.FormatPercent).ToArray(),
        "PVF 原版默认（各副本统一，不按地下城区分）：" + string.Join(" · ", parts));
}

/// <summary>65 深渊赐福：回填 PVF 原版默认 = 深渊表难度 A 行（etc/itemdropinfo_monster_hell.etc，含 +1.5% 稀有度加成，与游戏内实际一致）；B / C 行写入说明。</summary>
private static (string[]?, string?) HellQrateDefaults(PvfReader pvf)
{
    var nums = DropRules.DropNumbers(DropRules.ReadDropSections(pvf.ReadText("etc/itemdropinfo_monster_hell.etc")), "[basis of rarity dicision]");
    if (nums.Count < 7) return (null, null);
    int rows = (int)nums[0];
    if (rows < 1 || nums.Count < 1 + rows * 6) return (null, null);
    int[] main = QrateWidths(nums, 1, 1.5);
    string[] tags = ["A", "B", "C"];
    var parts = new List<string>();
    for (int r = 0; r < rows && r < 3; r++)
        parts.Add("难度 " + tags[r] + " " + QrateRowText(QrateWidths(nums, 1 + r * 6, 1.5)) + (r == 0 ? "（上方回填）" : ""));
    return (main.Select(EventQualityRateRules.FormatPercent).ToArray(),
        "PVF 原版默认（各副本统一，含 +1.5% 稀有度加成）：" + string.Join(" · ", parts));
}

/// <summary>s197：校验物品真的是「开启随机物品类的消耗品」：罐类 stackable 类型 + PVF 里抽奖规则有效（右键能开罐）。</summary>
private bool IsLotteryConsumable(WebGmItem item, out string reason)
{
    reason = string.Empty;
    if (!item.Stackable || !IsLegacyLotteryType(item.Type))
    {
        string typeText = CleanType(item.Type);
        reason = $"物品类型为 {(typeText.Length > 0 ? typeText : "未知")}/{(item.Stackable ? "道具" : "非道具")}，只支持 [legacy] / [upgradable legacy] / [stackable legacy] 型罐类消耗品";
        return false;
    }
    if (item.Id > ushort.MaxValue)
    {
        reason = "物品 ID 超出服务端认的上限 65535";
        return false;
    }
    PvfReader? pvf = EventPvfReader();
    if (pvf is null)
        return true; // 读不到 PVF 时只按类型放行（服务端开罐仍会再校验抽奖规则）
    LotteryRule rule;
    try { rule = LotteryRules.ReadLotteryRule(pvf.ReadText(item.Path)); }
    catch { return true; }
    if (!rule.Valid)
    {
        reason = "PVF 脚本里没有有效的抽奖奖池（[int data] 缺失或权重不合法），客户端右键打不开";
        return false;
    }
    return true;
}

private void EnsureEventFreeTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_free_flags(" +
                 "event_type INTEGER PRIMARY KEY,free_cost INTEGER NOT NULL DEFAULT 0);");
        }
        catch { /* 库暂不可写时忽略：读取端按未勾选（关）处理 */ }
    }

    // s244：活动 58「105度的宝库」配置表（频道/地区/物品/怪物条件；概率存 dnf_event_log.parameter1）
    private void EnsureEventVaultTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_vault(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=58)," +
                 "all_channels INTEGER NOT NULL DEFAULT 1 CHECK(all_channels IN (0,1))," +
                 "all_dungeons INTEGER NOT NULL DEFAULT 1 CHECK(all_dungeons IN (0,1))," +
                 "channels TEXT NOT NULL DEFAULT ''," +
                 "regions TEXT NOT NULL DEFAULT ''," +
                 "items TEXT NOT NULL DEFAULT ''," +
                 "monsters TEXT NOT NULL DEFAULT ''," +
                 "hells TEXT NOT NULL DEFAULT '');");
        }
        catch { /* 库暂不可写时忽略：读取端按默认（全频道+全地下城、无物品）处理 */ }
    }

#if !VANILLA
    // s252：活动 67「天界的神力」配置表（14 项角色面板属性赋能；slot = 真实 QolGodStats 索引，value 有符号，channels 逗号分隔、空 = 全频道）
    private void EnsureEventGodStatsTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_god_stats(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=67)," +
                 "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 29)," +
                 "value INTEGER NOT NULL CHECK(value BETWEEN -999999 AND 999999)," +
                 "channels TEXT NOT NULL DEFAULT ''," +
                 "PRIMARY KEY(event_type,slot));");
        }
        catch { /* 库暂不可写时忽略：读取端按未配置处理 */ }
    }
#endif

    // s253：活动 29「累计在线有奖活动」配置表（六套奖励：slot 1..6、物品 ID + 数量；进度表 dnf_event_online_progress 由服务端建表维护）
    private void EnsureEventOnlineTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_online_rewards(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=29)," +
                 "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 6)," +
                 "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                 "item_count INTEGER NOT NULL CHECK(item_count BETWEEN 1 AND 65535)," +
                 "PRIMARY KEY(event_type,slot));");
        }
        catch { /* 库暂不可写时忽略：读取端按未配置处理 */ }
    }

    // s254：活动 30「升级成长有礼活动」配置表（职业过滤 + 每升 N 级奖励 + 初次转职/一次觉醒奖励；6 组升至等级奖励在 milestones 表）
    private void EnsureEventGrowthTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_growth(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=30)," +
                 "classes TEXT NOT NULL DEFAULT ''," +
                 "recurring_step INTEGER NOT NULL DEFAULT 0 CHECK(recurring_step BETWEEN 0 AND 60)," +
                 "recurring_item_id INTEGER NOT NULL DEFAULT 0 CHECK(recurring_item_id BETWEEN 0 AND 65535)," +
                 "recurring_item_count INTEGER NOT NULL DEFAULT 0 CHECK(recurring_item_count BETWEEN 0 AND 65535)," +
                 "jobchange_item_id INTEGER NOT NULL DEFAULT 0 CHECK(jobchange_item_id BETWEEN 0 AND 65535)," +
                 "jobchange_item_count INTEGER NOT NULL DEFAULT 0 CHECK(jobchange_item_count BETWEEN 0 AND 65535)," +
                 "awaken_item_id INTEGER NOT NULL DEFAULT 0 CHECK(awaken_item_id BETWEEN 0 AND 65535)," +
                 "awaken_item_count INTEGER NOT NULL DEFAULT 0 CHECK(awaken_item_count BETWEEN 0 AND 65535)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_growth_milestones(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=30)," +
                 "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 6)," +
                 "level INTEGER NOT NULL DEFAULT 0 CHECK(level BETWEEN 0 AND 60)," +
                 "item_id INTEGER NOT NULL DEFAULT 0 CHECK(item_id BETWEEN 0 AND 65535)," +
                 "item_count INTEGER NOT NULL DEFAULT 0 CHECK(item_count BETWEEN 0 AND 65535)," +
                 "PRIMARY KEY(event_type,slot));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_growth_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=30)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "last_level INTEGER NOT NULL DEFAULT 0 CHECK(last_level BETWEEN 0 AND 60)," +
                 "last_job INTEGER NOT NULL DEFAULT -1 CHECK(last_job BETWEEN -1 AND 255)," +
                 "last_grow INTEGER NOT NULL DEFAULT -1 CHECK(last_grow BETWEEN -1 AND 255)," +
                 "last_awakening INTEGER NOT NULL DEFAULT -1 CHECK(last_awakening BETWEEN -1 AND 255)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略：读取端按未配置处理 */ }
    }

    /// <summary>s255：活动 57「消费陷阱与拍卖行的保护费」配置表（单行 event_type=57）。</summary>
    private void EnsureEventProtectionFeeTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_protection_fee(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=57)," +
                 "deposit_gold INTEGER NOT NULL DEFAULT -1 CHECK(deposit_gold BETWEEN -1 AND 2000000000)," +
                 "fee_percent INTEGER NOT NULL DEFAULT -1 CHECK(fee_percent BETWEEN -1 AND 100)," +
                 "mall_mode INTEGER NOT NULL DEFAULT 0 CHECK(mall_mode BETWEEN 0 AND 2)," +
                 "mall_discount_tenths INTEGER NOT NULL DEFAULT 0 CHECK(mall_discount_tenths BETWEEN 0 AND 100)," +
                 "mall_increase_percent INTEGER NOT NULL DEFAULT -1 CHECK(mall_increase_percent BETWEEN -1 AND 1000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
        }
        catch { /* 库暂不可写时忽略：读取端按默认配置处理 */ }
    }

    private readonly List<string> _growthClassOptions = [];
    private bool _growthClassOptionsLoaded;
    private List<string> GrowthClassOptions()
    {
        if (_growthClassOptionsLoaded) return _growthClassOptions;
        _growthClassOptionsLoaded = true;
        try
        {
            _growthClassOptions.AddRange(EventGrowthRewardRules.KnownClassNames(EventPvfReader(), new ServerConfig { PvfPath = _ctx.PvfPath }));
        }
        catch { /* 读不到 PVF 时至少保底基础名称 */ }
        if (_growthClassOptions.Count == 0)
            _growthClassOptions.AddRange(["全职业", "鬼剑士", "格斗家", "神枪手", "魔法师", "圣职者", "女神枪手", "暗夜使者", "剑魂", "阿修罗", "剑圣"]);
        return _growthClassOptions;
    }

    /// <summary>s254：从库中读取已保存的活动 30 配置（GetEvents / 摘要 / 未传 growth 时启用校验用）。</summary>
    private EventGrowthConfig LoadEventGrowthConfigFromDb()
    {
        var cfg = new EventGrowthConfig();
        try
        {
            foreach (var row in Query("SELECT classes,recurring_step,recurring_item_id,recurring_item_count," +
                                      "jobchange_item_id,jobchange_item_count,awaken_item_id,awaken_item_count " +
                                      "FROM dnf_event_growth WHERE event_type=30 LIMIT 1;"))
            {
                cfg.Classes = EventGrowthRewardRules.SplitTokens(Convert.ToString(row["classes"]) ?? string.Empty);
                cfg.RecurringStep = (int)Math.Clamp(Convert.ToInt64(row["recurring_step"]), 0, EventGrowthRewardRules.MaxLevel);
                cfg.RecurringItemId = (ushort)Math.Clamp(Convert.ToInt64(row["recurring_item_id"]), 0, ushort.MaxValue);
                cfg.RecurringItemCount = (ushort)Math.Clamp(Convert.ToInt64(row["recurring_item_count"]), 0, ushort.MaxValue);
                cfg.JobChangeItemId = (ushort)Math.Clamp(Convert.ToInt64(row["jobchange_item_id"]), 0, ushort.MaxValue);
                cfg.JobChangeItemCount = (ushort)Math.Clamp(Convert.ToInt64(row["jobchange_item_count"]), 0, ushort.MaxValue);
                cfg.AwakenItemId = (ushort)Math.Clamp(Convert.ToInt64(row["awaken_item_id"]), 0, ushort.MaxValue);
                cfg.AwakenItemCount = (ushort)Math.Clamp(Convert.ToInt64(row["awaken_item_count"]), 0, ushort.MaxValue);
            }
            foreach (var row in Query("SELECT slot,level,item_id,item_count FROM dnf_event_growth_milestones WHERE event_type=30 ORDER BY slot LIMIT 6;"))
            {
                int slot = (int)Math.Clamp(Convert.ToInt64(row["slot"]), 0, EventGrowthRewardRules.MaxMilestones);
                int level = (int)Math.Clamp(Convert.ToInt64(row["level"]), 0, EventGrowthRewardRules.MaxLevel);
                ushort itemId = (ushort)Math.Clamp(Convert.ToInt64(row["item_id"]), 0, ushort.MaxValue);
                ushort count = (ushort)Math.Clamp(Convert.ToInt64(row["item_count"]), 0, ushort.MaxValue);
                if (slot < 1 || slot > EventGrowthRewardRules.MaxMilestones)
                    continue;
                if (cfg.Milestones.Exists(m => m.Slot == slot))
                    continue;
                cfg.Milestones.Add(new EventGrowthMilestone(slot, level, itemId, count));
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        cfg.Milestones.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        for (int slot = 1; slot <= EventGrowthRewardRules.MaxMilestones; slot++)
        {
            if (!cfg.Milestones.Exists(m => m.Slot == slot))
                cfg.Milestones.Add(new EventGrowthMilestone(slot, 0, 0, 0));
        }
        cfg.Milestones.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        return cfg;
    }

    /// <summary>s254：GetEvents 返回的活动 30 配置对象（前端渲染职业过滤 / 灯 / 时间段 / 6 组升至等级奖励 / 每升 N 级 / 转职 / 觉醒）。</summary>
    private object BuildGrowthJson()
    {
        EventGrowthConfig cfg = LoadEventGrowthConfigFromDb();
        List<string> options = GrowthClassOptions();
        List<string> unknown = EventGrowthRewardRules.UnknownTokens(cfg.Classes, EventPvfReader(), new ServerConfig { PvfPath = _ctx.PvfPath });
        var ms = new List<object>();
        foreach (EventGrowthMilestone m in cfg.Milestones.OrderBy(m => m.Slot))
        {
            _byId.TryGetValue(m.ItemId, out WebGmItem? item);
            ms.Add(new
            {
                slot = m.Slot,
                level = m.Level,
                item_id = (int)m.ItemId,
                item_name = item?.Name ?? string.Empty,
                count = (int)m.Count,
                stackable = item?.Stackable ?? false,
                stack_limit = item?.StackLimit ?? 0u,
            });
        }
        _byId.TryGetValue(cfg.RecurringItemId, out WebGmItem? recItem);
        _byId.TryGetValue(cfg.JobChangeItemId, out WebGmItem? jobItem);
        _byId.TryGetValue(cfg.AwakenItemId, out WebGmItem? awkItem);
        return new
        {
            classes = cfg.Classes,
            classes_text = string.Join(",", cfg.Classes),
            class_valid = cfg.Classes.Count > 0 && unknown.Count == 0,
            class_unknown = unknown,
            class_options = options,
            milestones = ms,
            recurring_step = cfg.RecurringStep,
            recurring_item_id = (int)cfg.RecurringItemId,
            recurring_item_name = recItem?.Name ?? string.Empty,
            recurring_item_count = (int)cfg.RecurringItemCount,
            jobchange_item_id = (int)cfg.JobChangeItemId,
            jobchange_item_name = jobItem?.Name ?? string.Empty,
            jobchange_item_count = (int)cfg.JobChangeItemCount,
            awaken_item_id = (int)cfg.AwakenItemId,
            awaken_item_name = awkItem?.Name ?? string.Empty,
            awaken_item_count = (int)cfg.AwakenItemCount,
        };
    }

    /// <summary>s255：从库中读取活动 57「消费陷阱与拍卖行的保护费」配置（缺省/表不存在返回全默认）。</summary>
    private EventProtectionFeeConfig LoadEventProtectionFeeConfigFromDb()
    {
        var cfg = new EventProtectionFeeConfig();
        try
        {
            foreach (var row in Query(
                         "SELECT deposit_gold,fee_percent,mall_mode,mall_discount_tenths,mall_increase_percent " +
                         "FROM dnf_event_protection_fee WHERE event_type=57 LIMIT 1;"))
            {
                cfg.DepositGold = (int)Math.Clamp(Convert.ToInt64(row["deposit_gold"]), -1, EventProtectionFeeConfig.MaxDepositGold);
                cfg.FeePercent = (int)Math.Clamp(Convert.ToInt64(row["fee_percent"]), -1, EventProtectionFeeConfig.MaxFeePercent);
                cfg.MallMode = (int)Math.Clamp(Convert.ToInt64(row["mall_mode"]), 0, 2);
                cfg.MallDiscountTenths = (int)Math.Clamp(Convert.ToInt64(row["mall_discount_tenths"]), 0, EventProtectionFeeConfig.MaxDiscountTenths);
                cfg.MallIncreasePercent = (int)Math.Clamp(Convert.ToInt64(row["mall_increase_percent"]), -1, EventProtectionFeeConfig.MaxIncreasePercent);
            }
        }
        catch { /* 表不存在 / 库暂不可读按默认处理 */ }
        return cfg;
    }

    /// <summary>s255：GetEvents 返回的活动 57 配置对象（前端渲染时间段 / 押金 / 手续费 / 商城折扣或上涨）。</summary>
    private object BuildProtectionFeeJson()
    {
        EventProtectionFeeConfig cfg = LoadEventProtectionFeeConfigFromDb();
        return new
        {
            deposit_gold = cfg.DepositGold,
            deposit_set = cfg.DepositGold >= 0,
            system_deposit_gold = EventProtectionFeeConfig.SystemDepositGold,
            fee_percent = cfg.FeePercent,
            fee_set = cfg.FeePercent >= 0,
            system_fee_percent = EventProtectionFeeConfig.SystemFeePercent,
            system_fee_percent_coupon = EventProtectionFeeConfig.SystemFeePercentWithCoupon,
            mall_mode = cfg.MallMode,
            mall_discount_tenths = cfg.MallDiscountTenths,
            mall_discount_text = cfg.MallMode == 1 ? cfg.MallAdjustText() : string.Empty,
            mall_increase_percent = cfg.MallIncreasePercent,
            mall_mode_text = cfg.MallMode switch { 1 => $"打 {cfg.MallAdjustText()}", 2 => cfg.MallAdjustText(), _ => "系统原价" },
            has_any_override = cfg.HasAnyOverride,
            summary = cfg.FormatSummary(),
        };
    }

    private static long PFIntOrBlank(JsonElement el, string name, long blankValue, string label)
    {
        if (!el.TryGetProperty(name, out var e) || e.ValueKind == JsonValueKind.Null)
            return blankValue;
        if (e.ValueKind == JsonValueKind.Number)
        {
            if (!e.TryGetInt64(out long n))
                throw new WebGmException($"{label}需要填写整数（或留空使用系统默认值）");
            return n;
        }
        if (e.ValueKind == JsonValueKind.String)
        {
            string s = (e.GetString() ?? string.Empty).Trim();
            if (s.Length == 0) return blankValue;
            if (!long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long n))
                throw new WebGmException($"{label}需要填写整数（或留空使用系统默认值）");
            return n;
        }
        throw new WebGmException($"{label}格式无效");
    }

    /// <summary>s255：解析 / 校验 WebGM 提交的活动 57 配置（protection_fee 对象）。</summary>
    private EventProtectionFeeConfig ParseProtectionFeeConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("protection_fee 必须是对象（包含 deposit_gold / fee_percent / mall_mode 等）");
        var cfg = new EventProtectionFeeConfig();

        long deposit = PFIntOrBlank(el, "deposit_gold", -1, "拍卖行上架押金");
        if (deposit < -1 || deposit > EventProtectionFeeConfig.MaxDepositGold)
            throw new WebGmException($"拍卖行上架押金必须在 0..{EventProtectionFeeConfig.MaxDepositGold} 金币之间（留空 = 系统默认 {EventProtectionFeeConfig.SystemDepositGold} 金币；填 0 = 免押金）");
        cfg.DepositGold = (int)deposit;

        long fee = PFIntOrBlank(el, "fee_percent", -1, "拍卖行成交手续费");
        if (fee < -1 || fee > EventProtectionFeeConfig.MaxFeePercent)
            throw new WebGmException($"拍卖行成交手续费必须在 0..{EventProtectionFeeConfig.MaxFeePercent}% 之间（留空 = 系统默认：普通 5% / 有拍卖行优惠券 3%；填 0 = 免手续费）");
        cfg.FeePercent = (int)fee;

        long mode = PFIntOrBlank(el, "mall_mode", 0, "商城在售商品调价方式");
        if (mode < 0 || mode > 2)
            throw new WebGmException("商城在售商品调价方式只能是：0 = 系统原价（留空）、1 = X 折、2 = 上涨 X%");
        cfg.MallMode = (int)mode;

        long discountTenths = PFIntOrBlank(el, "mall_discount_tenths", 0, "商城折扣");
        long increase = PFIntOrBlank(el, "mall_increase_percent", -1, "商城上涨百分比");
        if (cfg.MallMode == 1)
        {
            if (discountTenths < EventProtectionFeeConfig.MinDiscountTenths || discountTenths > EventProtectionFeeConfig.MaxDiscountTenths)
                throw new WebGmException($"商城折扣必须在 1.0 ~ 10.0 折之间（填 8.5 = 8.5 折；留空请把调价方式改为系统原价）");
            if (increase >= 0 && increase != 0 && el.TryGetProperty("mall_increase_percent", out _))
            {
                // 折扣与上涨互斥：带非空上涨值时拒绝，避免前端配置歧义
                throw new WebGmException("商城「X 折」与「上涨 X%」只能二选一，请清空另一个输入框");
            }
            cfg.MallDiscountTenths = (int)discountTenths;
            cfg.MallIncreasePercent = -1;
        }
        else if (cfg.MallMode == 2)
        {
            if (increase < EventProtectionFeeConfig.MinIncreasePercent || increase > EventProtectionFeeConfig.MaxIncreasePercent)
                throw new WebGmException($"商城上涨百分比必须在 0..{EventProtectionFeeConfig.MaxIncreasePercent}% 之间（填 0 = 原价；留空请把调价方式改为系统原价）");
            if (discountTenths > 0 && el.TryGetProperty("mall_discount_tenths", out _))
                throw new WebGmException("商城「X 折」与「上涨 X%」只能二选一，请清空另一个输入框");
            cfg.MallDiscountTenths = 0;
            cfg.MallIncreasePercent = (int)increase;
        }
        else
        {
            cfg.MallDiscountTenths = 0;
            cfg.MallIncreasePercent = -1;
        }
        return cfg;
    }

    private void SaveProtectionFeeConfig(EventProtectionFeeConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec(
            "INSERT INTO dnf_event_protection_fee(event_type,deposit_gold,fee_percent,mall_mode,mall_discount_tenths,mall_increase_percent,updated_at) " +
            "VALUES(57,$1,$2,$3,$4,$5,$6) ON CONFLICT(event_type) DO UPDATE SET deposit_gold=excluded.deposit_gold," +
            "fee_percent=excluded.fee_percent,mall_mode=excluded.mall_mode,mall_discount_tenths=excluded.mall_discount_tenths," +
            "mall_increase_percent=excluded.mall_increase_percent,updated_at=excluded.updated_at;",
            ("$1", cfg.DepositGold), ("$2", cfg.FeePercent), ("$3", cfg.MallMode),
            ("$4", cfg.MallDiscountTenths), ("$5", cfg.MallIncreasePercent), ("$6", now));
    }

    /// <summary>s256：活动 16「一个人怕孤单」配置表 + 累计进度表。</summary>
    private void EnsureEventPartyClearTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_party_clear(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=16)," +
                 "min_companions INTEGER NOT NULL DEFAULT 1 CHECK(min_companions BETWEEN 1 AND 3)," +
                 "all_regions INTEGER NOT NULL DEFAULT 0 CHECK(all_regions IN (0,1))," +
                 "regions TEXT NOT NULL DEFAULT ''," +
                 "target_clears INTEGER NOT NULL DEFAULT 1 CHECK(target_clears BETWEEN 1 AND 9999)," +
                 "reward_item_id INTEGER NOT NULL DEFAULT 0 CHECK(reward_item_id BETWEEN 0 AND 65535)," +
                 "reward_item_count INTEGER NOT NULL DEFAULT 0 CHECK(reward_item_count BETWEEN 0 AND 65535)," +
                 "gold_per_clear INTEGER NOT NULL DEFAULT 0 CHECK(gold_per_clear BETWEEN 0 AND 2000000000)," +
                 "cera_per_clear INTEGER NOT NULL DEFAULT 0 CHECK(cera_per_clear BETWEEN 0 AND 2000000000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_party_clear_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=16)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "clears INTEGER NOT NULL DEFAULT 0 CHECK(clears>=0)," +
                 "reward_claimed INTEGER NOT NULL DEFAULT 0 CHECK(reward_claimed IN (0,1))," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventPartyClearConfig LoadEventPartyClearConfigFromDb()
    {
        var cfg = new EventPartyClearConfig();
        try
        {
            foreach (var row in Query(
                         "SELECT min_companions,all_regions,regions,target_clears,reward_item_id,reward_item_count," +
                         "gold_per_clear,cera_per_clear,updated_at FROM dnf_event_party_clear WHERE event_type=16 LIMIT 1;"))
            {
                cfg.MinCompanions = (int)Math.Clamp(Convert.ToInt64(row["min_companions"]), 1, EventPartyClearConfig.MaxCompanions);
                cfg.AllRegions = Convert.ToInt32(row["all_regions"]) != 0;
                cfg.Regions = EventPartyClearRules.SplitRegions(Convert.ToString(row["regions"]));
                cfg.TargetClears = (int)Math.Clamp(Convert.ToInt64(row["target_clears"]), 1, EventPartyClearConfig.MaxTargetClears);
                cfg.RewardItemId = (ushort)Math.Clamp(Convert.ToInt64(row["reward_item_id"]), 0, ushort.MaxValue);
                cfg.RewardItemCount = (int)Math.Clamp(Convert.ToInt64(row["reward_item_count"]), 0, EventPartyClearConfig.MaxRewardCount);
                cfg.GoldPerClear = (uint)Math.Clamp(Convert.ToInt64(row["gold_per_clear"]), 0, EventPartyClearConfig.MaxGoldPerClear);
                cfg.CeraPerClear = (uint)Math.Clamp(Convert.ToInt64(row["cera_per_clear"]), 0, EventPartyClearConfig.MaxCeraPerClear);
                cfg.Stamp = Convert.ToInt64(row["updated_at"]);
                if (EventPartyClearRules.ContainsAllRegions(cfg.Regions))
                    cfg.AllRegions = true;
                cfg.Regions.RemoveAll(r => string.Equals(r, EventPartyClearRules.AllRegionsName, StringComparison.Ordinal));
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildPartyClearJson()
    {
        EventPartyClearConfig cfg = LoadEventPartyClearConfigFromDb();
        _byId.TryGetValue(cfg.RewardItemId, out WebGmItem? item);
        return new
        {
            min_companions = cfg.MinCompanions,
            all_regions = cfg.AllRegions,
            regions = string.Join("、", cfg.Regions),
            regions_text = cfg.AllRegions ? EventPartyClearRules.AllRegionsName : string.Join("、", cfg.Regions),
            region_options = EventVaultRules.RegionOptions,
            target_clears = cfg.TargetClears,
            reward_item_id = (int)cfg.RewardItemId,
            reward_item_name = item?.Name ?? string.Empty,
            reward_item_count = cfg.RewardItemCount,
            gold_per_clear = cfg.GoldPerClear,
            cera_per_clear = cfg.CeraPerClear,
            usable = cfg.IsUsable,
            stamp = cfg.Stamp,
            summary = EventPartyClearRules.FormatSummary(cfg, id => _byId.TryGetValue(id, out WebGmItem? it) ? it.Name : $"#{id}"),
        };
    }

    /// <summary>s256：解析 / 校验 WebGM 提交的活动 16 配置（party_clear 对象）。</summary>
    private EventPartyClearConfig ParseEventPartyClearConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("party_clear 必须是对象（包含 min_companions / regions / target_clears / reward_item_id 等）");
        var cfg = new EventPartyClearConfig();

        long minComp = JLong(el, "min_companions", 1);
        if (minComp < 1 || minComp > EventPartyClearConfig.MaxCompanions)
            throw new WebGmException($"好友/公会成员人数必须在 1..{EventPartyClearConfig.MaxCompanions} 之间（队伍最多 4 人，不含自己）");
        cfg.MinCompanions = (int)minComp;

        string regionText = string.Empty;
        if (el.TryGetProperty("regions", out var regEl) || el.TryGetProperty("regions_text", out regEl))
        {
            if (regEl.ValueKind == JsonValueKind.String)
                regionText = regEl.GetString() ?? string.Empty;
            else if (regEl.ValueKind == JsonValueKind.Array)
            {
                var names = new List<string>();
                foreach (var re in regEl.EnumerateArray())
                    if (re.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(re.GetString()))
                        names.Add(re.GetString()!.Trim());
                regionText = string.Join("、", names);
            }
            else if (regEl.ValueKind != JsonValueKind.Null)
                throw new WebGmException("regions 必须是字符串（如「全地区」或「天空之城、格兰之森」）");
        }
        List<string> regions = EventPartyClearRules.SplitRegions(regionText);
        if (regions.Count == 0)
            throw new WebGmException("地区不能为空：请填「全地区」或「天空之城、格兰之森」等多个地区（用逗号/顿号分隔）");
        cfg.AllRegions = EventPartyClearRules.ContainsAllRegions(regions);
        List<string> unknown = EventPartyClearRules.UnknownRegions(regions);
        if (unknown.Count > 0)
            throw new WebGmException($"未知地区：{string.Join("、", unknown)}（可选：全地区、{string.Join("、", EventVaultRules.RegionOptions)}）");
        regions.RemoveAll(r => string.Equals(r, EventPartyClearRules.AllRegionsName, StringComparison.Ordinal));
        cfg.Regions = regions;

        long target = JLong(el, "target_clears", 1);
        if (target < 1 || target > EventPartyClearConfig.MaxTargetClears)
            throw new WebGmException($"累计通关次数必须在 1..{EventPartyClearConfig.MaxTargetClears} 之间");
        cfg.TargetClears = (int)target;

        long itemId = JLong(el, "reward_item_id", 0);
        if (itemId <= 0 && el.TryGetProperty("reward_item_name", out var iname) && iname.ValueKind == JsonValueKind.String)
            itemId = ResolveCatalogIdByName(iname.GetString() ?? string.Empty);
        if (itemId <= 0 || itemId > ushort.MaxValue || !_byId.TryGetValue((uint)itemId, out WebGmItem? rewardItem))
            throw new WebGmException("赠送物品无效：请从物品名称下拉里选择要赠送的物品");
        long itemCount = JLong(el, "reward_item_count", 1);
        if (itemCount < 1)
            throw new WebGmException("赠送物品数量必须大于 0");
        if (!rewardItem.Stackable)
            itemCount = 1;
        else
        {
            long maxCount = Math.Min((long)rewardItem.StackLimit, EventPartyClearConfig.MaxRewardCount);
            if (maxCount <= 0 || itemCount > maxCount)
                throw new WebGmException($"「{rewardItem.Name}」数量需在 1 ~ {Math.Max(1, maxCount)} 之间（叠加上限）");
        }
        cfg.RewardItemId = (ushort)itemId;
        cfg.RewardItemCount = (int)itemCount;

        long gold = JLong(el, "gold_per_clear", 0);
        if (gold < 0 || gold > EventPartyClearConfig.MaxGoldPerClear)
            throw new WebGmException($"每次通关奖励金币必须在 0..{EventPartyClearConfig.MaxGoldPerClear} 之间（默认 0）");
        cfg.GoldPerClear = (uint)gold;

        long cera = JLong(el, "cera_per_clear", 0);
        if (cera < 0 || cera > EventPartyClearConfig.MaxCeraPerClear)
            throw new WebGmException($"每次通关奖励点券必须在 0..{EventPartyClearConfig.MaxCeraPerClear} 之间（默认 0）");
        cfg.CeraPerClear = (uint)cera;
        return cfg;
    }

    private void SaveEventPartyClearConfig(EventPartyClearConfig cfg)
    {
        long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Exec("INSERT INTO dnf_event_party_clear(event_type,min_companions,all_regions,regions,target_clears," +
             "reward_item_id,reward_item_count,gold_per_clear,cera_per_clear,updated_at) " +
             "VALUES(16,$1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT(event_type) DO UPDATE SET " +
             "min_companions=excluded.min_companions,all_regions=excluded.all_regions,regions=excluded.regions," +
             "target_clears=excluded.target_clears,reward_item_id=excluded.reward_item_id,reward_item_count=excluded.reward_item_count," +
             "gold_per_clear=excluded.gold_per_clear,cera_per_clear=excluded.cera_per_clear,updated_at=excluded.updated_at;",
            ("$1", cfg.MinCompanions), ("$2", cfg.AllRegions ? 1 : 0), ("$3", string.Join("、", cfg.Regions)),
            ("$4", cfg.TargetClears), ("$5", (long)cfg.RewardItemId), ("$6", cfg.RewardItemCount),
            ("$7", (long)cfg.GoldPerClear), ("$8", (long)cfg.CeraPerClear), ("$9", stamp));
        cfg.Stamp = stamp;
        try { Exec("DELETE FROM dnf_event_party_clear_progress WHERE event_type=16;"); } catch { /* ignore */ }
    }

    /// <summary>s257：活动 24「师徒情深与恩断义绝」配置表（徒弟 3 件装备、师父金币/点券、解除双方各付金币）。</summary>
    private void EnsureEventMentorTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_mentor(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=24)," +
                 "item1 INTEGER NOT NULL DEFAULT 0 CHECK(item1 BETWEEN 0 AND 65535)," +
                 "item2 INTEGER NOT NULL DEFAULT 0 CHECK(item2 BETWEEN 0 AND 65535)," +
                 "item3 INTEGER NOT NULL DEFAULT 0 CHECK(item3 BETWEEN 0 AND 65535)," +
                 "master_gold INTEGER NOT NULL DEFAULT 0 CHECK(master_gold BETWEEN 0 AND 2000000000)," +
                 "master_cera INTEGER NOT NULL DEFAULT 0 CHECK(master_cera BETWEEN 0 AND 2000000000)," +
                 "dissolve_gold INTEGER NOT NULL DEFAULT 0 CHECK(dissolve_gold BETWEEN 0 AND 2000000000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventMentorConfig LoadEventMentorConfigFromDb()
    {
        var cfg = new EventMentorConfig();
        try
        {
            foreach (var row in Query(
                         "SELECT item1,item2,item3,master_gold,master_cera,dissolve_gold,updated_at " +
                         "FROM dnf_event_mentor WHERE event_type=24 LIMIT 1;"))
            {
                cfg.Item1 = (ushort)Math.Clamp(Convert.ToInt64(row["item1"]), 0, ushort.MaxValue);
                cfg.Item2 = (ushort)Math.Clamp(Convert.ToInt64(row["item2"]), 0, ushort.MaxValue);
                cfg.Item3 = (ushort)Math.Clamp(Convert.ToInt64(row["item3"]), 0, ushort.MaxValue);
                cfg.MasterGold = (uint)Math.Clamp(Convert.ToInt64(row["master_gold"]), 0, EventMentorConfig.MaxGold);
                cfg.MasterCera = (uint)Math.Clamp(Convert.ToInt64(row["master_cera"]), 0, EventMentorConfig.MaxGold);
                cfg.DissolveGold = (uint)Math.Clamp(Convert.ToInt64(row["dissolve_gold"]), 0, EventMentorConfig.MaxGold);
                cfg.Stamp = Convert.ToInt64(row["updated_at"]);
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildMentorJson()
    {
        EventMentorConfig cfg = LoadEventMentorConfigFromDb();
        string NameOf(ushort id) => _byId.TryGetValue(id, out WebGmItem? it) ? it.Name : (id > 0 ? $"#{id}" : string.Empty);
        return new
        {
            item1 = (int)cfg.Item1,
            item2 = (int)cfg.Item2,
            item3 = (int)cfg.Item3,
            item1_name = NameOf(cfg.Item1),
            item2_name = NameOf(cfg.Item2),
            item3_name = NameOf(cfg.Item3),
            master_gold = cfg.MasterGold,
            master_cera = cfg.MasterCera,
            dissolve_gold = cfg.DissolveGold,
            usable = cfg.IsUsable,
            stamp = cfg.Stamp,
            summary = EventMentorRules.FormatSummary(cfg, NameOf),
            equipped_disabled = false,
        };
    }

    /// <summary>s257：解析 / 校验 WebGM 提交的活动 24 配置（mentor 对象；三个装备槽都必填且只能选装备）。</summary>
    private EventMentorConfig ParseEventMentorConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("mentor 必须是对象（包含 item_ids 三个装备 ID / master_gold / master_cera / dissolve_gold）");
        var cfg = new EventMentorConfig();
        var ids = new List<long>();
        if (el.TryGetProperty("item_ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var ie in arr.EnumerateArray())
            {
                if (ie.ValueKind == JsonValueKind.Number && ie.TryGetInt64(out long v)) ids.Add(v);
                else if (ie.ValueKind == JsonValueKind.Object && ie.TryGetProperty("item_id", out var iid) && iid.TryGetInt64(out long v2)) ids.Add(v2);
                else throw new WebGmException("mentor.item_ids 的每一项必须是装备物品 ID");
            }
        }
        else
        {
            // 兼容直接传 item1/item2/item3
            if (el.TryGetProperty("item1", out var i1) && i1.TryGetInt64(out long v1)) ids.Add(v1); else ids.Add(0);
            if (el.TryGetProperty("item2", out var i2) && i2.TryGetInt64(out long v2)) ids.Add(v2); else ids.Add(0);
            if (el.TryGetProperty("item3", out var i3) && i3.TryGetInt64(out long v3)) ids.Add(v3); else ids.Add(0);
        }
        if (ids.Count != EventMentorConfig.ApprenticeSlotCount)
            throw new WebGmException("徒弟必须填满 3 个装备框（三个框都不能默认为空、只能选装备）");
        var resolved = new ushort[EventMentorConfig.ApprenticeSlotCount];
        for (int i = 0; i < resolved.Length; i++)
        {
            long id = ids[i];
            if (id <= 0 || id > ushort.MaxValue || !_byId.TryGetValue((uint)id, out WebGmItem? item))
                throw new WebGmException($"徒弟第 {i + 1} 个装备框未选择有效物品（不能留空，请从装备下拉里点选）");
            if (!string.Equals(item.Kind, "装备", StringComparison.Ordinal))
                throw new WebGmException($"徒弟第 {i + 1} 个框只能选装备：`{item.Name}` 是「{item.Kind}」，不能选");
            resolved[i] = (ushort)id;
        }
        cfg.Item1 = resolved[0];
        cfg.Item2 = resolved[1];
        cfg.Item3 = resolved[2];

        long mg = JLong(el, "master_gold", 0);
        if (mg < 0 || mg > EventMentorConfig.MaxGold)
            throw new WebGmException($"师父奖励金币必须在 0..{EventMentorConfig.MaxGold} 之间");
        cfg.MasterGold = (uint)mg;

        long mc = JLong(el, "master_cera", 0);
        if (mc < 0 || mc > EventMentorConfig.MaxGold)
            throw new WebGmException($"师父奖励点券必须在 0..{EventMentorConfig.MaxGold} 之间");
        cfg.MasterCera = (uint)mc;

        long dg = JLong(el, "dissolve_gold", 0);
        if (dg < 0 || dg > EventMentorConfig.MaxGold)
            throw new WebGmException($"解除师徒双方各自支付金币必须在 0..{EventMentorConfig.MaxGold} 之间");
        cfg.DissolveGold = (uint)dg;
        return cfg;
    }

    private void SaveEventMentorConfig(EventMentorConfig cfg)
    {
        long stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Exec("INSERT INTO dnf_event_mentor(event_type,item1,item2,item3,master_gold,master_cera,dissolve_gold,updated_at) " +
             "VALUES(24,$1,$2,$3,$4,$5,$6,$7) ON CONFLICT(event_type) DO UPDATE SET " +
             "item1=excluded.item1,item2=excluded.item2,item3=excluded.item3," +
             "master_gold=excluded.master_gold,master_cera=excluded.master_cera,dissolve_gold=excluded.dissolve_gold,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.Item1), ("$2", (long)cfg.Item2), ("$3", (long)cfg.Item3),
            ("$4", (long)cfg.MasterGold), ("$5", (long)cfg.MasterCera), ("$6", (long)cfg.DissolveGold), ("$7", stamp));
        cfg.Stamp = stamp;
    }

    /// <summary>s258：活动 29「层层阻力，寸步难行」配置表（7 项属性每层扣减 + 商城点券手续费 + 交易手续费）。</summary>
    private void EnsureEventStubbornTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_stubborn(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=29)," +
                 "hp_regen INTEGER NOT NULL DEFAULT 0 CHECK(hp_regen BETWEEN 0 AND 65535)," +
                 "mp_regen INTEGER NOT NULL DEFAULT 0 CHECK(mp_regen BETWEEN 0 AND 65535)," +
                 "strength INTEGER NOT NULL DEFAULT 0 CHECK(strength BETWEEN 0 AND 65535)," +
                 "intelligence INTEGER NOT NULL DEFAULT 0 CHECK(intelligence BETWEEN 0 AND 65535)," +
                 "vitality INTEGER NOT NULL DEFAULT 0 CHECK(vitality BETWEEN 0 AND 65535)," +
                 "spirit INTEGER NOT NULL DEFAULT 0 CHECK(spirit BETWEEN 0 AND 65535)," +
                 "evasion INTEGER NOT NULL DEFAULT 0 CHECK(evasion BETWEEN 0 AND 65535)," +
                 "mall_cera_fee INTEGER NOT NULL DEFAULT 0 CHECK(mall_cera_fee BETWEEN 0 AND 100)," +
                 "trade_fee INTEGER NOT NULL DEFAULT 0 CHECK(trade_fee BETWEEN 0 AND 100)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventStubbornConfig LoadEventStubbornConfigFromDb()
    {
        var cfg = new EventStubbornConfig();
        try
        {
            foreach (var row in Query(
                         "SELECT hp_regen,mp_regen,strength,intelligence,vitality,spirit,evasion,mall_cera_fee,trade_fee " +
                         "FROM dnf_event_stubborn WHERE event_type=29 LIMIT 1;"))
            {
                cfg.HpRegen = (int)Math.Clamp(Convert.ToInt64(row["hp_regen"]), 0, EventStubbornRules.MaxStatInput);
                cfg.MpRegen = (int)Math.Clamp(Convert.ToInt64(row["mp_regen"]), 0, EventStubbornRules.MaxStatInput);
                cfg.Strength = (int)Math.Clamp(Convert.ToInt64(row["strength"]), 0, EventStubbornRules.MaxStatInput);
                cfg.Intelligence = (int)Math.Clamp(Convert.ToInt64(row["intelligence"]), 0, EventStubbornRules.MaxStatInput);
                cfg.Vitality = (int)Math.Clamp(Convert.ToInt64(row["vitality"]), 0, EventStubbornRules.MaxStatInput);
                cfg.Spirit = (int)Math.Clamp(Convert.ToInt64(row["spirit"]), 0, EventStubbornRules.MaxStatInput);
                cfg.Evasion = (int)Math.Clamp(Convert.ToInt64(row["evasion"]), 0, EventStubbornRules.MaxStatInput);
                cfg.MallCeraFeePercent = (int)Math.Clamp(Convert.ToInt64(row["mall_cera_fee"]), 0, EventStubbornRules.MaxFeeInput);
                cfg.TradeFeePercent = (int)Math.Clamp(Convert.ToInt64(row["trade_fee"]), 0, EventStubbornRules.MaxFeeInput);
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildStubbornJson()
    {
        EventStubbornConfig cfg = LoadEventStubbornConfigFromDb();
        return new
        {
            hp_regen = cfg.HpRegen,
            mp_regen = cfg.MpRegen,
            strength = cfg.Strength,
            intelligence = cfg.Intelligence,
            vitality = cfg.Vitality,
            spirit = cfg.Spirit,
            evasion = cfg.Evasion,
            mall_cera_fee = cfg.MallCeraFeePercent,
            trade_fee = cfg.TradeFeePercent,
            configured = cfg.HasAnyPenalty,
            summary = EventStubbornRules.FormatSummary(cfg),
        };
    }

    private EventStubbornConfig ParseEventStubbornConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("stubborn 必须是对象（包含 hp_regen / mp_regen / strength / intelligence / vitality / spirit / evasion / mall_cera_fee / trade_fee）");
        var cfg = new EventStubbornConfig();
        int Stat(string name, string label)
        {
            long v = JLong(el, name, 0);
            if (v < 0 || v > EventStubbornRules.MaxStatInput)
                throw new WebGmException($"{label} 每层扣减值必须在 0..{EventStubbornRules.MaxStatInput} 之间（面板的减号由系统显示，框里只填正数）");
            return (int)v;
        }
        int Fee(string name, string label)
        {
            long v = JLong(el, name, 0);
            if (v < 0 || v > EventStubbornRules.MaxFeeInput)
                throw new WebGmException($"{label} 必须在 0..{EventStubbornRules.MaxFeeInput} 之间");
            return (int)v;
        }
        cfg.HpRegen = Stat("hp_regen", "HP恢复量");
        cfg.MpRegen = Stat("mp_regen", "MP恢复量");
        cfg.Strength = Stat("strength", "力量");
        cfg.Intelligence = Stat("intelligence", "智力");
        cfg.Vitality = Stat("vitality", "体力");
        cfg.Spirit = Stat("spirit", "精神");
        cfg.Evasion = Stat("evasion", "回避率");
        cfg.MallCeraFeePercent = Fee("mall_cera_fee", "商城消费点券手续费 %");
        cfg.TradeFeePercent = Fee("trade_fee", "各类交易手续费 %");
        return cfg;
    }

    private void SaveEventStubbornConfig(EventStubbornConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_stubborn(event_type,hp_regen,mp_regen,strength,intelligence,vitality,spirit,evasion,mall_cera_fee,trade_fee,updated_at) " +
             "VALUES(29,$1,$2,$3,$4,$5,$6,$7,$8,$9,$10) ON CONFLICT(event_type) DO UPDATE SET " +
             "hp_regen=excluded.hp_regen,mp_regen=excluded.mp_regen,strength=excluded.strength,intelligence=excluded.intelligence," +
             "vitality=excluded.vitality,spirit=excluded.spirit,evasion=excluded.evasion,mall_cera_fee=excluded.mall_cera_fee," +
             "trade_fee=excluded.trade_fee,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.HpRegen), ("$2", (long)cfg.MpRegen), ("$3", (long)cfg.Strength), ("$4", (long)cfg.Intelligence),
            ("$5", (long)cfg.Vitality), ("$6", (long)cfg.Spirit), ("$7", (long)cfg.Evasion),
            ("$8", (long)cfg.MallCeraFeePercent), ("$9", (long)cfg.TradeFeePercent), ("$10", now));
    }

    /// <summary>s258：活动 43「暗夜使者升级活动 / 越战越勇」配置表 + 每角色本轮等级基线表。</summary>
    private void EnsureEventThiefLevelTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_thief_level(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=43)," +
                 "step INTEGER NOT NULL DEFAULT 0 CHECK(step BETWEEN 0 AND 60)," +
                 "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 2000000000)," +
                 "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2000000000)," +
                 "qualities TEXT NOT NULL DEFAULT ''," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_thief_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=43)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "last_level INTEGER NOT NULL DEFAULT 0 CHECK(last_level BETWEEN 0 AND 60)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventThiefLevelConfig LoadEventThiefLevelConfigFromDb()
    {
        var cfg = new EventThiefLevelConfig();
        try
        {
            foreach (var row in Query(
                         "SELECT step,gold,cera,qualities FROM dnf_event_thief_level WHERE event_type=43 LIMIT 1;"))
            {
                cfg.Step = (int)Math.Clamp(Convert.ToInt64(row["step"]), 0, EventThiefLevelRules.MaxStep);
                cfg.Gold = (uint)Math.Clamp(Convert.ToInt64(row["gold"]), 0, EventThiefLevelRules.MaxCurrency);
                cfg.Cera = (uint)Math.Clamp(Convert.ToInt64(row["cera"]), 0, EventThiefLevelRules.MaxCurrency);
                string text = row["qualities"]?.ToString() ?? string.Empty;
                cfg.RarityMask = EventThiefLevelRules.ParseQualities(text, out string normalized, out _);
                cfg.Qualities = normalized;
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildThiefLevelJson()
    {
        EventThiefLevelConfig cfg = LoadEventThiefLevelConfigFromDb();
        return new
        {
            step = cfg.Step,
            gold = cfg.Gold,
            cera = cfg.Cera,
            qualities = cfg.Qualities,
            rarity_mask = cfg.RarityMask,
            configured = cfg.IsUsable,
            summary = EventThiefLevelRules.FormatSummary(cfg),
        };
    }

    private EventThiefLevelConfig ParseEventThiefLevelConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("thief_level 必须是对象（包含 step / gold / cera / qualities）");
        var cfg = new EventThiefLevelConfig();
        long step = JLong(el, "step", 0);
        if (step < 0 || step > EventThiefLevelRules.MaxStep)
            throw new WebGmException($"每升 N 级必须在 0..{EventThiefLevelRules.MaxStep} 之间（0 = 未填，开启前必须填写 1~60）");
        cfg.Step = (int)step;
        long gold = JLong(el, "gold", 0);
        if (gold < 0 || gold > EventThiefLevelRules.MaxCurrency)
            throw new WebGmException($"金币必须在 0..{EventThiefLevelRules.MaxCurrency} 之间");
        cfg.Gold = (uint)gold;
        long cera = JLong(el, "cera", 0);
        if (cera < 0 || cera > EventThiefLevelRules.MaxCurrency)
            throw new WebGmException($"点券必须在 0..{EventThiefLevelRules.MaxCurrency} 之间");
        cfg.Cera = (uint)cera;
        string qText = el.TryGetProperty("qualities", out var qEl) && qEl.ValueKind == JsonValueKind.String
            ? qEl.GetString() ?? string.Empty
            : string.Empty;
        int mask = EventThiefLevelRules.ParseQualities(qText, out string normalized, out List<string> unknown);
        if (unknown.Count > 0)
            throw new WebGmException($"装备品质无法识别：{string.Join("、", unknown)}；可填 全（六档全部）或 普通 / 高级 / 稀有 / 神器 / 史诗 / 勇者，多个用逗号或斜杠分隔（如 普通/高级/神器）");
        cfg.RarityMask = mask;
        cfg.Qualities = normalized;
        return cfg;
    }

    private void SaveEventThiefLevelConfig(EventThiefLevelConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_thief_level(event_type,step,gold,cera,qualities,updated_at) " +
             "VALUES(43,$1,$2,$3,$4,$5) ON CONFLICT(event_type) DO UPDATE SET " +
             "step=excluded.step,gold=excluded.gold,cera=excluded.cera,qualities=excluded.qualities,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.Step), ("$2", (long)cfg.Gold), ("$3", (long)cfg.Cera), ("$4", cfg.Qualities ?? string.Empty), ("$5", now));
        // GM 每次保存都重置本轮基线（活动 43 以 dnf_event_log.start_time 作为轮次 stamp）
        try { Exec("DELETE FROM dnf_event_thief_progress WHERE event_type=43;"); } catch { /* ignore */ }
    }

    /// <summary>s259：活动 69「谁是幸运儿？」配置表 + 本轮整点结算进度表。</summary>
    private void EnsureEventLuckyTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_lucky(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=69)," +
                 "interval_minutes INTEGER NOT NULL DEFAULT 0 CHECK(interval_minutes BETWEEN 0 AND 65535)," +
                 "winners INTEGER NOT NULL DEFAULT 0 CHECK(winners BETWEEN 0 AND 999)," +
                 "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 2000000000)," +
                 "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2000000000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_lucky_state(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=69)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "last_period INTEGER NOT NULL DEFAULT 0 CHECK(last_period>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventLuckyConfig LoadEventLuckyConfigFromDb()
    {
        var cfg = new EventLuckyConfig();
        try
        {
            foreach (var row in Query(
                         "SELECT interval_minutes,winners,gold,cera FROM dnf_event_lucky WHERE event_type=69 LIMIT 1;"))
            {
                cfg.IntervalMinutes = (int)Math.Clamp(Convert.ToInt64(row["interval_minutes"]), 0, EventLuckyRules.MaxIntervalMinutes);
                cfg.Winners = (int)Math.Clamp(Convert.ToInt64(row["winners"]), 0, EventLuckyRules.MaxWinners);
                cfg.Gold = (uint)Math.Clamp(Convert.ToInt64(row["gold"]), 0, EventLuckyRules.MaxCurrency);
                cfg.Cera = (uint)Math.Clamp(Convert.ToInt64(row["cera"]), 0, EventLuckyRules.MaxCurrency);
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildLuckyJson()
    {
        EventLuckyConfig cfg = LoadEventLuckyConfigFromDb();
        long stateStamp = 0, lastPeriod = 0;
        try
        {
            foreach (var row in Query("SELECT stamp,last_period FROM dnf_event_lucky_state WHERE event_type=69 LIMIT 1;"))
            {
                stateStamp = Convert.ToInt64(row["stamp"]);
                lastPeriod = Convert.ToInt64(row["last_period"]);
            }
        }
        catch { /* 表不存在按 0 处理 */ }
        return new
        {
            interval_minutes = cfg.IntervalMinutes,
            winners = cfg.Winners,
            gold = cfg.Gold,
            cera = cfg.Cera,
            configured = cfg.IsUsable,
            summary = EventLuckyRules.FormatSummary(cfg),
            state_stamp = stateStamp,
            last_period = lastPeriod,
        };
    }

    private EventLuckyConfig ParseEventLuckyConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("lucky 必须是对象（包含 interval_minutes / winners / gold / cera）");
        var cfg = new EventLuckyConfig();
        long interval = JLong(el, "interval_minutes", 0);
        if (interval < 0 || interval > EventLuckyRules.MaxIntervalMinutes)
            throw new WebGmException($"每隔多少分钟必须在 0..{EventLuckyRules.MaxIntervalMinutes} 之间（0 = 未填，开启前必须填写 1~{EventLuckyRules.MaxIntervalMinutes}）");
        cfg.IntervalMinutes = (int)interval;
        long winners = JLong(el, "winners", 0);
        if (winners < 0 || winners > EventLuckyRules.MaxWinners)
            throw new WebGmException($"抽取人数必须在 0..{EventLuckyRules.MaxWinners} 之间（默认 0 = 未填，开启前必须填写 1~{EventLuckyRules.MaxWinners}）");
        cfg.Winners = (int)winners;
        long gold = JLong(el, "gold", 0);
        if (gold < 0 || gold > EventLuckyRules.MaxCurrency)
            throw new WebGmException($"金币必须在 0..{EventLuckyRules.MaxCurrency} 之间");
        cfg.Gold = (uint)gold;
        long cera = JLong(el, "cera", 0);
        if (cera < 0 || cera > EventLuckyRules.MaxCurrency)
            throw new WebGmException($"点券必须在 0..{EventLuckyRules.MaxCurrency} 之间");
        cfg.Cera = (uint)cera;
        return cfg;
    }

    private void SaveEventLuckyConfig(EventLuckyConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_lucky(event_type,interval_minutes,winners,gold,cera,updated_at) " +
             "VALUES(69,$1,$2,$3,$4,$5) ON CONFLICT(event_type) DO UPDATE SET " +
             "interval_minutes=excluded.interval_minutes,winners=excluded.winners,gold=excluded.gold,cera=excluded.cera,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.IntervalMinutes), ("$2", (long)cfg.Winners), ("$3", (long)cfg.Gold), ("$4", (long)cfg.Cera), ("$5", now));
        // GM 每次保存都清空整点结算进度；活动 69 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从新的开启时间起算。
        try { Exec("DELETE FROM dnf_event_lucky_state WHERE event_type=69;"); } catch { /* ignore */ }
    }

    /// <summary>s259：活动 70「来自阿拉德的先辈们」配置表 + 人偶清单 + 本轮整点发放进度表。</summary>
    private void EnsureEventApcDollTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_apc_dolls(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=70)," +
                 "interval_minutes INTEGER NOT NULL DEFAULT 0 CHECK(interval_minutes BETWEEN 0 AND 65535)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_apc_items(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=70)," +
                 "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 10)," +
                 "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                 "item_name TEXT NOT NULL DEFAULT ''," +
                 "item_count INTEGER NOT NULL CHECK(item_count BETWEEN 1 AND 1000)," +
                 "PRIMARY KEY(event_type,slot));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_apc_state(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=70)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "last_period INTEGER NOT NULL DEFAULT 0 CHECK(last_period>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private static bool IsApcDollItem(WebGmItem? item) =>
        item is not null && item.Kind == "道具" &&
        item.Path.StartsWith(EventApcDollRules.PoolPathPrefix, StringComparison.OrdinalIgnoreCase);

    private List<WebGmItem> ListApcDollPool()
    {
        var pool = new List<WebGmItem>();
        foreach (var item in _byId.Values)
        {
            if (IsApcDollItem(item))
                pool.Add(item);
        }
        pool.Sort((a, b) => a.Id.CompareTo(b.Id));
        return pool;
    }

    private EventApcDollConfig LoadEventApcDollConfigFromDb()
    {
        var cfg = new EventApcDollConfig();
        try
        {
            foreach (var row in Query("SELECT interval_minutes FROM dnf_event_apc_dolls WHERE event_type=70 LIMIT 1;"))
                cfg.IntervalMinutes = (int)Math.Clamp(Convert.ToInt64(row["interval_minutes"]), 0, EventApcDollRules.MaxIntervalMinutes);
            foreach (var row in Query("SELECT item_id,item_name,item_count FROM dnf_event_apc_items WHERE event_type=70 ORDER BY slot;"))
            {
                if (cfg.Items.Count >= EventApcDollRules.MaxKinds)
                    break;
                uint id = (uint)Math.Clamp(Convert.ToInt64(row["item_id"]), 0, ushort.MaxValue);
                if (id == 0)
                    continue;
                string savedName = Convert.ToString(row["item_name"]) ?? string.Empty;
                string name = _byId.TryGetValue(id, out WebGmItem? it) ? it.Name : savedName;
                cfg.Items.Add(new EventApcDollItem
                {
                    ItemId = id,
                    Name = name,
                    Count = (int)Math.Clamp(Convert.ToInt64(row["item_count"]), 1, EventApcDollRules.MaxCount),
                });
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildApcDollJson()
    {
        EventApcDollConfig cfg = LoadEventApcDollConfigFromDb();
        long stateStamp = 0, lastPeriod = 0;
        try
        {
            foreach (var row in Query("SELECT stamp,last_period FROM dnf_event_apc_state WHERE event_type=70 LIMIT 1;"))
            {
                stateStamp = Convert.ToInt64(row["stamp"]);
                lastPeriod = Convert.ToInt64(row["last_period"]);
            }
        }
        catch { /* 表不存在按 0 处理 */ }
        var pool = ListApcDollPool().Select(it => new { id = (int)it.Id, name = it.Name }).ToList();
        return new
        {
            interval_minutes = cfg.IntervalMinutes,
            items = cfg.Items.Select((it, i) => new { slot = i + 1, item_id = it.ItemId, item_name = it.Name, count = it.Count }).ToList(),
            pool,
            configured = cfg.IsUsable,
            summary = EventApcDollRules.FormatSummary(cfg),
            state_stamp = stateStamp,
            last_period = lastPeriod,
        };
    }

    private EventApcDollConfig ParseEventApcDollConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("apc_dolls 必须是对象（包含 interval_minutes / items）");
        var cfg = new EventApcDollConfig();
        long interval = JLong(el, "interval_minutes", 0);
        if (interval < 0 || interval > EventApcDollRules.MaxIntervalMinutes)
            throw new WebGmException($"每隔多少分钟必须在 0..{EventApcDollRules.MaxIntervalMinutes} 之间（0 = 未填，开启前必须填写 1~{EventApcDollRules.MaxIntervalMinutes}）");
        cfg.IntervalMinutes = (int)interval;

        if (!el.TryGetProperty("items", out JsonElement itemsEl) || itemsEl.ValueKind == JsonValueKind.Null)
            return cfg;
        if (itemsEl.ValueKind != JsonValueKind.Array)
            throw new WebGmException("apc_dolls.items 必须是数组 [{item_id|name, count}]");

        var pool = ListApcDollPool();
        var byName = new Dictionary<string, WebGmItem>(StringComparer.OrdinalIgnoreCase);
        var byId = new Dictionary<uint, WebGmItem>();
        foreach (var it in pool)
        {
            byName[it.Name.Trim()] = it;
            byId[it.Id] = it;
        }
        var seen = new HashSet<uint>();
        int slot = 0;
        foreach (JsonElement ge in itemsEl.EnumerateArray())
        {
            slot++;
            if (ge.ValueKind != JsonValueKind.Object)
                throw new WebGmException($"第 {slot} 种 APC 人偶必须是对象 {{item_id|name, count}}");
            WebGmItem? picked = null;
            long rawId = JLong(ge, "item_id", 0);
            string rawName = ge.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                ? (nEl.GetString() ?? string.Empty).Trim()
                : string.Empty;
            if (rawId > 0)
            {
                if (rawId > ushort.MaxValue || !byId.TryGetValue((uint)rawId, out picked))
                {
                    string label = rawId <= ushort.MaxValue && _byId.TryGetValue((uint)rawId, out WebGmItem? any)
                        ? $"「{any.Name}」不是 APC 人偶消耗品"
                        : $"物品 ID {rawId} 不存在";
                    throw new WebGmException($"第 {slot} 种：{label}；只能选择本服 PVF 的 APC 人偶（stackable/professional/puppet 下的 {pool.Count} 种，如 阿甘左、G.S.D、德利拉）");
                }
            }
            else if (!string.IsNullOrEmpty(rawName))
            {
                if (!byName.TryGetValue(rawName, out picked))
                {
                    string hint = rawName is "遗迹少女" or "28号"
                        ? "（当前 ACT8 的 PVF 中没有该物品）"
                        : string.Empty;
                    throw new WebGmException($"第 {slot} 种「{rawName}」不是本服 PVF 的 APC 人偶消耗品{hint}；只能选择 stackable/professional/puppet 下的 APC 人偶（如 阿甘左、G.S.D、德利拉）");
                }
            }
            else
            {
                continue; // 空白行忽略
            }

            if (cfg.Items.Count >= EventApcDollRules.MaxKinds)
                throw new WebGmException($"APC 人偶最多设置 {EventApcDollRules.MaxKinds} 种");
            if (!seen.Add(picked!.Id))
                throw new WebGmException($"APC 人偶「{picked.Name}」重复设置了多次，请合并为一种并填写总数量");
            long count = JLong(ge, "count", 0);
            int maxCount = Math.Min(EventApcDollRules.MaxCount, (int)Math.Max(1, picked.StackLimit));
            if (count < 1 || count > maxCount)
                throw new WebGmException($"第 {slot} 种「{picked.Name}」的数量必须在 1~{maxCount} 之间（单个邮件附件上限 {maxCount} 个）");
            cfg.Items.Add(new EventApcDollItem { ItemId = picked.Id, Name = picked.Name, Count = (int)count });
        }
        return cfg;
    }

    private void SaveEventApcDollConfig(EventApcDollConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_apc_dolls(event_type,interval_minutes,updated_at) VALUES(70,$1,$2) " +
             "ON CONFLICT(event_type) DO UPDATE SET interval_minutes=excluded.interval_minutes,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.IntervalMinutes), ("$2", now));
        try { Exec("DELETE FROM dnf_event_apc_items WHERE event_type=70;"); } catch { /* ignore */ }
        int slot = 0;
        foreach (var it in cfg.Items)
        {
            if (slot >= EventApcDollRules.MaxKinds)
                break;
            slot++;
            Exec("INSERT INTO dnf_event_apc_items(event_type,slot,item_id,item_name,item_count) VALUES(70,$1,$2,$3,$4);",
                ("$1", (long)slot), ("$2", (long)it.ItemId), ("$3", it.Name), ("$4", (long)it.Count));
        }
        // GM 每次保存都清空整点发放进度；活动 70 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从新的开启时间起算。
        try { Exec("DELETE FROM dnf_event_apc_state WHERE event_type=70;"); } catch { /* ignore */ }
    }

    /// <summary>s260：活动 71「COS装扮狂欢节」配置表 + 每种数量 + 角色累计在线进度表。</summary>
    private void EnsureEventCosPartyTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_cos_party(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=71)," +
                 "online_minutes INTEGER NOT NULL DEFAULT 0 CHECK(online_minutes BETWEEN 0 AND 65535)," +
                 "kinds INTEGER NOT NULL DEFAULT 0 CHECK(kinds BETWEEN 0 AND 10)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_cos_counts(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=71)," +
                 "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 10)," +
                 "count INTEGER NOT NULL DEFAULT 0 CHECK(count BETWEEN 1 AND 100)," +
                 "PRIMARY KEY(event_type,slot));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_cos_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=71)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "seconds INTEGER NOT NULL DEFAULT 0 CHECK(seconds>=0)," +
                 "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                 "last_tick_at INTEGER NOT NULL DEFAULT 0 CHECK(last_tick_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private static bool IsCosConsumableItem(WebGmItem? item) =>
        item is not null && item.Kind == "道具" &&
        item.Type.Replace("[", string.Empty).Replace("]", string.Empty).Trim()
            .Equals("disguise", StringComparison.OrdinalIgnoreCase);

    private List<WebGmItem> ListCosConsumablePool()
    {
        var pool = new List<WebGmItem>();
        foreach (var item in _byId.Values)
        {
            if (IsCosConsumableItem(item))
                pool.Add(item);
        }
        pool.Sort((a, b) => a.Id.CompareTo(b.Id));
        return pool;
    }

    private EventCosPartyConfig LoadEventCosPartyConfigFromDb()
    {
        var cfg = new EventCosPartyConfig();
        try
        {
            foreach (var row in Query("SELECT online_minutes,kinds FROM dnf_event_cos_party WHERE event_type=71 LIMIT 1;"))
            {
                cfg.OnlineMinutes = (int)Math.Clamp(Convert.ToInt64(row["online_minutes"]), 0, EventCosPartyRules.MaxMinutes);
                cfg.Kinds = (int)Math.Clamp(Convert.ToInt64(row["kinds"]), 0, EventCosPartyRules.MaxKinds);
            }
            foreach (var row in Query("SELECT count FROM dnf_event_cos_counts WHERE event_type=71 ORDER BY slot;"))
            {
                if (cfg.Counts.Count >= EventCosPartyRules.MaxKinds)
                    break;
                cfg.Counts.Add((int)Math.Clamp(Convert.ToInt64(row["count"]), 1, EventCosPartyRules.MaxCount));
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildCosPartyJson()
    {
        EventCosPartyConfig cfg = LoadEventCosPartyConfigFromDb();
        var pool = ListCosConsumablePool().Select(it => new { id = (int)it.Id, name = it.Name }).ToList();
        return new
        {
            online_minutes = cfg.OnlineMinutes,
            kinds = cfg.Kinds,
            counts = cfg.Counts.Take(EventCosPartyRules.MaxKinds).ToList(),
            pool,
            configured = cfg.IsUsable,
            summary = EventCosPartyRules.FormatSummary(cfg),
        };
    }

    private EventCosPartyConfig ParseEventCosPartyConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("cos_party 必须是对象（包含 online_minutes / kinds / counts）");
        var cfg = new EventCosPartyConfig();
        long minutes = JLong(el, "online_minutes", 0);
        if (minutes < 0 || minutes > EventCosPartyRules.MaxMinutes)
            throw new WebGmException($"累计在线分钟数必须在 0..{EventCosPartyRules.MaxMinutes} 之间（0 = 未填，开启前必须填写 1~{EventCosPartyRules.MaxMinutes}）");
        cfg.OnlineMinutes = (int)minutes;
        long kinds = JLong(el, "kinds", 0);
        if (kinds < 0 || kinds > EventCosPartyRules.MaxKinds)
            throw new WebGmException($"随机发放种数必须在 0..{EventCosPartyRules.MaxKinds} 之间（0 = 未填，开启前必须填写 1~{EventCosPartyRules.MaxKinds}）");
        cfg.Kinds = (int)kinds;
        if (!el.TryGetProperty("counts", out JsonElement countsEl) || countsEl.ValueKind == JsonValueKind.Null)
            return cfg;
        if (countsEl.ValueKind != JsonValueKind.Array)
            throw new WebGmException("cos_party.counts 必须是数组（第 1~K 种各自数量）");
        int slot = 0;
        foreach (JsonElement ce in countsEl.EnumerateArray())
        {
            slot++;
            if (slot > EventCosPartyRules.MaxKinds)
                throw new WebGmException($"COS 消耗品数量最多设置 {EventCosPartyRules.MaxKinds} 项");
            long count = ce.ValueKind == JsonValueKind.Number ? ce.GetInt64() : 0;
            if (count < 1 || count > EventCosPartyRules.MaxCount)
                throw new WebGmException($"第 {slot} 种数量必须在 1~{EventCosPartyRules.MaxCount} 之间");
            cfg.Counts.Add((int)count);
        }
        return cfg;
    }

    private void SaveEventCosPartyConfig(EventCosPartyConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_cos_party(event_type,online_minutes,kinds,updated_at) VALUES(71,$1,$2,$3) " +
             "ON CONFLICT(event_type) DO UPDATE SET online_minutes=excluded.online_minutes,kinds=excluded.kinds,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.OnlineMinutes), ("$2", (long)cfg.Kinds), ("$3", now));
        try { Exec("DELETE FROM dnf_event_cos_counts WHERE event_type=71;"); } catch { /* ignore */ }
        int slot = 0;
        foreach (int count in cfg.Counts.Take(Math.Min(cfg.Kinds, EventCosPartyRules.MaxKinds)))
        {
            slot++;
            Exec("INSERT INTO dnf_event_cos_counts(event_type,slot,count) VALUES(71,$1,$2);",
                ("$1", (long)slot), ("$2", (long)count));
        }
        // GM 每次保存都重置本轮累计在线进度；活动 71 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从 0 开始累计。
        try { Exec("DELETE FROM dnf_event_cos_progress WHERE event_type=71;"); } catch { /* ignore */ }
    }

    /// <summary>s260：活动 72「五罐朝贺」配置表 + 每角色累计消耗疲劳进度表。</summary>
    private void EnsureEventFivePotsTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_five_pots(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=72)," +
                 "fatigue_per INTEGER NOT NULL DEFAULT 0 CHECK(fatigue_per BETWEEN 0 AND 65535)," +
                 "pot_count INTEGER NOT NULL DEFAULT 0 CHECK(pot_count BETWEEN 0 AND 1000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_five_pots_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=72)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "consumed INTEGER NOT NULL DEFAULT 0 CHECK(consumed>=0)," +
                 "rewarded_units INTEGER NOT NULL DEFAULT 0 CHECK(rewarded_units>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventFivePotsConfig LoadEventFivePotsConfigFromDb()
    {
        var cfg = new EventFivePotsConfig();
        try
        {
            foreach (var row in Query("SELECT fatigue_per,pot_count FROM dnf_event_five_pots WHERE event_type=72 LIMIT 1;"))
            {
                cfg.FatiguePerReward = (int)Math.Clamp(Convert.ToInt64(row["fatigue_per"]), 0, EventFivePotsRules.MaxFatiguePerReward);
                cfg.PotCount = (int)Math.Clamp(Convert.ToInt64(row["pot_count"]), 0, EventFivePotsRules.MaxPotCount);
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildFivePotsJson()
    {
        EventFivePotsConfig cfg = LoadEventFivePotsConfigFromDb();
        var pots = EventFivePotsRules.PotItems.Select(p => new
        {
            id = (int)p.ItemId,
            color = p.Color,
            name = _byId.TryGetValue(p.ItemId, out WebGmItem? it) ? it.Name : p.Color + "的袖珍罐",
        }).ToList();
        return new
        {
            fatigue_per = cfg.FatiguePerReward,
            pot_count = cfg.PotCount,
            pots,
            configured = cfg.IsUsable,
            summary = EventFivePotsRules.FormatSummary(cfg),
        };
    }

    private EventFivePotsConfig ParseEventFivePotsConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("five_pots 必须是对象（包含 fatigue_per / pot_count）");
        var cfg = new EventFivePotsConfig();
        long fatiguePer = JLong(el, "fatigue_per", 0);
        if (fatiguePer < 0 || fatiguePer > EventFivePotsRules.MaxFatiguePerReward)
            throw new WebGmException($"每消耗多少疲劳值必须在 0..{EventFivePotsRules.MaxFatiguePerReward} 之间（0 = 未填，开启前必须填写 1~{EventFivePotsRules.MaxFatiguePerReward}）");
        cfg.FatiguePerReward = (int)fatiguePer;
        long potCount = JLong(el, "pot_count", 0);
        if (potCount < 0 || potCount > EventFivePotsRules.MaxPotCount)
            throw new WebGmException($"每种袖珍罐数量必须在 0..{EventFivePotsRules.MaxPotCount} 之间（0 = 未填，开启前必须填写 1~{EventFivePotsRules.MaxPotCount}）");
        cfg.PotCount = (int)potCount;
        return cfg;
    }

    private void SaveEventFivePotsConfig(EventFivePotsConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_five_pots(event_type,fatigue_per,pot_count,updated_at) VALUES(72,$1,$2,$3) " +
             "ON CONFLICT(event_type) DO UPDATE SET fatigue_per=excluded.fatigue_per,pot_count=excluded.pot_count,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.FatiguePerReward), ("$2", (long)cfg.PotCount), ("$3", now));
        // GM 每次保存都重置本轮累计消耗疲劳进度；活动 72 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从 0 开始累计。
        try { Exec("DELETE FROM dnf_event_five_pots_progress WHERE event_type=72;"); } catch { /* ignore */ }
    }

    /// <summary>s261：活动 73「勤劳的你」配置表 + 每角色累计完成任务进度表。</summary>
    private void EnsureEventDiligentTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_diligent(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=73)," +
                 "need_tasks INTEGER NOT NULL DEFAULT 0 CHECK(need_tasks BETWEEN 0 AND 65535)," +
                 "task_mask INTEGER NOT NULL DEFAULT 0 CHECK(task_mask BETWEEN 0 AND 31)," +
                 "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 999999999)," +
                 "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 999999999)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_diligent_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=73)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "completed INTEGER NOT NULL DEFAULT 0 CHECK(completed>=0)," +
                 "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventDiligentConfig LoadEventDiligentConfigFromDb()
    {
        var cfg = new EventDiligentConfig();
        try
        {
            foreach (var row in Query("SELECT need_tasks,task_mask,gold,cera FROM dnf_event_diligent WHERE event_type=73 LIMIT 1;"))
            {
                cfg.NeedTasks = (int)Math.Clamp(Convert.ToInt64(row["need_tasks"]), 0, EventDiligentRules.MaxNeedTasks);
                cfg.TaskMask = (int)Math.Clamp(Convert.ToInt64(row["task_mask"]), 0, EventDiligentRules.AllMask);
                cfg.Gold = (uint)Math.Clamp(Convert.ToInt64(row["gold"]), 0, (long)EventDiligentRules.MaxCurrency);
                cfg.Cera = (uint)Math.Clamp(Convert.ToInt64(row["cera"]), 0, (long)EventDiligentRules.MaxCurrency);
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildDiligentJson()
    {
        EventDiligentConfig cfg = LoadEventDiligentConfigFromDb();
        var taskTypes = EventDiligentRules.TaskTypes.Select(t => new { bit = t.Bit, name = t.Name }).ToList();
        return new
        {
            need_tasks = cfg.NeedTasks,
            task_mask = cfg.TaskMask,
            gold = cfg.Gold,
            cera = cfg.Cera,
            task_types = taskTypes,
            configured = cfg.IsUsable,
            summary = EventDiligentRules.FormatSummary(cfg),
        };
    }

    private EventDiligentConfig ParseEventDiligentConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("diligent 必须是对象（包含 need_tasks / task_mask / gold / cera）");
        var cfg = new EventDiligentConfig();
        long need = JLong(el, "need_tasks", 0);
        if (need < 0 || need > EventDiligentRules.MaxNeedTasks)
            throw new WebGmException($"需完成的任务数必须在 0..{EventDiligentRules.MaxNeedTasks} 之间（0 = 未填，开启前必须填写 1~{EventDiligentRules.MaxNeedTasks}）");
        cfg.NeedTasks = (int)need;
        long mask = JLong(el, "task_mask", 0);
        if (mask < 0 || mask > EventDiligentRules.AllMask || (mask & ~EventDiligentRules.AllMask) != 0)
            throw new WebGmException($"任务类型掩码必须在 0..{EventDiligentRules.AllMask} 之间（主线1/支线2/重复4/成就8/每日16，可多选相加）");
        cfg.TaskMask = (int)mask;
        long gold = JLong(el, "gold", 0);
        if (gold < 0 || gold > EventDiligentRules.MaxCurrency)
            throw new WebGmException($"金币必须在 0..{EventDiligentRules.MaxCurrency} 之间");
        cfg.Gold = (uint)gold;
        long cera = JLong(el, "cera", 0);
        if (cera < 0 || cera > EventDiligentRules.MaxCurrency)
            throw new WebGmException($"点券必须在 0..{EventDiligentRules.MaxCurrency} 之间");
        cfg.Cera = (uint)cera;
        return cfg;
    }

    private void SaveEventDiligentConfig(EventDiligentConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_diligent(event_type,need_tasks,task_mask,gold,cera,updated_at) VALUES(73,$1,$2,$3,$4,$5) " +
             "ON CONFLICT(event_type) DO UPDATE SET need_tasks=excluded.need_tasks,task_mask=excluded.task_mask," +
             "gold=excluded.gold,cera=excluded.cera,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.NeedTasks), ("$2", (long)cfg.TaskMask),
            ("$3", (long)cfg.Gold), ("$4", (long)cfg.Cera), ("$5", now));
        // GM 每次保存都重置本轮累计完成任务进度；活动 73 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从 0 开始累计。
        try { Exec("DELETE FROM dnf_event_diligent_progress WHERE event_type=73;"); } catch { /* ignore */ }
    }

    /// <summary>s262：活动 76「赛丽亚的呵护」配置表 + 每角色本轮在赛丽亚房间累计在线秒数表。</summary>
    private void EnsureEventSeriaCareTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_seria_care(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=76)," +
                 "minutes INTEGER NOT NULL DEFAULT 0 CHECK(minutes BETWEEN 0 AND 65535)," +
                 "black_count INTEGER NOT NULL DEFAULT 0 CHECK(black_count BETWEEN 0 AND 1000)," +
                 "white_count INTEGER NOT NULL DEFAULT 0 CHECK(white_count BETWEEN 0 AND 1000)," +
                 "red_count INTEGER NOT NULL DEFAULT 0 CHECK(red_count BETWEEN 0 AND 1000)," +
                 "blue_count INTEGER NOT NULL DEFAULT 0 CHECK(blue_count BETWEEN 0 AND 1000)," +
                 "clear_count INTEGER NOT NULL DEFAULT 0 CHECK(clear_count BETWEEN 0 AND 1000)," +
                 "gold_count INTEGER NOT NULL DEFAULT 0 CHECK(gold_count BETWEEN 0 AND 1000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_seria_care_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=76)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "seconds INTEGER NOT NULL DEFAULT 0 CHECK(seconds>=0)," +
                 "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventSeriaCareConfig LoadEventSeriaCareConfigFromDb()
    {
        var cfg = new EventSeriaCareConfig();
        try
        {
            foreach (var row in Query("SELECT minutes,black_count,white_count,red_count,blue_count,clear_count,gold_count FROM dnf_event_seria_care WHERE event_type=76 LIMIT 1;"))
            {
                cfg.Minutes = (int)Math.Clamp(Convert.ToInt64(row["minutes"]), 0, EventSeriaCareRules.MaxMinutes);
                cfg.Counts = new List<int>
                {
                    (int)Math.Clamp(Convert.ToInt64(row["black_count"]), 0, EventSeriaCareRules.MaxCount),
                    (int)Math.Clamp(Convert.ToInt64(row["white_count"]), 0, EventSeriaCareRules.MaxCount),
                    (int)Math.Clamp(Convert.ToInt64(row["red_count"]), 0, EventSeriaCareRules.MaxCount),
                    (int)Math.Clamp(Convert.ToInt64(row["blue_count"]), 0, EventSeriaCareRules.MaxCount),
                    (int)Math.Clamp(Convert.ToInt64(row["clear_count"]), 0, EventSeriaCareRules.MaxCount),
                    (int)Math.Clamp(Convert.ToInt64(row["gold_count"]), 0, EventSeriaCareRules.MaxCount),
                };
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        while (cfg.Counts.Count < EventSeriaCareRules.CubeItems.Length)
            cfg.Counts.Add(0);
        return cfg;
    }

    private object BuildSeriaCareJson()
    {
        EventSeriaCareConfig cfg = LoadEventSeriaCareConfigFromDb();
        var items = new List<object>();
        for (int i = 0; i < EventSeriaCareRules.CubeItems.Length; i++)
        {
            (string name, ushort itemId) = EventSeriaCareRules.CubeItems[i];
            items.Add(new { name, item_id = itemId, count = i < cfg.Counts.Count ? cfg.Counts[i] : 0 });
        }
        return new
        {
            minutes = cfg.Minutes,
            counts = cfg.Counts,
            items,
            town = EventSeriaCareRules.SeriaTown,
            area = EventSeriaCareRules.SeriaArea,
            configured = cfg.IsUsable,
            summary = EventSeriaCareRules.FormatSummary(cfg),
        };
    }

    private EventSeriaCareConfig ParseEventSeriaCareConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("seria_care 必须是对象（包含 minutes / counts 六色小晶块数量数组）");
        var cfg = new EventSeriaCareConfig();
        long minutes = JLong(el, "minutes", 0);
        if (minutes < 0 || minutes > EventSeriaCareRules.MaxMinutes)
            throw new WebGmException($"累计在线分钟数必须在 0..{EventSeriaCareRules.MaxMinutes} 之间（0 = 未填，开启前必须填写 1~{EventSeriaCareRules.MaxMinutes}）");
        cfg.Minutes = (int)minutes;
        if (!el.TryGetProperty("counts", out var countsEl) || countsEl.ValueKind != JsonValueKind.Array)
            throw new WebGmException("counts 必须是长度 6 的数组（顺序：黑、白、红、蓝、无、金 色小晶块数量）");
        int len = countsEl.GetArrayLength();
        if (len != EventSeriaCareRules.CubeItems.Length)
            throw new WebGmException($"counts 必须恰好包含 {EventSeriaCareRules.CubeItems.Length} 个数量（黑、白、红、蓝、无、金 色小晶块）");
        int idx = 0;
        foreach (JsonElement c in countsEl.EnumerateArray())
        {
            long v;
            if (c.ValueKind == JsonValueKind.Number && c.TryGetInt64(out long n)) v = n;
            else if (c.ValueKind == JsonValueKind.String && long.TryParse((c.GetString() ?? "").Trim(), out long p)) v = p;
            else v = 0;
            if (v < 0 || v > EventSeriaCareRules.MaxCount)
                throw new WebGmException($"{EventSeriaCareRules.CubeItems[idx].Name}数量必须在 0..{EventSeriaCareRules.MaxCount} 之间（0 = 未填，开启前必须填写 1~{EventSeriaCareRules.MaxCount}）");
            cfg.Counts.Add((int)v);
            idx++;
        }
        return cfg;
    }

    private void SaveEventSeriaCareConfig(EventSeriaCareConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_seria_care(event_type,minutes,black_count,white_count,red_count,blue_count,clear_count,gold_count,updated_at) " +
             "VALUES(76,$1,$2,$3,$4,$5,$6,$7,$8) " +
             "ON CONFLICT(event_type) DO UPDATE SET minutes=excluded.minutes,black_count=excluded.black_count," +
             "white_count=excluded.white_count,red_count=excluded.red_count,blue_count=excluded.blue_count," +
             "clear_count=excluded.clear_count,gold_count=excluded.gold_count,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.Minutes), ("$2", (long)cfg.Counts[0]), ("$3", (long)cfg.Counts[1]),
            ("$4", (long)cfg.Counts[2]), ("$5", (long)cfg.Counts[3]), ("$6", (long)cfg.Counts[4]),
            ("$7", (long)cfg.Counts[5]), ("$8", now));
        // GM 每次保存都重置本轮在赛丽亚房间累计在线进度；活动 76 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从 0 开始累计。
        try { Exec("DELETE FROM dnf_event_seria_care_progress WHERE event_type=76;"); } catch { /* ignore */ }
    }

    /// <summary>s263：活动 56「为了变强」配置表 + 每角色本轮触发次数表。</summary>
    private void EnsureEventPowerCardsTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_power_cards(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=56)," +
                 "max_triggers INTEGER NOT NULL DEFAULT 0 CHECK(max_triggers BETWEEN 0 AND 9999)," +
                 "rate_5 INTEGER NOT NULL DEFAULT 0 CHECK(rate_5 BETWEEN 0 AND 1000)," +
                 "rate_7 INTEGER NOT NULL DEFAULT 0 CHECK(rate_7 BETWEEN 0 AND 1000)," +
                 "rate_8 INTEGER NOT NULL DEFAULT 0 CHECK(rate_8 BETWEEN 0 AND 1000)," +
                 "rate_10 INTEGER NOT NULL DEFAULT 0 CHECK(rate_10 BETWEEN 0 AND 1000)," +
                 "rate_12 INTEGER NOT NULL DEFAULT 0 CHECK(rate_12 BETWEEN 0 AND 1000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_power_cards_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=56)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "character_name TEXT NOT NULL DEFAULT ''," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "triggers INTEGER NOT NULL DEFAULT 0 CHECK(triggers>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
            Exec("CREATE INDEX IF NOT EXISTS idx_event_power_cards_name " +
                 "ON dnf_event_power_cards_progress(event_type,character_name,stamp);");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventPowerCardsConfig LoadEventPowerCardsConfigFromDb()
    {
        var cfg = new EventPowerCardsConfig();
        try
        {
            foreach (var row in Query("SELECT max_triggers,rate_5,rate_7,rate_8,rate_10,rate_12 FROM dnf_event_power_cards WHERE event_type=56 LIMIT 1;"))
            {
                cfg.MaxTriggers = (int)Math.Clamp(Convert.ToInt64(row["max_triggers"]), 0, EventPowerCardsRules.MaxTriggersLimit);
                cfg.RatesPermille = [
                    (int)Math.Clamp(Convert.ToInt64(row["rate_5"]), 0, 1000),
                    (int)Math.Clamp(Convert.ToInt64(row["rate_7"]), 0, 1000),
                    (int)Math.Clamp(Convert.ToInt64(row["rate_8"]), 0, 1000),
                    (int)Math.Clamp(Convert.ToInt64(row["rate_10"]), 0, 1000),
                    (int)Math.Clamp(Convert.ToInt64(row["rate_12"]), 0, 1000),
                ];
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildPowerCardsJson()
    {
        EventPowerCardsConfig cfg = LoadEventPowerCardsConfigFromDb();
        var tickets = new List<object>();
        for (int i = 0; i < EventPowerCardsRules.Tickets.Length; i++)
        {
            EventPowerCardsRules.TicketDef t = EventPowerCardsRules.Tickets[i];
            int permille = i < cfg.RatesPermille.Length ? cfg.RatesPermille[i] : 0;
            tickets.Add(new
            {
                name = $"+{t.UpgradeLevel} 装备强化券",
                upgrade_level = t.UpgradeLevel,
                item_id = t.ItemId,
                rate = permille / 1000.0,
            });
        }
        return new
        {
            max_triggers = cfg.MaxTriggers,
            rates = cfg.RatesPermille.Select(r => r / 1000.0).ToArray(),
            rate_permille = cfg.RatesPermille,
            tickets,
            configured = cfg.IsUsable,
            summary = EventPowerCardsRules.FormatSummary(cfg),
        };
    }

    private EventPowerCardsConfig ParseEventPowerCardsConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("power_cards 必须是对象（包含 rates 五项概率数组与 max_triggers 每角色最多触发次数）");
        var cfg = new EventPowerCardsConfig();
        long maxTriggers = JLong(el, "max_triggers", 0);
        if (maxTriggers < 0 || maxTriggers > EventPowerCardsRules.MaxTriggersLimit)
            throw new WebGmException($"每角色每周期最多触发次数必须在 0..{EventPowerCardsRules.MaxTriggersLimit} 之间（0 = 未填，开启前必须填写 1~{EventPowerCardsRules.MaxTriggersLimit}）");
        cfg.MaxTriggers = (int)maxTriggers;
        if (!el.TryGetProperty("rates", out var ratesEl) || ratesEl.ValueKind != JsonValueKind.Array)
            throw new WebGmException("rates 必须是长度 5 的数组（顺序：+5 / +7 / +8 / +10 / +12 装备强化券概率，每项 0~1，合计必须为 1）");
        int len = ratesEl.GetArrayLength();
        if (len != EventPowerCardsRules.Tickets.Length)
            throw new WebGmException($"rates 必须恰好包含 {EventPowerCardsRules.Tickets.Length} 个概率（+5 / +7 / +8 / +10 / +12）");
        int idx = 0, sum = 0;
        foreach (JsonElement re in ratesEl.EnumerateArray())
        {
            int permille = ParseRatePermille(re, $"+{EventPowerCardsRules.Tickets[idx].UpgradeLevel} 强化券概率");
            cfg.RatesPermille[idx] = permille;
            sum += permille;
            idx++;
        }
        if (sum != 1000)
            throw new WebGmException($"5 项强化券概率合计必须为 1（当前合计 {EventPowerCardsRules.FormatRate(sum)}），最多允许 3 位小数");
        return cfg;
    }

    private void SaveEventPowerCardsConfig(EventPowerCardsConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_power_cards(event_type,max_triggers,rate_5,rate_7,rate_8,rate_10,rate_12,updated_at) " +
             "VALUES(56,$1,$2,$3,$4,$5,$6,$7) " +
             "ON CONFLICT(event_type) DO UPDATE SET max_triggers=excluded.max_triggers,rate_5=excluded.rate_5," +
             "rate_7=excluded.rate_7,rate_8=excluded.rate_8,rate_10=excluded.rate_10,rate_12=excluded.rate_12,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.MaxTriggers), ("$2", (long)cfg.RatesPermille[0]), ("$3", (long)cfg.RatesPermille[1]),
            ("$4", (long)cfg.RatesPermille[2]), ("$5", (long)cfg.RatesPermille[3]), ("$6", (long)cfg.RatesPermille[4]),
            ("$7", now));
        // GM 每次保存都重置本轮触发次数（活动 56 以 dnf_event_log.start_time 作为轮次 stamp）。
        try { Exec("DELETE FROM dnf_event_power_cards_progress WHERE event_type=56;"); } catch { /* ignore */ }
    }

    /// <summary>s263：活动 49「开始注重打扮」配置表 + 每角色本轮购买高级时装进度表。</summary>
    private void EnsureEventDressUpTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_dress_up(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=49)," +
                 "rate_1 INTEGER NOT NULL DEFAULT 0 CHECK(rate_1 BETWEEN 0 AND 1000)," +
                 "rate_2 INTEGER NOT NULL DEFAULT 0 CHECK(rate_2 BETWEEN 0 AND 1000)," +
                 "rate_3 INTEGER NOT NULL DEFAULT 0 CHECK(rate_3 BETWEEN 0 AND 1000)," +
                 "rate_4 INTEGER NOT NULL DEFAULT 0 CHECK(rate_4 BETWEEN 0 AND 1000)," +
                 "rate_5 INTEGER NOT NULL DEFAULT 0 CHECK(rate_5 BETWEEN 0 AND 1000)," +
                 "rate_6 INTEGER NOT NULL DEFAULT 0 CHECK(rate_6 BETWEEN 0 AND 1000)," +
                 "rate_7 INTEGER NOT NULL DEFAULT 0 CHECK(rate_7 BETWEEN 0 AND 1000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_dress_up_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=49)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "purchased_count INTEGER NOT NULL DEFAULT 0 CHECK(purchased_count>=0)," +
                 "rewarded_count INTEGER NOT NULL DEFAULT 0 CHECK(rewarded_count>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventDressUpConfig LoadEventDressUpConfigFromDb()
    {
        var cfg = new EventDressUpConfig();
        try
        {
            foreach (var row in Query("SELECT rate_1,rate_2,rate_3,rate_4,rate_5,rate_6,rate_7 FROM dnf_event_dress_up WHERE event_type=49 LIMIT 1;"))
            {
                cfg.Rates = [
                    Math.Clamp(Convert.ToInt64(row["rate_1"]), 0, 1000) / 1000.0,
                    Math.Clamp(Convert.ToInt64(row["rate_2"]), 0, 1000) / 1000.0,
                    Math.Clamp(Convert.ToInt64(row["rate_3"]), 0, 1000) / 1000.0,
                    Math.Clamp(Convert.ToInt64(row["rate_4"]), 0, 1000) / 1000.0,
                    Math.Clamp(Convert.ToInt64(row["rate_5"]), 0, 1000) / 1000.0,
                    Math.Clamp(Convert.ToInt64(row["rate_6"]), 0, 1000) / 1000.0,
                    Math.Clamp(Convert.ToInt64(row["rate_7"]), 0, 1000) / 1000.0,
                ];
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildDressUpJson()
    {
        EventDressUpConfig cfg = LoadEventDressUpConfigFromDb();
        var tickets = new List<object>();
        for (int i = 0; i < EventDressUpRules.Tickets.Length; i++)
        {
            EventDressUpRules.DressTicket t = EventDressUpRules.Tickets[i];
            tickets.Add(new
            {
                name = t.Name,
                item_id = t.ItemId,
                rate = i < cfg.Rates.Length ? cfg.Rates[i] : 0,
            });
        }
        return new
        {
            rates = cfg.Rates,
            tickets,
            pieces_per_reward = EventDressUpRules.PiecesPerReward,
            configured = cfg.IsUsable,
            summary = EventDressUpRules.FormatSummary(cfg),
        };
    }

    private EventDressUpConfig ParseEventDressUpConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("dress_up 必须是对象（包含 rates 七项概率数组）");
        var cfg = new EventDressUpConfig();
        if (!el.TryGetProperty("rates", out var ratesEl) || ratesEl.ValueKind != JsonValueKind.Array)
            throw new WebGmException("rates 必须是长度 7 的数组（顺序：普通7天 / 普通30天 / 普通无期限 / 高级7天 / 高级30天 / 高级无期限 / 稀有）");
        int len = ratesEl.GetArrayLength();
        if (len != EventDressUpRules.Tickets.Length)
            throw new WebGmException($"rates 必须恰好包含 {EventDressUpRules.Tickets.Length} 个概率（7 种装扮兑换券）");
        int idx = 0, sum = 0;
        foreach (JsonElement re in ratesEl.EnumerateArray())
        {
            int permille = ParseRatePermille(re, $"{EventDressUpRules.Tickets[idx].Name} 概率");
            cfg.Rates[idx] = permille / 1000.0;
            sum += permille;
            idx++;
        }
        if (sum != 1000)
            throw new WebGmException($"7 项装扮兑换券概率合计必须为 1（当前合计 {EventDressUpRules.FormatRate(sum)}），最多允许 3 位小数");
        return cfg;
    }

    private void SaveEventDressUpConfig(EventDressUpConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int[] p = new int[7];
        for (int i = 0; i < 7; i++)
            p[i] = (int)Math.Round((i < cfg.Rates.Length ? cfg.Rates[i] : 0) * 1000.0, MidpointRounding.AwayFromZero);
        Exec("INSERT INTO dnf_event_dress_up(event_type,rate_1,rate_2,rate_3,rate_4,rate_5,rate_6,rate_7,updated_at) " +
             "VALUES(49,$1,$2,$3,$4,$5,$6,$7,$8) " +
             "ON CONFLICT(event_type) DO UPDATE SET rate_1=excluded.rate_1,rate_2=excluded.rate_2,rate_3=excluded.rate_3," +
             "rate_4=excluded.rate_4,rate_5=excluded.rate_5,rate_6=excluded.rate_6,rate_7=excluded.rate_7,updated_at=excluded.updated_at;",
            ("$1", (long)p[0]), ("$2", (long)p[1]), ("$3", (long)p[2]), ("$4", (long)p[3]),
            ("$5", (long)p[4]), ("$6", (long)p[5]), ("$7", (long)p[6]), ("$8", now));
        // GM 每次保存都重置本轮购买件数；活动 49 以 dnf_event_log.start_time 作为轮次 stamp。
        try { Exec("DELETE FROM dnf_event_dress_up_progress WHERE event_type=49;"); } catch { /* ignore */ }
    }

    /// <summary>s264：活动 52「炽星魔盒的挑衅」配置表 + 每角色累计消耗魔锤进度表。</summary>
    private void EnsureEventAmazingBoxTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_amazing_box(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type=52)," +
                 "hammer_per INTEGER NOT NULL DEFAULT 0 CHECK(hammer_per BETWEEN 0 AND 65535)," +
                 "box_count INTEGER NOT NULL DEFAULT 0 CHECK(box_count BETWEEN 0 AND 1000)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_amazing_box_progress(" +
                 "event_type INTEGER NOT NULL CHECK(event_type=52)," +
                 "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                 "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                 "consumed INTEGER NOT NULL DEFAULT 0 CHECK(consumed>=0)," +
                 "rewarded_units INTEGER NOT NULL DEFAULT 0 CHECK(rewarded_units>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                 "PRIMARY KEY(event_type,character_id));");
        }
        catch { /* 库暂不可写时忽略 */ }
    }

    private EventAmazingBoxConfig LoadEventAmazingBoxConfigFromDb()
    {
        var cfg = new EventAmazingBoxConfig();
        try
        {
            foreach (var row in Query("SELECT hammer_per,box_count FROM dnf_event_amazing_box WHERE event_type=52 LIMIT 1;"))
            {
                cfg.HammersPerReward = (int)Math.Clamp(Convert.ToInt64(row["hammer_per"]), 0, EventAmazingBoxRules.MaxHammersPerReward);
                cfg.BoxCount = (int)Math.Clamp(Convert.ToInt64(row["box_count"]), 0, EventAmazingBoxRules.MaxBoxCount);
            }
        }
        catch { /* 表不存在 / 库暂不可读按未配置处理 */ }
        return cfg;
    }

    private object BuildAmazingBoxJson()
    {
        EventAmazingBoxConfig cfg = LoadEventAmazingBoxConfigFromDb();
        return new
        {
            hammer_per = cfg.HammersPerReward,
            box_count = cfg.BoxCount,
            hammer_item_id = (int)EventAmazingBoxRules.HammerItemId,
            box_item_id = (int)EventAmazingBoxRules.BoxItemId,
            hammer_item_name = _byId.TryGetValue(EventAmazingBoxRules.HammerItemId, out WebGmItem? hammer) ? hammer.Name : "魔锤",
            box_item_name = _byId.TryGetValue(EventAmazingBoxRules.BoxItemId, out WebGmItem? box) ? box.Name : "炽星魔盒",
            configured = cfg.IsUsable,
            summary = EventAmazingBoxRules.FormatSummary(cfg),
        };
    }

    private EventAmazingBoxConfig ParseEventAmazingBoxConfig(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new WebGmException("amazing_box 必须是对象（包含 hammer_per / box_count）");
        var cfg = new EventAmazingBoxConfig();
        long hammerPer = JLong(el, "hammer_per", 0);
        if (hammerPer < 0 || hammerPer > EventAmazingBoxRules.MaxHammersPerReward)
            throw new WebGmException($"每消耗多少个魔锤必须在 0..{EventAmazingBoxRules.MaxHammersPerReward} 之间（0 = 未填，开启前必须填写 1~{EventAmazingBoxRules.MaxHammersPerReward}）");
        cfg.HammersPerReward = (int)hammerPer;
        long boxCount = JLong(el, "box_count", 0);
        if (boxCount < 0 || boxCount > EventAmazingBoxRules.MaxBoxCount)
            throw new WebGmException($"获得多少个炽星魔盒必须在 0..{EventAmazingBoxRules.MaxBoxCount} 之间（0 = 未填，开启前必须填写 1~{EventAmazingBoxRules.MaxBoxCount}）");
        cfg.BoxCount = (int)boxCount;
        return cfg;
    }

    private void SaveEventAmazingBoxConfig(EventAmazingBoxConfig cfg)
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Exec("INSERT INTO dnf_event_amazing_box(event_type,hammer_per,box_count,updated_at) VALUES(52,$1,$2,$3) " +
             "ON CONFLICT(event_type) DO UPDATE SET hammer_per=excluded.hammer_per,box_count=excluded.box_count,updated_at=excluded.updated_at;",
            ("$1", (long)cfg.HammersPerReward), ("$2", (long)cfg.BoxCount), ("$3", now));
        // GM 每次保存都重置本轮累计消耗魔锤进度；活动 52 以 dnf_event_log.start_time 作为轮次 stamp，重新开启后从 0 开始累计。
        try { Exec("DELETE FROM dnf_event_amazing_box_progress WHERE event_type=52;"); } catch { /* ignore */ }
    }

    /// <summary>概率文本 → 千分比整数（最多 3 位小数，0~1）。</summary>
    private int ParseRatePermille(JsonElement el, string label)
    {
        double v;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double num))
            v = num;
        else if (el.ValueKind == JsonValueKind.String &&
                 double.TryParse((el.GetString() ?? string.Empty).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            v = parsed;
        else
            throw new WebGmException($"{label}必须是 0~1 的数字（最多 3 位小数）");
        if (double.IsNaN(v) || double.IsInfinity(v) || v < 0 || v > 1)
            throw new WebGmException($"{label}必须在 0~1 之间（最多 3 位小数）");
        double scaled = v * 1000.0;
        int permille = (int)Math.Round(scaled, MidpointRounding.AwayFromZero);
        if (Math.Abs(scaled - permille) > 0.0001)
            throw new WebGmException($"{label}最多允许 3 位小数（如 0.285、0.001），当前填了 {v.ToString("0.########", CultureInfo.InvariantCulture)}");
        return permille;
    }

    private void EnsureEventGiftTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_gift_items(" +
                 "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 3)," +
                 "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                 "item_count INTEGER NOT NULL CHECK(item_count BETWEEN 1 AND 65535)," +
                 "PRIMARY KEY(event_type,slot));");
        }
        catch { /* 库暂不可写时忽略：服务端建角时按无自选清单 = 旧默认处理 */ }
    }

    private void EnsureEventMasterTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_master(" +
                 "id INTEGER PRIMARY KEY CHECK(id=1)," +
                 "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN (0,1))," +
                 "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                 "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
            Exec("INSERT OR IGNORE INTO dnf_event_master(id,enabled,start_time,end_time,updated_at) VALUES(1,0,0,0,$1);",
                ("$1", DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
        }
        catch { /* 库暂不可写时忽略：读取按默认关闭处理 */ }
    }

    private EventMasterState ReadEventMaster(long now, out string phase, out bool autoClosed)
    {
        autoClosed = false;
        var m = new EventMasterState();
        try
        {
            var rows = Query("SELECT enabled,start_time,end_time FROM dnf_event_master WHERE id=1 LIMIT 1;");
            if (rows.Count > 0)
            {
                m.Enabled = Convert.ToInt64(rows[0]["enabled"]) != 0;
                m.StartTime = Convert.ToInt64(rows[0]["start_time"]);
                m.EndTime = Convert.ToInt64(rows[0]["end_time"]);
            }
        }
        catch { /* 表不存在 → 默认关闭 */ }

        phase = m.PhaseAt(now);
        if (m.WindowEndedAt(now))
        {
            // 时段已过：活动结束，自动回关并写库（之后保持关闭）
            try
            {
                Exec("UPDATE dnf_event_master SET enabled=0,updated_at=$1 WHERE id=1;", ("$1", now));
            }
            catch { /* 忽略：下次读取仍会判定过期 */ }
            m.Enabled = false;
            autoClosed = true;
        }
        return m;
    }

    private static string MasterPhaseText(EventMasterState m, string phase) => phase switch
    {
        "on" => m.HasWindow ? "生效中（时段内）" : "已开启（长期生效）",
        "waiting" => "已开启 · 等待时段开始",
        "ended" => "时段已结束 · 已自动关闭",
        _ => m.HasWindow ? "总开关关闭（时段待命）" : "总开关关闭",
    };

    private static object BuildEventMasterJson(EventMasterState m, string phase, long now, int checkedCount) => new
    {
        enabled = m.Enabled,
        start_time = m.StartTime,
        end_time = m.EndTime,
        has_window = m.HasWindow,
        active = m.ActiveAt(now),
        phase,
        phase_text = MasterPhaseText(m, phase),
        checked_count = checkedCount,
    };

    private static string FmtLocalTime(long sec)
    {
        if (sec <= 0) return "—";
        return DateTimeOffset.FromUnixTimeSeconds(sec).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    private string PostEventsMaster(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        EventMasterState cur = ReadEventMaster(now, out _, out _);

        bool hasEnabled = root.TryGetProperty("enabled", out var enEl) &&
                          (enEl.ValueKind == JsonValueKind.True || enEl.ValueKind == JsonValueKind.False || enEl.ValueKind == JsonValueKind.Number);
        bool wantEnabled = cur.Enabled;
        if (hasEnabled)
            wantEnabled = enEl.ValueKind == JsonValueKind.True ||
                          (enEl.ValueKind == JsonValueKind.Number && enEl.TryGetInt64(out long enNum) && enNum != 0);

        bool clearWindow = root.TryGetProperty("clear_window", out var cw) && cw.ValueKind == JsonValueKind.True;
        bool hasWindowInput = JHas(root, "start_time") || JHas(root, "end_time");

        long start = cur.StartTime, end = cur.EndTime;
        if (clearWindow)
        {
            start = 0;
            end = 0;
        }
        else if (hasWindowInput)
        {
            start = JLong(root, "start_time", 0);
            end = JLong(root, "end_time", 0);
            if (start <= 0 || end <= 0)
                throw new WebGmException("请同时填写开始时间和结束时间");
            if (end <= start)
                throw new WebGmException("结束时间必须晚于开始时间");
            if (end <= now)
                throw new WebGmException("结束时间必须晚于当前时间（该时段已经过去，无法启用）");
        }

        // 设置时间段即视为「按时段启用」：未显式传 enabled 时自动打开总开关
        if (hasWindowInput && !clearWindow && !hasEnabled)
            wantEnabled = true;

        if (wantEnabled && start > 0 && end > start && end <= now)
            throw new WebGmException("设定时间段已经结束，请先修改或清空时间段，再开启总开关");

        Exec(
            "INSERT INTO dnf_event_master(id,enabled,start_time,end_time,updated_at) VALUES(1,$1,$2,$3,$4) " +
            "ON CONFLICT(id) DO UPDATE SET enabled=excluded.enabled,start_time=excluded.start_time," +
            "end_time=excluded.end_time,updated_at=excluded.updated_at;",
            ("$1", wantEnabled ? 1 : 0), ("$2", start), ("$3", end), ("$4", now));

        var m = ReadEventMaster(now, out string phase, out bool autoClosed);
        int checkedCount = (int)Scalar("SELECT COUNT(*) FROM dnf_event_log WHERE start_time<=$1 AND end_time=0;", ("$1", now));
        string msg;
        if (autoClosed || phase == "ended")
            msg = $"时间段 {FmtLocalTime(start)} ~ {FmtLocalTime(end)} 已结束：活动已回归关闭状态。";
        else if (phase == "on")
            msg = m.HasWindow
                ? $"活动总开关已开启，当前在时段内：已勾选活动立即生效，{FmtLocalTime(end)} 自动结束关闭。"
                : "活动总开关已开启（未设时段）：已勾选活动立即生效，长期保留直到手动关闭。";
        else if (phase == "waiting")
            msg = $"已保存时间段并开启总开关：{FmtLocalTime(start)} 自动生效，{FmtLocalTime(end)} 自动结束关闭。";
        else
            msg = "活动总开关已关闭：所有活动停止生效（下方勾选保留，下次开启总开关即恢复）。";

        return Json(new
        {
            ok = true,
            master = BuildEventMasterJson(m, phase, now, checkedCount),
            message = msg,
        });
    }

    // ---------------- 活动独立时间段（dnf_event_windows，s208）----------------
    // 给单个活动（WebGM「活动开关」页活动 12「土罐改版」行）单独设一个时间段开关：
    // 设了时段（enabled=1 且 end>start）后，该活动只按自己的时段生效 —— now∈[start,end) 即生效（即使活动总开关关闭也生效），
    // 时段外 / 已结束不生效；清空该行即恢复为「跟随活动总开关」。服务端 EventRuntime 每 1 秒重读 dnf_event_windows（≤1 秒热生效）。

    private void EnsureEventWindowTable()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec("CREATE TABLE IF NOT EXISTS dnf_event_windows(" +
                 "event_type INTEGER PRIMARY KEY CHECK(event_type BETWEEN 1 AND 65535)," +
                 "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN (0,1))," +
                 "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                 "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0)," +
                 "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));");
        }
        catch { /* 库暂不可写时忽略：读取按未设独立时段处理（跟随总开关） */ }
    }

    /// <summary>s208：读取全部活动的独立时间段（dnf_event_windows；表不存在按空处理）。</summary>
    private Dictionary<int, EventWindowState> ReadEventWindows(long now)
    {
        _ = now;
        var windows = new Dictionary<int, EventWindowState>();
        try
        {
            foreach (var r in Query("SELECT event_type,enabled,start_time,end_time FROM dnf_event_windows;"))
            {
                int id = Convert.ToInt32(r["event_type"]);
                windows[id] = new EventWindowState
                {
                    EventType = id,
                    Enabled = Convert.ToInt64(r["enabled"]) != 0,
                    StartTime = Convert.ToInt64(r["start_time"]),
                    EndTime = Convert.ToInt64(r["end_time"]),
                };
            }
        }
        catch { /* 表不存在 → 全部按未设独立时段处理 */ }
        return windows;
    }

    private static string EventWindowPhaseText(EventWindowState w, string phase) => phase switch
    {
        "on" => "单独时段生效中",
        "waiting" => "单独时段 · 等待开始",
        "ended" => "单独时段已结束",
        _ => "未设单独时段（跟随活动总开关）",
    };

    /// <summary>s208：活动 12 行的 own_window JSON（enabled/start_time/end_time/has_window/active/phase/phase_text）。</summary>
    private static object BuildEventWindowJson(Dictionary<int, EventWindowState> windows, int id, long now)
    {
        if (!windows.TryGetValue(id, out EventWindowState? w))
            w = new EventWindowState { EventType = id };
        string phase = w.PhaseAt(now);
        return new
        {
            enabled = w.Enabled,
            start_time = w.StartTime,
            end_time = w.EndTime,
            has_window = w.HasWindow,
            active = w.ActiveAt(now),
            phase,
            phase_text = EventWindowPhaseText(w, phase),
        };
    }

    /// <summary>s208：POST /api/event-window —— {id, start_time, end_time} 设/改单独时间段；{id, clear:true} 清空。</summary>
    private string PostEventWindow(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long idRaw = JLong(root, "id", 0);
        if (idRaw < 1 || idRaw > ushort.MaxValue) throw new WebGmException("活动 id 无效");
        ushort id = (ushort)idRaw;

        var catalog = EventRuntime.FindCatalogEntry(id);
#if VANILLA
        if (catalog is null)
            throw new WebGmException($"未知活动 id={id}（不在 ACT8 原版活动目录中）");
#else
        if (catalog is null && !EventRuntime.HasClientHandler(id))
            throw new WebGmException($"未知活动 id={id}（不在 ACT8 活动目录中）");
#endif
        string name = catalog?.Name ?? $"未知活动（{id}）";

        bool clear = root.TryGetProperty("clear", out var cl) && cl.ValueKind == JsonValueKind.True;
        if (clear)
        {
            Exec("DELETE FROM dnf_event_windows WHERE event_type=$1;", ("$1", (long)id));
            return Json(new
            {
                ok = true,
                id = (int)id,
                name,
                window = BuildEventWindowJson(new Dictionary<int, EventWindowState>(), id, now),
                message = $"活动 #{id}「{name}」的单独时间段已清空：恢复为跟随活动总开关。",
            });
        }

        if (!JHas(root, "start_time") && !JHas(root, "end_time"))
            throw new WebGmException("请同时填写开始时间和结束时间");
        long start = JLong(root, "start_time", 0);
        long end = JLong(root, "end_time", 0);
        if (start <= 0 || end <= 0)
            throw new WebGmException("请同时填写开始时间和结束时间");
        if (end <= start)
            throw new WebGmException("结束时间必须晚于开始时间");
        if (end <= now)
            throw new WebGmException("结束时间必须晚于当前时间（该时段已经过去，无法启用）");

        Exec(
            "INSERT INTO dnf_event_windows(event_type,enabled,start_time,end_time,updated_at) VALUES($1,1,$2,$3,$4) " +
            "ON CONFLICT(event_type) DO UPDATE SET enabled=1,start_time=excluded.start_time," +
            "end_time=excluded.end_time,updated_at=excluded.updated_at;",
            ("$1", (long)id), ("$2", start), ("$3", end), ("$4", now));

        var w = new EventWindowState { EventType = id, Enabled = true, StartTime = start, EndTime = end };
        string phase = w.PhaseAt(now);
        bool checkedNow = Scalar(
            "SELECT COUNT(*) FROM dnf_event_log WHERE event_type=$1 AND start_time<=$2 AND end_time=0;",
            ("$1", (long)id), ("$2", now)) > 0;
        string msg;
        if (phase == "on")
            msg = checkedNow
                ? $"活动 #{id}「{name}」单独时间段已生效：{FmtLocalTime(start)} ~ {FmtLocalTime(end)}（到点自动结束；不受活动总开关影响）。"
                : $"活动 #{id}「{name}」单独时间段已保存：{FmtLocalTime(start)} ~ {FmtLocalTime(end)}（当前在时段内），但该活动还没勾选 —— 勾选后立即生效。";
        else
            msg = $"活动 #{id}「{name}」单独时间段已保存：{FmtLocalTime(start)} 自动生效，{FmtLocalTime(end)} 自动结束（不受活动总开关影响；该活动需保持勾选）。";

        return Json(new
        {
            ok = true,
            id = (int)id,
            name,
            window = BuildEventWindowJson(new Dictionary<int, EventWindowState> { [id] = w }, id, now),
            message = msg,
        });
    }

#if !VANILLA
    // ---------------- 活动 66 骑士源助力专属配置（dnf_knight_duel / dnf_knight_duel_channels，s209）----------------
    // 活动 66「骑士源助力活动」不走 dnf_event_log 勾选，也不受 dnf_event_master 总开关约束：
    // 只认 dnf_knight_duel（enabled + start_time + end_time）+ dnf_knight_duel_channels（8 位骑士 × 2 = 16 个据点频道，互不重复）。
    // 服务端 KnightDuel 引擎在 MaintenanceLoop 里每秒重读并热生效：到点开窗（可购币 / 计杀 / 每 10 分钟播报排行）→ 结束前 60 秒停售并快照
    // → 到点开奖、删全部骑士币、给快照持有获胜骑士币的角色发 GM 邮件（每枚 6 × 47500 = 285,000 金币）。

    private void EnsureKnightDuelTables()
    {
        if (!File.Exists(_ctx.DbPath)) return;
        try
        {
            Exec(
                "CREATE TABLE IF NOT EXISTS dnf_knight_duel(" +
                "id INTEGER PRIMARY KEY CHECK(id=1)," +
                "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN(0,1))," +
                "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0)," +
                "round_id INTEGER NOT NULL DEFAULT 0 CHECK(round_id>=0)," +
                "snapshot_at INTEGER NOT NULL DEFAULT 0 CHECK(snapshot_at>=0)," +
                "last_broadcast_at INTEGER NOT NULL DEFAULT 0 CHECK(last_broadcast_at>=0)," +
                "winner INTEGER NOT NULL DEFAULT -1 CHECK(winner BETWEEN -1 AND 7)," +
                "drawn_at INTEGER NOT NULL DEFAULT 0 CHECK(drawn_at>=0)," +
                "payout_done INTEGER NOT NULL DEFAULT 0 CHECK(payout_done IN(0,1))," +
                "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));" +
                "CREATE TABLE IF NOT EXISTS dnf_knight_duel_channels(" +
                "knight_idx INTEGER NOT NULL CHECK(knight_idx BETWEEN 0 AND 7)," +
                "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 1)," +
                "channel_id INTEGER NOT NULL CHECK(channel_id BETWEEN 1 AND 255)," +
                "PRIMARY KEY(knight_idx,slot));" +
                "CREATE TABLE IF NOT EXISTS dnf_knight_duel_kills(" +
                "round_id INTEGER NOT NULL,character_id INTEGER NOT NULL,hour_bucket INTEGER NOT NULL," +
                "knight_idx INTEGER NOT NULL CHECK(knight_idx BETWEEN 0 AND 7)," +
                "kills INTEGER NOT NULL DEFAULT 0 CHECK(kills>=0)," +
                "PRIMARY KEY(round_id,character_id,hour_bucket,knight_idx));" +
                "CREATE TABLE IF NOT EXISTS dnf_knight_duel_snapshot(" +
                "round_id INTEGER NOT NULL,character_id INTEGER NOT NULL," +
                "knight_idx INTEGER NOT NULL CHECK(knight_idx BETWEEN 0 AND 7)," +
                "coins INTEGER NOT NULL CHECK(coins>0)," +
                "PRIMARY KEY(round_id,character_id,knight_idx));" +
                "CREATE TABLE IF NOT EXISTS dnf_knight_duel_rounds(" +
                "id INTEGER PRIMARY KEY,start_time INTEGER NOT NULL,end_time INTEGER NOT NULL," +
                "snapshot_at INTEGER NOT NULL DEFAULT 0,snap_holders INTEGER NOT NULL DEFAULT 0,snap_coins INTEGER NOT NULL DEFAULT 0," +
                "winner INTEGER NOT NULL DEFAULT -1,drawn_at INTEGER NOT NULL DEFAULT 0," +
                "rates TEXT NOT NULL DEFAULT '',kills TEXT NOT NULL DEFAULT ''," +
                "holders INTEGER NOT NULL DEFAULT 0,coins INTEGER NOT NULL DEFAULT 0,gold_paid INTEGER NOT NULL DEFAULT 0," +
                "created_at INTEGER NOT NULL DEFAULT 0);" +
                "CREATE TABLE IF NOT EXISTS dnf_knight_duel_payouts(" +
                "round_id INTEGER NOT NULL,character_id INTEGER NOT NULL," +
                "knight_idx INTEGER NOT NULL,coins INTEGER NOT NULL,gold INTEGER NOT NULL," +
                "paid_at INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(round_id,character_id));" +
                "INSERT OR IGNORE INTO dnf_knight_duel(id) VALUES(1);");
        }
        catch { /* 库暂不可写时忽略：读取按未启用处理 */ }
    }

    /// <summary>s209：读 dnf_knight_duel 主状态 + 16 个据点频道（表不存在/读取失败按未启用返回）。</summary>
    private KnightDuelState ReadKnightDuelWebState()
    {
        var st = new KnightDuelState();
        try
        {
            var rows = Query("SELECT enabled,start_time,end_time,round_id,snapshot_at,last_broadcast_at,winner,drawn_at,payout_done,updated_at FROM dnf_knight_duel WHERE id=1;");
            if (rows.Count > 0)
            {
                var r = rows[0];
                st.Enabled = Convert.ToInt64(r["enabled"]) != 0;
                st.StartTime = Convert.ToInt64(r["start_time"]);
                st.EndTime = Convert.ToInt64(r["end_time"]);
                st.RoundId = Convert.ToInt64(r["round_id"]);
                st.SnapshotAt = Convert.ToInt64(r["snapshot_at"]);
                st.LastBroadcastAt = Convert.ToInt64(r["last_broadcast_at"]);
                st.Winner = Convert.ToInt32(r["winner"]);
                st.DrawnAt = Convert.ToInt64(r["drawn_at"]);
                st.PayoutDone = Convert.ToInt32(r["payout_done"]);
                st.UpdatedAt = Convert.ToInt64(r["updated_at"]);
            }
            foreach (var cr in Query("SELECT knight_idx,slot,channel_id FROM dnf_knight_duel_channels ORDER BY knight_idx,slot;"))
            {
                int k = Convert.ToInt32(cr["knight_idx"]);
                int s = Convert.ToInt32(cr["slot"]);
                if (k >= 0 && k < KnightDuelRules.KnightCount && s >= 0 && s < 2)
                    st.Channels[k * 2 + s] = Convert.ToInt32(cr["channel_id"]);
            }
        }
        catch { /* 表不存在按未启用处理 */ }
        return st;
    }

    /// <summary>s209：活动 66 行的 knight_duel JSON（配置 + 阶段 + 击杀/胜率/快照/发奖汇总）。</summary>
    private object BuildKnightDuelJson(KnightDuelState st, long now, out bool checkedNow, out bool activeNow)
    {
        bool windowValid = KnightDuelRules.ValidWindow(st.StartTime, st.EndTime);
        bool channelsValid = KnightDuelRules.ChannelsValid(st.Channels);
        long stopAt = st.EndTime - KnightDuelRules.SnapshotLeadSeconds;
        bool inWindow = st.Enabled && windowValid && channelsValid && now >= st.StartTime && now < st.EndTime;
        checkedNow = st.Enabled;
        activeNow = inWindow;

        string phase;
        string phaseText;
        if (!st.Enabled) { phase = "inactive"; phaseText = "未启用"; }
        else if (!windowValid) { phase = "unconfigured"; phaseText = "未配置时段（需 10 分钟～2 小时）"; }
        else if (!channelsValid) { phase = "unconfigured"; phaseText = "未配置完整 16 个据点频道（8 骑士 × 2，互不重复）"; }
        else if (now < st.StartTime) { phase = "waiting"; phaseText = $"等待开始（{FmtLocalTime(st.StartTime)} 开窗）"; }
        else if (now < stopAt) { phase = "running"; phaseText = $"进行中（{FmtLocalTime(stopAt)} 停售并快照）"; }
        else if (now < st.EndTime) { phase = "stopped"; phaseText = $"已停售·已快照（{FmtLocalTime(st.EndTime)} 开奖）"; }
        else if (st.DrawnAt > 0) { phase = "drawn"; phaseText = "已开奖：" + KnightDuelRules.CoinNames[Math.Clamp(st.Winner, 0, KnightDuelRules.KnightCount - 1)]; }
        else { phase = "pending_draw"; phaseText = "等待服务端开奖（每秒轮询，数秒内完成）"; }

        long roundId = st.RoundId != 0 ? st.RoundId : st.StartTime;
        int[] kills = new int[KnightDuelRules.KnightCount];
        try
        {
            if (roundId > 0)
            {
                foreach (var kr in Query("SELECT knight_idx,SUM(kills) AS k FROM dnf_knight_duel_kills WHERE round_id=$1 GROUP BY knight_idx;", ("$1", roundId)))
                {
                    int k = Convert.ToInt32(kr["knight_idx"]);
                    if (k >= 0 && k < KnightDuelRules.KnightCount) kills[k] = Convert.ToInt32(kr["k"]);
                }
            }
        }
        catch { }
        int[] rates = KnightDuelRules.ComputeRates(kills);

        long snapHolders = 0, snapCoins = 0, paidHolders = 0, paidCoins = 0, goldPaid = 0;
        int[] heldByKnight = new int[KnightDuelRules.KnightCount];
        try
        {
            if (roundId > 0)
            {
                var rr = Query("SELECT snap_holders,snap_coins,holders,coins,gold_paid FROM dnf_knight_duel_rounds WHERE id=$1;", ("$1", roundId));
                if (rr.Count > 0)
                {
                    snapHolders = Convert.ToInt64(rr[0]["snap_holders"]);
                    snapCoins = Convert.ToInt64(rr[0]["snap_coins"]);
                    paidHolders = Convert.ToInt64(rr[0]["holders"]);
                    paidCoins = Convert.ToInt64(rr[0]["coins"]);
                    goldPaid = Convert.ToInt64(rr[0]["gold_paid"]);
                }
                foreach (var sr in Query("SELECT knight_idx,SUM(coins) AS c FROM dnf_knight_duel_snapshot WHERE round_id=$1 GROUP BY knight_idx;", ("$1", roundId)))
                {
                    int k = Convert.ToInt32(sr["knight_idx"]);
                    if (k >= 0 && k < KnightDuelRules.KnightCount) heldByKnight[k] = Convert.ToInt32(sr["c"]);
                }
            }
        }
        catch { }

        var channelList = new List<object>();
        for (int k = 0; k < KnightDuelRules.KnightCount; k++)
        {
            var slots = new List<object>();
            for (int s = 0; s < 2; s++)
            {
                int ch = st.Channels[k * 2 + s];
                string chName = ch > 0 ? ChannelNameOf(ch) : string.Empty;
                slots.Add(new
                {
                    slot = s,
                    channel_id = ch,
                    name = chName,
                    label = ch > 0 ? $"{ch:00} {chName}" : "未设置",
                });
            }
            channelList.Add(new
            {
                knight_idx = k,
                knight = KnightDuelRules.KnightDisplayNames[k],   /* s237：带外号的完整显示名（如 踏雪无痕·爱德华） */
                title = KnightDuelRules.KnightTitles[k],
                coin = KnightDuelRules.CoinNames[k],
                coin_id = (int)KnightDuelRules.CoinItemIdOf(k),
                channels = slots,
                kills = kills[k],
                rate = rates[k],
                rate_text = KnightDuelRules.FormatRate(rates[k]),
                held_coins = heldByKnight[k],
            });
        }

        return new
        {
            enabled = st.Enabled,
            start_time = st.StartTime,
            end_time = st.EndTime,
            stop_at = st.EndTime > 0 ? st.EndTime - KnightDuelRules.SnapshotLeadSeconds : 0,
            duration_seconds = st.EndTime > st.StartTime ? st.EndTime - st.StartTime : 0,
            window_valid = windowValid,
            channels_valid = channelsValid,
            round_id = st.RoundId,
            snapshot_at = st.SnapshotAt,
            last_broadcast_at = st.LastBroadcastAt,
            winner = st.Winner,
            drawn_at = st.DrawnAt,
            payout_done = st.PayoutDone != 0,
            phase,
            phase_text = phaseText,
            channels = channelList,
            kills = kills,
            rates = rates,
            total_kills = kills.Sum(),
            snapshot = new { holders = snapHolders, coins = snapCoins, taken = st.SnapshotAt > 0, by_knight = heldByKnight },
            payout = new { holders = paidHolders, coins = paidCoins, gold = goldPaid, done = st.PayoutDone != 0 },
            rules = new
            {
                coin_price = KnightDuelRules.CoinPrice,
                coin_value = KnightDuelRules.CoinValue,
                hold_limit = KnightDuelRules.MaxHoldPerCharacter,
                reward_multiplier = KnightDuelRules.RewardMultiplier,
                reward_gold_per_coin = KnightDuelRules.RewardGoldPerCoin,
                snapshot_lead_seconds = KnightDuelRules.SnapshotLeadSeconds,
                kills_cap_per_hour = KnightDuelRules.KillsPerCharacterHourCap,
                min_duration_seconds = KnightDuelRules.MinDurationSeconds,
                max_duration_seconds = KnightDuelRules.MaxDurationSeconds,
                broadcast_interval_seconds = windowValid ? KnightDuelRules.BroadcastInterval(st.EndTime - st.StartTime) : 0,
            },
        };
    }

    /// <summary>s209：GET /api/knight-duel —— 活动 66 当前配置 + 实时状态。</summary>
    private string GetKnightDuel()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        KnightDuelState st = ReadKnightDuelWebState();
        object kd = BuildKnightDuelJson(st, now, out _, out _);
        var channelOptions = AvailableChannels().Select(a => new { id = a.Id, name = a.Name, label = a.Label }).ToList();
        return Json(new { ok = true, now, channel_options = channelOptions, knight_duel = kd });
    }

    /// <summary>
    /// s209：POST /api/knight-duel —— 活动 66 专属配置。
    /// 请求体：{ enabled:true, start_time, end_time, channels:[16 个频道号，按 骑士序号×2+据点 顺序] }；{ enabled:false } 或 { enabled:false, clear:true } = 关闭活动 66（保留已填时段与频道）。
    /// 校验：10 分钟 ≤ end−start ≤ 2 小时；16 个频道 1..255、两两互不重复、必须在频道表内。
    /// </summary>
    private string PostKnightDuel(string body)
    {
        using var doc = ParseJson(body);
        var root = doc.RootElement;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        KnightDuelState cur = ReadKnightDuelWebState();

        bool hasEnabled = root.TryGetProperty("enabled", out var enEl) &&
                          (enEl.ValueKind == JsonValueKind.True || enEl.ValueKind == JsonValueKind.False || enEl.ValueKind == JsonValueKind.Number);
        bool wantEnabled = cur.Enabled;
        if (hasEnabled)
            wantEnabled = enEl.ValueKind == JsonValueKind.True ||
                          (enEl.ValueKind == JsonValueKind.Number && enEl.TryGetInt64(out long enNum) && enNum != 0);

        if (!wantEnabled)
        {
            Exec("UPDATE dnf_knight_duel SET enabled=0,updated_at=$1 WHERE id=1;", ("$1", now));
            KnightDuelState st0 = ReadKnightDuelWebState();
            object kd0 = BuildKnightDuelJson(st0, now, out _, out _);
            return Json(new
            {
                ok = true,
                enabled = false,
                knight_duel = kd0,
                message = "活动 #66「骑士源助力活动」已关闭：活动 66 不再生效、骑士币停售；已填的时段与据点频道保留，下次点【启用】即沿用。",
            });
        }

        long start = JLong(root, "start_time", 0);
        long end = JLong(root, "end_time", 0);
        if (start <= 0 || end <= 0)
            throw new WebGmException("请填写活动开始时间和结束时间（年-月-日 时:分）");
        if (end <= start)
            throw new WebGmException("结束时间必须晚于开始时间");
        if (!KnightDuelRules.ValidWindow(start, end))
            throw new WebGmException($"活动时长需在 {KnightDuelRules.MinDurationSeconds / 60} 分钟 ~ {KnightDuelRules.MaxDurationSeconds / 3600} 小时之间（当前 {Math.Max(0, (end - start) / 60)} 分钟）");
        if (end <= now)
            throw new WebGmException("结束时间必须晚于当前时间（该时段已经过去，无法启用）");
        if (cur.DrawnAt > 0 && start == cur.StartTime)
            throw new WebGmException($"本轮（开始时间 {FmtLocalTime(cur.StartTime)}）已开奖并完成发奖，不能复用同一个开始时间重跑；请把开始时间改为新的时间");
        if (Scalar("SELECT COUNT(*) FROM dnf_knight_duel_payouts WHERE round_id=$1;", ("$1", start)) > 0)
            throw new WebGmException($"开始时间 {FmtLocalTime(start)} 对应的轮次已发过奖（邮件已按该轮次记录防重），不能复用同一个开始时间；请把开始时间改为新的时间");

        // 16 个据点频道：接受一维 16 元数组，或 8×2 的嵌套数组；每项可为数字或 "06 交易-拍卖行"
        int[] channels = new int[KnightDuelRules.KnightCount * 2];
        if (!root.TryGetProperty("channels", out var chEl) || chEl.ValueKind != JsonValueKind.Array)
            throw new WebGmException("请为 8 位骑士各设置 2 个据点频道（共 16 个频道号，互不重复）");
        var flat = new List<int>();
        foreach (var item in chEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Array)
            {
                foreach (var sub in item.EnumerateArray()) flat.Add(ParseChannelToken(sub));
            }
            else
            {
                flat.Add(ParseChannelToken(item));
            }
        }
        if (flat.Count != channels.Length)
            throw new WebGmException($"据点频道必须正好 16 个（8 位骑士 × 2 个频道），当前 {flat.Count} 个");
        var avail = AvailableChannels();
        var seen = new HashSet<int>();
        for (int i = 0; i < flat.Count; i++)
        {
            int ch = flat[i];
            if (ch < 1 || ch > 255)
                throw new WebGmException($"第 {i / 2 + 1} 位骑士的第 {i % 2 + 1} 个频道无效：{ch}（需为 1..255 的频道编号）");
            if (avail.Count > 0 && !avail.Any(a => a.Id == ch))
                throw new WebGmException($"第 {i / 2 + 1} 位骑士的第 {i % 2 + 1} 个频道 {ch:00} 不存在（可在频道下拉里选，如 06 交易-拍卖行）");
            if (!seen.Add(ch))
                throw new WebGmException($"据点频道不能重复：频道 {ch:00} 被填了多次（16 个据点频道必须两两不同）");
            channels[i] = ch;
        }

        // 时段是否变更（变更 → 本轮统计重置；不变 → 保留本轮击杀/快照/发奖状态，仅更新频道）
        bool windowChanged = start != cur.StartTime || end != cur.EndTime;
        if (windowChanged)
        {
            Exec(
                "UPDATE dnf_knight_duel SET enabled=1,start_time=$1,end_time=$2,round_id=0,snapshot_at=0,last_broadcast_at=0," +
                "winner=-1,drawn_at=0,payout_done=0,updated_at=$3 WHERE id=1;",
                ("$1", start), ("$2", end), ("$3", now));
        }
        else
        {
            Exec("UPDATE dnf_knight_duel SET enabled=1,updated_at=$1 WHERE id=1;", ("$1", now));
        }
        Exec("DELETE FROM dnf_knight_duel_channels;");
        for (int i = 0; i < channels.Length; i++)
        {
            Exec("INSERT INTO dnf_knight_duel_channels(knight_idx,slot,channel_id) VALUES($1,$2,$3);",
                ("$1", (long)(i / 2)), ("$2", (long)(i % 2)), ("$3", (long)channels[i]));
        }

        long stopAt = end - KnightDuelRules.SnapshotLeadSeconds;
        long durMin = (end - start) / 60;
        KnightDuelState st = ReadKnightDuelWebState();
        object kd = BuildKnightDuelJson(st, now, out _, out _);
        string msg = $"活动 #66「骑士源助力活动」已启用：{FmtLocalTime(start)} ~ {FmtLocalTime(end)}（{durMin} 分钟）；" +
                     (start < now ? "开始时间早于当前时间，保存后立即开窗；" : string.Empty) +
                     $"{FmtLocalTime(stopAt)} 停售并快照持币、{FmtLocalTime(end)} 开奖并删除全部骑士币、{FmtLocalTime(end + 300)} 前完成邮件发奖（每枚获胜骑士币 {KnightDuelRules.RewardGoldPerCoin:N0} 金币）。16 个据点频道已保存。" +
                     (windowChanged && cur.RoundId != 0 ? " 时段已变更：本轮统计已重置（击杀/快照/开奖状态清零）。" : string.Empty);
        return Json(new { ok = true, enabled = true, knight_duel = kd, message = msg });
    }

#endif

    /// <summary>频道号解析：数字 或 "06 交易-拍卖行" / "06" 字符串。</summary>
    private static int ParseChannelToken(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int n)) return n;
        if (el.ValueKind == JsonValueKind.String)
        {
            string cs = (el.GetString() ?? string.Empty).Trim();
            int cp = 0;
            while (cp < cs.Length && char.IsDigit(cs[cp])) cp++;
            if (cp > 0 && int.TryParse(cs[..cp], out int parsed)) return parsed;
        }
        return 0;
    }

    private string PostBackup()
    {
        string path = CreateBackup();
        return Json(new { ok = true, path, message = "已创建整库备份: " + path });
    }

    private string PostShutdownRequest()
    {
        if (!IsServerOnline(out _, out string err)) throw new WebGmException("游戏服务端未运行: " + err);
        File.WriteAllText(Path.Combine(_ctx.DataDir, "stop.request"), "stop", Encoding.ASCII);
        return Json(new { ok = true, message = "已写入 stop.request，服务端将在数秒内优雅停服并合并 WAL。" });
    }
}
