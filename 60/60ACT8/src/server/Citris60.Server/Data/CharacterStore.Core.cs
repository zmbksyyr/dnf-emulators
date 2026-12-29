using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 角色与全局持久化 SQLite 存储中心（核心连接、WAL 生命周期、基础 Schema 迁移与账号接口，对应 character_store.cpp + data/account_store.cpp）。
/// </summary>
public sealed partial class CharacterStore : IDisposable
{
    internal readonly record struct MentorOnlineHint(long MentorId, bool Online);

    private enum AccountOption
    {
        Settings,
        Keys,
    }

    private SqliteConnection? _conn;
    private sqlite3? _db => _conn?.Handle;
    private bool _schemasReady;
    private readonly object _mutex = new();

    private List<BurningFatigueRule> _burningRules = [];
    private readonly uint[] _guildExperienceWeights = new uint[256];
    private MentorRules _mentorRules = new();
    private Func<long, bool>? _mentorOnline;
    private Dictionary<uint, ItemExpiryRule> _itemExpiryRules = [];
    private uint _blacklistDecayDays;
    private uint _blacklistDecayPoints;
    private readonly Dictionary<ushort, List<int>> _growth = [];
    private readonly Dictionary<ushort, byte> _careerStartLevels = [];
    private List<uint> _skillPointTable = [];
    private readonly byte[] _dimensionLimits = new byte[3];
    private long _siegeRewardAnchor;

    public SqliteConnection? Connection => _conn;

    /// <summary>登录时账号不存在是否自动注册；对应 server.ini [database] auto_register_on_login（默认 true 兼容旧行为，发布版设 0）。</summary>
    public bool AutoRegisterOnLogin { get; set; } = true;

    private SqlStmt Prepare(string sql) => new(_db, sql);
    private bool Exec(string sql) => SqlControl.Exec(_db, sql);
    private int Changes() => SqlControl.Changes(_db);
    private long LastInsertRowId() => SqlControl.LastInsertRowId(_db);
    private DbWriteTransaction BeginWrite(bool enabled = true) => new(_db, enabled);
    private DbReadTransaction BeginRead(bool enabled = true) => new(_db, enabled);
    private DbSavepoint Savepoint(string name) => new(_db, name);

    public void Dispose() => Close();

    public bool Ok()
    {
        lock (_mutex)
            return _conn is not null && _db is not null && !_db.IsInvalid;
    }

    public void Close()
    {
        lock (_mutex)
        {
            if (_conn is not null)
            {
                try
                {
                    if (_db is not null && !_db.IsInvalid)
                    {
                        raw.sqlite3_busy_timeout(_db, 8000);
                        raw.sqlite3_wal_checkpoint_v2(_db, null, raw.SQLITE_CHECKPOINT_TRUNCATE, out _, out _);
                        int jmRc = raw.sqlite3_exec(_db, "PRAGMA journal_mode=DELETE;", out string? jmErr);
                        if (jmRc != raw.SQLITE_OK)
                        {
                            string jmMsg = !string.IsNullOrEmpty(jmErr) ? jmErr : raw.sqlite3_errmsg(_db).utf8_to_string();
                            DnfLog.Warn("database", $"shutdown journal_mode=DELETE skipped: {jmMsg}");
                        }
                    }
                }
                catch
                {
                    // 停服清理时忽略次要异常
                }

                try
                {
                    SqliteConnection.ClearPool(_conn);
                    _conn.Close();
                    _conn.Dispose();
                }
                catch
                {
                    // 忽略关闭异常
                }
                _conn = null;
            }
            _schemasReady = false;
        }
    }

    private bool HasColumn(string table, string column)
    {
        using var stmt = Prepare($"PRAGMA table_info({table});");
        if (!stmt.IsValid) return false;
        while (stmt.StepRow())
        {
            string name = stmt.ColText(1);
            if (string.Equals(name, column, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public void SetItemExpiryRules(Dictionary<uint, ItemExpiryRule> rules)
    {
        lock (_mutex)
            _itemExpiryRules = new Dictionary<uint, ItemExpiryRule>(rules);
    }

    public void ConfigureBurningFatigue(List<BurningFatigueRule> rules)
    {
        lock (_mutex)
            _burningRules = [.. rules];
    }

    public ushort BurningExperiencePercent(ushort used)
    {
        lock (_mutex)
            return ExperienceAndFatigueRules.BurningExperience(_burningRules, used);
    }

    public void ConfigureBlacklistDecay(uint days, uint points)
    {
        lock (_mutex)
        {
            _blacklistDecayDays = days;
            _blacklistDecayPoints = points;
        }
    }

    public void SetSkillPointTable(IReadOnlyList<uint> table)
    {
        lock (_mutex)
            _skillPointTable = [.. table];
    }

    public void ConfigureGuildGrowth(ReadOnlySpan<uint> weights)
    {
        lock (_mutex)
        {
            Array.Clear(_guildExperienceWeights);
            int n = Math.Min(weights.Length, _guildExperienceWeights.Length);
            weights[..n].CopyTo(_guildExperienceWeights);
        }
    }

    public bool SetDimensionLimits(ReadOnlySpan<byte> limits)
    {
        if (limits.Length < 3) return false;
        lock (_mutex)
        {
            _dimensionLimits[0] = limits[0];
            _dimensionLimits[1] = limits[1];
            _dimensionLimits[2] = limits[2];
            return true;
        }
    }

    public void ConfigureMentors(MentorRules rules, Func<long, bool>? online)
    {
        lock (_mutex)
        {
            _mentorRules = rules;
            _mentorOnline = online;
        }
    }

    public bool Open(string path)
    {
        lock (_mutex)
        {
            if (_conn is not null)
                return true;

            _schemasReady = false;
            _siegeRewardAnchor = VillageSiegeRewardClock.Load(path);
            if (_siegeRewardAnchor < 0)
                return false;

            try
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                var csb = new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadWriteCreate,
                    Pooling = false,
                    ForeignKeys = true,
                    DefaultTimeout = 3,
                };
                _conn = new SqliteConnection(csb.ToString());
                _conn.Open();
            }
            catch (Exception ex)
            {
                DnfLog.Err("database", $"open failed: {ex.Message}");
                _conn?.Dispose();
                _conn = null;
                return false;
            }

            bool committed = false;
            try
            {
                raw.sqlite3_busy_timeout(_db!, 3000);
                using (var wal = Prepare("PRAGMA journal_mode=WAL;"))
                {
                    if (!wal.IsValid || !wal.StepRow())
                    {
                        DnfLog.Err("database", "enable WAL journal_mode failed");
                        return false;
                    }
                    string version = raw.sqlite3_libversion().utf8_to_string();
                    DnfLog.Info("database", $"sqlite={version} journal_mode={wal.ColText(0)}");
                }

                if (!Exec("PRAGMA synchronous=NORMAL;") ||
                    !Exec("PRAGMA foreign_keys=ON;") ||
                    !Exec("CREATE TABLE IF NOT EXISTS accounts(" +
                          "account_id INTEGER PRIMARY KEY AUTOINCREMENT," +
                          "account_name TEXT NOT NULL UNIQUE COLLATE NOCASE," +
                          "password TEXT NOT NULL DEFAULT ''," +
                          "created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                          "last_login_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS characters(" +
                          "character_id INTEGER PRIMARY KEY AUTOINCREMENT," +
                          "account_id INTEGER NOT NULL," +
                          "slot_index INTEGER NOT NULL," +
                          "name TEXT NOT NULL UNIQUE COLLATE NOCASE," +
                          "job INTEGER NOT NULL," +
                          "grow_type INTEGER NOT NULL DEFAULT 0," +
                          "level INTEGER NOT NULL DEFAULT 1," +
                          "exp INTEGER NOT NULL DEFAULT 0," +
                          "gold INTEGER NOT NULL DEFAULT 0," +
                          "town_id INTEGER NOT NULL DEFAULT 1," +
                          "area_id INTEGER NOT NULL DEFAULT 1," +
                          "pos_x INTEGER NOT NULL DEFAULT 474," +
                          "pos_y INTEGER NOT NULL DEFAULT 336," +
                          "direction INTEGER NOT NULL DEFAULT 5," +
                          "created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                          "updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                          "FOREIGN KEY(account_id) REFERENCES accounts(account_id) ON DELETE CASCADE," +
                          "UNIQUE(account_id,slot_index));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_village_siege_period(character_id INTEGER NOT NULL," +
                          "cycle_start INTEGER NOT NULL,started INTEGER NOT NULL,wins INTEGER NOT NULL,entries INTEGER NOT NULL," +
                          "claimed INTEGER NOT NULL,PRIMARY KEY(character_id,cycle_start));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_timed_items(" +
                          "character_id INTEGER NOT NULL,item_id INTEGER NOT NULL,kind INTEGER NOT NULL CHECK(kind IN (0,1))," +
                          "group_id INTEGER NOT NULL,expires_at INTEGER NOT NULL," +
                          "PRIMARY KEY(character_id,item_id,kind)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_modules(" +
                          "character_id INTEGER NOT NULL," +
                          "module_id INTEGER NOT NULL CHECK(module_id BETWEEN 0 AND 65)," +
                          "PRIMARY KEY(character_id,module_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_npc_favor(" +
                          "character_id INTEGER NOT NULL,npc_id INTEGER NOT NULL," +
                          "favor INTEGER NOT NULL CHECK(favor BETWEEN 0 AND 65535)," +
                          "gift_day INTEGER NOT NULL DEFAULT -1,gift_count INTEGER NOT NULL DEFAULT 0," +
                          "version INTEGER NOT NULL DEFAULT 0,PRIMARY KEY(character_id,npc_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_gm_effects(" +
                          "character_id INTEGER NOT NULL,effect INTEGER NOT NULL CHECK(effect BETWEEN 1 AND 3)," +
                          "pending INTEGER NOT NULL CHECK(pending IN (0,1)),PRIMARY KEY(character_id,effect)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_quests(" +
                          "character_id INTEGER NOT NULL,quest_id INTEGER NOT NULL,progress INTEGER NOT NULL," +
                          "PRIMARY KEY(character_id,quest_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_completed_quests(" +
                          "character_id INTEGER NOT NULL,quest_id INTEGER NOT NULL," +
                          "PRIMARY KEY(character_id,quest_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_daily_items(" +
                          "character_id INTEGER NOT NULL,item_id INTEGER NOT NULL,refresh_day INTEGER NOT NULL," +
                          "PRIMARY KEY(character_id,item_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_daily_refresh(" +
                          "character_id INTEGER PRIMARY KEY,quest_day INTEGER NOT NULL," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_dungeon_permissions(" +
                          "character_id INTEGER NOT NULL,dungeon_id INTEGER NOT NULL," +
                          "difficulty INTEGER NOT NULL CHECK(difficulty BETWEEN 0 AND 3)," +
                          "PRIMARY KEY(character_id,dungeon_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_permanent_items(" +
                          "character_id INTEGER NOT NULL,item_id INTEGER NOT NULL,effect INTEGER NOT NULL," +
                          "amount INTEGER NOT NULL CHECK(amount>0),used_count INTEGER NOT NULL CHECK(used_count>0)," +
                          "PRIMARY KEY(character_id,item_id),FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_expert_recipes(" +
                          "character_id INTEGER NOT NULL,recipe_id INTEGER NOT NULL CHECK(recipe_id>0)," +
                          "PRIMARY KEY(character_id,recipe_id)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_skills(" +
                          "character_id INTEGER NOT NULL," +
                          "tree_index INTEGER NOT NULL DEFAULT 0," +
                          "slot_index INTEGER NOT NULL," +
                          "skill_id INTEGER NOT NULL," +
                          "skill_level INTEGER NOT NULL," +
                          "PRIMARY KEY(character_id,tree_index,slot_index)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_items(" +
                          "character_id INTEGER NOT NULL," +
                          "slot_index INTEGER NOT NULL," +
                          "item_key INTEGER NOT NULL," +
                          "item_count INTEGER NOT NULL DEFAULT 1," +
                          "durability INTEGER NOT NULL DEFAULT 0," +
                          "enhance_type INTEGER NOT NULL DEFAULT 0," +
                          "enhance_value INTEGER NOT NULL DEFAULT 0," +
                          "created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                          "PRIMARY KEY(character_id,slot_index)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);"))
                {
                    return false;
                }

                (string Column, string Sql)[] migrations =
                [
                    ("expert_job", "ALTER TABLE characters ADD COLUMN expert_job INTEGER NOT NULL DEFAULT 0 CHECK(expert_job BETWEEN 0 AND 4);"),
                    ("expert_exp", "ALTER TABLE characters ADD COLUMN expert_exp INTEGER NOT NULL DEFAULT 0 CHECK(expert_exp BETWEEN 0 AND 2147483647);"),
                    ("expert_revision", "ALTER TABLE characters ADD COLUMN expert_revision INTEGER NOT NULL DEFAULT 0;"),
                    ("expert_giveup_count", "ALTER TABLE characters ADD COLUMN expert_giveup_count INTEGER NOT NULL DEFAULT 0 CHECK(expert_giveup_count BETWEEN 0 AND 255);"),
                    ("expert_machine_level", "ALTER TABLE characters ADD COLUMN expert_machine_level INTEGER NOT NULL DEFAULT 1;"),
                    ("expert_endurance", "ALTER TABLE characters ADD COLUMN expert_endurance INTEGER NOT NULL DEFAULT 0;"),
                    ("awakening_type", "ALTER TABLE characters ADD COLUMN awakening_type INTEGER NOT NULL DEFAULT 0 CHECK(awakening_type BETWEEN 0 AND 2);"),
                    ("max_hp", "ALTER TABLE characters ADD COLUMN max_hp INTEGER NOT NULL DEFAULT 0;"),
                    ("max_mp", "ALTER TABLE characters ADD COLUMN max_mp INTEGER NOT NULL DEFAULT 0;"),
                    ("strength", "ALTER TABLE characters ADD COLUMN strength INTEGER NOT NULL DEFAULT 0;"),
                    ("vitality", "ALTER TABLE characters ADD COLUMN vitality INTEGER NOT NULL DEFAULT 0;"),
                    ("intelligence", "ALTER TABLE characters ADD COLUMN intelligence INTEGER NOT NULL DEFAULT 0;"),
                    ("spirit", "ALTER TABLE characters ADD COLUMN spirit INTEGER NOT NULL DEFAULT 0;"),
                    ("fire_resistance", "ALTER TABLE characters ADD COLUMN fire_resistance INTEGER NOT NULL DEFAULT 0;"),
                    ("water_resistance", "ALTER TABLE characters ADD COLUMN water_resistance INTEGER NOT NULL DEFAULT 0;"),
                    ("dark_resistance", "ALTER TABLE characters ADD COLUMN dark_resistance INTEGER NOT NULL DEFAULT 0;"),
                    ("light_resistance", "ALTER TABLE characters ADD COLUMN light_resistance INTEGER NOT NULL DEFAULT 0;"),
                    ("inventory_limit", "ALTER TABLE characters ADD COLUMN inventory_limit INTEGER NOT NULL DEFAULT 0;"),
                    ("hp_regen", "ALTER TABLE characters ADD COLUMN hp_regen INTEGER NOT NULL DEFAULT 0;"),
                    ("mp_regen", "ALTER TABLE characters ADD COLUMN mp_regen INTEGER NOT NULL DEFAULT 0;"),
                    ("move_speed", "ALTER TABLE characters ADD COLUMN move_speed INTEGER NOT NULL DEFAULT 0;"),
                    ("attack_speed", "ALTER TABLE characters ADD COLUMN attack_speed INTEGER NOT NULL DEFAULT 0;"),
                    ("cast_speed", "ALTER TABLE characters ADD COLUMN cast_speed INTEGER NOT NULL DEFAULT 0;"),
                    ("hit_recovery", "ALTER TABLE characters ADD COLUMN hit_recovery INTEGER NOT NULL DEFAULT 0;"),
                    ("jump_power", "ALTER TABLE characters ADD COLUMN jump_power INTEGER NOT NULL DEFAULT 0;"),
                    ("weight", "ALTER TABLE characters ADD COLUMN weight INTEGER NOT NULL DEFAULT 0;"),
                    ("character_weight", "ALTER TABLE characters ADD COLUMN character_weight INTEGER NOT NULL DEFAULT 100;"),
                    ("max_fatigue", "ALTER TABLE characters ADD COLUMN max_fatigue INTEGER NOT NULL DEFAULT 156;"),
                    ("used_fatigue", "ALTER TABLE characters ADD COLUMN used_fatigue INTEGER NOT NULL DEFAULT 0;"),
                    ("cumulative_fatigue", "ALTER TABLE characters ADD COLUMN cumulative_fatigue INTEGER NOT NULL DEFAULT 0;"),
                    ("cumulative_fatigue_day", "ALTER TABLE characters ADD COLUMN cumulative_fatigue_day INTEGER NOT NULL DEFAULT -1;"),
                    ("fatigue_day", "ALTER TABLE characters ADD COLUMN fatigue_day INTEGER NOT NULL DEFAULT 0;"),
                    ("fatigue_buff", "ALTER TABLE characters ADD COLUMN fatigue_buff INTEGER NOT NULL DEFAULT 0;"),
                    ("skill_points", "ALTER TABLE characters ADD COLUMN skill_points INTEGER NOT NULL DEFAULT 0;"),
                    ("skill_points2", "ALTER TABLE characters ADD COLUMN skill_points2 INTEGER NOT NULL DEFAULT 0;"),
                    ("skill_style", "ALTER TABLE characters ADD COLUMN skill_style INTEGER NOT NULL DEFAULT -1 CHECK(skill_style BETWEEN -1 AND 1);"),
                    ("display_order", "ALTER TABLE characters ADD COLUMN display_order INTEGER NOT NULL DEFAULT -1;"),
                    ("dungeon_difficulty_notice", "ALTER TABLE characters ADD COLUMN dungeon_difficulty_notice INTEGER NOT NULL DEFAULT 0 CHECK(dungeon_difficulty_notice IN (0,1));"),
                    ("tutorial_completed", "ALTER TABLE characters ADD COLUMN tutorial_completed INTEGER NOT NULL DEFAULT 1;"),
                    ("revival_coins", "ALTER TABLE characters ADD COLUMN revival_coins INTEGER NOT NULL DEFAULT 0 CHECK(revival_coins BETWEEN 0 AND 2147483647);"),
                    ("free_coin_day", "ALTER TABLE characters ADD COLUMN free_coin_day INTEGER NOT NULL DEFAULT -1;"),
                    ("pvp_exp", "ALTER TABLE characters ADD COLUMN pvp_exp INTEGER NOT NULL DEFAULT 0 CHECK(pvp_exp BETWEEN 0 AND 2147483647);"),
                    ("pvp_grade", "ALTER TABLE characters ADD COLUMN pvp_grade INTEGER NOT NULL DEFAULT 0 CHECK(pvp_grade BETWEEN 0 AND 34);"),
                    ("pvp_wins", "ALTER TABLE characters ADD COLUMN pvp_wins INTEGER NOT NULL DEFAULT 0 CHECK(pvp_wins BETWEEN 0 AND 2147483647);"),
                    ("pvp_losses", "ALTER TABLE characters ADD COLUMN pvp_losses INTEGER NOT NULL DEFAULT 0 CHECK(pvp_losses BETWEEN 0 AND 2147483647);"),
                    ("pvp_draws", "ALTER TABLE characters ADD COLUMN pvp_draws INTEGER NOT NULL DEFAULT 0 CHECK(pvp_draws BETWEEN 0 AND 2147483647);"),
                    ("win_points", "ALTER TABLE characters ADD COLUMN win_points INTEGER NOT NULL DEFAULT 0 CHECK(win_points BETWEEN 0 AND 2147483647);"),
                ];

                bool hadFatigueDay = HasColumn("characters", "fatigue_day");
                foreach (var (col, sql) in migrations)
                {
                    if (!HasColumn("characters", col) && !Exec(sql))
                        return false;
                }

                // SuperDOF ACT12 存档把 fatigue_day 叫作 fatigue_reset_day（默认 -1）。
                // 第一次打开这种存档时把日期搬过来，否则会被当成"跨天"而清空当天已用疲劳。
                if (!hadFatigueDay && HasColumn("characters", "fatigue_reset_day") &&
                    !Exec("UPDATE characters SET fatigue_day=fatigue_reset_day WHERE fatigue_reset_day>=0;"))
                    return false;

                if (!HasColumn("accounts", "cera") &&
                    !Exec("ALTER TABLE accounts ADD COLUMN cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2147483647);"))
                    return false;

                if (!HasColumn("accounts", "qq_pc_room") &&
                    !Exec("ALTER TABLE accounts ADD COLUMN qq_pc_room INTEGER NOT NULL DEFAULT 0 CHECK(qq_pc_room IN (0,1));"))
                    return false;

                if (!Exec("CREATE TABLE IF NOT EXISTS account_premiums(" +
                          "account_id INTEGER NOT NULL REFERENCES accounts(account_id) ON DELETE CASCADE," +
                          "service_id INTEGER NOT NULL CHECK(service_id BETWEEN 1 AND 256)," +
                          "expires_at INTEGER NOT NULL CHECK(expires_at>=0),PRIMARY KEY(account_id,service_id));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_premium_effects(" +
                          "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "service_id INTEGER NOT NULL,active INTEGER NOT NULL CHECK(active IN (0,1))," +
                          "PRIMARY KEY(character_id,service_id));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_pending_returns(" +
                          "return_id INTEGER PRIMARY KEY AUTOINCREMENT," +
                          "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "item_key INTEGER NOT NULL,item_count INTEGER NOT NULL,durability INTEGER NOT NULL," +
                          "enhance_type INTEGER NOT NULL,enhance_value INTEGER NOT NULL,sealed INTEGER NOT NULL," +
                          "item_attr INTEGER NOT NULL,expires_at INTEGER NOT NULL DEFAULT 0);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_premium_skill_costs(" +
                          "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "tree_index INTEGER NOT NULL,skill_id INTEGER NOT NULL,skill_level INTEGER NOT NULL," +
                          "required_level INTEGER NOT NULL,sp_cost INTEGER NOT NULL CHECK(sp_cost>=0)," +
                          "PRIMARY KEY(character_id,tree_index,skill_id,skill_level));") ||
                    !Exec("CREATE TRIGGER IF NOT EXISTS remove_premium_skill_costs AFTER DELETE ON character_skills BEGIN " +
                          "DELETE FROM character_premium_skill_costs WHERE character_id=OLD.character_id " +
                          "AND tree_index=OLD.tree_index AND skill_id=OLD.skill_id; END;") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_lethe_snapshots(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "job INTEGER NOT NULL,grow_type INTEGER NOT NULL," +
                          "sp INTEGER NOT NULL CHECK(sp>=0),sp2 INTEGER NOT NULL CHECK(sp2>=0)," +
                          "saved_exp INTEGER NOT NULL CHECK(saved_exp>=0)," +
                          "saved_perm_sp INTEGER NOT NULL CHECK(saved_perm_sp>=0)," +
                          "skills_blob TEXT NOT NULL,saved_at INTEGER NOT NULL);"))
                {
                    return false;
                }

                if (!HasColumn("characters", "cargo_capacity") &&
                    !Exec("ALTER TABLE characters ADD COLUMN cargo_capacity INTEGER NOT NULL DEFAULT 8 CHECK(cargo_capacity IN (8,24,40,56,72,88,104,120));"))
                    return false;

                if (!HasColumn("accounts", "gm_enabled") &&
                    !Exec("ALTER TABLE accounts ADD COLUMN gm_enabled INTEGER NOT NULL DEFAULT 0 CHECK(gm_enabled IN (0,1));"))
                    return false;

                if (HasColumn("characters", "fatigue") &&
                    !Exec("ALTER TABLE characters DROP COLUMN fatigue;"))
                    return false;

                if (!HasColumn("accounts", "game_settings") &&
                    !Exec("ALTER TABLE accounts ADD COLUMN game_settings BLOB;"))
                    return false;

                if (!HasColumn("accounts", "key_bindings") &&
                    !Exec("ALTER TABLE accounts ADD COLUMN key_bindings BLOB;"))
                    return false;

                if (!HasColumn("character_items", "item_space"))
                {
                    bool migrated = Exec("BEGIN IMMEDIATE;") &&
                        Exec("ALTER TABLE character_items RENAME TO character_items_legacy;") &&
                        Exec("CREATE TABLE character_items(" +
                             "character_id INTEGER NOT NULL,item_space INTEGER NOT NULL DEFAULT 0," +
                             "slot_index INTEGER NOT NULL,item_key INTEGER NOT NULL," +
                             "item_count INTEGER NOT NULL DEFAULT 1,durability INTEGER NOT NULL DEFAULT 0," +
                             "enhance_type INTEGER NOT NULL DEFAULT 0,enhance_value INTEGER NOT NULL DEFAULT 0," +
                             "created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP," +
                             "PRIMARY KEY(character_id,item_space,slot_index)," +
                             "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);") &&
                        Exec("INSERT INTO character_items SELECT character_id,0,slot_index,item_key,item_count," +
                             "durability,enhance_type,enhance_value,created_at FROM character_items_legacy;") &&
                        Exec("DROP TABLE character_items_legacy;") &&
                        Exec("COMMIT;");
                    if (!migrated)
                    {
                        Exec("ROLLBACK;");
                        return false;
                    }
                }

                if (!HasColumn("character_items", "sealed") &&
                    !Exec("ALTER TABLE character_items ADD COLUMN sealed INTEGER NOT NULL DEFAULT 0 CHECK(sealed IN (0,1));"))
                    return false;

                if (!HasColumn("character_items", "item_attr") &&
                    !Exec("ALTER TABLE character_items ADD COLUMN item_attr INTEGER NOT NULL DEFAULT 0 CHECK(item_attr BETWEEN 0 AND 255);"))
                    return false;

                foreach (string table in new[] { "character_items", "character_pending_returns" })
                {
                    if (!HasColumn(table, "quality_seed") &&
                        !Exec($"ALTER TABLE {table} ADD COLUMN quality_seed INTEGER NOT NULL DEFAULT -1 CHECK(quality_seed BETWEEN -1 AND 2147483647);"))
                        return false;
                    if (!HasColumn(table, "enchant_card") &&
                        !Exec($"ALTER TABLE {table} ADD COLUMN enchant_card INTEGER NOT NULL DEFAULT 0 CHECK(enchant_card BETWEEN 0 AND 2147483647);"))
                        return false;
                }

                if (!HasColumn("character_items", "avatar_sockets") &&
                    !Exec("ALTER TABLE character_items ADD COLUMN avatar_sockets BLOB NOT NULL DEFAULT X'000000000000000000000000000000000000000000000000000000000000' CHECK(length(avatar_sockets)=30);"))
                    return false;

                if ((!HasColumn("character_items", "creature_uid") &&
                     !Exec("ALTER TABLE character_items ADD COLUMN creature_uid INTEGER NOT NULL DEFAULT 0 CHECK(creature_uid BETWEEN 0 AND 2147483647);")) ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_creatures(" +
                          "creature_uid INTEGER PRIMARY KEY AUTOINCREMENT CHECK(creature_uid BETWEEN 1 AND 2147483647)," +
                          "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "item_key INTEGER NOT NULL CHECK(item_key>0)," +
                          "experience INTEGER NOT NULL DEFAULT 0 CHECK(experience BETWEEN 0 AND 2147483647)," +
                          "level INTEGER NOT NULL CHECK(level BETWEEN 1 AND 255)," +
                          "stomach REAL NOT NULL CHECK(stomach BETWEEN 0 AND 255)," +
                          "name TEXT NOT NULL DEFAULT '',no_charge INTEGER NOT NULL DEFAULT 0 CHECK(no_charge IN (0,1)));" +
                          "CREATE UNIQUE INDEX IF NOT EXISTS idx_creature_inventory_uid ON character_items(creature_uid) WHERE creature_uid<>0;" +
                          "CREATE TRIGGER IF NOT EXISTS remove_inventory_creature AFTER DELETE ON character_items WHEN OLD.creature_uid<>0 " +
                          "BEGIN DELETE FROM character_creatures WHERE creature_uid=OLD.creature_uid AND character_id=OLD.character_id; END;"))
                {
                    return false;
                }

                if (!Exec("CREATE TABLE IF NOT EXISTS creature_feed_effects(" +
                          "creature_uid INTEGER PRIMARY KEY REFERENCES character_creatures(creature_uid) ON DELETE CASCADE," +
                          "expires_at_ms INTEGER NOT NULL,cooldown_until_ms INTEGER NOT NULL,charge_rate INTEGER NOT NULL);"))
                    return false;

                if (!HasColumn("characters", "stamina_updated_at") &&
                    !Exec("ALTER TABLE characters ADD COLUMN stamina_updated_at INTEGER NOT NULL DEFAULT 0 CHECK(stamina_updated_at>=0);"))
                    return false;

                if (!HasColumn("characters", "stamina") &&
                    !Exec("ALTER TABLE characters ADD COLUMN stamina INTEGER NOT NULL DEFAULT 100 CHECK(stamina BETWEEN 0 AND 100);"))
                    return false;

                if (!HasColumn("characters", "emotion") &&
                    !Exec("ALTER TABLE characters ADD COLUMN emotion INTEGER NOT NULL DEFAULT 0 CHECK(emotion BETWEEN 0 AND 32767);"))
                    return false;

                // s202：活动 13「点券狂欢活动」每日点券上限提高到 9999999 —— 旧库 dnf_event_log.parameter1 的 CHECK 只到 65535，
                // 这里检测旧表 SQL 并在事务里重建表（仅放宽 CHECK，数据原样保留）；新库直接按新 CHECK 建表。
                bool legacyEventLogCheck = false;
                using (var evLogStmt = Prepare("SELECT sql FROM sqlite_master WHERE type='table' AND name='dnf_event_log';"))
                {
                    if (evLogStmt.IsValid && evLogStmt.StepRow())
                        legacyEventLogCheck = evLogStmt.ColText(0).Contains("BETWEEN -1 AND 65535", StringComparison.OrdinalIgnoreCase);
                }
                if (legacyEventLogCheck)
                {
                    bool eventLogMigrated = Exec("BEGIN IMMEDIATE;") &&
                        Exec("DROP TABLE IF EXISTS dnf_event_log_legacy;") &&
                        Exec("ALTER TABLE dnf_event_log RENAME TO dnf_event_log_legacy;") &&
                        Exec("CREATE TABLE dnf_event_log(" +
                             "event_type INTEGER PRIMARY KEY CHECK(event_type BETWEEN 1 AND 65535 AND event_type<>9)," +
                             "parameter1 INTEGER NOT NULL DEFAULT -1 CHECK(parameter1 BETWEEN -1 AND 9999999)," +
                             "parameter2 INTEGER NOT NULL DEFAULT 0 CHECK(parameter2 BETWEEN 0 AND 65535)," +
                             "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                             "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0));") &&
                        Exec("INSERT INTO dnf_event_log(event_type,parameter1,parameter2,start_time,end_time) " +
                             "SELECT event_type,parameter1,parameter2,start_time,end_time FROM dnf_event_log_legacy;") &&
                        Exec("DROP TABLE dnf_event_log_legacy;") &&
                        Exec("COMMIT;");
                    if (!eventLogMigrated)
                    {
                        Exec("ROLLBACK;");
                        return false;
                    }
                }

                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_log(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type BETWEEN 1 AND 65535 AND event_type<>9)," +
                          "parameter1 INTEGER NOT NULL DEFAULT -1 CHECK(parameter1 BETWEEN -1 AND 9999999)," +
                          "parameter2 INTEGER NOT NULL DEFAULT 0 CHECK(parameter2 BETWEEN 0 AND 65535)," +
                          "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                          "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0));"))
                    return false;

                // 活动独立时段表（与 WebGM 建表同构）：服务端启动即建，未开网页 GM 时也能读取独立时段。
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_windows(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type BETWEEN 1 AND 65535)," +
                          "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN (0,1))," +
                          "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                          "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s195：id=5「新建角色赠送物品」GM 自选清单（最多 3 种：物品 ID + 数量；WebGM 写入，服务端建角时读取）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_gift_items(" +
                          "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 3)," +
                          "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                          "item_count INTEGER NOT NULL CHECK(item_count BETWEEN 1 AND 65535)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s196：id=6「引导频道」GM 指定频道列表（1 个或多个频道编号 1..255；WebGM 写入，服务端通关结算时按当前频道判定）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_channels(" +
                          "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 64)," +
                          "channel_id INTEGER NOT NULL CHECK(channel_id BETWEEN 1 AND 255)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s197：id=12「土罐改版」旧版自选罐类消耗品清单（1~16 个物品 ID；s199 起由 dnf_event_pot_keywords 名称关键词取代，仅保留表与读取兼容）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_pot_items(" +
                          "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 16)," +
                          "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s199：id=12「土罐改版」GM 填写的道具名称关键词（1~16 个；名称包含任一关键词的随机开启类消耗品 —— 袖珍罐 / 魔盒 / 随机盒 —— 开时额外多抽，多抽奖励走 GM 邮件）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_pot_keywords(" +
                          "event_type INTEGER NOT NULL,slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 16)," +
                          "keyword TEXT NOT NULL CHECK(length(keyword) BETWEEN 1 AND 64)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s211：活动 64「副本夺宝」/ 65「深渊燃魂」六品质装备爆率（slot 0..5 = 普通/高级/稀有/神器/史诗/勇者，rate 为万分比 0..10000，六档合计 = 10000）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_quality_rates(" +
                          "event_type INTEGER NOT NULL CHECK(event_type IN (64,65))," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 5)," +
                          "rate INTEGER NOT NULL CHECK(rate BETWEEN 0 AND 10000)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s244：活动 58「105度的宝库」配置（频道/地区/物品/怪物条件；概率存 dnf_event_log.parameter1）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_vault(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=58)," +
                          "all_channels INTEGER NOT NULL DEFAULT 1 CHECK(all_channels IN (0,1))," +
                          "all_dungeons INTEGER NOT NULL DEFAULT 1 CHECK(all_dungeons IN (0,1))," +
                          "channels TEXT NOT NULL DEFAULT ''," +
                          "regions TEXT NOT NULL DEFAULT ''," +
                          "items TEXT NOT NULL DEFAULT ''," +
                          "monsters TEXT NOT NULL DEFAULT ''," +
                          "hells TEXT NOT NULL DEFAULT '');"))
                    return false;

                // s252：活动 67「天界的神力」14 项角色面板属性赋能（slot = 真实 QolGodStats 索引，value = 有符号调整量，channels = 逗号分隔频道号，空 = 全频道）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_god_stats(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=67)," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 29)," +
                          "value INTEGER NOT NULL CHECK(value BETWEEN -999999 AND 999999)," +
                          "channels TEXT NOT NULL DEFAULT ''," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s253：活动 29「累计在线有奖活动」六套奖励（slot 1..6 = 第几套；item_id + item_count；WebGM 写入，服务端发奖时读取）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_online_rewards(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=29)," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 6)," +
                          "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                          "item_count INTEGER NOT NULL CHECK(item_count BETWEEN 1 AND 65535)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s253：活动 29「累计在线有奖活动」每个角色的累计进度（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置进度）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_online_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=29)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "seconds INTEGER NOT NULL DEFAULT 0 CHECK(seconds>=0)," +
                          "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                          "last_tick_at INTEGER NOT NULL DEFAULT 0 CHECK(last_tick_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s254：活动 30「升级成长有礼活动」主配置（职业过滤 + 每升N级奖励 + 初次转职/一次觉醒奖励；单行 event_type=30）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_growth(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=30)," +
                          "classes TEXT NOT NULL DEFAULT ''," +
                          "recurring_step INTEGER NOT NULL DEFAULT 0 CHECK(recurring_step BETWEEN 0 AND 60)," +
                          "recurring_item_id INTEGER NOT NULL DEFAULT 0 CHECK(recurring_item_id BETWEEN 0 AND 65535)," +
                          "recurring_item_count INTEGER NOT NULL DEFAULT 0 CHECK(recurring_item_count BETWEEN 0 AND 65535)," +
                          "jobchange_item_id INTEGER NOT NULL DEFAULT 0 CHECK(jobchange_item_id BETWEEN 0 AND 65535)," +
                          "jobchange_item_count INTEGER NOT NULL DEFAULT 0 CHECK(jobchange_item_count BETWEEN 0 AND 65535)," +
                          "awaken_item_id INTEGER NOT NULL DEFAULT 0 CHECK(awaken_item_id BETWEEN 0 AND 65535)," +
                          "awaken_item_count INTEGER NOT NULL DEFAULT 0 CHECK(awaken_item_count BETWEEN 0 AND 65535)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s254：活动 30「升级成长有礼活动」六组升至等级奖励（slot 1..6；level 0 / item_id 0 / count 0 = 未配置该组）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_growth_milestones(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=30)," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 6)," +
                          "level INTEGER NOT NULL DEFAULT 0 CHECK(level BETWEEN 0 AND 60)," +
                          "item_id INTEGER NOT NULL DEFAULT 0 CHECK(item_id BETWEEN 0 AND 65535)," +
                          "item_count INTEGER NOT NULL DEFAULT 0 CHECK(item_count BETWEEN 0 AND 65535)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;

                // s255：活动 30「升级成长有礼活动」每个角色本轮基线进度 —— 只在活动生效期间记录/比对：
                // 首次看到角色时仅写入当前等级/转职/觉醒基线（不补发既有状态）；之后仅对「在本轮活动生效期间发生变化」的项发奖。
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_growth_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=30)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "last_level INTEGER NOT NULL DEFAULT 0 CHECK(last_level BETWEEN 0 AND 60)," +
                          "last_job INTEGER NOT NULL DEFAULT -1 CHECK(last_job BETWEEN -1 AND 255)," +
                          "last_grow INTEGER NOT NULL DEFAULT -1 CHECK(last_grow BETWEEN -1 AND 255)," +
                          "last_awakening INTEGER NOT NULL DEFAULT -1 CHECK(last_awakening BETWEEN -1 AND 255)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s255：活动 57「消费陷阱与拍卖行的保护费」配置（单行 event_type=57；-1 / 0 = 系统默认，具体由 EventProtectionFeeConfig 解释）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_protection_fee(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=57)," +
                          "deposit_gold INTEGER NOT NULL DEFAULT -1 CHECK(deposit_gold BETWEEN -1 AND 2000000000)," +
                          "fee_percent INTEGER NOT NULL DEFAULT -1 CHECK(fee_percent BETWEEN -1 AND 100)," +
                          "mall_mode INTEGER NOT NULL DEFAULT 0 CHECK(mall_mode BETWEEN 0 AND 2)," +
                          "mall_discount_tenths INTEGER NOT NULL DEFAULT 0 CHECK(mall_discount_tenths BETWEEN 0 AND 100)," +
                          "mall_increase_percent INTEGER NOT NULL DEFAULT -1 CHECK(mall_increase_percent BETWEEN -1 AND 1000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s256：活动 16「一个人怕孤单」配置（单行 event_type=16；好友/公会人数、地区、累计次数、物品、金币、点券）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_party_clear(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=16)," +
                          "min_companions INTEGER NOT NULL DEFAULT 1 CHECK(min_companions BETWEEN 1 AND 3)," +
                          "all_regions INTEGER NOT NULL DEFAULT 0 CHECK(all_regions IN (0,1))," +
                          "regions TEXT NOT NULL DEFAULT ''," +
                          "target_clears INTEGER NOT NULL DEFAULT 1 CHECK(target_clears BETWEEN 1 AND 9999)," +
                          "reward_item_id INTEGER NOT NULL DEFAULT 0 CHECK(reward_item_id BETWEEN 0 AND 65535)," +
                          "reward_item_count INTEGER NOT NULL DEFAULT 0 CHECK(reward_item_count BETWEEN 0 AND 65535)," +
                          "gold_per_clear INTEGER NOT NULL DEFAULT 0 CHECK(gold_per_clear BETWEEN 0 AND 2000000000)," +
                          "cera_per_clear INTEGER NOT NULL DEFAULT 0 CHECK(cera_per_clear BETWEEN 0 AND 2000000000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s256：活动 16「一个人怕孤单」每个角色本轮累计进度（stamp=配置 updated_at；保存调整即重置）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_party_clear_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=16)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "clears INTEGER NOT NULL DEFAULT 0 CHECK(clears>=0)," +
                          "reward_claimed INTEGER NOT NULL DEFAULT 0 CHECK(reward_claimed IN (0,1))," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s257：活动 24「师徒情深与恩断义绝」配置（单行 event_type=24；徒弟 3 件装备、师父金币/点券、解约双方各付金币）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_mentor(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=24)," +
                          "item1 INTEGER NOT NULL DEFAULT 0 CHECK(item1 BETWEEN 0 AND 65535)," +
                          "item2 INTEGER NOT NULL DEFAULT 0 CHECK(item2 BETWEEN 0 AND 65535)," +
                          "item3 INTEGER NOT NULL DEFAULT 0 CHECK(item3 BETWEEN 0 AND 65535)," +
                          "master_gold INTEGER NOT NULL DEFAULT 0 CHECK(master_gold BETWEEN 0 AND 2000000000)," +
                          "master_cera INTEGER NOT NULL DEFAULT 0 CHECK(master_cera BETWEEN 0 AND 2000000000)," +
                          "dissolve_gold INTEGER NOT NULL DEFAULT 0 CHECK(dissolve_gold BETWEEN 0 AND 2000000000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s258：活动 29「层层阻力，寸步难行」配置（单行 event_type=29；只存正数，面板显示为减号；每被 1 人拉黑叠 1 层）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_stubborn(" +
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
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s258：活动 43「暗夜使者升级活动 / 越战越勇」配置（单行 event_type=43；每升 step 级发金币/点券/随机装备）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_thief_level(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=43)," +
                          "step INTEGER NOT NULL DEFAULT 0 CHECK(step BETWEEN 0 AND 60)," +
                          "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 2000000000)," +
                          "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2000000000)," +
                          "qualities TEXT NOT NULL DEFAULT ''," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s258：活动 43「暗夜使者升级活动 / 越战越勇」每角色本轮基线等级（只发本轮活动生效期间升级跨过的档位）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_thief_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=43)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "last_level INTEGER NOT NULL DEFAULT 0 CHECK(last_level BETWEEN 0 AND 60)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s259：活动 69「谁是幸运儿？」配置（单行 event_type=69；每隔 N 分钟抽全服在线幸运儿发金币/点券）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_lucky(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=69)," +
                          "interval_minutes INTEGER NOT NULL DEFAULT 0 CHECK(interval_minutes BETWEEN 0 AND 65535)," +
                          "winners INTEGER NOT NULL DEFAULT 0 CHECK(winners BETWEEN 0 AND 999)," +
                          "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 2000000000)," +
                          "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2000000000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s259：活动 69 本轮整点结算进度（stamp=活动开启时间；last_period=已结算/已跳过的整点周期序号）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_lucky_state(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=69)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "last_period INTEGER NOT NULL DEFAULT 0 CHECK(last_period>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s259：活动 70「来自阿拉德的先辈们」配置（单行 event_type=70；每隔 N 分钟给全服在线玩家发 APC 人偶）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_apc_dolls(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=70)," +
                          "interval_minutes INTEGER NOT NULL DEFAULT 0 CHECK(interval_minutes BETWEEN 0 AND 65535)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s259：活动 70 发放的 APC 人偶清单（1~10 种，每种独立数量；只允许 stackable/professional/puppet 下的 APC 人偶）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_apc_items(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=70)," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 10)," +
                          "item_id INTEGER NOT NULL CHECK(item_id BETWEEN 1 AND 65535)," +
                          "item_name TEXT NOT NULL DEFAULT ''," +
                          "item_count INTEGER NOT NULL CHECK(item_count BETWEEN 1 AND 1000)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;
                // s259：活动 70 本轮整点结算进度（stamp=活动开启时间；last_period=已结算/已跳过的整点周期序号）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_apc_state(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=70)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "last_period INTEGER NOT NULL DEFAULT 0 CHECK(last_period>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s260：活动 71「COS装扮狂欢节」主配置（累计在线分钟数 + 随机发放 COS 消耗品种数；单行 event_type=71）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_cos_party(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=71)," +
                          "online_minutes INTEGER NOT NULL DEFAULT 0 CHECK(online_minutes BETWEEN 0 AND 65535)," +
                          "kinds INTEGER NOT NULL DEFAULT 0 CHECK(kinds BETWEEN 0 AND 10)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s260：活动 71 每种 COS 消耗品的数量（第 1..K 种分别对应的数量，1~100）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_cos_counts(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=71)," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 1 AND 10)," +
                          "count INTEGER NOT NULL DEFAULT 0 CHECK(count BETWEEN 1 AND 100)," +
                          "PRIMARY KEY(event_type,slot));"))
                    return false;
                // s260：活动 71 每个角色的累计在线进度（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置进度）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_cos_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=71)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "seconds INTEGER NOT NULL DEFAULT 0 CHECK(seconds>=0)," +
                          "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                          "last_tick_at INTEGER NOT NULL DEFAULT 0 CHECK(last_tick_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s260：活动 72「五罐朝贺」主配置（每消耗 N 疲劳值 + 五色袖珍罐各多少个；单行 event_type=72）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_five_pots(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=72)," +
                          "fatigue_per INTEGER NOT NULL DEFAULT 0 CHECK(fatigue_per BETWEEN 0 AND 65535)," +
                          "pot_count INTEGER NOT NULL DEFAULT 0 CHECK(pot_count BETWEEN 0 AND 1000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s260：活动 72 每个角色本轮累计消耗疲劳值与已发轮数（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_five_pots_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=72)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "consumed INTEGER NOT NULL DEFAULT 0 CHECK(consumed>=0)," +
                          "rewarded_units INTEGER NOT NULL DEFAULT 0 CHECK(rewarded_units>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s264：活动 52「炽星魔盒的挑衅」主配置（每消耗 N 个魔锤 + 获得多少个炽星魔盒；单行 event_type=52）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_amazing_box(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=52)," +
                          "hammer_per INTEGER NOT NULL DEFAULT 0 CHECK(hammer_per BETWEEN 0 AND 65535)," +
                          "box_count INTEGER NOT NULL DEFAULT 0 CHECK(box_count BETWEEN 0 AND 1000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s264：活动 52 每个角色本轮累计消耗魔锤与已发轮数（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_amazing_box_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=52)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "consumed INTEGER NOT NULL DEFAULT 0 CHECK(consumed>=0)," +
                          "rewarded_units INTEGER NOT NULL DEFAULT 0 CHECK(rewarded_units>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s261：活动 73「勤劳的你」主配置（需完成任务数 / 任务类型掩码 / 金币 / 点券；单行 event_type=73）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_diligent(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=73)," +
                          "need_tasks INTEGER NOT NULL DEFAULT 0 CHECK(need_tasks BETWEEN 0 AND 65535)," +
                          "task_mask INTEGER NOT NULL DEFAULT 0 CHECK(task_mask BETWEEN 0 AND 31)," +
                          "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 999999999)," +
                          "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 999999999)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s261：活动 73 每角色本轮累计完成任务数与发奖标记（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_diligent_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=73)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "completed INTEGER NOT NULL DEFAULT 0 CHECK(completed>=0)," +
                          "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s262：活动 76「赛丽亚的呵护」主配置（累计在线分钟数 + 六色小晶块各数量；单行 event_type=76）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_seria_care(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=76)," +
                          "minutes INTEGER NOT NULL DEFAULT 0 CHECK(minutes BETWEEN 0 AND 65535)," +
                          "black_count INTEGER NOT NULL DEFAULT 0 CHECK(black_count BETWEEN 0 AND 1000)," +
                          "white_count INTEGER NOT NULL DEFAULT 0 CHECK(white_count BETWEEN 0 AND 1000)," +
                          "red_count INTEGER NOT NULL DEFAULT 0 CHECK(red_count BETWEEN 0 AND 1000)," +
                          "blue_count INTEGER NOT NULL DEFAULT 0 CHECK(blue_count BETWEEN 0 AND 1000)," +
                          "clear_count INTEGER NOT NULL DEFAULT 0 CHECK(clear_count BETWEEN 0 AND 1000)," +
                          "gold_count INTEGER NOT NULL DEFAULT 0 CHECK(gold_count BETWEEN 0 AND 1000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s262：活动 76 每角色本轮在赛丽亚房间累计在线秒数与发奖标记（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_seria_care_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=76)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "seconds INTEGER NOT NULL DEFAULT 0 CHECK(seconds>=0)," +
                          "rewarded INTEGER NOT NULL DEFAULT 0 CHECK(rewarded IN (0,1))," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s263：活动 56「为了变强」每角色（按角色名）每个活动周期触发次数（stamp = dnf_event_log.start_time；GM 每次保存刷新 stamp 即重置；上限 3）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_power_cards_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=56)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "character_name TEXT NOT NULL DEFAULT ''," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "triggers INTEGER NOT NULL DEFAULT 0 CHECK(triggers>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;
                if (!Exec("CREATE INDEX IF NOT EXISTS idx_event_power_cards_name ON dnf_event_power_cards_progress(event_type,character_name,stamp);"))
                    return false;
                // s263：活动 56「为了变强」主配置（5 项强化券概率千分比合计 1000 + 每角色每周期最多触发次数）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_power_cards(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=56)," +
                          "max_triggers INTEGER NOT NULL DEFAULT 0 CHECK(max_triggers BETWEEN 0 AND 9999)," +
                          "rate_5 INTEGER NOT NULL DEFAULT 0 CHECK(rate_5 BETWEEN 0 AND 1000)," +
                          "rate_7 INTEGER NOT NULL DEFAULT 0 CHECK(rate_7 BETWEEN 0 AND 1000)," +
                          "rate_8 INTEGER NOT NULL DEFAULT 0 CHECK(rate_8 BETWEEN 0 AND 1000)," +
                          "rate_10 INTEGER NOT NULL DEFAULT 0 CHECK(rate_10 BETWEEN 0 AND 1000)," +
                          "rate_12 INTEGER NOT NULL DEFAULT 0 CHECK(rate_12 BETWEEN 0 AND 1000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;

                // s263：活动 49「开始注重打扮」主配置（7 项装扮兑换券概率千分比合计 1000）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_dress_up(" +
                          "event_type INTEGER PRIMARY KEY CHECK(event_type=49)," +
                          "rate_1 INTEGER NOT NULL DEFAULT 0 CHECK(rate_1 BETWEEN 0 AND 1000)," +
                          "rate_2 INTEGER NOT NULL DEFAULT 0 CHECK(rate_2 BETWEEN 0 AND 1000)," +
                          "rate_3 INTEGER NOT NULL DEFAULT 0 CHECK(rate_3 BETWEEN 0 AND 1000)," +
                          "rate_4 INTEGER NOT NULL DEFAULT 0 CHECK(rate_4 BETWEEN 0 AND 1000)," +
                          "rate_5 INTEGER NOT NULL DEFAULT 0 CHECK(rate_5 BETWEEN 0 AND 1000)," +
                          "rate_6 INTEGER NOT NULL DEFAULT 0 CHECK(rate_6 BETWEEN 0 AND 1000)," +
                          "rate_7 INTEGER NOT NULL DEFAULT 0 CHECK(rate_7 BETWEEN 0 AND 1000)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                // s263：活动 49 每角色本轮购买高级时装件数与已发奖次数（stamp = dnf_event_log.start_time；GM 每次保存刷新即重置）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_dress_up_progress(" +
                          "event_type INTEGER NOT NULL CHECK(event_type=49)," +
                          "character_id INTEGER NOT NULL CHECK(character_id>0)," +
                          "stamp INTEGER NOT NULL DEFAULT 0 CHECK(stamp>=0)," +
                          "purchased_count INTEGER NOT NULL DEFAULT 0 CHECK(purchased_count>=0)," +
                          "rewarded_count INTEGER NOT NULL DEFAULT 0 CHECK(rewarded_count>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0)," +
                          "PRIMARY KEY(event_type,character_id));"))
                    return false;

                // s177：GM 活动总开关 + 时间段启用（单行表 id=1；默认关闭，第一次需 GM 手动开启）
                if (!Exec("CREATE TABLE IF NOT EXISTS dnf_event_master(" +
                          "id INTEGER PRIMARY KEY CHECK(id=1)," +
                          "enabled INTEGER NOT NULL DEFAULT 0 CHECK(enabled IN (0,1))," +
                          "start_time INTEGER NOT NULL DEFAULT 0 CHECK(start_time>=0)," +
                          "end_time INTEGER NOT NULL DEFAULT 0 CHECK(end_time>=0)," +
                          "updated_at INTEGER NOT NULL DEFAULT 0 CHECK(updated_at>=0));"))
                    return false;
                if (!Exec("INSERT OR IGNORE INTO dnf_event_master(id,enabled,start_time,end_time,updated_at) VALUES(1,0,0,0,0);"))
                    return false;

                if (!HasColumn("character_items", "expires_at") &&
                    !Exec("ALTER TABLE character_items ADD COLUMN expires_at INTEGER NOT NULL DEFAULT 0 CHECK(expires_at>=0);"))
                    return false;

                if (!Exec("CREATE TABLE IF NOT EXISTS account_cash_purchase_limits(" +
                          "account_id INTEGER NOT NULL,limit_group INTEGER NOT NULL CHECK(limit_group>0)," +
                          "created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,PRIMARY KEY(account_id,limit_group)," +
                          "FOREIGN KEY(account_id) REFERENCES accounts(account_id) ON DELETE CASCADE);"))
                    return false;

                if (!Exec("CREATE TABLE IF NOT EXISTS character_avatar_looks(" +
                          "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "slot INTEGER NOT NULL CHECK(slot BETWEEN 0 AND 8),item_key INTEGER NOT NULL CHECK(item_key>=0)," +
                          "PRIMARY KEY(character_id,slot));"))
                    return false;

                if (!Exec("CREATE TABLE IF NOT EXISTS character_entry_usage(" +
                          "character_id INTEGER NOT NULL,entry_group INTEGER NOT NULL CHECK(entry_group>0)," +
                          "game_day INTEGER NOT NULL,used_count INTEGER NOT NULL CHECK(used_count>=0)," +
                          "PRIMARY KEY(character_id,entry_group)," +
                          "FOREIGN KEY(character_id) REFERENCES characters(character_id) ON DELETE CASCADE);"))
                    return false;

                if (!Exec("CREATE TABLE IF NOT EXISTS mentor_activity(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "registered_at INTEGER NOT NULL DEFAULT 0,deleted_at INTEGER NOT NULL DEFAULT 0);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS mentor_relations(" +
                          "student_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "mentor_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "experience INTEGER NOT NULL DEFAULT 0 CHECK(experience BETWEEN 0 AND 2147483647)," +
                          "joined_at INTEGER NOT NULL DEFAULT(CAST(strftime('%s','now') AS INTEGER)),CHECK(student_id<>mentor_id));") ||
                    !Exec("CREATE INDEX IF NOT EXISTS mentor_relations_parent ON mentor_relations(mentor_id);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS mentor_contributions(" +
                          "student_id INTEGER PRIMARY KEY REFERENCES mentor_relations(student_id) ON DELETE CASCADE," +
                          "mentor_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 2147483647)," +
                          "fatigue INTEGER NOT NULL DEFAULT 0 CHECK(fatigue BETWEEN 0 AND 2147483647));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS mentor_daily_fatigue(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "day INTEGER NOT NULL,amount INTEGER NOT NULL DEFAULT 0);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS mentor_account_fatigue(" +
                          "account_id INTEGER PRIMARY KEY REFERENCES accounts(account_id) ON DELETE CASCADE," +
                          "day INTEGER NOT NULL,amount INTEGER NOT NULL DEFAULT 0);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_friends(" +
                          "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "friend_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "PRIMARY KEY(character_id,friend_id),CHECK(character_id<>friend_id));") ||
                    !Exec("CREATE INDEX IF NOT EXISTS friends_by_target ON character_friends(friend_id);") ||
                    !Exec("CREATE TABLE IF NOT EXISTS account_blacklist(" +
                          "account_id INTEGER NOT NULL REFERENCES accounts(account_id) ON DELETE CASCADE," +
                          "target_character INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "created_at INTEGER NOT NULL,PRIMARY KEY(account_id,target_character));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_cof(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "points INTEGER NOT NULL DEFAULT 0 CHECK(points BETWEEN 0 AND 4294967295));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_blacklist_reputation(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "black_point INTEGER NOT NULL DEFAULT 0 CHECK(black_point BETWEEN 0 AND 2147483647)," +
                          "offset_point INTEGER NOT NULL DEFAULT 0 CHECK(offset_point BETWEEN 0 AND black_point)," +
                          "total_point INTEGER NOT NULL DEFAULT 0 CHECK(total_point BETWEEN 0 AND 2147483647)," +
                          "problem_child_time INTEGER NOT NULL DEFAULT 0 CHECK(problem_child_time>=0));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS guilds(" +
                          "guild_id INTEGER PRIMARY KEY AUTOINCREMENT," +
                          "name TEXT NOT NULL UNIQUE CHECK(length(name)>0)," +
                          "address TEXT NOT NULL COLLATE NOCASE UNIQUE CHECK(length(address)>0));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS guild_state(" +
                          "guild_id INTEGER PRIMARY KEY REFERENCES guilds(guild_id) ON DELETE CASCADE," +
                          "master INTEGER NOT NULL REFERENCES characters(character_id)," +
                          "level INTEGER NOT NULL DEFAULT 0 CHECK(level BETWEEN 0 AND 255)," +
                          "experience INTEGER NOT NULL DEFAULT 0 CHECK(experience BETWEEN 0 AND 2147483647)," +
                          "funds INTEGER NOT NULL DEFAULT 0 CHECK(funds BETWEEN 0 AND 2147483647)," +
                          "skill_points INTEGER NOT NULL DEFAULT 0 CHECK(skill_points BETWEEN 0 AND 65535)," +
                          "message TEXT NOT NULL DEFAULT '');") ||
                    !Exec("CREATE TABLE IF NOT EXISTS guild_members(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "guild_id INTEGER NOT NULL REFERENCES guilds(guild_id) ON DELETE CASCADE," +
                          "grade INTEGER NOT NULL CHECK(grade BETWEEN 1 AND 5)," +
                          "joined_at INTEGER NOT NULL DEFAULT (CAST(strftime('%s','now') AS INTEGER)));") ||
                    !Exec("CREATE INDEX IF NOT EXISTS guild_members_by_guild ON guild_members(guild_id);"))
                {
                    return false;
                }

                if ((!HasColumn("guild_state", "points") &&
                     !Exec("ALTER TABLE guild_state ADD COLUMN points INTEGER NOT NULL DEFAULT 0 CHECK(points BETWEEN 0 AND 2147483647);")) ||
                    (!HasColumn("guild_members", "memo") &&
                     !Exec("ALTER TABLE guild_members ADD COLUMN memo TEXT NOT NULL DEFAULT '';")))
                {
                    return false;
                }

                // s258b：活动 29 改为「累计被拉黑次数」—— 新增 total_point（只增不减，解除拉黑 / 衰减不扣），旧数据按 black_point 回填
                if (!HasColumn("character_blacklist_reputation", "total_point") &&
                    !Exec("ALTER TABLE character_blacklist_reputation ADD COLUMN total_point INTEGER NOT NULL DEFAULT 0 CHECK(total_point BETWEEN 0 AND 2147483647);" +
                          "UPDATE character_blacklist_reputation SET total_point=black_point WHERE total_point=0;"))
                {
                    return false;
                }

                if (!UpgradeGuildMemberSchema())
                    return false;

                if (!Exec("CREATE TABLE IF NOT EXISTS guild_skills(" +
                          "guild_id INTEGER NOT NULL REFERENCES guilds(guild_id) ON DELETE CASCADE," +
                          "skill_id INTEGER NOT NULL CHECK(skill_id BETWEEN 200 AND 211)," +
                          "skill_level INTEGER NOT NULL CHECK(skill_level BETWEEN 1 AND 255),PRIMARY KEY(guild_id,skill_id));") ||
                    !Exec("CREATE TABLE IF NOT EXISTS character_guild_run(" +
                          "character_id INTEGER PRIMARY KEY REFERENCES characters(character_id) ON DELETE CASCADE," +
                          "guild_id INTEGER NOT NULL REFERENCES guilds(guild_id) ON DELETE CASCADE," +
                          "experience INTEGER NOT NULL CHECK(experience BETWEEN 0 AND 2147483647));"))
                {
                    return false;
                }

                using (var lockTx = BeginWrite())
                {
                    if (!lockTx.Ok) return false;
                    if (!Exec("CREATE TABLE IF NOT EXISTS character_item_locks(" +
                              "character_id INTEGER NOT NULL REFERENCES characters(character_id) ON DELETE CASCADE," +
                              "item_space INTEGER NOT NULL,slot_index INTEGER NOT NULL,unlock_at INTEGER NOT NULL DEFAULT 0," +
                              "PRIMARY KEY(character_id,item_space,slot_index));"))
                        return false;

                    if (HasColumn("character_items", "lock_state") && HasColumn("character_items", "unlock_at"))
                    {
                        if (!Exec("INSERT OR IGNORE INTO character_item_locks(character_id,item_space,slot_index,unlock_at) " +
                                  "SELECT character_id,item_space,slot_index,CASE WHEN lock_state=1 THEN 0 ELSE unlock_at END " +
                                  "FROM character_items WHERE lock_state=1 OR (lock_state=2 AND unlock_at>CAST(strftime('%s','now') AS INTEGER));"))
                            return false;
                    }

                    if (!Exec("DROP TRIGGER IF EXISTS protect_locked_item_delete;" +
                              "DROP TRIGGER IF EXISTS protect_locked_item_transfer;" +
                              "DROP TRIGGER IF EXISTS protect_locked_item_update;" +
                              "DROP TRIGGER IF EXISTS move_item_lock;" +
                              "DROP TRIGGER IF EXISTS remove_expired_item_lock;" +
                              "CREATE TRIGGER protect_locked_item_delete BEFORE DELETE ON character_items " +
                              "WHEN EXISTS(SELECT 1 FROM character_item_locks l WHERE l.character_id=OLD.character_id " +
                              "AND l.item_space=OLD.item_space AND l.slot_index=OLD.slot_index " +
                              "AND (l.unlock_at=0 OR l.unlock_at>CAST(strftime('%s','now') AS INTEGER))) " +
                              "AND (OLD.expires_at=0 OR OLD.expires_at>CAST(strftime('%s','now') AS INTEGER)) " +
                              "AND EXISTS(SELECT 1 FROM characters WHERE character_id=OLD.character_id) " +
                              "BEGIN SELECT RAISE(ABORT,'item is locked'); END;" +
                              "CREATE TRIGGER IF NOT EXISTS protect_locked_item_update BEFORE UPDATE ON character_items " +
                              "WHEN (NEW.character_id<>OLD.character_id OR NEW.item_key<>OLD.item_key OR NEW.item_count<>OLD.item_count " +
                              "OR NEW.item_space NOT IN(0,1,2,3,7) OR (NEW.item_space<>OLD.item_space AND NOT ((OLD.item_space=0 AND NEW.item_space=2) OR (OLD.item_space=2 AND NEW.item_space=0) " +
                              "OR (OLD.item_space IN(0,1,7) AND NEW.item_space=3) OR (OLD.item_space=3 AND NEW.item_space IN(0,1,7)))) OR NEW.enhance_type<>OLD.enhance_type " +
                              "OR NEW.enhance_value<>OLD.enhance_value OR NEW.item_attr<>OLD.item_attr OR NEW.enchant_card<>OLD.enchant_card OR NEW.quality_seed<>OLD.quality_seed OR NEW.avatar_sockets<>OLD.avatar_sockets " +
                              "OR (NEW.sealed<>OLD.sealed AND NOT(OLD.sealed=1 AND NEW.sealed=0 AND NEW.item_space=3))) " +
                              "AND EXISTS(SELECT 1 FROM character_item_locks l WHERE l.character_id=OLD.character_id " +
                              "AND l.item_space=OLD.item_space AND l.slot_index=OLD.slot_index " +
                              "AND (l.unlock_at=0 OR l.unlock_at>CAST(strftime('%s','now') AS INTEGER))) " +
                              "BEGIN SELECT RAISE(ABORT,'item is locked'); END;" +
                              "CREATE TRIGGER IF NOT EXISTS move_item_lock AFTER UPDATE OF item_space,slot_index ON character_items " +
                              "BEGIN UPDATE character_item_locks SET item_space=NEW.item_space,slot_index=NEW.slot_index " +
                              "WHERE character_id=OLD.character_id AND item_space=OLD.item_space AND slot_index=OLD.slot_index; END;" +
                              "CREATE TRIGGER IF NOT EXISTS remove_expired_item_lock AFTER DELETE ON character_items " +
                              "BEGIN DELETE FROM character_item_locks WHERE character_id=OLD.character_id " +
                              "AND item_space=OLD.item_space AND slot_index=OLD.slot_index; END;"))
                        return false;

                    if (HasColumn("character_items", "lock_state") && HasColumn("character_items", "unlock_at"))
                    {
                        if (!Exec("UPDATE character_items SET lock_state=0,unlock_at=0 WHERE lock_state<>0 OR unlock_at<>0;"))
                            return false;
                    }

                    if (!lockTx.Commit())
                        return false;
                }

                if (!EnsureAuctionSchemaLocked() ||
                    !EnsureMailSchemaLocked() ||
                    !EnsurePrivateStoreSchemaLocked() ||
                    !EnsureAltarRewardSchemaLocked() ||
                    !EnsureTowerSchemaLocked() ||
                    !EnsureVillageSiegeSchemaLocked() ||
                    !EnsureNpcMoodSchemaLocked()
#if !VANILLA
                    || !EnsureModSwitchSchemaLocked() || !EnsureKnightDuelSchemaLocked()
#endif
                    )
                {
                    return false;
                }

                _schemasReady = true;
                if (!RecoverPrivateStoresLocked())
                    return false;
                if (!InitializeMonsterRewardsLocked())
                    return false;

                committed = true;
                DnfLog.Info("database", "database ready");
                return true;
            }
            finally
            {
                if (!committed && _conn is not null)
                {
                    _conn.Close();
                    _conn.Dispose();
                    _conn = null;
                    _schemasReady = false;
                }
            }
        }
    }

    // ---------------- data/account_store.cpp ----------------

    public bool EnsureDefaultAccount(string account, string password)
    {
        if (string.IsNullOrEmpty(account) || account.Length > 64 || password.Length > 128)
            return false;

        lock (_mutex)
        {
            if (_db is null) return false;
            using var exists = Prepare("SELECT 1 FROM accounts WHERE account_name=?1 LIMIT 1;");
            if (!exists.IsValid) return false;
            exists.BindText(1, account);
            if (exists.StepRow())
                return true;
        }

        if (!AccountPassword.HashAccountPassword(password, out string hashed))
            return false;

        lock (_mutex)
        {
            if (_db is null) return false;
            using var insert = Prepare("INSERT OR IGNORE INTO accounts(account_name,password,gm_enabled,cera) VALUES(?1,?2,1,1000000);");
            if (!insert.IsValid) return false;
            insert.BindText(1, account);
            insert.BindText(2, hashed);
            return insert.StepDone();
        }
    }

    public bool CompleteCitrisBootstrapTutorial(long characterId)
    {
        lock (_mutex)
        {
            if (_db is null || characterId <= 0) return false;
            using var sp = Savepoint("sp_citris_tutorial");
            if (!sp.Ok) return false;
            using var update = Prepare("UPDATE characters SET tutorial_completed=1,updated_at=CURRENT_TIMESTAMP WHERE character_id=?1;");
            using var insertMod = Prepare("INSERT OR IGNORE INTO character_modules(character_id,module_id) VALUES(?1,30);");
            if (!update.IsValid || !insertMod.IsValid) return false;
            update.BindInt64(1, characterId);
            insertMod.BindInt64(1, characterId);
            if (!update.StepDone() || !insertMod.StepDone())
                return false;
            return sp.Release();
        }
    }

    /// <summary>只查已有账号的 id（不注册、不校验口令），并刷新最后登录时间；不存在返回 0。</summary>
    public long FindAccountId(string account)
    {
        if (string.IsNullOrWhiteSpace(account) || account.Length > 64)
            return 0;
        lock (_mutex)
        {
            if (_db is null) return 0;
            using var select = Prepare("SELECT account_id FROM accounts WHERE account_name=?1;");
            if (!select.IsValid) return 0;
            select.BindText(1, account);
            if (!select.StepRow()) return 0;
            long id = select.ColInt64(0);
            select.Dispose();
            using var update = Prepare("UPDATE accounts SET last_login_at=CURRENT_TIMESTAMP WHERE account_id=?1;");
            if (update.IsValid)
            {
                update.BindInt64(1, id);
                update.StepDone();
            }
            return id;
        }
    }

    public long Login(string account, string password)
    {
        if (string.IsNullOrWhiteSpace(account) || account.Length > 64 ||
            string.IsNullOrEmpty(password) || password.Length > 128)
        {
            return 0;
        }

        foreach (char ch in account)
        {
            if (char.IsControl(ch))
                return 0;
        }
        foreach (char ch in password)
        {
            if (ch == '\0')
                return 0;
        }

        long id = 0;
        string? stored = null;
        bool exists = false;
        lock (_mutex)
        {
            if (_db is null) return 0;
            using var select = Prepare("SELECT account_id,password FROM accounts WHERE account_name=?1;");
            if (!select.IsValid) return 0;
            select.BindText(1, account);
            if (select.StepRow())
            {
                exists = true;
                id = select.ColInt64(0);
                if (select.ColIsNull(1)) return 0;
                stored = select.ColText(1);
            }
        }

        if (!exists)
        {
            // 发布版（auto_register_on_login=0）：未注册账号直接拒绝登录，不自动建号
            if (!AutoRegisterOnLogin)
                return 0;

            // 账号不存在时自动完成注册（PBKDF2-SHA256 存储，默认普通玩家权限 gm_enabled=0）
            if (!AccountPassword.HashAccountPassword(password, out string hashed))
                return 0;

            lock (_mutex)
            {
                if (_db is null) return 0;
                using var tx = BeginWrite();
                if (!tx.Ok) return 0;

                using var checkAgain = Prepare("SELECT account_id,password FROM accounts WHERE account_name=?1;");
                if (!checkAgain.IsValid) return 0;
                checkAgain.BindText(1, account);
                if (checkAgain.StepRow())
                {
                    exists = true;
                    id = checkAgain.ColInt64(0);
                    if (checkAgain.ColIsNull(1)) return 0;
                    stored = checkAgain.ColText(1);
                }
                else
                {
                    checkAgain.Dispose();
                    using var insert = Prepare(
                        "INSERT INTO accounts(account_name,password,gm_enabled,cera) VALUES(?1,?2,0,1000000);");
                    if (!insert.IsValid) return 0;
                    insert.BindText(1, account);
                    insert.BindText(2, hashed);
                    if (!insert.StepDone() || Changes() != 1)
                        return 0;

                    long createdId = LastInsertRowId();
                    if (!tx.Commit())
                        return 0;

                    DnfLog.Info("auth", $"auto-registered account={account} id={createdId}");
                    return createdId;
                }
            }
        }

        if (stored is null || !AccountPassword.VerifyAccountPassword(stored, password))
            return 0;

        lock (_mutex)
        {
            if (_db is null) return 0;
            using var update = Prepare("UPDATE accounts SET last_login_at=CURRENT_TIMESTAMP WHERE account_id=?1 AND password=?2 COLLATE BINARY;");
            if (!update.IsValid) return 0;
            update.BindInt64(1, id);
            update.BindText(2, stored);
            if (!update.StepDone() || Changes() != 1)
                return 0;
            return id;
        }
    }

    private bool LoadAccountOption(long accountId, AccountOption option, out byte[] bytes)
    {
        bytes = [];
        lock (_mutex)
        {
            if (_db is null || accountId <= 0) return false;
            bool keys = option == AccountOption.Keys;
            using var select = Prepare(keys
                ? "SELECT key_bindings FROM accounts WHERE account_id=?1;"
                : "SELECT game_settings FROM accounts WHERE account_id=?1;");
            if (!select.IsValid) return false;
            select.BindInt64(1, accountId);
            int expected = keys ? KeyBindingRules.CitrisKeyBindingBytes : 84;
            if (!select.StepRow())
                return false;
            int colLen = select.ColBytes(0);
            if (!keys && colLen != expected)
                return false;
            if (keys && colLen != expected && colLen != 130)
                return false;
            byte[] blob = select.ColBlob(0);
            if (keys && blob.Length == 130)
            {
                byte[] expanded = new byte[KeyBindingRules.CitrisKeyBindingBytes];
                Buffer.BlockCopy(blob, 0, expanded, 0, 130);
                BinaryHelpers.WrU16(expanded, 130, 0x0086);
                blob = expanded;
            }
            if (blob.Length != expected) return false;
            if (keys && !KeyBindingRules.ValidKeyBindings(blob))
                return false;
            bytes = blob;
            return true;
        }
    }

    private bool SaveAccountOption(long accountId, AccountOption option, ReadOnlySpan<byte> bytes)
    {
        bool keys = option == AccountOption.Keys;
        if (accountId <= 0 || (keys ? !KeyBindingRules.ValidKeyBindings(bytes) : bytes.Length != 84))
            return false;

        lock (_mutex)
        {
            if (_db is null) return false;
            using var update = Prepare(keys
                ? "UPDATE accounts SET key_bindings=?2 WHERE account_id=?1;"
                : "UPDATE accounts SET game_settings=?2 WHERE account_id=?1;");
            if (!update.IsValid) return false;
            update.BindInt64(1, accountId);
            update.BindBlob(2, bytes);
            return update.StepDone() && Changes() == 1;
        }
    }

    public bool LoadGameSettings(long accountId, out byte[] settings) =>
        LoadAccountOption(accountId, AccountOption.Settings, out settings);

    public bool SaveGameSettings(long accountId, ReadOnlySpan<byte> settings) =>
        SaveAccountOption(accountId, AccountOption.Settings, settings);

    public bool LoadKeyBindings(long accountId, out byte[] keys) =>
        LoadAccountOption(accountId, AccountOption.Keys, out keys);

    public bool SaveKeyBindings(long accountId, ReadOnlySpan<byte> keys) =>
        SaveAccountOption(accountId, AccountOption.Keys, keys);

    public bool LoadAccountCurrency(long accountId, out uint cera)
    {
        cera = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0) return false;
            using var select = Prepare("SELECT cera FROM accounts WHERE account_id=?1;");
            if (!select.IsValid) return false;
            select.BindInt64(1, accountId);
            if (!select.StepRow()) return false;
            cera = select.ColUInt(0);
            return true;
        }
    }

    public bool ConsumeRevivalCoin(long accountId, long characterId, out uint remaining)
    {
        remaining = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0) return false;
            using var update = Prepare(
                "UPDATE characters SET revival_coins=revival_coins-1 " +
                "WHERE account_id=?1 AND character_id=?2 AND revival_coins>0 RETURNING revival_coins;");
            if (!update.IsValid) return false;
            update.BindInt64(1, accountId);
            update.BindInt64(2, characterId);
            if (!update.StepRow()) return false;
            uint balance = update.ColUInt(0);
            if (!update.StepDone()) return false;
            remaining = balance;
            return true;
        }
    }

    public bool LoadCargoCapacity(long accountId, long characterId, out ushort capacity)
    {
        capacity = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0) return false;
            using var query = Prepare("SELECT cargo_capacity FROM characters WHERE account_id=?1 AND character_id=?2;");
            if (!query.IsValid) return false;
            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            if (!query.StepRow()) return false;
            capacity = query.ColUShort(0);
            return true;
        }
    }

    public bool GmEnabled(long accountId)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0) return false;
            using var query = Prepare("SELECT gm_enabled FROM accounts WHERE account_id=?1;");
            if (!query.IsValid) return false;
            query.BindInt64(1, accountId);
            return query.StepRow() && query.ColInt(0) == 1;
        }
    }

    public bool SetGmEnabled(long accountId, bool enabled)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0) return false;
            using var update = Prepare("UPDATE accounts SET gm_enabled=?2 WHERE account_id=?1;");
            if (!update.IsValid) return false;
            update.BindInt64(1, accountId);
            update.BindInt(2, enabled ? 1 : 0);
            return update.StepDone() && Changes() == 1;
        }
    }

    public StoreItemResult GrantGmItem(long accountId, long characterId, QuestItemGrant grant, out uint slot, List<CharacterItem>? delivered = null)
    {
        slot = 0;
        var terms = new AccountTrade
        {
            AccountId = accountId,
            RequireGm = true,
        };
        var added = new List<CharacterItem>();
        var removed = new List<CharacterItem>();
        var result = TradeItems(characterId, [], [], [], 0, 0, [grant], added, removed, out _, terms);
        if (result == StoreItemResult.Ok)
        {
            if (added.Count > 0) slot = added[0].SlotIndex;
            if (delivered is not null)
            {
                delivered.Clear();
                delivered.AddRange(added);
            }
        }
        return result;
    }

    public bool GrantGmCurrency(long accountId, long characterId, uint kind, uint amount)
    {
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || kind > 2 || amount == 0 || amount > int.MaxValue)
                return false;
            ReadOnlySpan<string> columns = ["gold", "revival_coins", "win_points"];
            string col = columns[(int)kind];
            string sql = $"UPDATE characters SET {col}={col}+?3 " +
                         $"WHERE character_id=?1 AND account_id=?2 AND {col}+?3 BETWEEN 0 AND 2147483647 " +
                         "AND EXISTS(SELECT 1 FROM accounts WHERE account_id=?2 AND gm_enabled=1);";
            using var update = Prepare(sql);
            if (!update.IsValid) return false;
            update.BindInt64(1, characterId);
            update.BindInt64(2, accountId);
            update.BindInt64(3, amount);
            return update.StepDone() && Changes() == 1;
        }
    }

    public bool GrantGmCera(long accountId, uint amount, out uint balance)
    {
        balance = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || amount == 0 || amount > int.MaxValue)
                return false;
            using var update = Prepare(
                "UPDATE accounts SET cera=cera+?2 WHERE account_id=?1 AND gm_enabled=1 " +
                "AND cera+?2 BETWEEN 0 AND 2147483647 RETURNING cera;");
            if (!update.IsValid) return false;
            update.BindInt64(1, accountId);
            update.BindInt64(2, amount);
            if (!update.StepRow()) return false;
            uint updated = update.ColUInt(0);
            if (!update.StepDone()) return false;
            balance = updated;
            return true;
        }
    }

    public bool LoadTimedItems(long characterId, byte kind, long now, out List<(uint ItemId, uint Remaining)> items)
    {
        items = [];
        return LoadTimedItems(characterId, kind, now, items);
    }

    public bool RefillDailyItem(long characterId, long day, QuestItemGrant grant, out List<CharacterItem> changed, bool replace = false)
    {
        changed = [];
        return RefillDailyItem(characterId, day, grant, changed, replace);
    }
}
