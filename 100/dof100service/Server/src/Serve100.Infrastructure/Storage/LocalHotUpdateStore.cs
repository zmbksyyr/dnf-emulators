using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>玩家库内 GM 热更新（s9a1_hot_*）表的读写。热路径读快照，GM 网页走写入。</summary>
public static class LocalHotUpdateStore
{
    public const string SellTable = "s9a1_hot_sell_scope";
    public const string UpgradeTable = "s9a1_hot_upgrade_scope";
    public const string EpicTable = "s9a1_hot_epic_rate_override";
    public const string WisdomTable = "s9a1_hot_wisdom_rates";
    public const string LuckyBoxTable = "s9a1_hot_lucky_box_scope";

    private const string LegacySellTable = "s9a1_hot_sell_override";
    private const string LegacyUpgradeTable = "s9a1_hot_upgrade_override";
    private const string LegacyLuckyBoxTable = "s9a1_hot_lucky_box_reward";

    public static LocalHotUpdateSnapshot Load(string database)
    {
        if (!File.Exists(database)) return LocalHotUpdateSnapshot.Empty;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 5
        }.ToString());
        connection.Open();
        return Read(connection, null);
    }

    public static void MigrateLegacy(string database)
    {
        if (!File.Exists(database)) return;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5
        }.ToString());
        connection.Open();
        using var tx = connection.BeginTransaction();
        EnsureSchema(connection, tx);
        if (Exists(connection, tx, LegacySellTable))
        {
            using (var copy = Command(connection, tx, $"INSERT OR IGNORE INTO {SellTable}(scope_type,scope_id,item_id,sell_gold,updated_at) SELECT 'global','',item_id,sell_gold,updated_at FROM {LegacySellTable}")) copy.ExecuteNonQuery();
            using var clear = Command(connection, tx, $"DELETE FROM {LegacySellTable}");
            clear.ExecuteNonQuery();
        }
        if (Exists(connection, tx, LegacyUpgradeTable))
        {
            using (var copy = Command(connection, tx, $"INSERT OR IGNORE INTO {UpgradeTable}(scope_type,scope_id,mode,target_level,success_weight,updated_at) SELECT 'global','',mode,target_level,success_weight,updated_at FROM {LegacyUpgradeTable}")) copy.ExecuteNonQuery();
            using var clear = Command(connection, tx, $"DELETE FROM {LegacyUpgradeTable}");
            clear.ExecuteNonQuery();
        }
        if (Exists(connection, tx, LegacyLuckyBoxTable))
        {
            using (var copy = Command(connection, tx, $"INSERT OR IGNORE INTO {LuckyBoxTable}(scope_type,scope_id,box_item_id,pools_json,updated_at) SELECT 'global','',box_item_id,pools_json,updated_at FROM {LegacyLuckyBoxTable}")) copy.ExecuteNonQuery();
            using var clear = Command(connection, tx, $"DELETE FROM {LegacyLuckyBoxTable}");
            clear.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public static LocalHotUpdateSnapshot Read(SqliteConnection db, SqliteTransaction? tx)
    {
        var sell = ImmutableDictionary.CreateBuilder<LocalHotSellKey, long>();
        var upgrade = ImmutableDictionary.CreateBuilder<LocalHotUpgradeKey, int>();
        var epic = ImmutableDictionary.CreateBuilder<ushort, double>();
        var wisdom = ImmutableDictionary.CreateBuilder<string, LocalHotWisdomRates>();
        var luckyBoxes = ImmutableDictionary.CreateBuilder<LocalHotLuckyBoxKey, LocalHotLuckyBoxOverride>();
        var accounts = ImmutableDictionary.CreateBuilder<ushort, string>();
        if (!Exists(db, tx, SellTable) && !Exists(db, tx, UpgradeTable) && !Exists(db, tx, EpicTable)
            && !Exists(db, tx, WisdomTable) && !Exists(db, tx, LuckyBoxTable))
            return LocalHotUpdateSnapshot.Empty;
        if (Exists(db, tx, SellTable))
        {
            using var cmd = Command(db, tx, $"SELECT scope_type,scope_id,item_id,sell_gold FROM {SellTable}");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(2), gold = reader.GetInt64(3);
                if (id is > 0 and <= uint.MaxValue && gold >= 0 && TryScope(reader.GetString(0), reader.GetString(1), out string scopeType, out string scopeId))
                    sell[new(scopeType, scopeId, (uint)id)] = gold;
            }
        }
        if (Exists(db, tx, UpgradeTable))
        {
            using var cmd = Command(db, tx, $"SELECT scope_type,scope_id,mode,target_level,success_weight FROM {UpgradeTable}");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!TryScope(reader.GetString(0), reader.GetString(1), out string scopeType, out string scopeId)) continue;
                try
                {
                    string mode = LocalHotUpdateRules.NormalizeUpgradeMode(reader.GetString(2));
                    long level = reader.GetInt64(3), weight = reader.GetInt64(4);
                    if (level is < 1 or > 1000) continue;
                    upgrade[new(scopeType, scopeId, mode, (int)level)] = (int)Math.Clamp(weight, 0, LocalHotUpdateRules.UpgradeSuccessBase);
                }
                catch (InvalidDataException) { }
            }
        }
        if (Exists(db, tx, EpicTable))
        {
            using var cmd = Command(db, tx, $"SELECT character_id,multiplier FROM {EpicTable}");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                double multiplier = reader.GetDouble(1);
                if (id is > 0 and <= ushort.MaxValue && multiplier > 0 && multiplier <= 100) epic[(ushort)id] = multiplier;
            }
        }
        if (Exists(db, tx, WisdomTable))
        {
            using var cmd = Command(db, tx, $"SELECT scope_type,scope_id,rates_json FROM {WisdomTable}");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!TryScope(reader.GetString(0), reader.GetString(1), out string scopeType, out string scopeId)) continue;
                try
                {
                    double[]? raw = JsonSerializer.Deserialize<double[]>(reader.GetString(2));
                    if (raw is null) continue;
                    var rates = LocalHotUpdateRules.NormalizeWisdomRates(raw);
                    string key = LocalHotUpdateRules.ScopeKey(scopeType, scopeId);
                    wisdom[key] = new LocalHotWisdomRates(scopeType, scopeId, rates, LocalHotUpdateRules.WisdomThresholds(rates));
                }
                catch (Exception error) when (error is JsonException or InvalidDataException) { }
            }
        }
        if (Exists(db, tx, "s9a1_local_entry_characters"))
        {
            using var cmd = Command(db, tx, "SELECT id,account FROM s9a1_local_entry_characters");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                long id = reader.GetInt64(0);
                if (id is > 0 and <= ushort.MaxValue) accounts[(ushort)id] = reader.GetString(1);
            }
        }
        if (Exists(db, tx, LuckyBoxTable))
        {
            using var cmd = Command(db, tx, $"SELECT scope_type,scope_id,box_item_id,pools_json FROM {LuckyBoxTable}");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (!TryScope(reader.GetString(0), reader.GetString(1), out string scopeType, out string scopeId)) continue;
                long box = reader.GetInt64(2);
                if (box is < 1 or > uint.MaxValue) continue;
                try
                {
                    string raw = reader.GetString(3);
                    string trimmed = raw.TrimStart();
                    List<LuckyPoolDto>? rows;
                    uint[]? grades = null;
                    uint limitedWeight = 0;
                    if (trimmed.StartsWith("["))
                    {
                        // 旧格式：只存奖池数组，限定奖池权重合计即限定概率；载入时转为池内占比 + 独立限定概率。
                        rows = JsonSerializer.Deserialize<List<LuckyPoolDto>>(raw);
                    }
                    else
                    {
                        var dto = JsonSerializer.Deserialize<LuckyBoxDto>(raw);
                        rows = dto?.Pools;
                        if (dto?.Grades is { Length: 4 } g && g.All(x => x <= 100_000) && g.Sum(x => (long)x) == 100_000)
                            grades = g;
                        if (dto?.Limited is >= 1 and <= 100_000) limitedWeight = (uint)dto.Limited.Value;
                    }
                    if (rows is null) continue;
                    var poolMap = ImmutableDictionary.CreateBuilder<int, ImmutableArray<LocalHotLuckyBoxEntry>>();
                    foreach (var row in rows)
                    {
                        if (row.Pool is < 1 or > LocalHotUpdateRules.LuckyBoxPoolCount || row.Entries is null) continue;
                        var valid = row.Entries
                            .Where(entry => entry.ItemId != 0 && entry.Count is >= 1 and <= 1_000_000 && entry.Weight <= 100_000)
                            .ToList();
                        if (valid.Count is < 1 or > 512) continue;
                        if (row.Pool == 5)
                        {
                            long total = valid.Sum(entry => (long)entry.Weight);
                            if (total <= 0) continue;
                            long[] shares = valid.Select(entry => (long)entry.Weight).ToArray();
                            if (grades is null && limitedWeight == 0)
                            {
                                // 旧格式限定奖池：权重合计就是限定概率
                                if (total > 100_000) continue;
                                limitedWeight = (uint)total;
                                shares = LocalHotUpdateRules.ScaleWeights(shares, 100_000).Select(x => (long)x).ToArray();
                            }
                            else if (total != 100_000)
                            {
                                shares = LocalHotUpdateRules.ScaleWeights(shares, 100_000).Select(x => (long)x).ToArray();
                            }
                            for (int i = 0; i < valid.Count; i++)
                                valid[i] = valid[i] with { Weight = (uint)shares[i] };
                        }
                        poolMap[row.Pool] = valid.Select(entry => new LocalHotLuckyBoxEntry(entry.ItemId, entry.Count, entry.Weight)).ToImmutableArray();
                    }
                    if (poolMap.Count > 0)
                        luckyBoxes[new(scopeType, scopeId, (uint)box)] = new LocalHotLuckyBoxOverride(
                            poolMap.ToImmutable(), grades is null ? default : grades.ToImmutableArray(), limitedWeight);
                }
                catch (Exception error) when (error is JsonException or InvalidDataException) { }
            }
        }
        return new LocalHotUpdateSnapshot
        {
            SellPrices = sell.ToImmutable(),
            UpgradeSuccess = upgrade.ToImmutable(),
            EpicMultipliers = epic.ToImmutable(),
            WisdomRates = wisdom.ToImmutable(),
            LuckyBoxes = luckyBoxes.ToImmutable(),
            AccountOfCharacter = accounts.ToImmutable()
        };
    }

    private static bool TryScope(string? rawType, string? rawId, out string scopeType, out string scopeId)
    {
        scopeType = (rawType ?? "").Trim().ToLowerInvariant();
        scopeId = (rawId ?? "").Trim();
        if (scopeType is not ("global" or "account" or "character")) return false;
        if (scopeType == "global") { scopeId = ""; return true; }
        return scopeId.Length is > 0 and <= 64;
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql)
    {
        var cmd = db.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static bool Exists(SqliteConnection db, SqliteTransaction? tx, string table)
    {
        using var cmd = Command(db, tx, "SELECT 1 FROM sqlite_master WHERE type='table' AND name=@p0");
        cmd.Parameters.AddWithValue("@p0", table);
        return cmd.ExecuteScalar() is not null;
    }

    public static void EnsureSchema(SqliteConnection db, SqliteTransaction tx)
    {
        using var cmd = Command(db, tx, $"""
            CREATE TABLE IF NOT EXISTS {SellTable}(
                scope_type TEXT NOT NULL,scope_id TEXT NOT NULL,item_id INTEGER NOT NULL,sell_gold INTEGER NOT NULL CHECK(sell_gold >= 0),
                updated_at INTEGER NOT NULL,PRIMARY KEY(scope_type,scope_id,item_id));
            CREATE TABLE IF NOT EXISTS {UpgradeTable}(
                scope_type TEXT NOT NULL,scope_id TEXT NOT NULL,mode TEXT NOT NULL,target_level INTEGER NOT NULL,
                success_weight INTEGER NOT NULL CHECK(success_weight >= 0 AND success_weight <= 100000),
                updated_at INTEGER NOT NULL,PRIMARY KEY(scope_type,scope_id,mode,target_level));
            CREATE TABLE IF NOT EXISTS {EpicTable}(
                character_id INTEGER PRIMARY KEY,multiplier REAL NOT NULL CHECK(multiplier > 0 AND multiplier <= 100),updated_at INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS {WisdomTable}(
                scope_type TEXT NOT NULL,scope_id TEXT NOT NULL,rates_json TEXT NOT NULL,updated_at INTEGER NOT NULL,PRIMARY KEY(scope_type,scope_id));
            CREATE TABLE IF NOT EXISTS {LuckyBoxTable}(
                scope_type TEXT NOT NULL,scope_id TEXT NOT NULL,box_item_id INTEGER NOT NULL,pools_json TEXT NOT NULL,
                updated_at INTEGER NOT NULL,PRIMARY KEY(scope_type,scope_id,box_item_id));
            """);
        cmd.ExecuteNonQuery();
    }

    public static void SetSell(SqliteConnection db, SqliteTransaction tx, string scopeType, string scopeId, uint itemId, long sellGold)
    {
        EnsureSchema(db, tx);
        using var cmd = Command(db, tx, $"""
            INSERT INTO {SellTable}(scope_type,scope_id,item_id,sell_gold,updated_at) VALUES(@p0,@p1,@p2,@p3,@p4)
            ON CONFLICT(scope_type,scope_id,item_id) DO UPDATE SET sell_gold=excluded.sell_gold,updated_at=excluded.updated_at
            """);
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId);
        cmd.Parameters.AddWithValue("@p2", itemId);
        cmd.Parameters.AddWithValue("@p3", sellGold);
        cmd.Parameters.AddWithValue("@p4", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public static void ClearSell(SqliteConnection db, SqliteTransaction tx, string? scopeType, string? scopeId, uint itemId)
    {
        EnsureSchema(db, tx);
        if (scopeType is null)
        {
            using var all = Command(db, tx, $"DELETE FROM {SellTable}");
            all.ExecuteNonQuery();
            return;
        }
        if (itemId == 0)
        {
            using var scope = Command(db, tx, $"DELETE FROM {SellTable} WHERE scope_type=@p0 AND scope_id=@p1");
            scope.Parameters.AddWithValue("@p0", scopeType);
            scope.Parameters.AddWithValue("@p1", scopeId ?? "");
            scope.ExecuteNonQuery();
            return;
        }
        using var cmd = Command(db, tx, $"DELETE FROM {SellTable} WHERE scope_type=@p0 AND scope_id=@p1 AND item_id=@p2");
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId ?? "");
        cmd.Parameters.AddWithValue("@p2", itemId);
        cmd.ExecuteNonQuery();
    }

    public static void SetUpgrade(SqliteConnection db, SqliteTransaction tx, string scopeType, string scopeId, string mode, int level, int successWeight)
    {
        EnsureSchema(db, tx);
        using var cmd = Command(db, tx, $"""
            INSERT INTO {UpgradeTable}(scope_type,scope_id,mode,target_level,success_weight,updated_at) VALUES(@p0,@p1,@p2,@p3,@p4,@p5)
            ON CONFLICT(scope_type,scope_id,mode,target_level) DO UPDATE SET success_weight=excluded.success_weight,updated_at=excluded.updated_at
            """);
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId);
        cmd.Parameters.AddWithValue("@p2", mode);
        cmd.Parameters.AddWithValue("@p3", level);
        cmd.Parameters.AddWithValue("@p4", successWeight);
        cmd.Parameters.AddWithValue("@p5", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public static void ClearUpgrade(SqliteConnection db, SqliteTransaction tx, string? scopeType, string? scopeId, string? mode, int level)
    {
        EnsureSchema(db, tx);
        if (scopeType is null)
        {
            using var all = Command(db, tx, $"DELETE FROM {UpgradeTable}");
            all.ExecuteNonQuery();
            return;
        }
        if (mode is null)
        {
            using var scope = Command(db, tx, $"DELETE FROM {UpgradeTable} WHERE scope_type=@p0 AND scope_id=@p1");
            scope.Parameters.AddWithValue("@p0", scopeType);
            scope.Parameters.AddWithValue("@p1", scopeId ?? "");
            scope.ExecuteNonQuery();
            return;
        }
        if (level < 1)
        {
            using var byMode = Command(db, tx, $"DELETE FROM {UpgradeTable} WHERE scope_type=@p0 AND scope_id=@p1 AND mode=@p2");
            byMode.Parameters.AddWithValue("@p0", scopeType);
            byMode.Parameters.AddWithValue("@p1", scopeId ?? "");
            byMode.Parameters.AddWithValue("@p2", mode);
            byMode.ExecuteNonQuery();
            return;
        }
        using var cmd = Command(db, tx, $"DELETE FROM {UpgradeTable} WHERE scope_type=@p0 AND scope_id=@p1 AND mode=@p2 AND target_level=@p3");
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId ?? "");
        cmd.Parameters.AddWithValue("@p2", mode);
        cmd.Parameters.AddWithValue("@p3", level);
        cmd.ExecuteNonQuery();
    }

    public static void SetEpic(SqliteConnection db, SqliteTransaction tx, ushort characterId, double multiplier)
    {
        EnsureSchema(db, tx);
        using var cmd = Command(db, tx, $"""
            INSERT INTO {EpicTable}(character_id,multiplier,updated_at) VALUES(@p0,@p1,@p2)
            ON CONFLICT(character_id) DO UPDATE SET multiplier=excluded.multiplier,updated_at=excluded.updated_at
            """);
        cmd.Parameters.AddWithValue("@p0", characterId);
        cmd.Parameters.AddWithValue("@p1", multiplier);
        cmd.Parameters.AddWithValue("@p2", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public static void ClearEpic(SqliteConnection db, SqliteTransaction tx, ushort characterId)
    {
        EnsureSchema(db, tx);
        if (characterId == 0)
        {
            using var all = Command(db, tx, $"DELETE FROM {EpicTable}");
            all.ExecuteNonQuery();
            return;
        }
        using var cmd = Command(db, tx, $"DELETE FROM {EpicTable} WHERE character_id=@p0");
        cmd.Parameters.AddWithValue("@p0", characterId);
        cmd.ExecuteNonQuery();
    }

    public static void SetWisdomRates(SqliteConnection db, SqliteTransaction tx, string scopeType, string scopeId, string ratesJson)
    {
        EnsureSchema(db, tx);
        using var cmd = Command(db, tx, $"""
            INSERT INTO {WisdomTable}(scope_type,scope_id,rates_json,updated_at) VALUES(@p0,@p1,@p2,@p3)
            ON CONFLICT(scope_type,scope_id) DO UPDATE SET rates_json=excluded.rates_json,updated_at=excluded.updated_at
            """);
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId);
        cmd.Parameters.AddWithValue("@p2", ratesJson);
        cmd.Parameters.AddWithValue("@p3", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public static void ClearWisdomRates(SqliteConnection db, SqliteTransaction tx, string? scopeType, string? scopeId)
    {
        EnsureSchema(db, tx);
        if (string.IsNullOrWhiteSpace(scopeType) && string.IsNullOrWhiteSpace(scopeId))
        {
            using var all = Command(db, tx, $"DELETE FROM {WisdomTable}");
            all.ExecuteNonQuery();
            return;
        }
        if (string.IsNullOrWhiteSpace(scopeId))
        {
            using var byType = Command(db, tx, $"DELETE FROM {WisdomTable} WHERE scope_type=@p0");
            byType.Parameters.AddWithValue("@p0", scopeType);
            byType.ExecuteNonQuery();
            return;
        }
        using var cmd = Command(db, tx, $"DELETE FROM {WisdomTable} WHERE scope_type=@p0 AND scope_id=@p1");
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId);
        cmd.ExecuteNonQuery();
    }

    public static void SetLuckyBox(SqliteConnection db, SqliteTransaction tx, string scopeType, string scopeId, uint boxItemId, LocalHotLuckyBoxOverride value)
    {
        EnsureSchema(db, tx);
        var rows = value.Pools.OrderBy(pair => pair.Key)
            .Select(pair => new LuckyPoolDto(pair.Key, pair.Value.Select(entry => new LuckyEntryDto(entry.ItemId, entry.Count, entry.Weight)).ToList()))
            .ToList();
        var dto = new LuckyBoxDto(
            rows,
            value.GradeWeights.IsDefaultOrEmpty ? null : value.GradeWeights.ToArray(),
            value.LimitedWeight == 0 ? null : (long)value.LimitedWeight);
        string json = JsonSerializer.Serialize(dto);
        using var cmd = Command(db, tx, $"""
            INSERT INTO {LuckyBoxTable}(scope_type,scope_id,box_item_id,pools_json,updated_at) VALUES(@p0,@p1,@p2,@p3,@p4)
            ON CONFLICT(scope_type,scope_id,box_item_id) DO UPDATE SET pools_json=excluded.pools_json,updated_at=excluded.updated_at
            """);
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId);
        cmd.Parameters.AddWithValue("@p2", boxItemId);
        cmd.Parameters.AddWithValue("@p3", json);
        cmd.Parameters.AddWithValue("@p4", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        cmd.ExecuteNonQuery();
    }

    public static void ClearLuckyBox(SqliteConnection db, SqliteTransaction tx, string? scopeType, string? scopeId, uint boxItemId)
    {
        EnsureSchema(db, tx);
        if (scopeType is null)
        {
            using var all = Command(db, tx, $"DELETE FROM {LuckyBoxTable}");
            all.ExecuteNonQuery();
            return;
        }
        if (boxItemId == 0)
        {
            using var scope = Command(db, tx, $"DELETE FROM {LuckyBoxTable} WHERE scope_type=@p0 AND scope_id=@p1");
            scope.Parameters.AddWithValue("@p0", scopeType);
            scope.Parameters.AddWithValue("@p1", scopeId ?? "");
            scope.ExecuteNonQuery();
            return;
        }
        using var cmd = Command(db, tx, $"DELETE FROM {LuckyBoxTable} WHERE scope_type=@p0 AND scope_id=@p1 AND box_item_id=@p2");
        cmd.Parameters.AddWithValue("@p0", scopeType);
        cmd.Parameters.AddWithValue("@p1", scopeId ?? "");
        cmd.Parameters.AddWithValue("@p2", boxItemId);
        cmd.ExecuteNonQuery();
    }

    private sealed record LuckyBoxDto(List<LuckyPoolDto>? Pools, uint[]? Grades, long? Limited);
    private sealed record LuckyPoolDto(int Pool, List<LuckyEntryDto>? Entries);
    private sealed record LuckyEntryDto(uint ItemId, uint Count, uint Weight);
}
