using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

/// <summary>一条拾取奖励规则：某种品级拾取后奖励若干点券和/或一种道具若干数量。</summary>
public sealed record GmPickupRewardRule(int Rarity, long Cera, uint ItemId, uint ItemCount);

/// <summary>拾取播报配置。</summary>
public sealed record GmPickupSettings(bool Enabled, bool ItemLink, bool Unique, bool Epic, bool Legend, bool Myth, string Template)
{
    public GmPickupRewardRule[] Rewards { get; init; } = [];
    public const string DefaultTemplate = "恭喜玩家 {player} 在副本 [{dungeon}·{difficulty}] 中获得 [{item}]";
    public static GmPickupSettings Default { get; } = new(false, true, false, true, true, true, DefaultTemplate);

    // 100 服品级：0 普通 1 高级 2 稀有 3 神器 4 史诗 5 勇者 6 传说 7 神话。
    public bool Allows(int rarity) => rarity switch
    {
        3 => Unique,
        4 or 5 => Epic,
        6 => Legend,
        7 => Myth,
        _ => false
    };
}

/// <summary>一次地面拾取事件流水（装备类才写入 s9a1_pickup_events）。</summary>
public sealed record GmPickupEventRecord(DateTimeOffset Time, string Account, ushort Character, string CharacterName, uint Dungeon,
    string DungeonName, byte Difficulty, uint ItemId, string ItemName, int Rarity, bool IsEquipment, bool Broadcast, bool Linked, string Text);

/// <summary>事件记录查询结果：通关/未通关来自 s9a1_clear_records，拾取来自 s9a1_pickup_events。</summary>
public sealed record GmEventRecord(long Id, string Kind, DateTimeOffset Time, string Account, ushort Character, string CharacterName,
    uint Dungeon, string DungeonName, byte Difficulty, uint ItemId, string ItemName, int Rarity, uint ElapsedMilliseconds,
    bool Broadcast, bool Abandoned, bool Linked);

public sealed record GmEventQuery(string Type = "all", string Dungeon = "", string Account = "", string Character = "", string Item = "",
    int[]? Rarities = null, bool BroadcastOnly = false, int Offset = 0, int Limit = 30);

public sealed partial class GmOperationsStore
{
    private GmPickupSettings? pickupSettings;

    public GmPickupSettings PickupSettings()
    {
        lock (gate) if (pickupSettings is { } known) return known;
        using var db = Open();
        using var command = Command(db, "SELECT value FROM s9a1_pickup_settings WHERE id=1");
        var value = command.ExecuteScalar() is string text
            ? JsonSerializer.Deserialize<GmPickupSettings>(text, Json) ?? GmPickupSettings.Default
            : GmPickupSettings.Default;
        lock (gate) return pickupSettings = value;
    }

    public void SavePickupSettings(GmPickupSettings value)
    {
        using var db = Open();
        Execute(db, "INSERT INTO s9a1_pickup_settings VALUES(1,@p0) ON CONFLICT(id) DO UPDATE SET value=excluded.value",
            JsonSerializer.Serialize(value, Json));
        lock (gate) pickupSettings = value;
    }

    private const int MaximumPickupEvents = 50000;
    private int pickupEventWrites;
    private readonly object pickupGate = new();
    private bool pickupsPrepared;
    internal static string PickupPath(string players) => SqliteWindowsLoader.DatabasePath(Path.GetFullPath(players) + ".pickups.db");

    // 高频流水和主库的写锁、初始化锁独立。这里不连接玩家库，也不写奖励或播报配置。
    private SqliteConnection OpenPickups()
    {
        SqliteWindowsLoader.Register();
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = PickupPath(database), Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            db.Open();
            lock (pickupGate)
            {
                if (pickupsPrepared) return db;
                Execute(db, "PRAGMA journal_mode=WAL;" + PickupSchema);
                pickupsPrepared = true;
            }
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    public void AddPickupEvent(GmPickupEventRecord value)
    {
        using var db = OpenPickups();
        Execute(db, """
            INSERT INTO s9a1_pickup_events(at,account,character_id,character_name,dungeon,dungeon_name,difficulty,item,item_name,rarity,
              is_equipment,broadcast,linked,text) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6,@p7,@p8,@p9,@p10,@p11,@p12,@p13)
            """,
            value.Time.ToUnixTimeMilliseconds(),
            value.Account,
            value.Character,
            value.CharacterName,
            value.Dungeon,
            value.DungeonName,
            value.Difficulty,
            value.ItemId,
            value.ItemName,
            value.Rarity,
            value.IsEquipment ? 1 : 0,
            value.Broadcast ? 1 : 0,
            value.Linked ? 1 : 0,
            value.Text);
        if (Interlocked.Increment(ref pickupEventWrites) % 256 == 0) PrunePickupEvents(db);
    }

    private void PrunePickupEvents(SqliteConnection db)
    {
        Execute(db, "DELETE FROM s9a1_pickup_events WHERE at < @p0", DateTimeOffset.UtcNow.AddDays(-90).ToUnixTimeMilliseconds());
        Execute(db, "DELETE FROM s9a1_pickup_events WHERE id IN (SELECT id FROM s9a1_pickup_events ORDER BY id DESC LIMIT -1 OFFSET @p0)",
            MaximumPickupEvents);
    }

    public (int Total, GmEventRecord[] Items) EventRecords(GmEventQuery query)
    {
        // 两个文件各自分配自增编号。旧记录保留正号，新记录用负号区分，同毫秒先列新写入的记录。
        const string source = """
            SELECT 'clear' AS kind,id,cleared AS at,account,character_id,name AS character_name,dungeon,dungeon_name,difficulty,
                   0 AS item,'' AS item_name,0 AS rarity,elapsed_ms AS duration_ms,broadcast,abandoned,0 AS linked
              FROM s9a1_clear_records
            UNION ALL
            SELECT 'pickup',id,at,account,character_id,character_name,dungeon,dungeon_name,difficulty,
                   item,item_name,rarity,0,broadcast,0,linked
              FROM main.s9a1_pickup_events
            UNION ALL
            SELECT 'pickup',-id,at,account,character_id,character_name,dungeon,dungeon_name,difficulty,
                   item,item_name,rarity,0,broadcast,0,linked
              FROM pickup_log.s9a1_pickup_events
            """;
        var parts = new List<string>();
        var values = new List<object?>();
        void Add(string sql, object value)
        {
            parts.Add(sql.Replace("?", "@p" + values.Count));
            values.Add(value);
        }
        if (query.Type == "clear") parts.Add("kind='clear' AND abandoned=0");
        else if (query.Type == "incomplete") parts.Add("kind='clear' AND abandoned=1");
        else if (query.Type == "pickup") parts.Add("kind='pickup'");
        if (!string.IsNullOrWhiteSpace(query.Dungeon)) Add("instr(lower(dungeon_name),?)>0", query.Dungeon.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(query.Account)) Add("instr(lower(account),?)>0", query.Account.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(query.Character)) Add("instr(lower(character_name),?)>0", query.Character.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(query.Item)) Add("instr(lower(item_name),?)>0", query.Item.Trim().ToLowerInvariant());
        if (query.Rarities is { Length: > 0 } rarities)
        {
            parts.Add("kind='pickup' AND rarity IN (SELECT value FROM json_each(@p" + values.Count + "))");
            values.Add(JsonSerializer.Serialize(rarities));
        }
        if (query.BroadcastOnly) parts.Add("broadcast=1");
        string where = parts.Count == 0 ? "" : " WHERE " + string.Join(" AND ", parts);
        using var db = Open();
        using var hot = OpenPickups();
        Execute(db, "ATTACH DATABASE @p0 AS pickup_log", PickupPath(database));
        PruneLegacyPickupEvents(db);
        using var snapshot = db.BeginTransaction(deferred: true);
        using (var count = Command(db, "SELECT count(*) FROM (" + source + ")" + where, values.ToArray()))
        {
            count.Transaction = snapshot;
            int total = Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture);
            int at = values.Count;
            string sql = "SELECT kind,id,at,account,character_id,character_name,dungeon,dungeon_name,difficulty,item,item_name,rarity,"
                + "duration_ms,broadcast,abandoned,linked FROM (" + source + ")" + where
                + " ORDER BY at DESC, kind, (id<0) DESC, abs(id) DESC LIMIT @p" + at + " OFFSET @p" + (at + 1);
            values.Add(query.Limit);
            values.Add(query.Offset);
            using var command = Command(db, sql, values.ToArray());
            command.Transaction = snapshot;
            using var reader = command.ExecuteReader();
            var rows = new List<GmEventRecord>();
            while (reader.Read())
            {
                rows.Add(new GmEventRecord(
                    reader.GetInt64(1),
                    reader.GetString(0),
                    Time(reader.GetInt64(2)),
                    reader.GetString(3),
                    checked((ushort)reader.GetInt64(4)),
                    reader.GetString(5),
                    checked((uint)reader.GetInt64(6)),
                    reader.GetString(7),
                    checked((byte)reader.GetInt64(8)),
                    checked((uint)reader.GetInt64(9)),
                    reader.GetString(10),
                    reader.GetInt32(11),
                    checked((uint)reader.GetInt64(12)),
                    reader.GetInt64(13) != 0,
                    reader.GetInt64(14) != 0,
                    reader.GetInt64(15) != 0));
            }
            return (total, rows.ToArray());
        }
    }

    // 旧流水只在 GM 查历史时清理，绝不让第 256 次拾取重新排队等玩家库。
    // 新流水先占用保留额度，旧流水继续按旧版的 90 天、共 5 万条上限清理。
    private static void PruneLegacyPickupEvents(SqliteConnection db)
    {
        using var exists = Command(db, "SELECT 1 FROM main.s9a1_pickup_events LIMIT 1");
        if (exists.ExecuteScalar() is null) return;
        // 初次升级后仅查看历史不能触发清理，等新库达到原来的 256 次追加周期。
        using var cycle = Command(db, "SELECT 1 FROM pickup_log.sqlite_sequence WHERE name='s9a1_pickup_events' AND seq>=256");
        if (cycle.ExecuteScalar() is null) return;
        using var size = Command(db, "SELECT count(*) FROM pickup_log.s9a1_pickup_events");
        long remaining = Math.Max(0, MaximumPickupEvents - (long)size.ExecuteScalar()!);
        long cutoff = DateTimeOffset.UtcNow.AddDays(-90).ToUnixTimeMilliseconds();
        const string expired = """
            FROM main.s9a1_pickup_events WHERE at < @p0 OR id IN
              (SELECT id FROM main.s9a1_pickup_events WHERE at >= @p0 ORDER BY id DESC LIMIT -1 OFFSET @p1)
            """;
        using var check = Command(db, "SELECT 1 " + expired + " LIMIT 1", cutoff, remaining);
        if (check.ExecuteScalar() is not null) Execute(db, "DELETE " + expired, cutoff, remaining);
    }
}
