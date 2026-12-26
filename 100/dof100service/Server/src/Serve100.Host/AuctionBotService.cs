using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Host;

/// <summary>拍卖行机器人配置（字段名与 GM 前端 JSON 一致，缺省值即 90 版出厂配置）。</summary>
public sealed class AuctionBotConfig
{
    public bool Enabled { get; set; }
    public bool DryRun { get; set; } = true;
    public int IntervalSeconds { get; set; } = 600;
    public int ListingHours { get; set; } = 48;
    public int MaxRestockPerTick { get; set; } = 50;
    public bool RecycleEnabled { get; set; }
    public int RecycleScanLimit { get; set; } = 200;
    public int MaxRecyclePerTick { get; set; } = 20;
    public double SaleUpPercent { get; set; } = 1.2;
    public double DailyUpPercent { get; set; } = 5;
    public double RecycleDownPercent { get; set; } = 3;
    public double PriceMultMin { get; set; } = 0.6;
    public double PriceMultMax { get; set; } = 2.0;

    public const double PriceFloor = 0.6;

    public AuctionBotConfig Normalize()
    {
        var d = new AuctionBotConfig();
        var c = new AuctionBotConfig
        {
            Enabled = Enabled,
            DryRun = DryRun,
            IntervalSeconds = IntervalSeconds,
            ListingHours = ListingHours,
            MaxRestockPerTick = MaxRestockPerTick,
            RecycleEnabled = RecycleEnabled,
            RecycleScanLimit = RecycleScanLimit,
            MaxRecyclePerTick = MaxRecyclePerTick,
            SaleUpPercent = SaleUpPercent,
            DailyUpPercent = DailyUpPercent,
            RecycleDownPercent = RecycleDownPercent,
            PriceMultMin = PriceMultMin,
            PriceMultMax = PriceMultMax,
        };
        if (c.IntervalSeconds < 30) c.IntervalSeconds = 30;
        if (c.IntervalSeconds > 86400) c.IntervalSeconds = 86400;
        if (c.ListingHours <= 0) c.ListingHours = d.ListingHours;
        if (c.ListingHours > 24 * 30) c.ListingHours = 24 * 30;
        c.MaxRestockPerTick = Math.Clamp(c.MaxRestockPerTick, 0, 500);
        if (c.RecycleScanLimit <= 0) c.RecycleScanLimit = d.RecycleScanLimit;
        if (c.RecycleScanLimit > 5000) c.RecycleScanLimit = 5000;
        c.MaxRecyclePerTick = Math.Clamp(c.MaxRecyclePerTick, 0, 200);
        if (double.IsNaN(c.SaleUpPercent) || c.SaleUpPercent < 0 || c.SaleUpPercent > 100) c.SaleUpPercent = d.SaleUpPercent;
        if (double.IsNaN(c.DailyUpPercent) || c.DailyUpPercent < 0 || c.DailyUpPercent > 100) c.DailyUpPercent = d.DailyUpPercent;
        if (double.IsNaN(c.RecycleDownPercent) || c.RecycleDownPercent < 0 || c.RecycleDownPercent > 100) c.RecycleDownPercent = d.RecycleDownPercent;
        if (double.IsNaN(c.PriceMultMin) || c.PriceMultMin <= 0 || c.PriceMultMin > 1) c.PriceMultMin = d.PriceMultMin;
        if (double.IsNaN(c.PriceMultMax) || c.PriceMultMax < 1) c.PriceMultMax = d.PriceMultMax;
        if (c.PriceMultMin < PriceFloor) c.PriceMultMin = PriceFloor;
        if (c.PriceMultMax < c.PriceMultMin) c.PriceMultMax = c.PriceMultMin;
        return c;
    }
}

/// <summary>补货清单的一行（同一道具可以有多行，用不同的每件数量区分规格）。</summary>
public sealed class AuctionBotItemConfig
{
    public long ItemId { get; set; }
    public int TargetCount { get; set; }
    public int BatchSize { get; set; }
    public int DailyQuota { get; set; }
    public double UnsoldFallbackPercent { get; set; } = 5;
    public long ReferencePrice { get; set; }
}

/// <summary>GM 页面显示的清单行：配置 + 当前统计。</summary>
public sealed class AuctionBotItemView
{
    public long ItemId { get; set; }
    public string Name { get; set; } = "";
    public string Kind { get; set; } = "stackable";
    public int TargetCount { get; set; }
    public int BatchSize { get; set; }
    public int DailyQuota { get; set; }
    public double UnsoldFallbackPercent { get; set; }
    public long ReferencePrice { get; set; }
    public double Multiplier { get; set; } = 1;
    public long CurrentPrice { get; set; }
    public int ActiveBotCount { get; set; }
    public int ActiveMarketCount { get; set; }
    public long ActiveUnits { get; set; }
    public long ListedToday { get; set; }
    public long SoldToday { get; set; }
    public long RemainingQuota { get; set; } = -1;
}

public sealed class AuctionBotSummary
{
    public int BotListings { get; set; }
    public int TotalListings { get; set; }
    public string LastRun { get; set; } = "";
}

public sealed class AuctionBotState
{
    public AuctionBotConfig Config { get; set; } = new();
    public List<AuctionBotItemView> Items { get; set; } = [];
    public AuctionBotSummary Summary { get; set; } = new();
    public List<string> Logs { get; set; } = [];
}

public sealed record AuctionBotTickResult(int Restocked, int Skipped, int Recycled, int Swept, bool DryRun, string Message);

/// <summary>
/// 拍卖行机器人（90 版移植到 100）：自动补货、回收低价一口价玩家挂牌、成交涨价与次日未售完降价。
/// 挂牌直接写入 s9a1_auction_listing（卖家为保留账号 system_auction_bot），与玩家挂牌共用搜索与购买。
/// </summary>
public sealed class AuctionBotService : BackgroundService
{
    public static AuctionBotService? Instance { get; private set; }
    private const int MaxLogs = 80;
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan TickDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);

    private readonly string _database;
    private readonly LocalPvfItemTemplates _items;
    private readonly SqliteStateStore _store;
    private readonly ILocalCommerceCatalog? _commerce;
    private readonly ILogger<AuctionBotService> _log;
    private readonly SemaphoreSlim _initGate = new(1, 1);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _logSync = new();
    private readonly List<string> _logs = [];
    private DateTime _lastTick = DateTime.MinValue;
    private bool _ready;
    private bool _kick;

    public AuctionBotService(string database, LocalPvfItemTemplates items, SqliteStateStore store,
        ILocalCommerceCatalog? commerce, ILogger<AuctionBotService> log)
    {
        _database = Path.GetFullPath(database);
        _items = items;
        _store = store;
        _commerce = commerce;
        _log = log;
        Instance = this;
    }

    public void Kick() => _kick = true;

    private void AppendLog(string text)
    {
        string line = DateTimeOffset.UtcNow.ToOffset(ChinaOffset).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + text;
        lock (_logSync)
        {
            _logs.Add(line);
            if (_logs.Count > MaxLogs) _logs.RemoveRange(0, _logs.Count - MaxLogs);
        }
        _log.LogInformation("AuctionBot {Message}", text);
    }

    private List<string> SnapshotLogs()
    {
        lock (_logSync) return [.. _logs];
    }

    private static string DayString(DateTimeOffset now)
    {
        var local = now.ToOffset(ChinaOffset);
        return local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private async Task EnsureReadyAsync(CancellationToken token)
    {
        if (_ready) return;
        await _initGate.WaitAsync(token);
        try
        {
            if (_ready) return;
            await _store.EnsureAuctionBotSellerAsync(token);
            using var db = _store.OpenAuxiliaryConnection();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS s9a1_auction_bot_config(
                    name TEXT PRIMARY KEY, config_json TEXT NOT NULL, updated_at INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_auction_bot_items(
                    item_id INTEGER NOT NULL, batch_size INTEGER NOT NULL, target_count INTEGER NOT NULL,
                    daily_quota INTEGER NOT NULL DEFAULT 0, unsold_fallback_percent REAL NOT NULL DEFAULT 0,
                    reference_price INTEGER NOT NULL DEFAULT 0, updated_at INTEGER NOT NULL,
                    PRIMARY KEY(item_id,batch_size));
                CREATE TABLE IF NOT EXISTS s9a1_auction_bot_price(
                    item_id INTEGER PRIMARY KEY, multiplier REAL NOT NULL, updated_at INTEGER NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_auction_bot_daily(
                    day TEXT NOT NULL, item_id INTEGER NOT NULL, listed INTEGER NOT NULL DEFAULT 0,
                    listed_tx INTEGER NOT NULL DEFAULT 0, sold INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY(day,item_id));
                CREATE TABLE IF NOT EXISTS s9a1_auction_bot_flags(name TEXT PRIMARY KEY, value TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS s9a1_auction_bot_sales(
                    id INTEGER PRIMARY KEY AUTOINCREMENT, template INTEGER NOT NULL, quantity INTEGER NOT NULL,
                    paid INTEGER NOT NULL, at INTEGER NOT NULL, processed INTEGER NOT NULL DEFAULT 0);
                """;
            cmd.ExecuteNonQuery();
            CleanupLegacyBotEquipmentListings(db, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _ready = true;
        }
        finally
        {
            _initGate.Release();
        }
    }

    private static void CleanupLegacyBotEquipmentListings(SqliteConnection db, long now)
    {
        if (QueryString(db, "SELECT value FROM s9a1_auction_bot_flags WHERE name='equipment_sealed_v2'") is not null) return;
        var remove = new List<long>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id,item FROM s9a1_auction_listing
                WHERE seller=(SELECT id FROM s9a1_local_entry_characters WHERE account=$account)
                """;
            cmd.Parameters.AddWithValue("$account", SqliteStateStore.AuctionBotAccount);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                try
                {
                    var item = JsonSerializer.Deserialize<LocalItemAsset>(reader.GetString(1));
                    if (item is not null && item.Template.Kind != LocalItemKind.Stackable) remove.Add(reader.GetInt64(0));
                }
                catch (JsonException) { }
            }
        }
        foreach (long id in remove)
        {
            using var del = db.CreateCommand();
            del.CommandText = "DELETE FROM s9a1_auction_listing WHERE id=$id";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }
        SetFlag(db, "equipment_sealed_v2", now.ToString(CultureInfo.InvariantCulture));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await EnsureReadyAsync(stoppingToken); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _log.LogWarning(error, "AuctionBotInitFailed");
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TickDelay, stoppingToken);
                bool kick = _kick;
                _kick = false;
                var config = await LoadConfigSnapshotAsync(stoppingToken);
                if (!config.Enabled) continue;
                if (!kick && _lastTick != DateTime.MinValue && DateTime.UtcNow - _lastTick < TimeSpan.FromSeconds(config.IntervalSeconds)) continue;
                await RunTickAsync(false, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                _log.LogWarning(error, "AuctionBotLoopFailed");
            }
        }
    }

    private async Task<AuctionBotConfig> LoadConfigSnapshotAsync(CancellationToken token)
    {
        await EnsureReadyAsync(token);
        using var db = _store.OpenAuxiliaryConnection();
        return LoadConfig(db);
    }

    private static AuctionBotConfig LoadConfig(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT config_json FROM s9a1_auction_bot_config WHERE name='default'";
        if (cmd.ExecuteScalar() is not string raw) return new AuctionBotConfig();
        try { return (JsonSerializer.Deserialize<AuctionBotConfig>(raw, JsonOpts) ?? new AuctionBotConfig()).Normalize(); }
        catch (JsonException) { return new AuctionBotConfig(); }
    }

    private static List<AuctionBotItemConfig> LoadItems(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT item_id,batch_size,target_count,daily_quota,unsold_fallback_percent,reference_price
            FROM s9a1_auction_bot_items ORDER BY item_id,batch_size
            """;
        var list = new List<AuctionBotItemConfig>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(new AuctionBotItemConfig
            {
                ItemId = reader.GetInt64(0),
                BatchSize = reader.GetInt32(1),
                TargetCount = reader.GetInt32(2),
                DailyQuota = reader.GetInt32(3),
                UnsoldFallbackPercent = reader.GetDouble(4),
                ReferencePrice = reader.GetInt64(5),
            });
        return list;
    }

    private static double GetMultiplier(SqliteConnection db, long itemId)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT multiplier FROM s9a1_auction_bot_price WHERE item_id=$item";
        cmd.Parameters.AddWithValue("$item", itemId);
        if (cmd.ExecuteScalar() is double value && value > 0 && !double.IsNaN(value) && !double.IsInfinity(value)) return value;
        return 1;
    }

    private static double AdjustMultiplier(SqliteConnection db, long itemId, double factor, AuctionBotConfig config, long now)
    {
        double current = GetMultiplier(db, itemId);
        double next = current * factor;
        if (double.IsNaN(next) || double.IsInfinity(next) || next <= 0) next = current;
        if (next < config.PriceMultMin) next = config.PriceMultMin;
        if (next > config.PriceMultMax) next = config.PriceMultMax;
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO s9a1_auction_bot_price(item_id,multiplier,updated_at) VALUES($item,$mult,$now)
            ON CONFLICT(item_id) DO UPDATE SET multiplier=excluded.multiplier,updated_at=excluded.updated_at
            """;
        cmd.Parameters.AddWithValue("$item", itemId);
        cmd.Parameters.AddWithValue("$mult", next);
        cmd.Parameters.AddWithValue("$now", now);
        cmd.ExecuteNonQuery();
        return next;
    }

    private long CurrentPrice(AuctionBotItemConfig item, AuctionBotConfig config, double multiplier)
    {
        if (item.ReferencePrice <= 0) return 0;
        if (double.IsNaN(multiplier) || multiplier <= 0) multiplier = 1;
        if (multiplier < config.PriceMultMin) multiplier = config.PriceMultMin;
        if (multiplier > config.PriceMultMax) multiplier = config.PriceMultMax;
        double price = item.ReferencePrice * multiplier;
        double floor = item.ReferencePrice * AuctionBotConfig.PriceFloor;
        if (price < floor) price = floor;
        try
        {
            if (item.ItemId is > 0 and <= uint.MaxValue)
            {
                uint shop = _commerce?.SalePrice((uint)item.ItemId) ?? 0;
                if (shop > 0 && price < shop) price = shop;
            }
        }
        catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or OverflowException) { }
        long unit = (long)Math.Round(price, MidpointRounding.AwayFromZero);
        return unit < 1 ? 1 : unit;
    }

    private static (long Listed, long Sold) DailyCounts(SqliteConnection db, string day, long itemId)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT listed,sold FROM s9a1_auction_bot_daily WHERE day=$day AND item_id=$item";
        cmd.Parameters.AddWithValue("$day", day);
        cmd.Parameters.AddWithValue("$item", itemId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), reader.GetInt64(1)) : (0, 0);
    }

    private static void DailyAdd(SqliteConnection db, string day, long itemId, int listed, int listedTx, int sold)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO s9a1_auction_bot_daily(day,item_id,listed,listed_tx,sold) VALUES($day,$item,$listed,$tx,$sold)
            ON CONFLICT(day,item_id) DO UPDATE SET listed=listed+excluded.listed,listed_tx=listed_tx+excluded.listed_tx,sold=sold+excluded.sold
            """;
        cmd.Parameters.AddWithValue("$day", day);
        cmd.Parameters.AddWithValue("$item", itemId);
        cmd.Parameters.AddWithValue("$listed", listed);
        cmd.Parameters.AddWithValue("$tx", listedTx);
        cmd.Parameters.AddWithValue("$sold", sold);
        cmd.ExecuteNonQuery();
    }

    private static long BotSellerId(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id FROM s9a1_local_entry_characters WHERE account=$account";
        cmd.Parameters.AddWithValue("$account", SqliteStateStore.AuctionBotAccount);
        return cmd.ExecuteScalar() is long id ? id : 0;
    }

    private LocalItemAsset? BuildListingAsset(LocalItemTemplate template, uint count, long now, bool sealedEquipment)
    {
        if (!LocalItemRules.ValidTemplate(template)) return null;
        if (template.Kind == LocalItemKind.Stackable)
        {
            if (count == 0 || count > LocalMailboxRules.GmMailMaximumCount(template)) return null;
            LocalAssetGrant grant;
            if (template.PvfGiftItem || template.CashPackage || template.CashPackageReward)
                grant = LocalGiftBoxRules.Grant(template, count, DateTimeOffset.FromUnixTimeSeconds(now));
            else
                grant = new LocalAssetGrant(template, count, new LocalItemAttributes(0, template.MaximumDurability));
            var raw = grant.Raw119.IsDefault ? ImmutableArray.CreateRange(new byte[119]) : grant.Raw119;
            var detail = grant.Detail.IsDefault ? ImmutableArray<byte>.Empty : grant.Detail;
            return new LocalItemAsset(Guid.Empty, template, count, LocalItemRules.BagLocation(template),
                LocalItemRules.BagFirstSlot(template), grant.Attributes, raw, detail);
        }
        // 装备（武器/防具/首饰/特殊装备）单件挂牌：按建角初始装备同样的裸装实例生成。
        // [sealing] 类装备必须写成封装实例（PvfGiftItem + InitialSealed + Binding=1），
        // 客户端才显示为可交易的封装状态；购买入包时服务端会自动解封。
        if (count != 1) return null;
        uint quality = 1 + (uint)Random.Shared.NextInt64(999_999_997);
        var creation = sealedEquipment ? template with { PvfGiftItem = true, InitialSealed = true } : template;
        byte binding = sealedEquipment ? (byte)1 : (byte)0;
        var core = new byte[119];
        core[13] = binding;
        return new LocalItemAsset(Guid.Empty, creation, 1, LocalItemRules.BagLocation(creation),
            LocalItemRules.BagFirstSlot(creation), new LocalItemAttributes(quality, creation.MaximumDurability, Binding: binding),
            ImmutableArray.CreateRange(core), ImmutableArray<byte>.Empty);
    }

    private static double RecycleProbability(double ratio)
    {
        if (ratio <= 0) return 0;
        if (ratio <= 0.5) return 1;
        if (ratio < 0.9) return 1 - 0.7 * (ratio - 0.5) / 0.4;
        if (ratio <= 1.1) return 0.5;
        if (ratio <= 1.5) return 0.5 * (1 - (ratio - 1.1) / 0.4);
        return 0;
    }

    private static int QueryInt(SqliteConnection db, string sql, params (string Name, long Value)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
    }

    private static long QueryLong(SqliteConnection db, string sql, params (string Name, long Value)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L, CultureInfo.InvariantCulture);
    }

    private static string? QueryString(SqliteConnection db, string sql, params (string Name, long Value)[] args)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return cmd.ExecuteScalar() as string;
    }

    private static void SetFlag(SqliteConnection db, string name, string value)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO s9a1_auction_bot_flags(name,value) VALUES($name,$value)
            ON CONFLICT(name) DO UPDATE SET value=excluded.value
            """;
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>GM 读取：配置、清单（含当前统计）、日志。</summary>
    public async Task<AuctionBotState> BuildStateAsync(CancellationToken token)
    {
        await EnsureReadyAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            using var db = _store.OpenAuxiliaryConnection();
            return BuildState(db);
        }
        finally { _gate.Release(); }
    }

    private AuctionBotState BuildState(SqliteConnection db)
    {
        var config = LoadConfig(db);
        var items = LoadItems(db);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string today = DayString(DateTimeOffset.UtcNow);
        long bot = BotSellerId(db);
        var state = new AuctionBotState { Config = config };
        state.Summary.BotListings = QueryInt(db, "SELECT COUNT(*) FROM s9a1_auction_listing WHERE seller=$a AND quantity>0 AND expires>$now",
            ("$a", bot), ("$now", now));
        state.Summary.TotalListings = QueryInt(db, "SELECT COUNT(*) FROM s9a1_auction_listing WHERE quantity>0 AND expires>$now", ("$now", now));
        state.Summary.LastRun = _lastTick == DateTime.MinValue ? "" : _lastTick.AddHours(8).ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        foreach (var item in items)
        {
            int batch = item.BatchSize >= 1 ? item.BatchSize : 1;
            double multiplier = GetMultiplier(db, item.ItemId);
            var (listed, sold) = DailyCounts(db, today, item.ItemId);
            string kind = TryTemplate(item.ItemId, out var template) && template is not null && !IsStackableTemplate(template)
                ? "equipment" : "stackable";
            state.Items.Add(new AuctionBotItemView
            {
                ItemId = item.ItemId,
                Kind = kind,
                TargetCount = item.TargetCount,
                BatchSize = item.BatchSize,
                DailyQuota = item.DailyQuota,
                UnsoldFallbackPercent = item.UnsoldFallbackPercent,
                ReferencePrice = item.ReferencePrice,
                Multiplier = multiplier,
                CurrentPrice = CurrentPrice(item, config, multiplier),
                ActiveBotCount = QueryInt(db, "SELECT COUNT(*) FROM s9a1_auction_listing WHERE seller=$a AND template=$t AND quantity=$q AND expires>$now",
                    ("$a", bot), ("$t", item.ItemId), ("$q", batch), ("$now", now)),
                ActiveMarketCount = QueryInt(db, "SELECT COUNT(*) FROM s9a1_auction_listing WHERE template=$t AND quantity>0 AND expires>$now",
                    ("$t", item.ItemId), ("$now", now)),
                ActiveUnits = QueryLong(db, "SELECT IFNULL(SUM(quantity),0) FROM s9a1_auction_listing WHERE template=$t AND quantity>0 AND expires>$now",
                    ("$t", item.ItemId), ("$now", now)),
                ListedToday = listed,
                SoldToday = sold,
                RemainingQuota = item.DailyQuota > 0 ? Math.Max(0, item.DailyQuota - listed) : -1,
            });
        }
        state.Logs = SnapshotLogs();
        return state;
    }

    /// <summary>GM 保存整份配置。</summary>
    public async Task<(string Message, AuctionBotState State)> SaveConfigAsync(JsonElement body, CancellationToken token)
    {
        var config = (JsonSerializer.Deserialize<AuctionBotConfig>(body.GetRawText(), JsonOpts) ?? new AuctionBotConfig()).Normalize();
        await EnsureReadyAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            using var db = _store.OpenAuxiliaryConnection();
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = """
                    INSERT INTO s9a1_auction_bot_config(name,config_json,updated_at) VALUES('default',$json,$now)
                    ON CONFLICT(name) DO UPDATE SET config_json=excluded.config_json,updated_at=excluded.updated_at
                    """;
                cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(config, JsonOpts));
                cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                cmd.ExecuteNonQuery();
            }
            if (config.Enabled) _lastTick = DateTime.MinValue;
            Kick();
            AppendLog($"配置已保存：{(config.Enabled ? "已启用" : "未启用")}，{(config.DryRun ? "干跑" : "实际落库")}，间隔 {config.IntervalSeconds}s，回收{(config.RecycleEnabled ? "开" : "关")}");
            return ("配置已保存。", BuildState(db));
        }
        finally { _gate.Release(); }
    }

    private static long TryLong(JsonElement row, string name, long fallback)
    {
        if (!row.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
        if (value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)) return parsed;
        return fallback;
    }

    private static double TryDouble(JsonElement row, string name, double fallback)
    {
        if (!row.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)) return number;
        if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)) return parsed;
        return fallback;
    }

    /// <summary>GM 保存整表补货清单。</summary>
    public async Task<(string Message, AuctionBotState State)> SaveItemsAsync(JsonElement body, CancellationToken token)
    {
        JsonElement array = body;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("items", out var nested)) array = nested;
        if (array.ValueKind != JsonValueKind.Array) throw new InvalidDataException("清单必须是 JSON 数组。");
        var incoming = new List<AuctionBotItemConfig>();
        foreach (var row in array.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object) throw new InvalidDataException("清单每行必须是对象。");
            long id = TryLong(row, "itemId", 0);
            if (id <= 0 || id > uint.MaxValue) throw new InvalidDataException("清单里有无效的物品 ID。");
            int target = (int)Math.Clamp(TryLong(row, "targetCount", 0), 0, 100000);
            int batch = (int)Math.Clamp(TryLong(row, "batchSize", 0), 0, 100000);
            int quota = (int)Math.Clamp(TryLong(row, "dailyQuota", 0), 0, 1000000);
            double fallback = TryDouble(row, "unsoldFallbackPercent", 5);
            if (double.IsNaN(fallback) || fallback < 0 || fallback > 100) fallback = 0;
            long reference = Math.Clamp(TryLong(row, "referencePrice", 0), 0, int.MaxValue);
            incoming.Add(new AuctionBotItemConfig { ItemId = id, TargetCount = target, BatchSize = batch, DailyQuota = quota, UnsoldFallbackPercent = fallback, ReferencePrice = reference });
        }
        var seen = new HashSet<(long, int)>();
        foreach (var item in incoming)
        {
            if (!TryTemplate(item.ItemId, out var template))
                throw new InvalidDataException($"物品 #{item.ItemId} 不存在。");
            if (IsStackableTemplate(template!))
            {
                if (item.BatchSize > 0 && item.BatchSize > template!.StackLimit)
                    throw new InvalidDataException($"物品 #{item.ItemId} 每件数量 {item.BatchSize} 超过堆叠上限 {template.StackLimit}。");
            }
            else
            {
                // 装备按单件挂牌，“每件数量”没有意义，统一固定为 1。
                if (item.BatchSize > 1)
                    throw new InvalidDataException($"装备 #{item.ItemId} 只能单件挂牌，“每件数量”必须填 1。");
                item.BatchSize = 1;
                var rule = _store.AuctionBotEquipmentRule((uint)item.ItemId);
                if (!rule.Ok)
                    throw new InvalidDataException($"装备 #{item.ItemId} 不能由拍卖行机器人上架：{rule.Reason}。");
            }
            if (!seen.Add((item.ItemId, item.BatchSize)))
                throw new InvalidDataException($"道具 {item.ItemId} 的“每件数量”重复（{item.BatchSize}），同一道具的多行规格必须用不同的每件数量。");
        }
        await EnsureReadyAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            using var db = _store.OpenAuxiliaryConnection();
            using var tx = db.BeginTransaction();
            using (var clear = db.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM s9a1_auction_bot_items";
                clear.ExecuteNonQuery();
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var item in incoming)
            {
                using var insert = db.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = """
                    INSERT INTO s9a1_auction_bot_items(item_id,batch_size,target_count,daily_quota,unsold_fallback_percent,reference_price,updated_at)
                    VALUES($item,$batch,$target,$quota,$fallback,$reference,$now)
                    """;
                insert.Parameters.AddWithValue("$item", item.ItemId);
                insert.Parameters.AddWithValue("$batch", item.BatchSize);
                insert.Parameters.AddWithValue("$target", item.TargetCount);
                insert.Parameters.AddWithValue("$quota", item.DailyQuota);
                insert.Parameters.AddWithValue("$fallback", item.UnsoldFallbackPercent);
                insert.Parameters.AddWithValue("$reference", item.ReferencePrice);
                insert.Parameters.AddWithValue("$now", now);
                insert.ExecuteNonQuery();
            }
            tx.Commit();
            Kick();
            AppendLog($"补货清单已保存：{incoming.Count} 行");
            return ($"补货清单已保存，共 {incoming.Count} 行。", BuildState(db));
        }
        finally { _gate.Release(); }
    }

    /// <summary>GM 立即补货一轮（跳过间隔限制；未启用时报错）。</summary>
    public async Task<(string Message, AuctionBotTickResult Tick, AuctionBotState State)> RestockNowAsync(CancellationToken token)
    {
        await EnsureReadyAsync(token);
        var config = await LoadConfigSnapshotAsync(token);
        if (!config.Enabled) throw new InvalidDataException("请先启用拍卖行机器人并保存配置，再立即补货。");
        var tick = await RunTickAsync(true, token);
        var state = await BuildStateAsync(token);
        string message = tick.Message;
        return (message, tick, state);
    }

    /// <summary>GM 一键下架机器人挂牌（itemId=0 全部）。</summary>
    public async Task<(string Message, int Count, AuctionBotState State)> DelistAsync(uint itemId, CancellationToken token)
    {
        await EnsureReadyAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            int removed = _store.DelistBotAuctionListings(itemId);
            AppendLog(itemId == 0 ? $"一键下架机器人全部挂牌：{removed} 条" : $"一键下架物品 #{itemId} 的机器人挂牌：{removed} 条");
            using var db = _store.OpenAuxiliaryConnection();
            string message = itemId == 0 ? $"已下架机器人全部挂牌 {removed} 条。" : $"已下架物品 #{itemId} 的机器人挂牌 {removed} 条。";
            return (message, removed, BuildState(db));
        }
        finally { _gate.Release(); }
    }

    private async Task<List<(long Id, long Template, long Quantity, long Total, bool HasBid)>> ReadPlayerListingsAsync(SqliteConnection db, long bot, long now, CancellationToken token)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT l.id,l.template,l.quantity,l.total,
                   EXISTS(SELECT 1 FROM s9a1_auction_bid b WHERE b.listing=l.id)
            FROM s9a1_auction_listing l
            WHERE l.seller<>$bot AND l.quantity>0 AND l.expires>$now AND l.total<>4294967295
            ORDER BY l.id LIMIT 2000
            """;
        cmd.Parameters.AddWithValue("$bot", bot);
        cmd.Parameters.AddWithValue("$now", now);
        var rows = new List<(long, long, long, long, bool)>();
        using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetInt64(4) != 0));
        return rows;
    }

    private async Task ProcessPendingSalesAsync(SqliteConnection db, AuctionBotConfig config, long now, AuctionBotTickResultHolder tick, CancellationToken token)
    {
        var rows = new List<(long Id, long Template, long Quantity, long At)>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT id,template,quantity,at FROM s9a1_auction_bot_sales WHERE processed=0 ORDER BY id LIMIT 500";
            using var reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3)));
        }
        foreach (var row in rows)
        {
            double multiplier = AdjustMultiplier(db, row.Template, 1 + config.SaleUpPercent / 100.0, config, now);
            string day = DayString(DateTimeOffset.FromUnixTimeSeconds(row.At));
            DailyAdd(db, day, row.Template, 0, 0, 1);
            using var mark = db.CreateCommand();
            mark.CommandText = "UPDATE s9a1_auction_bot_sales SET processed=1 WHERE id=$id";
            mark.Parameters.AddWithValue("$id", row.Id);
            mark.ExecuteNonQuery();
            AppendLog($"机器人挂牌成交 物品#{row.Template} 数量 {row.Quantity} → 倍率调至 {multiplier:0.###}");
        }
    }

    private void SettleUnsoldDay(SqliteConnection db, AuctionBotConfig config, List<AuctionBotItemConfig> items, DateTimeOffset now, AuctionBotTickResultHolder tick)
    {
        string today = DayString(now);
        string? settled = QueryString(db, "SELECT value FROM s9a1_auction_bot_flags WHERE name='settled_day'");
        if (settled == today) return;
        string yesterday = DayString(now.AddDays(-1));
        var rows = new List<(long ItemId, long ListedTx, long Sold)>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT item_id,listed_tx,sold FROM s9a1_auction_bot_daily WHERE day=$day AND item_id>0 AND listed_tx>0";
            cmd.Parameters.AddWithValue("$day", yesterday);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2)));
        }
        var fallback = new Dictionary<long, double>();
        foreach (var item in items) fallback[item.ItemId] = item.UnsoldFallbackPercent;
        long at = now.ToUnixTimeSeconds();
        foreach (var row in rows)
        {
            double ratio = row.ListedTx <= 0 ? 0 : (double)row.Sold / row.ListedTx;
            double factor = 1.0;
            if (ratio >= 1.0)
            {
                if (config.DailyUpPercent <= 0) continue;
                factor = 1 + config.DailyUpPercent / 100.0;
                tick.Raised++;
            }
            else if (ratio >= 0.5) continue;
            else
            {
                double percent = fallback.GetValueOrDefault(row.ItemId, 0);
                if (percent <= 0) continue;
                factor = 1 - percent / 100.0;
                tick.Decayed++;
            }
            double multiplier = AdjustMultiplier(db, row.ItemId, factor, config, at);
            AppendLog($"次日调价 物品#{row.ItemId}（{yesterday} 成交 {row.Sold}/{row.ListedTx}）→ 倍率 {multiplier:0.###}");
        }
        SetFlag(db, "settled_day", today);
    }

    private sealed class AuctionBotTickResultHolder
    {
        public int Restocked;
        public int Skipped;
        public int Recycled;
        public int Swept;
        public int Raised;
        public int Decayed;
    }

    private bool TryTemplate(long itemId, out LocalItemTemplate? template)
    {
        try
        {
            uint id = checked((uint)itemId);
            _items.Prepare([id]);
            template = _items.Get(id);
        }
        catch (Exception error) when (error is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException or IOException) { template = null; }
        return template is not null && LocalItemRules.ValidTemplate(template);
    }

    private static bool IsStackableTemplate(LocalItemTemplate template) => template.Kind == LocalItemKind.Stackable;

    private async Task<AuctionBotTickResult> RunTickAsync(bool force, CancellationToken token)
    {
        await EnsureReadyAsync(token);
        await _gate.WaitAsync(token);
        try
        {
            using var db = _store.OpenAuxiliaryConnection();
            var config = LoadConfig(db);
            if (!config.Enabled) return new AuctionBotTickResult(0, 0, 0, 0, config.DryRun, "拍卖行机器人未启用。");
            var items = LoadItems(db);
            var now = DateTimeOffset.UtcNow;
            if (!force && _lastTick != DateTime.MinValue && now.UtcDateTime - _lastTick < TimeSpan.FromSeconds(config.IntervalSeconds))
                return new AuctionBotTickResult(0, 0, 0, 0, config.DryRun, "尚未到下次运行时间。");
            _lastTick = now.UtcDateTime;
            long nowUnix = now.ToUnixTimeSeconds();
            string today = DayString(now);
            long bot = BotSellerId(db);
            if (bot == 0) throw new InvalidDataException("拍卖行机器人卖家角色不存在。");
            var tick = new AuctionBotTickResultHolder();

            await ProcessPendingSalesAsync(db, config, nowUnix, tick, token);
            SettleUnsoldDay(db, config, items, now, tick);

            tick.Swept = _store.SweepExpiredBotAuctionListings(nowUnix);

            int maxRestock = Math.Max(0, config.MaxRestockPerTick);
            foreach (var item in items)
            {
                if (tick.Restocked >= maxRestock) break;
                if (item.ItemId <= 0 || item.TargetCount <= 0) continue;
                if (item.ReferencePrice <= 0) { tick.Skipped++; continue; }
                var (listedToday, _) = DailyCounts(db, today, item.ItemId);
                long remaining = item.DailyQuota > 0 ? Math.Max(0, item.DailyQuota - listedToday) : -1;
                if (item.DailyQuota > 0 && remaining <= 0) { tick.Skipped++; continue; }
                if (!TryTemplate(item.ItemId, out var template) || template is null)
                {
                    tick.Skipped++;
                    AppendLog($"跳过物品 #{item.ItemId}：物品不存在");
                    continue;
                }
                bool stackable = IsStackableTemplate(template);
                uint stack = stackable ? (uint)Math.Max(1, item.BatchSize) : 1u;
                if (stackable && template.StackLimit > 0 && stack > template.StackLimit) stack = template.StackLimit;
                bool sealedEquipment = false;
                if (!stackable)
                {
                    var rule = _store.AuctionBotEquipmentRule((uint)item.ItemId);
                    if (!rule.Ok)
                    {
                        tick.Skipped++;
                        AppendLog($"跳过物品 #{item.ItemId}：{rule.Reason}");
                        continue;
                    }
                    sealedEquipment = rule.Sealed;
                }
                int active = QueryInt(db,
                    "SELECT COUNT(*) FROM s9a1_auction_listing WHERE seller=$a AND template=$t AND quantity=$q AND expires>$now",
                    ("$a", bot), ("$t", item.ItemId), ("$q", (long)stack), ("$now", nowUnix));
                int need = item.TargetCount - active;
                for (; need > 0 && tick.Restocked < maxRestock && remaining != 0; need--)
                {
                    double mult = GetMultiplier(db, item.ItemId);
                    long price = CurrentPrice(item, config, mult);
                    if (price <= 0) { tick.Skipped++; break; }
                    if ((long)price * stack > int.MaxValue) { tick.Skipped++; break; }
                    if (config.DryRun)
                    {
                        tick.Restocked++;
                        if (remaining > 0) remaining -= stack;
                        AppendLog($"[干跑] 补货 物品#{item.ItemId} ×{stack} 单价 {price}");
                        continue;
                    }
                    try
                    {
                        var asset = BuildListingAsset(template, stack, nowUnix, sealedEquipment)
                            ?? throw new InvalidDataException("物品不能生成挂牌实例");
                        await _store.InsertBotAuctionListingAsync(asset, stack, (uint)price, config.ListingHours, token);
                        tick.Restocked++;
                        if (remaining > 0) remaining -= stack;
                        DailyAdd(db, today, item.ItemId, (int)stack, 1, 0);
                        AppendLog($"补货 物品#{item.ItemId} ×{stack} 单价 {price}");
                    }
                    catch (Exception error) when (error is InvalidDataException or SqliteException or OverflowException)
                    {
                        tick.Skipped++;
                        AppendLog($"补货失败 物品#{item.ItemId}: {error.Message}");
                        break;
                    }
                }
            }

            if (config.RecycleEnabled && config.MaxRecyclePerTick > 0)
            {
                var reference = new Dictionary<long, long>();
                foreach (var item in items)
                    if (item.ItemId > 0 && item.ReferencePrice > 0) reference.TryAdd(item.ItemId, item.ReferencePrice);
                if (reference.Count > 0)
                {
                    var listings = await ReadPlayerListingsAsync(db, bot, nowUnix, token);
                    int scanned = 0;
                    foreach (var listing in listings)
                    {
                        if (scanned >= config.RecycleScanLimit || tick.Recycled >= config.MaxRecyclePerTick) break;
                        if (listing.HasBid) continue;
                        if (listing.Quantity <= 0 || listing.Total <= 0 || listing.Total < listing.Quantity) continue;
                        if (!reference.TryGetValue(listing.Template, out long basePrice) || basePrice <= 0) continue;
                        double unit = (double)listing.Total / listing.Quantity;
                        double probability = RecycleProbability(unit / basePrice);
                        if (probability <= 0) { tick.Skipped++; continue; }
                        scanned++;
                        if (config.DryRun)
                        {
                            tick.Recycled++;
                            AppendLog($"[干跑] 回收 挂牌#{listing.Id} 物品#{listing.Template} 单价 {unit:0} 概率 {probability:P0}");
                            continue;
                        }
                        if (Random.Shared.NextDouble() > probability) { tick.Skipped++; continue; }
                        bool ok = await _store.RecycleAuctionListingAsync(listing.Id, (uint)listing.Quantity, (uint)listing.Total, token);
                        if (!ok) { tick.Skipped++; continue; }
                        tick.Recycled++;
                        double mult = AdjustMultiplier(db, listing.Template, 1 - config.RecycleDownPercent / 100.0, config, nowUnix);
                        AppendLog($"回收成交 挂牌#{listing.Id} 物品#{listing.Template} ×{listing.Quantity} 成交 {listing.Total} 金币 → 倍率 {mult:0.###}");
                    }
                }
            }

            string message = $"补货 {tick.Restocked}，跳过 {tick.Skipped}，回收 {tick.Recycled}，清理过期 {tick.Swept}，调价涨 {tick.Raised}/降 {tick.Decayed}"
                + (config.DryRun ? "（干跑，未落库）" : "");
            AppendLog("本轮运行：" + message);
            return new AuctionBotTickResult(tick.Restocked, tick.Skipped, tick.Recycled, tick.Swept, config.DryRun, message);
        }
        finally { _gate.Release(); }
    }
}
