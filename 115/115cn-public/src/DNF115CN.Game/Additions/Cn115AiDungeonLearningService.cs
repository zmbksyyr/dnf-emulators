using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record AiDungeonPlaybookEntry(
    int DungeonId,
    string Label,
    int Encounters,
    int Clears,
    int Deaths,
    int GroggyEvents,
    int AvgClearMs,
    bool WaitGroggy,
    bool BurstOnSight,
    int RetreatHp,
    int[] FocusMobs,
    int[] IgnoreMobs,
    int HpLockPct,
    int MasteryLevel);

public sealed record AiTelemetryIngestRequest(
    int DungeonId,
    int RoomX,
    int RoomY,
    int[]? NearbyMobIds,
    uint NearbyBossMask,
    string[]? NoteEvents);

public sealed record AiCombatAutoEvent(
    long Sequence,
    long TimestampMs,
    string TargetRobot,
    string Command);

/// <summary>
/// Fully automatic, zero-command-typing dungeon playbook and cross-run Bayesian learning service.
/// Combines:
///   Layer 0: Server-observed static non-blocking / HP-lock metadata.
///   Layer 1: Curated seed playbooks for all 14 core DNF 115 endgame dungeons, legions, and raids.
///   Layer 2: Persistent SQLite Bayesian smoothing from real kills, deaths, groggy triggers, and client 115T telemetry.
/// Also provides a lightweight real-time SSE event bus to feed CNRTI001 shared memory via the launcher.
/// </summary>
public sealed class Cn115AiDungeonLearningService
{
    private sealed record SeedRule(
        string Label,
        bool WaitGroggy,
        bool BurstOnSight,
        int RetreatHp,
        int[] FocusMobs,
        int[] IgnoreMobs,
        int HpLockPct);

    // Layer 1 curated seed knowledge for 115 endgame raids, legions, and special dungeons
    private static readonly Dictionary<int, SeedRule> SeedPlaybooks = new()
    {
        // Michaela Raid (Hard / Normal / Match / Single)
        [100005155] = new("米歇尔·金天使米迦勒", WaitGroggy: false, BurstOnSight: true, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005144] = new("米歇尔·一阶本体", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 10),
        [100005156] = new("米歇尔·二阶暗黑米歇尔", WaitGroggy: true, BurstOnSight: false, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 25),
        [100005157] = new("米歇尔·三阶融合体", WaitGroggy: true, BurstOnSight: false, RetreatHp: 40, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005158] = new("米歇尔·三阶终局", WaitGroggy: true, BurstOnSight: false, RetreatHp: 40, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005149] = new("米歇尔·锁血核心", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 80),
        [100005142] = new("米歇尔·绿天使乌列尔", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005153] = new("米歇尔·绿天使乌列尔(困难)", WaitGroggy: true, BurstOnSight: false, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005143] = new("米歇尔·黑天使拉斐尔", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005154] = new("米歇尔·黑天使拉斐尔(困难)", WaitGroggy: true, BurstOnSight: false, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        // Diregie Raid
        [100004600] = new("狄瑞吉·本体核心", WaitGroggy: true, BurstOnSight: false, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 1),
        [100004601] = new("狄瑞吉·一阶节点1", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100004602] = new("狄瑞吉·一阶节点2", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100004603] = new("狄瑞吉·一阶节点3", WaitGroggy: true, BurstOnSight: false, RetreatHp: 36, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100004683] = new("狄瑞吉·终局阶段", WaitGroggy: true, BurstOnSight: false, RetreatHp: 40, Array.Empty<int>(), Array.Empty<int>(), 0),
        // Moon Lake & Conquest115
        [100004136] = new("沉月湖", WaitGroggy: false, BurstOnSight: false, RetreatHp: 30, new[] { 109017557 }, Array.Empty<int>(), 0),
        [100004137] = new("沉月湖(进阶)", WaitGroggy: false, BurstOnSight: false, RetreatHp: 32, new[] { 109017557 }, Array.Empty<int>(), 0),
        [100005013] = new("星座灵龟大书库", WaitGroggy: false, BurstOnSight: true, RetreatHp: 34, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100003630] = new("叛教者城堡", WaitGroggy: false, BurstOnSight: false, RetreatHp: 32, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100004131] = new("蔚蓝号", WaitGroggy: false, BurstOnSight: false, RetreatHp: 32, Array.Empty<int>(), Array.Empty<int>(), 0),
        // World Boss (300s burst race, death costs -20s!)
        [100000747] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000748] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000749] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000750] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000751] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000752] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000753] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000754] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000755] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000756] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000757] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100000758] = new("世界领主·感染地", WaitGroggy: false, BurstOnSight: true, RetreatHp: 42, Array.Empty<int>(), Array.Empty<int>(), 0),
        // Ember Resistance (zero-revive 1-life gauntlet -> strict survival threshold!)
        [100005302] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005303] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005304] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005305] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005306] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005307] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005308] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005309] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005310] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005311] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005312] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005313] = new("余烬之抵抗", WaitGroggy: false, BurstOnSight: false, RetreatHp: 46, Array.Empty<int>(), Array.Empty<int>(), 0),
        // Final Trial
        [100005210] = new("最后的试炼", WaitGroggy: false, BurstOnSight: true, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005211] = new("最后的试炼", WaitGroggy: false, BurstOnSight: true, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005212] = new("最后的试炼", WaitGroggy: false, BurstOnSight: true, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005213] = new("最后的试炼", WaitGroggy: false, BurstOnSight: true, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
        [100005214] = new("最后的试炼", WaitGroggy: false, BurstOnSight: true, RetreatHp: 38, Array.Empty<int>(), Array.Empty<int>(), 0),
    };

    private readonly SqliteConnectionFactory _factory;
    private readonly IProtocolLog _log;
    private readonly object _schemaGate = new();
    private bool _schemaReady;
    private long _playbookRevision = 1;
    private long _eventSeq;
    private string? _cachedLuaPreamble;
    private long _cachedLuaPreambleRev = -1;

    private readonly ConcurrentDictionary<long, ConcurrentQueue<AiCombatAutoEvent>> _recentEventsByAccount = new();
    private readonly ConcurrentDictionary<long, ConcurrentDictionary<Guid, Channel<AiCombatAutoEvent>>> _subscribersByAccount = new();
    private readonly ConcurrentDictionary<(long LeaderId, int DungeonId), DateTimeOffset> _runEnterTime = new();
    private readonly ConcurrentDictionary<(int DungeonId, int MonsterId), PendingMobKill> _pendingMobKills = new();
    private readonly ConcurrentDictionary<long, DateTimeOffset> _lastTelemetryByAccount = new();
    private readonly object _flushGate = new();
    private DateTimeOffset _lastKillFlushUtc = DateTimeOffset.UtcNow;

    private sealed class PendingMobKill
    {
        public int Kills;
        public int IsBoss;
    }

    private const int MaxPlaybookDungeons = 512;
    private const int MaxMonstersPerDungeon = 64;
    private const int MaxSubscribersPerAccount = 4;

    public event Action? PlaybookUpdated;

    public long PlaybookRevision => Volatile.Read(ref _playbookRevision);

    public Cn115AiDungeonLearningService(SqliteConnectionFactory factory, IProtocolLog log)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public void EnsureSchema()
    {
        if (Volatile.Read(ref _schemaReady))
        {
            return;
        }
        lock (_schemaGate)
        {
            if (_schemaReady)
            {
                return;
            }
            using SqliteConnection conn = _factory.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS ai_dungeon_playbook(
                    dungeon_id INTEGER PRIMARY KEY,
                    label TEXT NOT NULL DEFAULT '',
                    encounters INTEGER NOT NULL DEFAULT 0,
                    clears INTEGER NOT NULL DEFAULT 0,
                    deaths INTEGER NOT NULL DEFAULT 0,
                    groggy_events INTEGER NOT NULL DEFAULT 0,
                    avg_clear_ms INTEGER NOT NULL DEFAULT 0,
                    wait_groggy INTEGER NOT NULL DEFAULT 0,
                    burst_on_sight INTEGER NOT NULL DEFAULT 0,
                    retreat_hp INTEGER NOT NULL DEFAULT 30,
                    hp_lock_pct INTEGER NOT NULL DEFAULT 0,
                    updated_utc TEXT NOT NULL DEFAULT ''
                );
                CREATE TABLE IF NOT EXISTS ai_monster_behavior(
                    dungeon_id INTEGER NOT NULL,
                    monster_id INTEGER NOT NULL,
                    encounters INTEGER NOT NULL DEFAULT 0,
                    kills INTEGER NOT NULL DEFAULT 0,
                    invul_hits INTEGER NOT NULL DEFAULT 0,
                    focus_hits INTEGER NOT NULL DEFAULT 0,
                    is_boss INTEGER NOT NULL DEFAULT 0,
                    is_static_nonblocking INTEGER NOT NULL DEFAULT 0,
                    updated_utc TEXT NOT NULL DEFAULT '',
                    PRIMARY KEY(dungeon_id, monster_id)
                );
                CREATE TABLE IF NOT EXISTS ai_playbook_meta(
                    meta_key TEXT PRIMARY KEY,
                    meta_value TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();

            using SqliteCommand revCmd = conn.CreateCommand();
            revCmd.CommandText = "SELECT meta_value FROM ai_playbook_meta WHERE meta_key='revision'";
            object? raw = revCmd.ExecuteScalar();
            if (raw != null && long.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), out long rev) && rev > 0)
            {
                Volatile.Write(ref _playbookRevision, rev);
            }
            _schemaReady = true;
        }
    }

    // ==================== AUTOMATIC REAL-TIME SERVER -> CLIENT EVENT BUS ====================

    public void PublishAutoEvent(long accountId, string command, string targetRobot = "*")
    {
        if (accountId <= 0 || string.IsNullOrWhiteSpace(command))
        {
            return;
        }
        long seq = Interlocked.Increment(ref _eventSeq);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var evt = new AiCombatAutoEvent(seq, nowMs, string.IsNullOrWhiteSpace(targetRobot) ? "*" : targetRobot.Trim(), command.Trim());

        ConcurrentQueue<AiCombatAutoEvent> queue = _recentEventsByAccount.GetOrAdd(accountId, _ => new ConcurrentQueue<AiCombatAutoEvent>());
        queue.Enqueue(evt);
        while (queue.Count > 32)
        {
            queue.TryDequeue(out _);
        }

        if (_subscribersByAccount.TryGetValue(accountId, out var subs))
        {
            foreach (var ch in subs.Values)
            {
                ch.Writer.TryWrite(evt);
            }
        }
    }

    public void PublishAutoEventToAccounts(IEnumerable<long> accountIds, string command, string targetRobot = "*")
    {
        var seen = new HashSet<long>();
        foreach (long accId in accountIds)
        {
            if (accId > 0 && seen.Add(accId))
            {
                PublishAutoEvent(accId, command, targetRobot);
            }
        }
    }

    public AiCombatAutoEvent[] PollRecentEvents(long accountId, long sinceSequence)
    {
        if (accountId <= 0 || !_recentEventsByAccount.TryGetValue(accountId, out var queue))
        {
            return Array.Empty<AiCombatAutoEvent>();
        }
        long cutoffMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 10_000;
        return queue
            .Where(e => e.Sequence > sinceSequence && e.TimestampMs >= cutoffMs)
            .OrderBy(e => e.Sequence)
            .ToArray();
    }

    public (Guid SubId, ChannelReader<AiCombatAutoEvent> Reader) Subscribe(long accountId)
    {
        Guid subId = Guid.NewGuid();
        var channel = Channel.CreateBounded<AiCombatAutoEvent>(new BoundedChannelOptions(32)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
        var dict = _subscribersByAccount.GetOrAdd(accountId, _ => new ConcurrentDictionary<Guid, Channel<AiCombatAutoEvent>>());
        while (dict.Count >= MaxSubscribersPerAccount)
        {
            Guid oldest = dict.Keys.FirstOrDefault();
            if (oldest == Guid.Empty) break;
            if (dict.TryRemove(oldest, out var dropped))
            {
                dropped.Writer.TryComplete();
            }
        }
        dict[subId] = channel;
        return (subId, channel.Reader);
    }

    public void Unsubscribe(long accountId, Guid subId)
    {
        if (_subscribersByAccount.TryGetValue(accountId, out var dict) && dict.TryRemove(subId, out var ch))
        {
            ch.Writer.TryComplete();
            if (dict.IsEmpty)
            {
                _subscribersByAccount.TryRemove(accountId, out _);
            }
        }
    }

    // ==================== SERVER GAMEPLAY LEARNING HOOKS ====================

    public void OnDungeonEnter(long leaderId, int dungeonId, IReadOnlyCollection<int>? nonBlockingMobIds = null)
    {
        if (dungeonId <= 0) return;
        if (_runEnterTime.Count > 2048)
        {
            DateTimeOffset expireCutoff = DateTimeOffset.UtcNow.AddHours(-2);
            foreach (var kv in _runEnterTime)
            {
                if (kv.Value < expireCutoff) _runEnterTime.TryRemove(kv.Key, out _);
            }
        }
        _runEnterTime[(leaderId, dungeonId)] = DateTimeOffset.UtcNow;
        try
        {
            EnsureSchema();
            string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using SqliteConnection conn = _factory.Open();
            using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
            UpsertDungeonBaseline(conn, tx, dungeonId, nowIso, encounterDelta: 1, clearDelta: 0, deathDelta: 0, groggyDelta: 0, clearMsSample: 0);
            if (nonBlockingMobIds is { Count: > 0 })
            {
                foreach (int mobId in nonBlockingMobIds.Where(id => id > 0).Distinct().Take(32))
                {
                    UpsertMonster(conn, tx, dungeonId, mobId, nowIso, encounterDelta: 1, killDelta: 0, invulDelta: 0, focusDelta: 0, isBoss: false, isStaticNonBlocking: true);
                }
            }
            tx.Commit();
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-LEARN", $"OnDungeonEnter skipped dgn={dungeonId}: {ex.Message}");
        }
    }

    public void OnMonsterKilled(int dungeonId, int monsterTemplateId, byte grade)
    {
        if (dungeonId <= 0 || monsterTemplateId <= 0) return;
        // Buffer kills lock-free in memory and batch-flush to SQLite to avoid per-mob write locks in the packet loop!
        var entry = _pendingMobKills.GetOrAdd((dungeonId, monsterTemplateId), _ => new PendingMobKill());
        Interlocked.Increment(ref entry.Kills);
        if (grade == 3)
        {
            Interlocked.Exchange(ref entry.IsBoss, 1);
        }
        if (_pendingMobKills.Count >= 64 || (DateTimeOffset.UtcNow - _lastKillFlushUtc).TotalSeconds >= 30)
        {
            FlushPendingMonsterKills();
        }
    }

    public void FlushPendingMonsterKills()
    {
        if (_pendingMobKills.IsEmpty) return;
        lock (_flushGate)
        {
            if (_pendingMobKills.IsEmpty) return;
            var batch = new List<(int DungeonId, int MonsterId, int Kills, bool IsBoss)>();
            foreach (var key in _pendingMobKills.Keys.ToArray())
            {
                if (_pendingMobKills.TryRemove(key, out PendingMobKill? st))
                {
                    int k = Volatile.Read(ref st.Kills);
                    if (k > 0)
                    {
                        batch.Add((key.DungeonId, key.MonsterId, k, Volatile.Read(ref st.IsBoss) != 0));
                    }
                }
            }
            _lastKillFlushUtc = DateTimeOffset.UtcNow;
            if (batch.Count == 0) return;
            try
            {
                EnsureSchema();
                string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                using SqliteConnection conn = _factory.Open();
                using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
                foreach (var item in batch)
                {
                    UpsertMonster(conn, tx, item.DungeonId, item.MonsterId, nowIso,
                        encounterDelta: item.Kills, killDelta: item.Kills, invulDelta: 0, focusDelta: 0,
                        isBoss: item.IsBoss, isStaticNonBlocking: false);
                }
                tx.Commit();
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-LEARN", $"FlushPendingMonsterKills skipped ({batch.Count} rows): {ex.Message}");
            }
        }
    }

    public void OnGroggyWindowTriggered(int dungeonId, IEnumerable<long> accountIds, int durationSeconds = 12)
    {
        int clamped = Math.Clamp(durationSeconds, 4, 25);
        PublishAutoEventToAccounts(accountIds, $"burst {clamped}");
        PublishAutoEventToAccounts(accountIds, $"sun {clamped}");
        if (dungeonId <= 0) return;
        try
        {
            EnsureSchema();
            string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using SqliteConnection conn = _factory.Open();
            using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
            UpsertDungeonBaseline(conn, tx, dungeonId, nowIso, encounterDelta: 0, clearDelta: 0, deathDelta: 0, groggyDelta: 1, clearMsSample: 0);
            RecomputePlaybookFlagsInTx(conn, tx, dungeonId);
            BumpRevisionInTx(conn, tx);
            tx.Commit();
            NotifyUpdated();
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-LEARN", $"OnGroggyWindowTriggered skipped dgn={dungeonId}: {ex.Message}");
        }
    }

    public void OnPlayerDied(int dungeonId, IEnumerable<long> partyAccountIds)
    {
        PublishAutoEventToAccounts(partyAccountIds, "ally_dead");
        if (dungeonId <= 0) return;
        try
        {
            EnsureSchema();
            string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using SqliteConnection conn = _factory.Open();
            using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
            UpsertDungeonBaseline(conn, tx, dungeonId, nowIso, encounterDelta: 0, clearDelta: 0, deathDelta: 1, groggyDelta: 0, clearMsSample: 0);
            RecomputePlaybookFlagsInTx(conn, tx, dungeonId);
            BumpRevisionInTx(conn, tx);
            tx.Commit();
            NotifyUpdated();
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-LEARN", $"OnPlayerDied skipped dgn={dungeonId}: {ex.Message}");
        }
    }

    public void OnDungeonCleared(long leaderId, int dungeonId)
    {
        if (dungeonId <= 0) return;
        FlushPendingMonsterKills();
        int clearMs = 0;
        if (_runEnterTime.TryRemove((leaderId, dungeonId), out DateTimeOffset entered))
        {
            clearMs = (int)Math.Clamp((DateTimeOffset.UtcNow - entered).TotalMilliseconds, 500, 1_800_000);
        }
        try
        {
            EnsureSchema();
            string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using SqliteConnection conn = _factory.Open();
            using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
            UpsertDungeonBaseline(conn, tx, dungeonId, nowIso, encounterDelta: 0, clearDelta: 1, deathDelta: 0, groggyDelta: 0, clearMsSample: clearMs);
            RecomputePlaybookFlagsInTx(conn, tx, dungeonId);
            BumpRevisionInTx(conn, tx);
            tx.Commit();
            NotifyUpdated();
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-LEARN", $"OnDungeonCleared skipped dgn={dungeonId}: {ex.Message}");
        }
    }

    // ==================== CLIENT 115T TELEMETRY INGESTION ====================

    public bool IngestClientTelemetry(AiTelemetryIngestRequest req, long accountId = 0)
    {
        if (req == null || req.DungeonId <= 0)
        {
            return false;
        }
        if (accountId > 0)
        {
            DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
            if (_lastTelemetryByAccount.TryGetValue(accountId, out DateTimeOffset prev) && (nowUtc - prev).TotalMilliseconds < 1200)
            {
                return false;
            }
            _lastTelemetryByAccount[accountId] = nowUtc;
            if (_lastTelemetryByAccount.Count > 2048) _lastTelemetryByAccount.Clear();
        }
        FlushPendingMonsterKills();
        try
        {
            EnsureSchema();
            bool mutated = false;
            string nowIso = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            using SqliteConnection conn = _factory.Open();
            using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
            // Guard against table-bloat DoS: cap total distinct dungeon playbooks & monsters per dungeon.
            using (SqliteCommand cntDgn = conn.CreateCommand())
            {
                cntDgn.Transaction = tx;
                cntDgn.CommandText = "SELECT COUNT(*) FROM ai_dungeon_playbook WHERE dungeon_id <> $d";
                cntDgn.Parameters.AddWithValue("$d", req.DungeonId);
                long otherDungeons = Convert.ToInt64(cntDgn.ExecuteScalar() ?? 0L);
                if (otherDungeons >= MaxPlaybookDungeons)
                {
                    tx.Rollback();
                    return false;
                }
            }
            int existingMobCount;
            using (SqliteCommand cntMob = conn.CreateCommand())
            {
                cntMob.Transaction = tx;
                cntMob.CommandText = "SELECT COUNT(*) FROM ai_monster_behavior WHERE dungeon_id = $d";
                cntMob.Parameters.AddWithValue("$d", req.DungeonId);
                existingMobCount = Convert.ToInt32(cntMob.ExecuteScalar() ?? 0);
            }
            UpsertDungeonBaseline(conn, tx, req.DungeonId, nowIso, encounterDelta: 0, clearDelta: 0, deathDelta: 0, groggyDelta: 0, clearMsSample: 0);

            if (req.NearbyMobIds is { Length: > 0 } && existingMobCount < MaxMonstersPerDungeon)
            {
                int budget = MaxMonstersPerDungeon - existingMobCount;
                for (int i = 0; i < Math.Min(Math.Min(24, budget), req.NearbyMobIds.Length); i++)
                {
                    int mobId = req.NearbyMobIds[i];
                    if (mobId <= 0) continue;
                    bool isBoss = ((req.NearbyBossMask >> i) & 1u) != 0;
                    UpsertMonster(conn, tx, req.DungeonId, mobId, nowIso, encounterDelta: 1, killDelta: 0, invulDelta: 0, focusDelta: 0, isBoss: isBoss, isStaticNonBlocking: false);
                }
            }

            if (req.NoteEvents is { Length: > 0 })
            {
                foreach (string rawNote in req.NoteEvents.Take(16))
                {
                    if (string.IsNullOrWhiteSpace(rawNote) || !rawNote.StartsWith("@L|", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    string[] parts = rawNote.Split('|');
                    if (parts.Length < 3) continue;
                    string kind = parts[1];
                    if (kind == "inv" && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int invMob) && invMob > 0)
                    {
                        UpsertMonster(conn, tx, req.DungeonId, invMob, nowIso, encounterDelta: 0, killDelta: 0, invulDelta: 1, focusDelta: 0, isBoss: false, isStaticNonBlocking: false);
                        mutated = true;
                    }
                    else if (kind == "foc" && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int focMob) && focMob > 0)
                    {
                        UpsertMonster(conn, tx, req.DungeonId, focMob, nowIso, encounterDelta: 0, killDelta: 0, invulDelta: 0, focusDelta: 1, isBoss: false, isStaticNonBlocking: false);
                        mutated = true;
                    }
                    else if (kind == "brk")
                    {
                        UpsertDungeonBaseline(conn, tx, req.DungeonId, nowIso, encounterDelta: 0, clearDelta: 0, deathDelta: 0, groggyDelta: 1, clearMsSample: 0);
                        mutated = true;
                    }
                }
            }

            if (mutated)
            {
                RecomputePlaybookFlagsInTx(conn, tx, req.DungeonId);
                BumpRevisionInTx(conn, tx);
            }
            tx.Commit();
            if (mutated)
            {
                NotifyUpdated();
            }
            return mutated;
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-LEARN", $"IngestClientTelemetry skipped dgn={req.DungeonId}: {ex.Message}");
            return false;
        }
    }

    // ==================== PLAYBOOK READ / RESET / LUA COMPILATION ====================

    // Chat needs one real server record, not the pre-seeded tactics or the full monster catalog.
    public string DescribeBattleRecord(int? dungeonId = null)
    {
        EnsureSchema();
        using SqliteConnection conn = _factory.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT dungeon_id, encounters, clears, deaths, groggy_events, avg_clear_ms
            FROM ai_dungeon_playbook
            WHERE ($d = 0 OR dungeon_id = $d) AND (encounters > 0 OR clears > 0)
            ORDER BY updated_utc DESC, dungeon_id LIMIT 1
            """;
        cmd.Parameters.AddWithValue("$d", dungeonId ?? 0);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read()) return "[AI战绩] 暂无该副本的实战记录。";
        string average = r.GetInt32(5) > 0 ? $"，平均 {r.GetInt32(5) / 1000.0:F1} 秒" : "";
        return $"[AI战绩] 全服副本 #{r.GetInt32(0)}：进图 {r.GetInt32(1)}，通关 {r.GetInt32(2)}，死亡 {r.GetInt32(3)}，破防 {r.GetInt32(4)}{average}。";
    }

    public AiDungeonPlaybookEntry[] GetPlaybookEntries(int limit = 120)
    {
        FlushPendingMonsterKills();
        EnsureSchema();
        var merged = new Dictionary<int, AiDungeonPlaybookEntry>();

        // 1. Seed Layer 1 defaults
        foreach (var kv in SeedPlaybooks)
        {
            SeedRule s = kv.Value;
            merged[kv.Key] = new AiDungeonPlaybookEntry(
                kv.Key, s.Label, 0, 0, 0, 0, 0,
                s.WaitGroggy, s.BurstOnSight, s.RetreatHp,
                s.FocusMobs, s.IgnoreMobs, s.HpLockPct, MasteryLevel: 1);
        }

        // 2. Overlay Layer 2 learned SQLite data
        using SqliteConnection conn = _factory.Open();
        var focusByDgn = new Dictionary<int, HashSet<int>>();
        var ignoreByDgn = new Dictionary<int, HashSet<int>>();
        using (SqliteCommand mcmd = conn.CreateCommand())
        {
            mcmd.CommandText = """
                SELECT dungeon_id, monster_id, encounters, kills, invul_hits, focus_hits, is_boss, is_static_nonblocking
                FROM ai_monster_behavior
                ORDER BY updated_utc DESC
                LIMIT 5000
                """;
            using SqliteDataReader mr = mcmd.ExecuteReader();
            while (mr.Read())
            {
                int dgn = mr.GetInt32(0);
                int mob = mr.GetInt32(1);
                int enc = mr.GetInt32(2);
                int kills = mr.GetInt32(3);
                int invHits = mr.GetInt32(4);
                int focHits = mr.GetInt32(5);
                bool isBoss = mr.GetInt32(6) != 0;
                bool isNonBlocking = mr.GetInt32(7) != 0;

                // Never permanently ignore a real Boss (grade=3)!
                if (!isBoss && (isNonBlocking || (invHits >= 3 && kills == 0 && enc >= 2)))
                {
                    if (!ignoreByDgn.TryGetValue(dgn, out var set)) ignoreByDgn[dgn] = set = new HashSet<int>();
                    set.Add(mob);
                }
                else if (!isBoss && focHits >= 2)
                {
                    if (!focusByDgn.TryGetValue(dgn, out var set)) focusByDgn[dgn] = set = new HashSet<int>();
                    set.Add(mob);
                }
            }
        }

        using (SqliteCommand dcmd = conn.CreateCommand())
        {
            dcmd.CommandText = """
                SELECT dungeon_id, label, encounters, clears, deaths, groggy_events, avg_clear_ms, wait_groggy, burst_on_sight, retreat_hp, hp_lock_pct
                FROM ai_dungeon_playbook
                ORDER BY encounters DESC, clears DESC
                LIMIT $lim
                """;
            dcmd.Parameters.AddWithValue("$lim", Math.Clamp(limit, 10, 200));
            using SqliteDataReader r = dcmd.ExecuteReader();
            while (r.Read())
            {
                int dgn = r.GetInt32(0);
                string dbLabel = r.GetString(1);
                int enc = r.GetInt32(2);
                int clears = r.GetInt32(3);
                int deaths = r.GetInt32(4);
                int groggies = r.GetInt32(5);
                int avgMs = r.GetInt32(6);
                bool waitGroggy = r.GetInt32(7) != 0;
                bool burstOnSight = r.GetInt32(8) != 0;
                int retreatHp = r.GetInt32(9);
                int hpLock = r.GetInt32(10);

                SeedPlaybooks.TryGetValue(dgn, out SeedRule? seed);
                string label = !string.IsNullOrWhiteSpace(dbLabel) ? dbLabel : (seed?.Label ?? $"副本 #{dgn}");

                var focSet = new HashSet<int>(seed?.FocusMobs ?? Array.Empty<int>());
                if (focusByDgn.TryGetValue(dgn, out var learnedFoc)) focSet.UnionWith(learnedFoc);
                var ignSet = new HashSet<int>(seed?.IgnoreMobs ?? Array.Empty<int>());
                if (ignoreByDgn.TryGetValue(dgn, out var learnedIgn)) ignSet.UnionWith(learnedIgn);

                int mastery = clears switch
                {
                    >= 20 => 5,
                    >= 10 => 4,
                    >= 5 => 3,
                    >= 2 => 2,
                    _ => 1
                };

                merged[dgn] = new AiDungeonPlaybookEntry(
                    dgn, label, enc, clears, deaths, groggies, avgMs,
                    waitGroggy, burstOnSight, retreatHp,
                    focSet.Take(12).ToArray(),
                    ignSet.Take(16).ToArray(),
                    hpLock > 0 ? hpLock : (seed?.HpLockPct ?? 0),
                    mastery);
            }
        }

        return merged.Values
            .OrderByDescending(e => e.Encounters)
            .ThenByDescending(e => e.WaitGroggy || e.BurstOnSight ? 1 : 0)
            .ThenBy(e => e.DungeonId)
            .Take(Math.Clamp(limit, 10, 200))
            .ToArray();
    }

    public void ResetPlaybook(int? dungeonId = null)
    {
        EnsureSchema();
        using SqliteConnection conn = _factory.Open();
        using SqliteTransaction tx = conn.BeginTransaction(deferred: false);
        using (SqliteCommand cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            if (dungeonId is int d && d > 0)
            {
                cmd.CommandText = "DELETE FROM ai_dungeon_playbook WHERE dungeon_id=$d; DELETE FROM ai_monster_behavior WHERE dungeon_id=$d;";
                cmd.Parameters.AddWithValue("$d", d);
            }
            else
            {
                cmd.CommandText = "DELETE FROM ai_dungeon_playbook; DELETE FROM ai_monster_behavior;";
            }
            cmd.ExecuteNonQuery();
        }
        BumpRevisionInTx(conn, tx);
        tx.Commit();
        NotifyUpdated();
    }

    /// <summary>
    /// Compiles the global compact Lua playbook table prepended ONCE to Companion.lua shared code blob.
    /// Zero duplication per character; total footprint ~4-16 KB (well inside DLL's 1 MiB header window).
    /// </summary>
    public string BuildLuaPlaybookPreamble()
    {
        EnsureSchema();
        long rev = PlaybookRevision;
        string? cached = Volatile.Read(ref _cachedLuaPreamble);
        if (cached != null && Volatile.Read(ref _cachedLuaPreambleRev) == rev)
        {
            return cached;
        }

        AiDungeonPlaybookEntry[] entries = GetPlaybookEntries(120);
        var sb = new StringBuilder(4096);
        sb.Append("local PLAYBOOK_REV=").Append(rev.ToString(CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("local PLAYBOOK={\n");
        foreach (AiDungeonPlaybookEntry e in entries)
        {
            sb.Append('[').Append(e.DungeonId.ToString(CultureInfo.InvariantCulture)).Append("]={");
            if (e.WaitGroggy) sb.Append("wg=1,");
            if (e.BurstOnSight) sb.Append("bs=1,");
            if (e.RetreatHp != 30) sb.Append("rh=").Append(e.RetreatHp.ToString(CultureInfo.InvariantCulture)).Append(',');
            if (e.HpLockPct > 0) sb.Append("hl=").Append(e.HpLockPct.ToString(CultureInfo.InvariantCulture)).Append(',');
            if (e.FocusMobs.Length > 0)
            {
                sb.Append("fc={");
                for (int i = 0; i < e.FocusMobs.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('[').Append(e.FocusMobs[i].ToString(CultureInfo.InvariantCulture)).Append("]=1");
                }
                sb.Append("},");
            }
            if (e.IgnoreMobs.Length > 0)
            {
                sb.Append("ig={");
                for (int i = 0; i < e.IgnoreMobs.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('[').Append(e.IgnoreMobs[i].ToString(CultureInfo.InvariantCulture)).Append("]=1");
                }
                sb.Append("},");
            }
            sb.Append("},\n");
        }
        sb.Append("}\n");

        string built = sb.ToString();
        Volatile.Write(ref _cachedLuaPreamble, built);
        Volatile.Write(ref _cachedLuaPreambleRev, rev);
        return built;
    }

    // ==================== PRIVATE SQLITE HELPERS ====================

    private static void UpsertDungeonBaseline(
        SqliteConnection conn,
        SqliteTransaction tx,
        int dungeonId,
        string nowIso,
        int encounterDelta,
        int clearDelta,
        int deathDelta,
        int groggyDelta,
        int clearMsSample)
    {
        SeedPlaybooks.TryGetValue(dungeonId, out SeedRule? seed);
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ai_dungeon_playbook(
                dungeon_id, label, encounters, clears, deaths, groggy_events, avg_clear_ms,
                wait_groggy, burst_on_sight, retreat_hp, hp_lock_pct, updated_utc)
            VALUES($d, $lbl, $enc, $clr, $dth, $grg, $ms, $wg, $bs, $rh, $hl, $now)
            ON CONFLICT(dungeon_id) DO UPDATE SET
                encounters = encounters + excluded.encounters,
                clears = clears + excluded.clears,
                deaths = deaths + excluded.deaths,
                groggy_events = groggy_events + excluded.groggy_events,
                avg_clear_ms = CASE
                    WHEN excluded.avg_clear_ms <= 0 THEN avg_clear_ms
                    WHEN avg_clear_ms <= 0 THEN excluded.avg_clear_ms
                    ELSE (avg_clear_ms * 7 + excluded.avg_clear_ms * 3) / 10
                END,
                updated_utc = excluded.updated_utc
            """;
        cmd.Parameters.AddWithValue("$d", dungeonId);
        cmd.Parameters.AddWithValue("$lbl", seed?.Label ?? string.Empty);
        cmd.Parameters.AddWithValue("$enc", encounterDelta);
        cmd.Parameters.AddWithValue("$clr", clearDelta);
        cmd.Parameters.AddWithValue("$dth", deathDelta);
        cmd.Parameters.AddWithValue("$grg", groggyDelta);
        cmd.Parameters.AddWithValue("$ms", clearMsSample);
        cmd.Parameters.AddWithValue("$wg", seed?.WaitGroggy == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$bs", seed?.BurstOnSight == true ? 1 : 0);
        cmd.Parameters.AddWithValue("$rh", seed?.RetreatHp ?? 30);
        cmd.Parameters.AddWithValue("$hl", seed?.HpLockPct ?? 0);
        cmd.Parameters.AddWithValue("$now", nowIso);
        cmd.ExecuteNonQuery();
    }

    private static void UpsertMonster(
        SqliteConnection conn,
        SqliteTransaction tx,
        int dungeonId,
        int monsterId,
        string nowIso,
        int encounterDelta,
        int killDelta,
        int invulDelta,
        int focusDelta,
        bool isBoss,
        bool isStaticNonBlocking)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ai_monster_behavior(
                dungeon_id, monster_id, encounters, kills, invul_hits, focus_hits, is_boss, is_static_nonblocking, updated_utc)
            VALUES($d, $m, $e, $k, $i, $f, $b, $nb, $now)
            ON CONFLICT(dungeon_id, monster_id) DO UPDATE SET
                encounters = encounters + excluded.encounters,
                kills = kills + excluded.kills,
                invul_hits = invul_hits + excluded.invul_hits,
                focus_hits = focus_hits + excluded.focus_hits,
                is_boss = MAX(is_boss, excluded.is_boss),
                is_static_nonblocking = MAX(is_static_nonblocking, excluded.is_static_nonblocking),
                updated_utc = excluded.updated_utc
            """;
        cmd.Parameters.AddWithValue("$d", dungeonId);
        cmd.Parameters.AddWithValue("$m", monsterId);
        cmd.Parameters.AddWithValue("$e", encounterDelta);
        cmd.Parameters.AddWithValue("$k", killDelta);
        cmd.Parameters.AddWithValue("$i", invulDelta);
        cmd.Parameters.AddWithValue("$f", focusDelta);
        cmd.Parameters.AddWithValue("$b", isBoss ? 1 : 0);
        cmd.Parameters.AddWithValue("$nb", isStaticNonBlocking ? 1 : 0);
        cmd.Parameters.AddWithValue("$now", nowIso);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Bayesian-smoothed self-adaptation:
    /// - If players outgear a dungeon (clears >= 3 and avg clear < 8.5s), relax wait_groggy to burst_on_sight.
    /// - If a dungeon takes >= 18s and has observed groggy/break windows, enable wait_groggy automatically.
    /// - If death rate rises, raise retreat_hp smoothly (up to 48%).
    /// </summary>
    private static void RecomputePlaybookFlagsInTx(SqliteConnection conn, SqliteTransaction tx, int dungeonId)
    {
        SeedPlaybooks.TryGetValue(dungeonId, out SeedRule? seed);
        int encounters, clears, deaths, groggies, avgMs;
        using (SqliteCommand q = conn.CreateCommand())
        {
            q.Transaction = tx;
            q.CommandText = "SELECT encounters, clears, deaths, groggy_events, avg_clear_ms FROM ai_dungeon_playbook WHERE dungeon_id=$d";
            q.Parameters.AddWithValue("$d", dungeonId);
            using SqliteDataReader r = q.ExecuteReader();
            if (!r.Read()) return;
            encounters = r.GetInt32(0);
            clears = r.GetInt32(1);
            deaths = r.GetInt32(2);
            groggies = r.GetInt32(3);
            avgMs = r.GetInt32(4);
        }

        bool waitGroggy = seed?.WaitGroggy ?? false;
        bool burstOnSight = seed?.BurstOnSight ?? false;
        int baseRetreat = seed?.RetreatHp ?? 30;

        if (clears >= 3 && avgMs > 0 && avgMs < 8500 && deaths == 0)
        {
            waitGroggy = false;
            burstOnSight = true;
        }
        else if (groggies >= 2 && (avgMs == 0 || avgMs >= 18000))
        {
            waitGroggy = true;
            burstOnSight = false;
        }

        // Bayesian smoothed death pressure: prior = 0.0 / (N0=4)
        double deathRate = deaths / (double)(Math.Max(1, encounters) + 4);
        int retreatHp = Math.Clamp(baseRetreat + (int)Math.Round(deathRate * 35.0), 26, 48);

        using SqliteCommand u = conn.CreateCommand();
        u.Transaction = tx;
        u.CommandText = "UPDATE ai_dungeon_playbook SET wait_groggy=$wg, burst_on_sight=$bs, retreat_hp=$rh WHERE dungeon_id=$d";
        u.Parameters.AddWithValue("$wg", waitGroggy ? 1 : 0);
        u.Parameters.AddWithValue("$bs", burstOnSight ? 1 : 0);
        u.Parameters.AddWithValue("$rh", retreatHp);
        u.Parameters.AddWithValue("$d", dungeonId);
        u.ExecuteNonQuery();
    }

    private void BumpRevisionInTx(SqliteConnection conn, SqliteTransaction tx)
    {
        long next = Interlocked.Increment(ref _playbookRevision);
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO ai_playbook_meta(meta_key, meta_value) VALUES('revision', $v)
            ON CONFLICT(meta_key) DO UPDATE SET meta_value = excluded.meta_value
            """;
        cmd.Parameters.AddWithValue("$v", next.ToString(CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    private void NotifyUpdated()
    {
        Volatile.Write(ref _cachedLuaPreamble, null);
        try
        {
            PlaybookUpdated?.Invoke();
        }
        catch
        {
        }
    }
}
