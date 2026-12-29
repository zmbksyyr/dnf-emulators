using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed record AiCompanionConfig(
    bool Enabled,
    string TacticsMode,
    bool AutoSkill,
    bool AutoAwaken,
    bool AutoQuestSync,
    bool AutoXpSync)
{
    public static readonly AiCompanionConfig Default = new(
        Enabled: true,
        TacticsMode: "smart",
        AutoSkill: true,
        AutoAwaken: true,
        AutoQuestSync: true,
        AutoXpSync: true);
}

public sealed record AiCompanionXpAwardResult(
    long CharacterId,
    string Name,
    byte OldLevel,
    byte NewLevel,
    byte OldAwakening,
    byte NewAwakening,
    uint GrantedExperience,
    bool Applied);

public sealed record AiCompanionQuestSyncSummary(
    int AcceptedCount,
    int ProgressedCount,
    int CompletedCount,
    IReadOnlyList<string> LevelUpMessages);

public sealed record AiPartyCharacterView(
    int Slot,
    long CharacterId,
    string Name,
    byte Level,
    byte Job,
    byte Growth,
    byte Awakening,
    bool Selected,
    bool IsBuffer,
    string JobName = "",
    string Archetype = "mid",
    bool Online = false);

public sealed record AiPartyStateView(
    long AccountId,
    AiCompanionConfig Config,
    AiPartyCharacterView[] Characters,
    int[] SelectedSlots);

/// <summary>
/// Full-featured 110us-style AI Party / Companion service for DNF 115CN:
///   - Any-level (Lv1-115) same-account characters via Explorer Club UI (C1719) or #ai chat commands.
///   - Dungeon entry N1754 (0xE1/0xE2/0xE3 scripted slots) + N1382 (full r12b=1 snapshots) + N1879.
///   - C1811 (group=2) tag info handshake and automatic town N1754 real-slot restoration.
///   - Permanent, idempotent monster &amp; dungeon-clear EXP + level-up persistence.
///   - Joint quest progression (accept/progress/finish aligned with leader without skipping unmet prerequisites).
///   - Smart auto-awakening, SP allocation, quickbar slotting &amp; VP customization (never modifies inventory/gear).
///   - Live robot-tactics.lua generation for gf115_elite_companion.dll's Lua 5.4.9 tactics VM.
/// </summary>
public sealed class Cn115AiCompanionService
{
    private readonly SqliteConnectionFactory _factory;
    private readonly Cn115EliteCompanionStore _eliteStore;
    private readonly SqliteCharacterStore _characters;
    private readonly Cn115Inventory? _inventory;
    private readonly Cn115Skills? _skills;
    private readonly Cn115Progression? _progression;
    private readonly Cn115QuestRuntime? _questRuntime;
    private readonly PvfQuestRewards? _questRewards;
    private readonly PvfOrdinaryRewards? _ordinaryRewards;
    private readonly Cn115DungeonSettlement? _settlement;
    private readonly Cn115BootstrapOptions _options;
    private readonly IProtocolLog _log;
    private readonly byte _maxLevel;
    private readonly object _schemaGate = new();
    private readonly ConcurrentDictionary<long, (long AccountId, long CharacterId)[]> _pendingDeploymentByLeader = new();
    private readonly ConcurrentDictionary<long, (long CharacterId, bool HooksWarmed, DateTimeOffset ExpiresUtc)> _channelHandoffs = new();
    private readonly ConcurrentDictionary<string, int> _boardAttemptCounters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _advancedBoardRuns = new(StringComparer.Ordinal);
    private readonly string _bootNonce = Guid.NewGuid().ToString("N")[..8];
    private bool _schemaReady;
    private long _tacticsRevision = 1;
    private readonly object _tacticsCacheGate = new();
    private long _cachedTacticsRevision = -1;
    private byte[]? _cachedAllTacticsBytes;
    private Cn115AiDungeonLearningService? _dungeonLearning;

    public long TacticsRevision => Volatile.Read(ref _tacticsRevision);

    public string GetTacticsEtag()
    {
        long pbRev = _dungeonLearning?.PlaybookRevision ?? 0;
        return $"\"{_bootNonce}-{TacticsRevision.ToString(CultureInfo.InvariantCulture)}-{pbRev.ToString(CultureInfo.InvariantCulture)}\"";
    }

    public void MarkTacticsDirty()
    {
        Interlocked.Increment(ref _tacticsRevision);
    }

    public static bool IsConnectionInDungeon(GameConnectionState conn, int dungeonId)
    {
        if (dungeonId <= 0 || conn.Disconnected.IsCancellationRequested || conn.StreamBroken)
        {
            return false;
        }
        if (conn.QuestAdventure is { } adv && unchecked((int)adv.Profile.Id) == dungeonId)
        {
            return true;
        }
        return !string.IsNullOrEmpty(conn.BoardAiRunId)
            && conn.BoardAiRunId.Contains($":{dungeonId}:", StringComparison.Ordinal);
    }

    public Cn115BuffSwap? BuffSwap { get; set; }

    public Cn115AiDungeonLearningService? DungeonLearning
    {
        get => _dungeonLearning;
        set
        {
            if (_dungeonLearning != null)
            {
                _dungeonLearning.PlaybookUpdated -= MarkTacticsDirty;
            }
            _dungeonLearning = value;
            if (_dungeonLearning != null)
            {
                _dungeonLearning.PlaybookUpdated += MarkTacticsDirty;
            }
        }
    }

    /// <summary>
    /// Optional predicate returning true if a character ID is currently logged in on any live connection.
    /// Prevents background AI XP/quest/skill mutations from racing with an active session playing that character.
    /// </summary>
    public Func<long, bool>? IsCharacterOnline { get; set; }

    /// <summary>
    /// Optional local client directory. When configured (e.g. local-play server), automatically refreshes
    /// &lt;ClientDir&gt;\.dnf115-mods\robot-tactics.lua whenever AI roster, mode, or skills change.
    /// </summary>
    public string? LocalClientDirectory { get; set; }

    public Cn115NativeFriends? NativeFriends { get; set; }

    public Cn115TownPresence? TownPresence { get; set; }
    public Func<long, long, bool>? IsInOtherGroup { get; set; }
    public Func<GameConnectionState, bool>? IsRaidChannel { get; set; }

    public Cn115PartyCreateHandler? PartyCreate { get; set; }

    public Cn115PartyDirectory? OrdinaryParties { get; set; }

    public Cn115AiCompanionService(
        SqliteConnectionFactory factory,
        Cn115EliteCompanionStore eliteStore,
        SqliteCharacterStore characters,
        Cn115BootstrapOptions options,
        IProtocolLog log,
        Cn115Inventory? inventory = null,
        Cn115Skills? skills = null,
        Cn115Progression? progression = null,
        Cn115QuestRuntime? questRuntime = null,
        PvfQuestRewards? questRewards = null,
        PvfOrdinaryRewards? ordinaryRewards = null,
        Cn115DungeonSettlement? settlement = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _eliteStore = eliteStore ?? throw new ArgumentNullException(nameof(eliteStore));
        _characters = characters ?? throw new ArgumentNullException(nameof(characters));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _inventory = inventory;
        _skills = skills;
        _progression = progression;
        _questRuntime = questRuntime;
        _questRewards = questRewards;
        _ordinaryRewards = ordinaryRewards;
        if (inventory != null) inventory.TownBotRewards = ordinaryRewards;
        _settlement = settlement;
        _maxLevel = Math.Min((byte)115, Math.Max((byte)1, options.SupportedTownMaximumLevel));
    }

    internal void ReserveCharacterIds(ISet<long> occupied, int floor)
    {
        using var conn = _factory.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT character_id FROM character WHERE character_id > $floor AND character_id < 65535";
        cmd.Parameters.AddWithValue("$floor", floor);
        using var rows = cmd.ExecuteReader();
        while (rows.Read()) occupied.Add(rows.GetInt64(0));
    }

    public void EnsureSchema()
    {
        lock (_schemaGate)
        {
            if (_schemaReady)
            {
                return;
            }
            _eliteStore.EnsureSchema();
            using SqliteConnection conn = _factory.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE IF NOT EXISTS account_ai_companion_config(
                    account_id INTEGER PRIMARY KEY REFERENCES account(account_id) ON DELETE CASCADE,
                    enabled INTEGER NOT NULL DEFAULT 1,
                    tactics_mode TEXT NOT NULL DEFAULT 'smart',
                    auto_skill INTEGER NOT NULL DEFAULT 1,
                    auto_awaken INTEGER NOT NULL DEFAULT 1,
                    auto_quest_sync INTEGER NOT NULL DEFAULT 1,
                    auto_xp_sync INTEGER NOT NULL DEFAULT 1
                );
                CREATE TABLE IF NOT EXISTS ai_companion_xp_receipt(
                    character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    event_key TEXT NOT NULL,
                    experience INTEGER NOT NULL,
                    PRIMARY KEY(character_id, event_key)
                );
                CREATE TABLE IF NOT EXISTS ai_companion_run_roster(
                    run_id TEXT NOT NULL,
                    leader_character_id INTEGER NOT NULL REFERENCES character(character_id) ON DELETE CASCADE,
                    account_id INTEGER NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
                    companion_ids TEXT NOT NULL,
                    PRIMARY KEY(run_id, leader_character_id)
                );
                """;
            cmd.ExecuteNonQuery();
            _schemaReady = true;
        }
    }

    public AiCompanionConfig GetConfig(long accountId)
    {
        EnsureSchema();
        if (accountId <= 0)
        {
            return AiCompanionConfig.Default;
        }
        using SqliteConnection conn = _factory.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT enabled, tactics_mode, auto_skill, auto_awaken, auto_quest_sync, auto_xp_sync
            FROM account_ai_companion_config
            WHERE account_id = $a
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read())
        {
            return AiCompanionConfig.Default;
        }
        return new AiCompanionConfig(
            r.GetInt32(0) != 0,
            Cn115AiCompanionTacticsBuilder.NormalizeMode(r.GetString(1)),
            r.GetInt32(2) != 0,
            r.GetInt32(3) != 0,
            r.GetInt32(4) != 0,
            r.GetInt32(5) != 0);
    }

    public void SaveConfig(long accountId, AiCompanionConfig config)
    {
        EnsureSchema();
        if (accountId <= 0)
        {
            return;
        }
        using SqliteConnection conn = _factory.Open();
        SaveConfigInTransaction(conn, transaction: null, accountId, config);
    }

    private static void SaveConfigInTransaction(
        SqliteConnection conn,
        SqliteTransaction? transaction,
        long accountId,
        AiCompanionConfig config)
    {
        string mode = Cn115AiCompanionTacticsBuilder.NormalizeMode(config.TacticsMode);
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = """
            INSERT INTO account_ai_companion_config(account_id, enabled, tactics_mode, auto_skill, auto_awaken, auto_quest_sync, auto_xp_sync)
            VALUES($a, $en, $mode, $sk, $aw, $q, $xp)
            ON CONFLICT(account_id) DO UPDATE SET
                enabled = excluded.enabled,
                tactics_mode = excluded.tactics_mode,
                auto_skill = excluded.auto_skill,
                auto_awaken = excluded.auto_awaken,
                auto_quest_sync = excluded.auto_quest_sync,
                auto_xp_sync = excluded.auto_xp_sync
            """;
        cmd.Parameters.AddWithValue("$a", accountId);
        cmd.Parameters.AddWithValue("$en", config.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$mode", mode);
        cmd.Parameters.AddWithValue("$sk", config.AutoSkill ? 1 : 0);
        cmd.Parameters.AddWithValue("$aw", config.AutoAwaken ? 1 : 0);
        cmd.Parameters.AddWithValue("$q", config.AutoQuestSync ? 1 : 0);
        cmd.Parameters.AddWithValue("$xp", config.AutoXpSync ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// Resolves currently active offline AI companions (up to maxCount, default 3) for the given account &amp; leader.
    /// Supports characters of ANY level (Lv1-115) and ANY profession/awakening stage.
    /// </summary>
    public IReadOnlyList<CharacterRecord> GetActiveCompanions(
        long accountId,
        long playingCharacterId,
        int maxCount = EliteCompanionWireCn115.MaxCompanions)
    {
        EnsureSchema();
        if (accountId <= 0 || playingCharacterId <= 0 || maxCount <= 0)
        {
            return Array.Empty<CharacterRecord>();
        }
        int limit = Math.Min(EliteCompanionWireCn115.MaxCompanions, maxCount);
        int[] selectedSlots = _eliteStore.LoadSelectionSlots(accountId, playingCharacterId, EliteCompanionWireCn115.Mode);
        if (selectedSlots.All(s => s < 0))
        {
            return Array.Empty<CharacterRecord>();
        }

        IReadOnlyList<CharacterRecord> all = _characters.List(accountId);
        var bySlot = all.ToDictionary(c => c.Slot);
        var result = new List<CharacterRecord>(limit);
        foreach (int slot in selectedSlots)
        {
            if (slot < 0 || !bySlot.TryGetValue(slot, out CharacterRecord? candidate))
            {
                continue;
            }
            if (candidate.Id == playingCharacterId)
            {
                continue;
            }
            if (IsCharacterOnline?.Invoke(candidate.Id) == true)
            {
                continue;
            }
            if (candidate.Id <= 0 || candidate.Id >= ushort.MaxValue)
            {
                continue;
            }
            result.Add(candidate);
            if (result.Count >= limit)
            {
                break;
            }
        }
        return result;
    }

    /// <summary>
    /// Builds the complete UTF-8 robot-tactics.lua file covering ALL characters of the given account
    /// (or all accounts if accountId is null) so any selected companion is instantly matched by gf115_elite_companion.dll.
    /// Uses pure read-only skill reads + revision caching to eliminate SQLite write-lock storms.
    /// </summary>
    public byte[] BuildTacticsLuaBytes(long? accountId)
    {
        EnsureSchema();
        string? playbookPreamble = _dungeonLearning?.BuildLuaPlaybookPreamble();

        if (accountId == null)
        {
            long rev = TacticsRevision;
            lock (_tacticsCacheGate)
            {
                if (_cachedAllTacticsBytes != null && _cachedTacticsRevision == rev)
                {
                    return _cachedAllTacticsBytes;
                }
            }
            var allProfiles = CollectProfilesForAllAccounts();
            byte[] built = Cn115AiCompanionTacticsBuilder.BuildFileBytes(allProfiles, playbookPreamble);
            lock (_tacticsCacheGate)
            {
                if (TacticsRevision == rev)
                {
                    _cachedAllTacticsBytes = built;
                    _cachedTacticsRevision = rev;
                }
            }
            return built;
        }

        return BuildAccountTactics(accountId.Value, [], playbookPreamble);
    }

    // Per-request only. Visitors can have the same name on different connections.
    // Never publish them in the shared file, global cache, or saved character list.
    public byte[]? TryBuildVisitorTactics(long accountId, GameConnectionState connection)
    {
        var identity = connection.Session.ReadIdentity();
        if (_skills == null || accountId <= 0 || identity.Account != accountId || identity.Character == null
            || connection.StreamBroken || connection.Disconnected.IsCancellationRequested)
            return null;

        var run = connection.QuestAdventure;
        // The client only reads its tactics file when a run loads. A finished run must keep
        // the invited party in it, or an immediate next run starts without their tactics.
        var visitors = run == null || run.Clear || run.Settled ? InvitedVisitors(connection) : run.TownBots;
        if (visitors.Length == 0 || visitors.Any(b => b.Character.AccountId != accountId)
            || !connection.Session.Owns(identity))
            return null;
        EnsureSchema();
        return BuildAccountTactics(accountId, visitors, _dungeonLearning?.BuildLuaPlaybookPreamble());
    }

    private byte[] BuildAccountTactics(long accId, TownBotLoadout[] visitors, string? playbookPreamble)
    {
        var profiles = new List<Cn115AiCompanionTacticsBuilder.CompanionTacticsProfile>();
        if (accId > 0)
        {
            AiCompanionConfig cfg = GetConfig(accId);
            foreach (CharacterRecord c in _characters.List(accId))
            {
                profiles.Add(Cn115AiCompanionTacticsBuilder.BuildProfile(c, _skills, cfg.TacticsMode));
            }
            // The name index keeps the first entry. Real characters take precedence.
            foreach (var visitor in visitors)
                profiles.Add(Cn115AiCompanionTacticsBuilder.BuildVisitorProfile(visitor, _skills!));
        }

        return Cn115AiCompanionTacticsBuilder.BuildFileBytes(profiles, playbookPreamble);
    }

    private List<Cn115AiCompanionTacticsBuilder.CompanionTacticsProfile> CollectProfilesForAllAccounts()
    {
        var profiles = new List<Cn115AiCompanionTacticsBuilder.CompanionTacticsProfile>();
        using SqliteConnection conn = _factory.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT account_id FROM character ORDER BY account_id";
        var accountIds = new List<long>();
        using (SqliteDataReader r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                accountIds.Add(r.GetInt64(0));
            }
        }
        foreach (long id in accountIds)
        {
            AiCompanionConfig cfg = GetConfig(id);
            foreach (CharacterRecord c in _characters.List(id))
            {
                profiles.Add(Cn115AiCompanionTacticsBuilder.BuildProfile(c, _skills, cfg.TacticsMode));
            }
        }
        return profiles;
    }

    public void TryWriteLocalTacticsLua(long? accountId, bool markDirty = true)
    {
        if (markDirty)
        {
            MarkTacticsDirty();
        }
        // Serve companion tactics via /api/ai-party/tactics (AiPartyTacticsSync);
        // never attempt to write robot-tactics.lua into the server's read-only client directory.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string? dir = LocalClientDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            return;
        }
        try
        {
            // Write across all accounts on the local server so switching accounts never clobbers another account's entries.
            byte[] bytes = BuildTacticsLuaBytes(null);
            string targetPath = Path.Combine(Path.GetFullPath(dir), ".dnf115-mods", "robot-tactics.lua");
            string? folder = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }
            string tempPath = targetPath + ".tmp." + Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", "Failed to write local robot-tactics.lua: " + ex.Message);
        }
    }

    public int ForceOptimizeAllAccountCharacters(long accountId)
    {
        EnsureSchema();
        if (_skills == null || accountId <= 0)
        {
            return 0;
        }
        AiCompanionConfig cfg = GetConfig(accountId);
        int optimized = 0;
        foreach (CharacterRecord c in _characters.List(accountId))
        {
            if (IsCharacterOnline?.Invoke(c.Id) == true)
            {
                continue;
            }
            try
            {
                AiSkillAllocationReport rep = _skills.OptimizeForAiCompanion(
                    c.AccountId,
                    c.Id,
                    autoAwaken: cfg.AutoAwaken,
                    autoAllocateSkills: true,
                    forceReallocate: true);
                if (rep.Changed)
                {
                    optimized++;
                }
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-SKILL", $"Force optimize skipped char={c.Id}: {ex.Message}");
            }
        }
        TryWriteLocalTacticsLua(accountId);
        return optimized;
    }

    public void OnSelectionChanged(long accountId, long playingCharacterId)
    {
        AiCompanionConfig cfg = GetConfig(accountId);
        if (cfg.AutoSkill || cfg.AutoAwaken)
        {
            foreach (CharacterRecord comp in GetActiveCompanions(accountId, playingCharacterId))
            {
                TryAutoOptimizeSkills(comp, cfg);
            }
        }
        TryWriteLocalTacticsLua(accountId);
    }

    public int[] GetSelectionSlots(long accountId, long playingCharacterId)
    {
        EnsureSchema();
        return _eliteStore.LoadSelectionSlots(accountId, playingCharacterId, EliteCompanionWireCn115.Mode);
    }

    /// <summary>
    /// Synchronizes the account's persisted AI companion selection from the in-game L-key Social / Party HUD roster.
    /// Automatically optimizes companion skills/VP and updates robot-tactics.lua.
    /// </summary>
    public int[] SyncSelectionFromTownParty(long accountId, long playingCharacterId, IReadOnlyList<long> companionCharacterIds)
    {
        EnsureSchema();
        IReadOnlyList<CharacterRecord> all = _characters.List(accountId);
        var byId = all.ToDictionary(c => c.Id);
        int[] slots = new int[EliteCompanionWireCn115.MaxCompanions];
        Array.Fill(slots, -1);
        int idx = 0;
        foreach (long cid in companionCharacterIds)
        {
            if (cid == playingCharacterId || !byId.TryGetValue(cid, out CharacterRecord? ch))
            {
                continue;
            }
            slots[idx++] = ch.Slot;
            if (idx >= EliteCompanionWireCn115.MaxCompanions)
            {
                break;
            }
        }
        var (applied, compacted, _) = _eliteStore.SaveSelection(accountId, playingCharacterId, EliteCompanionWireCn115.Mode, slots);
        int[] effective = applied ? compacted : GetSelectionSlots(accountId, playingCharacterId);
        OnSelectionChanged(accountId, playingCharacterId);
        return effective;
    }

    /// <summary>
    /// Toggles a same-account companion in or out of the active AI squad directly from the built-in L-key
    /// Social window without creating an N9 town party (avoiding town gate proximity blocks).
    /// Returns the effective slot array for N1754.
    /// </summary>
    public int[] ToggleCompanionSelection(
        long accountId,
        long playingCharacterId,
        long companionCharacterId,
        out bool added,
        out int totalSelected)
    {
        EnsureSchema();
        List<long> currentIds = GetActiveCompanions(accountId, playingCharacterId, EliteCompanionWireCn115.MaxCompanions)
            .Select(c => c.Id)
            .ToList();
        if (currentIds.Remove(companionCharacterId))
        {
            added = false;
        }
        else if (currentIds.Count < EliteCompanionWireCn115.MaxCompanions)
        {
            currentIds.Add(companionCharacterId);
            added = true;
        }
        else
        {
            added = false;
            totalSelected = currentIds.Count;
            return GetSelectionSlots(accountId, playingCharacterId);
        }

        int[] effective = SyncSelectionFromTownParty(accountId, playingCharacterId, currentIds);
        totalSelected = effective.Count(s => s >= 0);
        return effective;
    }

    /// <summary>
    /// Removes a same-account companion from the active AI squad (used by native Raid kick C661 action=1).
    /// Unlike ToggleCompanionSelection, never adds the companion if they are already absent.
    /// </summary>
    public int[] RemoveCompanionSelection(
        long accountId,
        long playingCharacterId,
        long companionCharacterId,
        out bool removed,
        out int totalSelected)
    {
        EnsureSchema();
        List<long> currentIds = GetActiveCompanions(accountId, playingCharacterId, EliteCompanionWireCn115.MaxCompanions)
            .Select(c => c.Id)
            .ToList();
        removed = currentIds.Remove(companionCharacterId);
        if (!removed)
        {
            totalSelected = currentIds.Count;
            return GetSelectionSlots(accountId, playingCharacterId);
        }

        int[] effective = SyncSelectionFromTownParty(accountId, playingCharacterId, currentIds);
        totalSelected = effective.Count(s => s >= 0);
        return effective;
    }

    public AiPartyStateView GetAccountState(long accountId)
    {
        EnsureSchema();
        AiCompanionConfig cfg = GetConfig(accountId);
        int[] selectedSlots = _eliteStore.LoadAccountSelectionSlots(accountId, EliteCompanionWireCn115.Mode);
        HashSet<int> selectedSet = selectedSlots.Where(s => s >= 0).ToHashSet();
        IReadOnlyList<CharacterRecord> chars = _characters.List(accountId);

        AiPartyCharacterView[] views = chars
            .OrderBy(c => c.Slot)
            .Select(c =>
            {
                AiBranchProfile branch = Cn115AiProfessionProfiles.GetBranch(c.Job, c.Growth);
                return new AiPartyCharacterView(
                    c.Slot,
                    c.Id,
                    c.Name,
                    c.Level,
                    c.Job,
                    c.Growth,
                    c.Awakening,
                    selectedSet.Contains(c.Slot),
                    branch.IsBuffer,
                    branch.DisplayName,
                    branch.Archetype,
                    IsCharacterOnline?.Invoke(c.Id) == true);
            })
            .ToArray();

        return new AiPartyStateView(accountId, cfg, views, selectedSlots);
    }

    public (bool Applied, string Reason, AiPartyStateView State) SaveAccountState(
        long accountId,
        AiCompanionConfig config,
        int[] selectedSlots,
        bool optimizeSkillsNow = true)
    {
        EnsureSchema();
        if (accountId <= 0)
        {
            return (false, "invalid account", GetAccountState(accountId));
        }

        AiCompanionConfig normalized = config with
        {
            TacticsMode = Cn115AiCompanionTacticsBuilder.NormalizeMode(config.TacticsMode)
        };

        int[] compacted;
        using (SqliteConnection conn = _factory.Open())
        using (SqliteTransaction tx = conn.BeginTransaction(deferred: false))
        {
            var (applied, slots, reason) = _eliteStore.SaveAccountSelectionInTransaction(
                conn,
                tx,
                accountId,
                EliteCompanionWireCn115.Mode,
                selectedSlots);
            if (!applied)
            {
                tx.Rollback();
                return (false, reason, GetAccountState(accountId));
            }

            SaveConfigInTransaction(conn, tx, accountId, normalized);
            tx.Commit();
            compacted = slots;
        }

        if (optimizeSkillsNow && (normalized.AutoSkill || normalized.AutoAwaken))
        {
            IReadOnlyList<CharacterRecord> all = _characters.List(accountId);
            HashSet<int> chosen = compacted.Where(s => s >= 0).ToHashSet();
            foreach (CharacterRecord c in all.Where(c => chosen.Contains(c.Slot)))
            {
                TryAutoOptimizeSkills(c, normalized);
            }
        }
        TryWriteLocalTacticsLua(accountId);
        return (true, string.Empty, GetAccountState(accountId));
    }

    public void FreezeRunRoster(long accountId, long leaderCharacterId, string runId, IReadOnlyList<long> companionIds)
    {
        var entries = companionIds
            .Where(id => id > 0 && id != leaderCharacterId && id < ushort.MaxValue)
            .Distinct()
            .Take(EliteCompanionWireCn115.MaxCompanions)
            .Select(id => (accountId, id))
            .ToArray();
        FreezeRunRosterEntries(accountId, leaderCharacterId, runId, entries);
    }

    internal void FreezeRunRosterEntries(
        long defaultAccountId,
        long leaderCharacterId,
        string runId,
        IReadOnlyList<(long AccountId, long CharacterId)> entries)
    {
        EnsureSchema();
        if (defaultAccountId <= 0 || leaderCharacterId <= 0 || string.IsNullOrWhiteSpace(runId))
        {
            return;
        }
        var filtered = new List<(long AccountId, long CharacterId)>(EliteCompanionWireCn115.MaxCompanions);
        var seenChars = new HashSet<long>();
        foreach (var (acc, cid) in entries)
        {
            long effAcc = acc > 0 ? acc : defaultAccountId;
            if (cid <= 0 || cid == leaderCharacterId || cid >= ushort.MaxValue || !seenChars.Add(cid))
            {
                continue;
            }
            filtered.Add((effAcc, cid));
            if (filtered.Count >= EliteCompanionWireCn115.MaxCompanions)
            {
                break;
            }
        }
        bool mixedAccounts = filtered.Any(e => e.AccountId != defaultAccountId);
        string serialized = mixedAccounts
            ? string.Join(",", filtered.Select(e => $"{e.AccountId.ToString(CultureInfo.InvariantCulture)}:{e.CharacterId.ToString(CultureInfo.InvariantCulture)}"))
            : string.Join(",", filtered.Select(e => e.CharacterId.ToString(CultureInfo.InvariantCulture)));

        using SqliteConnection conn = _factory.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO ai_companion_run_roster(run_id, leader_character_id, account_id, companion_ids)
            VALUES($r, $l, $a, $ids)
            """;
        cmd.Parameters.AddWithValue("$r", runId);
        cmd.Parameters.AddWithValue("$l", leaderCharacterId);
        cmd.Parameters.AddWithValue("$a", defaultAccountId);
        cmd.Parameters.AddWithValue("$ids", serialized);
        cmd.ExecuteNonQuery();
    }

    public bool TryGetFrozenRunRoster(string runId, long leaderCharacterId, out long[] companionIds)
        => TryGetFrozenRunRosterWithSource(runId, leaderCharacterId, out _, out companionIds);

    public bool TryGetFrozenRunRosterWithSource(string runId, long leaderCharacterId, out long sourceAccountId, out long[] companionIds)
    {
        if (!TryGetFrozenRunRosterEntries(runId, leaderCharacterId, out sourceAccountId, out var entries))
        {
            companionIds = Array.Empty<long>();
            return false;
        }
        companionIds = entries.Select(e => e.CharacterId).ToArray();
        return true;
    }

    internal bool TryGetFrozenRunRosterEntries(
        string runId,
        long leaderCharacterId,
        out long defaultAccountId,
        out (long AccountId, long CharacterId)[] entries)
    {
        EnsureSchema();
        defaultAccountId = 0;
        entries = Array.Empty<(long, long)>();
        if (string.IsNullOrWhiteSpace(runId) || leaderCharacterId <= 0)
        {
            return false;
        }
        using SqliteConnection conn = _factory.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT account_id, companion_ids
            FROM ai_companion_run_roster
            WHERE run_id = $r AND leader_character_id = $l
            """;
        cmd.Parameters.AddWithValue("$r", runId);
        cmd.Parameters.AddWithValue("$l", leaderCharacterId);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read())
        {
            return false;
        }
        defaultAccountId = r.GetInt64(0);
        string raw = r.IsDBNull(1) ? string.Empty : r.GetString(1);
        if (string.IsNullOrWhiteSpace(raw))
        {
            entries = Array.Empty<(long, long)>();
            return true;
        }
        var parsed = new List<(long, long)>(EliteCompanionWireCn115.MaxCompanions);
        var seen = new HashSet<long>();
        foreach (string token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            long acc = defaultAccountId;
            long id;
            int colon = token.IndexOf(':');
            if (colon > 0 && colon < token.Length - 1)
            {
                if (!long.TryParse(token.AsSpan(0, colon), NumberStyles.Integer, CultureInfo.InvariantCulture, out acc)
                    || !long.TryParse(token.AsSpan(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                {
                    continue;
                }
            }
            else if (!long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
            {
                continue;
            }

            if (acc > 0 && id > 0 && id != leaderCharacterId && id < ushort.MaxValue && seen.Add(id))
            {
                parsed.Add((acc, id));
                if (parsed.Count >= EliteCompanionWireCn115.MaxCompanions)
                {
                    break;
                }
            }
        }
        entries = parsed.ToArray();
        return true;
    }

    /// <summary>
    /// Resolves ONE deterministic companion roster for the current party.
    /// - Prioritizes 1 buffer AI when selected, then fills remaining open companion slots up to maxCount.
    /// - Preserves deterministic slot ordering across dungeon rooms and reconnects.
    /// </summary>
    private (long PrimaryAccountId, AiCompanionConfig PrimaryConfig, IReadOnlyList<CharacterRecord> Companions) ResolveSharedPartyCompanions(
        IReadOnlyList<(long AccountId, long CharacterId)> orderedHumanMembers,
        int maxCount)
    {
        if (maxCount <= 0 || orderedHumanMembers.Count == 0)
        {
            return (0, AiCompanionConfig.Default, Array.Empty<CharacterRecord>());
        }

        var humanCharIds = new HashSet<long>(orderedHumanMembers.Select(m => m.CharacterId));
        bool partyHasHumanBuffer = false;
        foreach (var (hAcc, hChar) in orderedHumanMembers)
        {
            if (hAcc > 0 && hChar > 0 && _characters.Find(hAcc, hChar) is { } humanRec
                && Cn115AiProfessionProfiles.IsOfficialBuffer(humanRec.Job, humanRec.Growth))
            {
                partyHasHumanBuffer = true;
                break;
            }
        }

        // Gather each participating account's enabled candidate list in deterministic seat order.
        var pools = new List<(long AccountId, AiCompanionConfig Config, List<CharacterRecord> Candidates)>();
        var seenAccounts = new HashSet<long>();
        foreach (var (accId, charId) in orderedHumanMembers)
        {
            if (accId <= 0 || charId <= 0 || !seenAccounts.Add(accId))
            {
                continue;
            }
            AiCompanionConfig cfg = GetConfig(accId);
            if (!cfg.Enabled)
            {
                continue;
            }
            IReadOnlyList<CharacterRecord> cands = GetActiveCompanions(accId, charId, EliteCompanionWireCn115.MaxCompanions);
            List<CharacterRecord> filtered = cands.Where(c => !humanCharIds.Contains(c.Id)).ToList();
            if (filtered.Count > 0)
            {
                pools.Add((accId, cfg, filtered));
            }
        }

        if (pools.Count == 0)
        {
            return (0, AiCompanionConfig.Default, Array.Empty<CharacterRecord>());
        }

        var chosen = new List<CharacterRecord>(maxCount);
        var chosenIds = new HashSet<long>();

        // 1. Ensure at least 1 buffer AI gets priority when configured.
        if (!partyHasHumanBuffer)
        {
            foreach (var pool in pools)
            {
                CharacterRecord? buf = pool.Candidates.FirstOrDefault(c => Cn115AiProfessionProfiles.IsOfficialBuffer(c.Job, c.Growth));
                if (buf != null && chosenIds.Add(buf.Id))
                {
                    chosen.Add(buf);
                    break;
                }
            }
        }

        // 2. Fill remaining companion slots in stable order.
        //    starting from the leader (seat 0) and continuing until maxCount is filled.
        int maxDepth = pools.Max(p => p.Candidates.Count);
        for (int depth = 0; depth < maxDepth && chosen.Count < maxCount; depth++)
        {
            foreach (var pool in pools)
            {
                if (chosen.Count >= maxCount)
                {
                    break;
                }
                CharacterRecord? next = pool.Candidates.FirstOrDefault(c => !chosenIds.Contains(c.Id));
                if (next != null && chosenIds.Add(next.Id))
                {
                    chosen.Add(next);
                }
            }
        }

        if (chosen.Count == 0)
        {
            return (0, AiCompanionConfig.Default, Array.Empty<CharacterRecord>());
        }

        return (pools[0].AccountId, pools[0].Config, chosen);
    }

    public void BindRunRoster(GameConnectionState connection, QuestAdventureState run)
    {
        if (connection.Session.AccountId is not long accountId
            || connection.Session.SelectedCharacterId is not long leaderId
            || string.IsNullOrWhiteSpace(run.RunId))
        {
            return;
        }

        if (TryGetFrozenRunRosterEntries(run.RunId, leaderId, out _, out _))
        {
            connection.PendingAiCompanionDeployment = null;
            _pendingDeploymentByLeader.TryRemove(leaderId, out _);
            return;
        }

        if (run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
        {
            connection.PendingAiCompanionDeployment = null;
            _pendingDeploymentByLeader.TryRemove(leaderId, out _);
            FreezeRunRoster(accountId, leaderId, run.RunId, Array.Empty<long>());
            return;
        }

        if (connection.PendingAiCompanionDeployment is { } pending && pending.LeaderCharacterId == leaderId)
        {
            connection.PendingAiCompanionDeployment = null;
            _pendingDeploymentByLeader.TryRemove(leaderId, out _);
            int maxAllowed = Math.Clamp(EliteCompanionWireCn115.MaxCompanions - CountOtherHumansInRun(run), 0, EliteCompanionWireCn115.MaxCompanions);
            var staged = _pendingDeploymentByLeader.TryRemove(leaderId, out var full) && full != null
                ? full
                : pending.CompanionIds.Select(id => (accountId, id)).ToArray();
            var bound = staged.Length > maxAllowed ? staged.Take(maxAllowed).ToArray() : staged;
            FreezeRunRosterEntries(accountId, leaderId, run.RunId, bound);
        }
    }

    public void RecordSuppressedDungeonEntry(GameConnectionState connection, CharacterRecord leader)
    {
        string? runId = connection.QuestAdventure?.RunId;
        if (!string.IsNullOrWhiteSpace(runId))
        {
            connection.PendingAiCompanionDeployment = null;
            _pendingDeploymentByLeader.TryRemove(leader.Id, out _);
            FreezeRunRoster(leader.AccountId, leader.Id, runId, Array.Empty<long>());
        }
        else
        {
            connection.PendingAiCompanionDeployment = (leader.Id, Array.Empty<long>());
            _pendingDeploymentByLeader[leader.Id] = Array.Empty<(long, long)>();
        }
    }

    public void OnConnectionDisconnected(GameConnectionState connection)
    {
        connection.PendingAiCompanionDeployment = null;
        connection.BoardAiRunId = null;
        if (connection.Session.SelectedCharacterId is long leaderId)
        {
            _pendingDeploymentByLeader.TryRemove(leaderId, out _);
        }
    }

    /// <summary>
    /// Marks a same-character channel transfer (C3 destination=1) so hopping into a Raid/Legion channel
    /// on the exact same character preserves the active squad, while switching characters or relogging clears it.
    /// </summary>
    public void OnChannelHandoff(GameConnectionState connection)
    {
        if (connection.Session.AccountId is long accountId && accountId > 0 &&
            connection.Session.SelectedCharacterId is long characterId && characterId > 0)
        {
            _channelHandoffs[accountId] = (characterId, connection.AiCompanionHooksWarmed, DateTimeOffset.UtcNow.AddSeconds(60));
        }
    }

    /// <summary>
    /// 110us-style party lifecycle: returning to character select (C7) or exiting the game (C3 destination=0)
    /// immediately disconnects and clears all AI teammates so the next character starts clean and lets the
    /// player pick fresh teammates via L-key Social.
    /// </summary>
    public void OnReturnToCharacterSelect(GameConnectionState connection)
    {
        connection.PendingAiCompanionDeployment = null;
        connection.BoardAiRunId = null;
        connection.CompanionTownPartySuspended = false;
        connection.AiCompanionDungeonSelectionArmed = false;
        connection.AiCompanionLoginInitializedCharId = null;
        Cn115EliteCompanionWire.ResetLoginSync(connection);

        long accountId = connection.Session.AccountId ?? 0;
        long characterId = connection.Session.SelectedCharacterId ?? 0;
        if (characterId > 0)
        {
            _pendingDeploymentByLeader.TryRemove(characterId, out _);
        }
        if (accountId > 0)
        {
            _channelHandoffs.TryRemove(accountId, out _);
            EnsureSchema();
            _eliteStore.SaveAccountSelection(accountId, EliteCompanionWireCn115.Mode, Array.Empty<int>());
            _log.Write(ProtocolLogLevel.Info, "AI-PARTY",
                $"Cleared AI companion squad on character leave account={accountId} char={characterId}",
                connection.ConnectionId);
        }
        if (OrdinaryParties != null &&
            OrdinaryParties.Find(connection) is { RunId: null, Closing: false } existing &&
            Cn115PartyDirectory.IsCompanionOnlyParty(existing))
        {
            OrdinaryParties.Leave(connection);
        }
    }

    /// <summary>
    /// Runs once per (connection, character) right before initial login N1754 sync.
    /// Preserves the active squad ONLY across a same-character channel handoff; fresh logins,
    /// character switches, and returns from character select always start with 0 AI teammates.
    /// </summary>
    public void OnCharacterEntered(GameConnectionState connection, long accountId, long characterId)
    {
        if (accountId <= 0 || characterId <= 0)
        {
            return;
        }
        if (connection.AiCompanionLoginInitializedCharId == characterId)
        {
            return;
        }
        connection.AiCompanionLoginInitializedCharId = characterId;

        bool preserveAcrossSameCharChannelHop =
            _channelHandoffs.TryRemove(accountId, out var handoff) &&
            handoff.CharacterId == characterId &&
            handoff.ExpiresUtc >= DateTimeOffset.UtcNow;
        if (preserveAcrossSameCharChannelHop)
        {
            if (handoff.HooksWarmed)
            {
                connection.AiCompanionHooksWarmed = true;
            }
            return;
        }

        EnsureSchema();
        int[] currentSlots = _eliteStore.LoadAccountSelectionSlots(accountId, EliteCompanionWireCn115.Mode);
        if (currentSlots.Any(s => s >= 0))
        {
            _eliteStore.SaveAccountSelection(accountId, EliteCompanionWireCn115.Mode, Array.Empty<int>());
            _log.Write(ProtocolLogLevel.Info, "AI-PARTY",
                $"Cleared previous AI companion squad on character entry/switch account={accountId} char={characterId}",
                connection.ConnectionId);
        }
    }

    public async Task<bool> SyncFrozenRunIfPresentAsync(
        GameConnectionState connection,
        CharacterRecord leader,
        QuestAdventureState run,
        int otherHumans,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(run.RunId)
            || run.Profile.IsBoostUpTraining
            || run.Profile.IsTrainingRoom
            || connection.Cn115KeyMaterial is not { Length: 334 }
            || connection.Session.State != SessionState.CharacterSelected)
        {
            return false;
        }
        if (!TryGetFrozenRunRosterEntries(run.RunId, leader.Id, out long sourceAccountId, out var frozenEntries))
        {
            return false;
        }
        connection.PendingAiCompanionDeployment = null;
        _pendingDeploymentByLeader.TryRemove(leader.Id, out _);

        long effectiveAccountId = sourceAccountId > 0 ? sourceAccountId : leader.AccountId;
        AiCompanionConfig cfg = GetConfig(effectiveAccountId);
        IReadOnlyList<CharacterRecord> companions = ResolveCharactersByEntries(leader.Id, frozenEntries);
        var refreshed = new List<CharacterRecord>(companions.Count);
        bool anyOwnOptimized = false;
        foreach (CharacterRecord comp in companions)
        {
            bool own = comp.AccountId == leader.AccountId;
            AiCompanionConfig ownerCfg = own ? cfg : GetConfig(comp.AccountId);
            CharacterRecord latest = (own && (ownerCfg.AutoSkill || ownerCfg.AutoAwaken)) ? TryAutoOptimizeSkills(comp, ownerCfg) : comp;
            if (own) anyOwnOptimized = true;
            refreshed.Add(latest);
        }
        if (anyOwnOptimized && refreshed.Count > 0)
        {
            TryWriteLocalTacticsLua(leader.AccountId);
        }

        // R302 can restore an unfinished ordinary dungeon after a new town invitation.
        // The persisted roster intentionally has no visitors, even when it exists but is empty.
        if (run.Profile.Ordinary && connection.CompanionTownPartySuspended)
            FillTownVisitorSeats(connection, run, frozenEntries.Length, otherHumans);
        bool allOwn = refreshed.All(c => c.AccountId == leader.AccountId);
        bool sent = await PushTagBundleAsync(
            connection,
            leader,
            cfg,
            refreshed,
            sendN1754: true,
            useScriptedN1754: !allOwn || !string.Equals(cfg.TacticsMode, "native", StringComparison.OrdinalIgnoreCase),
            contextLabel: "RECONNECT",
            ct).ConfigureAwait(false);
        run.AiCompanionsSynced = true;
        return sent;
    }

    internal static int CountOtherHumansInRun(QuestAdventureState run)
    {
        int maxMembers = 1;
        if (run.OrdinaryPartyR175 != null) maxMembers = Math.Max(maxMembers, run.OrdinaryPartyR175.Members.Count);
        if (run.TunerBattle != null) maxMembers = Math.Max(maxMembers, run.TunerBattle.Members.Count);
        if (run.Conquest115 != null) maxMembers = Math.Max(maxMembers, run.Conquest115.Members.Count);
        if (run.Raid != null)
        {
            int raidHumans = run.Raid.IndependentRooms
                ? run.Raid.Members.Count(m => m.State.Profile.Id == run.Profile.Id && m.State.Room == run.Room && m.Connection.QuestAdventure == m.State)
                : run.Raid.Members.Count;
            maxMembers = Math.Max(maxMembers, Math.Max(1, raidHumans));
        }
        if (run.Legion != null) maxMembers = Math.Max(maxMembers, run.Legion.Members.Count);
        if (run.Arbitrator != null) maxMembers = Math.Max(maxMembers, run.Arbitrator.Members.Count);
        if (run.AsrahanLibrary != null) maxMembers = Math.Max(maxMembers, run.AsrahanLibrary.Members.Count);
        if (run.AsrahanPre != null) maxMembers = Math.Max(maxMembers, run.AsrahanPre.Members.Count);
        if (run.Assault != null) maxMembers = Math.Max(maxMembers, run.Assault.Members.Count);
        if (run.BlackPurgatory != null) maxMembers = Math.Max(maxMembers, run.BlackPurgatory.Members.Count);
        if (run.Castle != null) maxMembers = Math.Max(maxMembers, run.Castle.Members.Count);
        if (run.Meister != null) maxMembers = Math.Max(maxMembers, run.Meister.Members.Count);
        if (run.Oculus != null) maxMembers = Math.Max(maxMembers, run.Oculus.Members.Count);
        if (run.Seon != null) maxMembers = Math.Max(maxMembers, run.Seon.Members.Count);
        if (run.Storm != null) maxMembers = Math.Max(maxMembers, run.Storm.Members.Count);
        if (run.Tayberrs != null) maxMembers = Math.Max(maxMembers, run.Tayberrs.Members.Count);
        if (run.TotalWar != null) maxMembers = Math.Max(maxMembers, run.TotalWar.Members.Count);
        if (run.BorderlineBattle != null) maxMembers = Math.Max(maxMembers, run.BorderlineBattle.Members.Count);
        if (run.SubjugationParty != null) maxMembers = Math.Max(maxMembers, run.SubjugationParty.Roster.Count);
        if (run.Subjugation?.EntryRoster != null) maxMembers = Math.Max(maxMembers, run.Subjugation.EntryRoster.Length);
        return Math.Max(0, maxMembers - 1);
    }

    private IReadOnlyList<CharacterRecord> ResolveCharactersByIds(long accountId, long leaderCharacterId, IReadOnlyList<long> companionIds)
    {
        if (accountId <= 0 || leaderCharacterId <= 0 || companionIds.Count == 0)
        {
            return Array.Empty<CharacterRecord>();
        }
        return ResolveCharactersByEntries(leaderCharacterId, companionIds.Select(id => (accountId, id)).ToArray());
    }

    private IReadOnlyList<CharacterRecord> ResolveCharactersByEntries(long leaderCharacterId, IReadOnlyList<(long AccountId, long CharacterId)> entries)
    {
        if (leaderCharacterId <= 0 || entries.Count == 0)
        {
            return Array.Empty<CharacterRecord>();
        }
        var cacheByAccount = new Dictionary<long, Dictionary<long, CharacterRecord>>();
        var result = new List<CharacterRecord>(entries.Count);
        var seen = new HashSet<long>();
        foreach (var (accId, cid) in entries)
        {
            if (accId <= 0 || cid <= 0 || cid == leaderCharacterId || cid >= ushort.MaxValue || !seen.Add(cid))
            {
                continue;
            }
            if (!cacheByAccount.TryGetValue(accId, out var byId))
            {
                byId = _characters.List(accId).ToDictionary(c => c.Id);
                cacheByAccount[accId] = byId;
            }
            if (!byId.TryGetValue(cid, out CharacterRecord? candidate))
            {
                continue;
            }
            if (IsCharacterOnline?.Invoke(candidate.Id) == true)
            {
                continue;
            }
            result.Add(candidate);
            if (result.Count >= EliteCompanionWireCn115.MaxCompanions)
            {
                break;
            }
        }
        return result;
    }

    private IReadOnlyList<CharacterRecord> GetFrozenCompanionsForDisplay(CharacterRecord recipient, QuestAdventureState run)
    {
        EnsureSchema();
        if (recipient.AccountId <= 0 || recipient.Id <= 0 || string.IsNullOrWhiteSpace(run.RunId))
        {
            return Array.Empty<CharacterRecord>();
        }
        if (run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
        {
            return Array.Empty<CharacterRecord>();
        }
        if (TryGetFrozenRunRosterEntries(run.RunId, recipient.Id, out _, out var frozenEntries))
        {
            return ResolveCharactersByEntries(recipient.Id, frozenEntries);
        }
        return GetFrozenCompanionsForRun(recipient, run);
    }

    private IReadOnlyList<CharacterRecord> GetFrozenCompanionsForRun(CharacterRecord leader, QuestAdventureState run)
    {
        EnsureSchema();
        if (leader.AccountId <= 0 || leader.Id <= 0 || string.IsNullOrWhiteSpace(run.RunId))
        {
            return Array.Empty<CharacterRecord>();
        }
        if (run.Profile.IsPractice || run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
        {
            return Array.Empty<CharacterRecord>();
        }
        if (TryGetFrozenRunRosterEntries(run.RunId, leader.Id, out _, out var frozenEntries))
        {
            var ownedEntries = frozenEntries.Where(e => e.AccountId == leader.AccountId).ToArray();
            return ownedEntries.Length == 0
                ? Array.Empty<CharacterRecord>()
                : ResolveCharactersByEntries(leader.Id, ownedEntries);
        }
        if (_pendingDeploymentByLeader.TryRemove(leader.Id, out var stagedEntries) && stagedEntries != null)
        {
            int maxAllowed = Math.Clamp(EliteCompanionWireCn115.MaxCompanions - CountOtherHumansInRun(run), 0, EliteCompanionWireCn115.MaxCompanions);
            var capped = stagedEntries.Length > maxAllowed ? stagedEntries.Take(maxAllowed).ToArray() : stagedEntries;
            FreezeRunRosterEntries(leader.AccountId, leader.Id, run.RunId, capped);
            if (TryGetFrozenRunRosterEntries(run.RunId, leader.Id, out _, out var committedEntries))
            {
                return ResolveCharactersByEntries(leader.Id, committedEntries.Where(e => e.AccountId == leader.AccountId).ToArray());
            }
            return ResolveCharactersByEntries(leader.Id, capped.Where(e => e.AccountId == leader.AccountId).ToArray());
        }

        FreezeRunRoster(leader.AccountId, leader.Id, run.RunId, Array.Empty<long>());
        return Array.Empty<CharacterRecord>();
    }

    private TownBotLoadout[] InvitedVisitors(GameConnectionState connection)
    {
        var party = OrdinaryParties?.Find(connection);
        if (party == null || !Cn115PartyDirectory.IsCompanionOnlyParty(party) || party.Closing ||
            party.Leader != connection.Session.SelectedCharacterId || IsRaidChannel?.Invoke(connection) == true)
            return [];
        return party.Members.OrderBy(m => m.Seat).Select(m => m.TownBot).OfType<TownBotLoadout>().ToArray();
    }

    // Only the current leader's invited visitors may fill free seats. Do not persist generated ids
    // or replace frozen player characters (even if a saved character is no longer resolvable).
    private void FillTownVisitorSeats(GameConnectionState connection, QuestAdventureState run, int reserved, int otherHumans)
    {
        if (connection.QuestAdventure != run || run.TownBots.Length != 0 || run.Clear || run.Settled
            || run.Profile.IsTrainingRoom || run.Profile.IsBoostUpTraining
            || reserved >= EliteCompanionWireCn115.MaxCompanions || otherHumans != 0 || CountOtherHumansInRun(run) != 0)
            return;
        run.TownBots = InvitedVisitors(connection)
            .Take(EliteCompanionWireCn115.MaxCompanions - reserved).ToArray();
    }

    // Mode 2 needs the invited visitors before the room N29 is built, not after
    // N30 when SyncForDungeonEntryAsync normally fills them. Only take this early
    // path when no real/saved companion would be deployed, so existing elite-squad
    // and roster logic keeps its own ordering.
    internal void PrepareTownVisitorSeatsForRoom(GameConnectionState connection, QuestAdventureState run, long leaderId)
    {
        if (connection.QuestAdventure != run || !run.Profile.Ordinary || run.TownBots.Length != 0 ||
            run.Clear || run.Settled || connection.CanDeployTownVisitors ||
            connection.Session.SelectedCharacterId != leaderId ||
            connection.Session.AccountId is not long accountId ||
            run.Profile.IsTrainingRoom || run.Profile.IsBoostUpTraining ||
            InvitedVisitors(connection).Length == 0) return;
        AiCompanionConfig cfg = GetConfig(accountId);
        if (cfg.Enabled && GetActiveCompanions(accountId, leaderId, EliteCompanionWireCn115.MaxCompanions).Count > 0)
            return;
        FillTownVisitorSeats(connection, run, 0, 0);
    }

    /// <summary>
    /// Pushes N1754 (scripted slots 0xE1/0xE2/0xE3 when Lua tactics enabled, or real slots in native mode)
    /// + N1382 (full r12b=1 companion snapshots) + N1879 (mode=2 done) before/during dungeon entry.
    /// Freezes the exact deployed companion character IDs per (RunId, LeaderCharacterId) so mid-run
    /// C1811 syncs, kill rewards, clear rewards, and reconnects always match the deployed roster.
    /// </summary>
    public async Task<bool> SyncForDungeonEntryAsync(
        GameConnectionState connection,
        CharacterRecord leader,
        bool isBoostUpTraining,
        int otherHumanPartyMembers,
        CancellationToken ct,
        string? runId = null,
        IReadOnlyList<(long AccountId, long CharacterId)>? sharedPartyMembers = null)
    {
        if (connection.Cn115KeyMaterial is not { Length: 334 }
            || connection.Session.State != SessionState.CharacterSelected)
        {
            return false;
        }

        string? effectiveRunId = !string.IsNullOrWhiteSpace(runId) ? runId : connection.QuestAdventure?.RunId;
        if (isBoostUpTraining)
        {
            if (!string.IsNullOrWhiteSpace(effectiveRunId))
            {
                connection.PendingAiCompanionDeployment = null;
                _pendingDeploymentByLeader.TryRemove(leader.Id, out _);
                FreezeRunRoster(leader.AccountId, leader.Id, effectiveRunId, Array.Empty<long>());
            }
            else
            {
                connection.PendingAiCompanionDeployment = (leader.Id, Array.Empty<long>());
                _pendingDeploymentByLeader[leader.Id] = Array.Empty<(long, long)>();
            }
            return false;
        }

        long sourceAccountId = leader.AccountId;
        AiCompanionConfig cfg = GetConfig(leader.AccountId);
        IReadOnlyList<CharacterRecord> companions;
        if (!string.IsNullOrWhiteSpace(effectiveRunId)
            && TryGetFrozenRunRosterEntries(effectiveRunId, leader.Id, out long frozenAccountId, out var existingFrozenEntries))
        {
            connection.PendingAiCompanionDeployment = null;
            _pendingDeploymentByLeader.TryRemove(leader.Id, out _);
            sourceAccountId = frozenAccountId > 0 ? frozenAccountId : leader.AccountId;
            cfg = GetConfig(sourceAccountId);
            companions = ResolveCharactersByEntries(leader.Id, existingFrozenEntries);
        }
        else
        {
            int runOtherHumans = connection.QuestAdventure != null ? CountOtherHumansInRun(connection.QuestAdventure) : 0;
            int sharedOtherHumans = sharedPartyMembers != null && sharedPartyMembers.Count > 1 ? sharedPartyMembers.Count - 1 : 0;
            int totalOtherHumans = Math.Max(Math.Max(0, otherHumanPartyMembers), Math.Max(runOtherHumans, sharedOtherHumans));
            int openSlots = Math.Clamp(EliteCompanionWireCn115.MaxCompanions - totalOtherHumans, 0, EliteCompanionWireCn115.MaxCompanions);

            if (openSlots == 0)
            {
                companions = Array.Empty<CharacterRecord>();
            }
            else if (sharedPartyMembers != null && sharedPartyMembers.Count > 1)
            {
                var shared = ResolveSharedPartyCompanions(sharedPartyMembers, openSlots);
                if (shared.Companions.Count > 0)
                {
                    sourceAccountId = shared.PrimaryAccountId;
                    cfg = shared.PrimaryConfig;
                    companions = shared.Companions;
                }
                else
                {
                    companions = Array.Empty<CharacterRecord>();
                }
            }
            else
            {
                companions = cfg.Enabled
                    ? GetActiveCompanions(leader.AccountId, leader.Id, openSlots)
                    : Array.Empty<CharacterRecord>();
            }

            (long AccountId, long CharacterId)[] deployedEntries = companions.Select(c => (c.AccountId, c.Id)).ToArray();
            long[] deployedIds = companions.Select(c => c.Id).ToArray();
            if (!string.IsNullOrWhiteSpace(effectiveRunId))
            {
                FreezeRunRosterEntries(sourceAccountId, leader.Id, effectiveRunId, deployedEntries);
                connection.PendingAiCompanionDeployment = null;
                _pendingDeploymentByLeader.TryRemove(leader.Id, out _);
            }
            else
            {
                connection.PendingAiCompanionDeployment = (leader.Id, deployedIds);
                _pendingDeploymentByLeader[leader.Id] = deployedEntries;
            }
        }

        if (connection.QuestAdventure is { } activeAdv
            && !activeAdv.Profile.IsPractice
            && !activeAdv.Profile.IsBoostUpTraining
            && !activeAdv.Profile.IsTrainingRoom)
        {
            int dgnId = (int)activeAdv.Profile.Id;
            if (dgnId > 0)
            {
                _dungeonLearning?.OnDungeonEnter(leader.Id, dgnId, activeAdv.Profile.Ordinary ? MapGimmicks(activeAdv) : null);
            }
        }

        if (connection.QuestAdventure is { } adventure && adventure.RunId == effectiveRunId
            && (sharedPartyMembers == null || sharedPartyMembers.Count <= 1))
            FillTownVisitorSeats(connection, adventure, companions.Count, otherHumanPartyMembers);
        if (companions.Count == 0 && connection.QuestAdventure?.TownBots.Length is not > 0)
        {
            return false;
        }

        bool allOwnCompanions = companions.All(c => c.AccountId == leader.AccountId);
        bool anyOwnCompanions = companions.Any(c => c.AccountId == leader.AccountId);
        bool anySkillOrAwakenChanged = false;
        var refreshed = new List<CharacterRecord>(companions.Count);
        foreach (CharacterRecord comp in companions)
        {
            CharacterRecord latest = comp;
            bool own = comp.AccountId == leader.AccountId;
            AiCompanionConfig ownerCfg = own ? GetConfig(comp.AccountId) : cfg;
            if (own && (ownerCfg.AutoSkill || ownerCfg.AutoAwaken))
            {
                latest = TryAutoOptimizeSkills(comp, ownerCfg);
                if (latest.Awakening != comp.Awakening || latest.Level != comp.Level)
                {
                    anySkillOrAwakenChanged = true;
                }
            }
            refreshed.Add(latest);
        }

        if (anyOwnCompanions)
        {
            // Only invalidate global ETag/cache when skills/awakenings actually changed; still ensure local file exists on Windows.
            bool localMissing = OperatingSystem.IsWindows()
                && !string.IsNullOrWhiteSpace(LocalClientDirectory)
                && !File.Exists(Path.Combine(Path.GetFullPath(LocalClientDirectory), ".dnf115-mods", "robot-tactics.lua"));
            if (anySkillOrAwakenChanged || localMissing)
            {
                TryWriteLocalTacticsLua(leader.AccountId, markDirty: anySkillOrAwakenChanged);
            }
        }

        return await PushTagBundleAsync(
            connection,
            leader,
            cfg,
            refreshed,
            sendN1754: true,
            useScriptedN1754: !allOwnCompanions || !string.Equals(cfg.TacticsMode, "native", StringComparison.OrdinalIgnoreCase),
            contextLabel: "DUNGEON",
            ct).ConfigureAwait(false);
    }

    // Board nodes publish N28/N29/N3 directly, outside QuestAdventure. Never borrow the
    // ordinary pending roster: it would bind the board characters to the next quest.
    internal async Task ClearBoardSceneBeforeN28Async(GameConnectionState c, CancellationToken ct, bool advanceAttempt = false)
    {
        if (advanceAttempt && !string.IsNullOrEmpty(c.BoardAiRunId) && _advancedBoardRuns.TryAdd(c.BoardAiRunId, 0))
        {
            if (_advancedBoardRuns.Count > 2048)
            {
                _advancedBoardRuns.Clear();
            }
            int lastColon = c.BoardAiRunId.LastIndexOf(':');
            if (lastColon > 0)
            {
                string prefix = c.BoardAiRunId.Substring(0, lastColon);
                _boardAttemptCounters.AddOrUpdate(prefix, 1, (_, v) => v + 1);
                if (_boardAttemptCounters.Count > 2048)
                {
                    _boardAttemptCounters.Clear();
                }
            }
        }
        bool hadRoster = !string.IsNullOrEmpty(c.BoardAiRunId) || c.AiCompanionDungeonSelectionArmed;
        c.BoardAiRunId = string.Empty;
        c.AiCompanionDungeonSelectionArmed = false;
        if (!hadRoster || c.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        await Cn115EliteCompanionWire.SendSync522Async(c,
            EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, new[] { -1, -1, -1 }),
            "AI-PARTY-BOARD-CLEAR", _log, ct).ConfigureAwait(false);
    }

    internal async Task ClearDungeonSelectionIfArmedAsync(GameConnectionState c, string label, CancellationToken ct)
    {
        if (!c.AiCompanionDungeonSelectionArmed || c.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        c.AiCompanionDungeonSelectionArmed = false;
        int[] emptySlots = new int[EliteCompanionWireCn115.MaxCompanions];
        Array.Fill(emptySlots, -1);
        await Cn115EliteCompanionWire.SendSync522Async(c,
            EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, emptySlots),
            label, _log, ct).ConfigureAwait(false);
    }

    internal async Task SendColdStartTagDonePulseAsync(GameConnectionState connection, string context, CancellationToken ct)
    {
        if (connection.Cn115KeyMaterial is not { Length: 334 }
            || connection.Session.State != SessionState.CharacterSelected
            || !connection.AiCompanionDungeonSelectionArmed)
        {
            return;
        }
        byte[] n1879Body = EliteCompanionWireCn115.BuildTagInfoDone(EliteCompanionWireCn115.Mode);
        await SendNotificationAsync(connection, EliteCompanionWireCn115.TagDoneNotification, n1879Body, compressed: false, "AI-PARTY-COLDSTART-N1879", ct).ConfigureAwait(false);
        _log.Write(ProtocolLogLevel.Info, "AI-PARTY", $"Cold-start post-N30 N1879 pulse sent ({context})", connection.ConnectionId);
    }

    /// <summary>
    /// Full cold-start rearm (N1754 + N1382 + N1879) triggered by the launcher bridge when the native DLL's
    /// 15/15 hooks activate inside a dungeon yet roomSpawns is still 0 (for example if Hook #3/#4 were not yet
    /// installed when the initial post-N3 bundle arrived). Rate-limited per connection and safe for both
    /// QuestAdventure runs and Diregie/Board scenes.
    /// </summary>
    public async Task<bool> TryRearmActiveDungeonColdStartAsync(GameConnectionState connection, string reason, CancellationToken ct)
    {
        if (connection.Disconnected.IsCancellationRequested || connection.StreamBroken
            || connection.Cn115KeyMaterial is not { Length: 334 }
            || connection.Session.AccountId is not long accountId)
            return false;

        // The 1.2.8 launcher's authenticated coldstart-rearm report can arrive in town
        // or after the first room. Do not treat partial startup or the server's timer as ready.
        bool readyReport = reason == "ready62-zero-spawn";
        if (readyReport && !connection.CanDeployTownVisitors)
        {
            connection.TownCompanionBridgeAccount = accountId;
            _log.Write(ProtocolLogLevel.Info, "AI-PARTY", "Town visitor bridge ready", connection.ConnectionId);
        }
        // Prefer the full visitors until the first APC dispatch. After that, keep the
        // capability for the next run without putting a second team in the same room.
        if (connection.QuestAdventure?.VisitorApcs is { SentGeneration: >= 0 }) return false;
        bool visitorRun = connection.QuestAdventure is { AiCompanionsSynced: true, TownBots.Length: > 0 };
        bool firstDelivery = visitorRun && readyReport && !connection.QuestAdventure!.TownVisitorSelectionSent;
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.SelectedCharacterId is not long characterId
            || (visitorRun ? !firstDelivery : !connection.AiCompanionDungeonSelectionArmed))
            return false;

        // A delayed first selection is not a replay of the previous run's own-character bundle.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!firstDelivery && (now - connection.AiCompanionLastColdStartRearmUtc) < TimeSpan.FromSeconds(2))
        {
            return false;
        }

        string? runId = null;
        string context = reason;
        if (connection.QuestAdventure is { } run)
        {
            if (run.Clear || run.Settled || run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
            {
                return false;
            }
            runId = run.RunId;
            context = $"dungeon={run.Profile.Id} room={run.Room} reason={reason}";
        }
        else if (!string.IsNullOrWhiteSpace(connection.BoardAiRunId))
        {
            runId = connection.BoardAiRunId;
            context = $"board={runId} reason={reason}";
        }
        else
        {
            return false;
        }

        connection.AiCompanionLastColdStartRearmUtc = now;
        connection.AiCompanionHooksWarmed = true;

        if (!string.IsNullOrWhiteSpace(runId)
            && _characters.Find(accountId, characterId) is { } leader
            && TryGetFrozenRunRosterEntries(runId, leader.Id, out long sourceAccountId, out var frozenEntries)
            && (frozenEntries.Length > 0 || connection.QuestAdventure?.TownBots.Length > 0))
        {
            long effectiveAccountId = sourceAccountId > 0 ? sourceAccountId : leader.AccountId;
            AiCompanionConfig cfg = GetConfig(effectiveAccountId);
            IReadOnlyList<CharacterRecord> companions = ResolveCharactersByEntries(leader.Id, frozenEntries);
            if (companions.Count > 0 || connection.QuestAdventure?.TownBots.Length > 0)
            {
                bool allOwn = companions.All(c => c.AccountId == leader.AccountId);
                if (firstDelivery && connection.QuestAdventure is { } pendingRun)
                    pendingRun.VisitorApcs = null;
                await PushTagBundleAsync(
                    connection,
                    leader,
                    cfg,
                    companions,
                    sendN1754: true,
                    useScriptedN1754: !allOwn || !string.Equals(cfg.TacticsMode, "native", StringComparison.OrdinalIgnoreCase),
                    contextLabel: $"COLDSTART-REARM({context})",
                    ct).ConfigureAwait(false);
                return true;
            }
        }

        if (visitorRun) return false;
        await SendColdStartTagDonePulseAsync(connection, $"rearm:{context}", ct).ConfigureAwait(false);
        return true;
    }

    // Actors a room clears without (flowers, switches). A template that also has to be killed
    // somewhere in the dungeon, or is a boss, is a real monster.
    private static int[] MapGimmicks(QuestAdventureState run)
    {
        var rows = run.Profile.Rooms.SelectMany(r => r.Scenes).SelectMany(s => s.Map.Records.Select(r => (
            Template: BinaryPrimitives.ReadInt32LittleEndian(r.AsSpan(8)),
            Gimmick: r[13] != 3 && s.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)))))).ToArray();
        return rows.Where(r => r.Gimmick).Select(r => r.Template)
            .Except(rows.Where(r => !r.Gimmick).Select(r => r.Template)).ToArray();
    }

    internal async Task SyncBoardSceneAsync(GameConnectionState c, long account, long actor,
        string runKey, byte party, int dungeon, int humans, bool combat, CancellationToken ct,
        IReadOnlyList<(long AccountId, long CharacterId)>? sharedPartyMembers = null)
    {
        if (c.Session.AccountId != account || c.Session.SelectedCharacterId != actor
            || c.Session.State != SessionState.CharacterSelected || c.Cn115KeyMaterial is not { Length: 334 })
            return;

        bool hadRoster = !string.IsNullOrEmpty(c.BoardAiRunId) || c.AiCompanionDungeonSelectionArmed;
        c.BoardAiRunId = string.Empty;
        if (combat && humans is >= 1 and <= 3 && _characters.Find(account, actor) is { } leader)
        {
            string baseKey = $"diregie:{runKey}:{party}:{dungeon}:{humans}";
            int attempt = _boardAttemptCounters.GetValueOrDefault(baseKey, 0);
            string id = $"{baseKey}:{attempt}";
            _dungeonLearning?.OnDungeonEnter(actor, dungeon);
            if (await SyncForDungeonEntryAsync(c, leader, false, humans - 1, ct, id, sharedPartyMembers).ConfigureAwait(false))
            {
                c.BoardAiRunId = id;
                _log.Write(ProtocolLogLevel.Info, "AI-PARTY",
                    $"Board post-N3 dungeon={dungeon} party={party} humans={humans} attempt={attempt} shared={(sharedPartyMembers?.Count ?? 1)}", c.ConnectionId);
                return;
            }
        }
        if (hadRoster)
        {
            c.AiCompanionDungeonSelectionArmed = false;
            await Cn115EliteCompanionWire.SendSync522Async(c,
                EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, new[] { -1, -1, -1 }),
                "AI-PARTY-BOARD-CLEAR", _log, ct).ConfigureAwait(false);
        }
    }

    private async Task<bool> PushTagBundleAsync(
        GameConnectionState connection,
        CharacterRecord leader,
        AiCompanionConfig cfg,
        IReadOnlyList<CharacterRecord> refreshed,
        bool sendN1754,
        bool useScriptedN1754,
        string contextLabel,
        CancellationToken ct)
    {
        var run = connection.QuestAdventure;
        if (run?.VisitorApcs != null) return false; // C1811 is a query, not a spawn.
        var visitors = run?.TownBots ?? [];
        if (visitors.Length > 0 && !connection.CanDeployTownVisitors)
        {
            if (sendN1754 && refreshed.Count == 0 && run != null &&
                Cn115QuestAdventure.TrySelectVisitorApcs(connection, run, leader.Id, _log))
            {
                await Cn115ChatHandler.SendLocalChatNoticeAsync(connection, checked((ushort)leader.Id),
                    "[假人陪玩] 本局尝试使用同职业助战人偶，外观和技能以人偶为准。", ct).ConfigureAwait(false);
                return false; // no Elite Squad slots, including pending ones from a previous run
            }
            // Keep the invited outfit frozen for a late ready report. Never send synthetic
            // character selections to a vanilla client or overwrite the player's own actor.
            if (sendN1754)
            {
                _log.Write(ProtocolLogLevel.Info, "AI-PARTY", $"Deferred {visitors.Length} visitor(s) [{contextLabel}]: waiting for companion bridge", connection.ConnectionId);
                await Cn115ChatHandler.SendLocalChatNoticeAsync(connection, checked((ushort)leader.Id),
                    "[假人陪玩] 伙伴模块尚未就绪，队友暂时留在城镇。", ct).ConfigureAwait(false);
            }
            visitors = [];
            if (refreshed.Count == 0) return false;
        }
        if (visitors.Length > 0)
        {
            // Like a shared squad, a visitor is not in the owner's character list. Never
            // refer to a vacant account slot: use the existing external companion positions.
            useScriptedN1754 = true;
            refreshed = refreshed.Concat(visitors.Select(b => b.Character)).Take(EliteCompanionWireCn115.MaxCompanions).ToArray();
        }
        if (sendN1754)
        {
            byte[] n1754Body = useScriptedN1754
                ? EliteCompanionWireCn115.BuildScriptedDungeonSelection522(refreshed.Count)
                : EliteCompanionWireCn115.BuildSelection522(
                    EliteCompanionWireCn115.Mode,
                    refreshed.Select(c => c.Slot).ToArray());
            await Cn115EliteCompanionWire.SendSync522Async(connection, n1754Body, "AI-PARTY-N1754", _log, ct).ConfigureAwait(false);
            connection.AiCompanionDungeonSelectionArmed = refreshed.Count > 0;
        }

        ushort ownerUid = SafeWireUid(leader.Id, reservedOther: 0);
        var usedUids = new HashSet<ushort> { ownerUid };
        EliteCompanionWireCn115.CompanionSnapshot[] snapshots = refreshed
            .Select((c, idx) => BuildCompanionSnapshot(c, (byte)(idx + 1), AllocateUniqueWireUid(c.Id, usedUids),
                visitors.FirstOrDefault(b => ReferenceEquals(b.Character, c))))
            .ToArray();
        byte[] n1382Body = EliteCompanionWireCn115.BuildTagInfo(ownerUid, snapshots);
        byte[] n1879Body = EliteCompanionWireCn115.BuildTagInfoDone(EliteCompanionWireCn115.Mode);

        await SendNotificationAsync(connection, EliteCompanionWireCn115.TagInfoNotification, n1382Body, compressed: true, "AI-PARTY-N1382", ct).ConfigureAwait(false);
        await SendNotificationAsync(connection, EliteCompanionWireCn115.TagDoneNotification, n1879Body, compressed: false, "AI-PARTY-N1879", ct).ConfigureAwait(false);

        if (sendN1754 && visitors.Length > 0 && connection.QuestAdventure is { } sentRun)
            sentRun.TownVisitorSelectionSent = true;
        _log.Write(
            ProtocolLogLevel.Info,
            "AI-PARTY",
            $"Synced {refreshed.Count} companion(s) [{contextLabel}] mode={cfg.TacticsMode} sendN1754={sendN1754} scripted={useScriptedN1754} n1382={n1382Body.Length}B names=[{string.Join(",", refreshed.Select(c => $"{c.Name}(Lv{c.Level})"))}]",
            connection.ConnectionId);
        return refreshed.Count > 0;
    }

    /// <summary>
    /// Handles C1811 (REQUEST_APC_TAG_INFO) for group=2 (Elite Squad / AI Companion).
    /// Returns true if handled (group=2), false if caller should fall through to group=3 (BoostUp).
    /// </summary>
    public async Task<bool> TryHandleTagInfoRequestAsync(
        GameConnectionState connection,
        ReadOnlyMemory<byte> frame,
        CancellationToken ct)
    {
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId
            || connection.Session.SelectedCharacterId is not long characterId
            || connection.Cn115KeyMaterial is not { Length: 334 } keys
            || frame.Length != 21)
        {
            return false;
        }

        byte[] plain = Cn115PacketCipher.Transform(keys, EliteCompanionWireCn115.TagRequestCommand, frame.Span.Slice(13), encrypt: false);
        if (!EliteCompanionWireCn115.TryParseTagRequest(plain, out int group) || group != EliteCompanionWireCn115.Mode)
        {
            return false;
        }

        CharacterRecord? leader = _characters.Find(accountId, characterId);
        if (leader == null)
        {
            return true;
        }

        bool isBoostUp = connection.QuestAdventure?.Profile.IsBoostUpTraining == true;
        // C1811 is a read, not a deployment. Before N3 there may be no roster yet.
        // Calling the settlement resolver here would persist an empty roster for the whole run.
        bool awaitingRoster = connection.QuestAdventure is { AiCompanionsSynced: false } entering
            && !TryGetFrozenRunRoster(entering.RunId, leader.Id, out _);
        if (awaitingRoster)
        {
            _log.Write(ProtocolLogLevel.Info, "AI-PARTY", "C1811 before deployment: ACK only; roster deferred to room entry", connection.ConnectionId);
        }
        if (!isBoostUp && !awaitingRoster)
        {
            AiCompanionConfig cfg = GetConfig(leader.AccountId);
            QuestAdventureState? activeRun = connection.QuestAdventure;
            string? boardId = connection.BoardAiRunId;
            bool inDungeon = activeRun != null || boardId != null;
            IReadOnlyList<CharacterRecord> active;
            if (boardId != null)
            {
                active = boardId.Length > 0 && TryGetFrozenRunRosterEntries(boardId, leader.Id, out _, out var boardEntries)
                    ? ResolveCharactersByEntries(leader.Id, boardEntries)
                    : Array.Empty<CharacterRecord>();
            }
            else if (activeRun != null)
            {
                active = GetFrozenCompanionsForDisplay(leader, activeRun);
            }
            else if (connection.QuestDungeonMenu
                && connection.PendingAiCompanionDeployment is { } pending
                && pending.LeaderCharacterId == leader.Id)
            {
                active = ResolveCharactersByIds(leader.AccountId, leader.Id, pending.CompanionIds);
            }
            else
            {
                active = cfg.Enabled
                    ? GetActiveCompanions(leader.AccountId, leader.Id, EliteCompanionWireCn115.MaxCompanions)
                    : Array.Empty<CharacterRecord>();
            }

            var refreshed = new List<CharacterRecord>(active.Count);
            bool anyOwnedCompanions = false;
            foreach (CharacterRecord comp in active)
            {
                bool own = comp.AccountId == leader.AccountId;
                if (own)
                {
                    anyOwnedCompanions = true;
                }
                CharacterRecord latest = (own && (cfg.AutoSkill || cfg.AutoAwaken)) ? TryAutoOptimizeSkills(comp, cfg) : comp;
                refreshed.Add(latest);
            }
            if (anyOwnedCompanions && refreshed.Count > 0)
            {
                TryWriteLocalTacticsLua(leader.AccountId);
            }

            // Do NOT overwrite N1754 on C1811: town already holds real slots (so overwriting with 0xE1 caused
            // both an unnecessary second C1811 echo and blanked town squad slots), while dungeon entry already
            // pushed N1754(0xE1..0xE3) via SyncForDungeonEntryAsync.
            await PushTagBundleAsync(
                connection,
                leader,
                cfg,
                refreshed,
                sendN1754: false,
                useScriptedN1754: inDungeon && !string.Equals(cfg.TacticsMode, "native", StringComparison.OrdinalIgnoreCase),
                contextLabel: inDungeon ? "C1811-DUNGEON" : "C1811-TOWN",
                ct).ConfigureAwait(false);

            // If the player entered a normal town with previously saved companions and has no active party/raid yet,
            // auto-restore the native town N9 party HUD so top-left portraits and native "请离队伍/退出队伍" work immediately.
            // Never push a Mode-0 town N9 party inside a Raid channel so native "创建攻坚队" stays unlocked.
            if (!inDungeon && refreshed.Count > 0 && connection.QuestTownId.HasValue
                && OrdinaryParties != null && OrdinaryParties.Find(connection) == null
                && IsInOtherGroup?.Invoke(leader.AccountId, leader.Id) != true
                && IsRaidChannel?.Invoke(connection) != true)
            {
                if (TownPresence != null)
                {
                    await TownPresence.ReconcileAsync(ct).ConfigureAwait(false);
                }
                await SyncTownCompanionPartyHudAsync(connection, leader.AccountId, leader.Id, refreshed.Select(a => a.Id).ToArray(), ct).ConfigureAwait(false);
            }
        }
        await SendReplyAsync(connection, EliteCompanionWireCn115.TagRequestCommand, EliteCompanionWireCn115.BuildTagRequestAccepted(), "AI-PARTY-S1811", ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Restores real character slots in N1754 when returning to town so the native Explorer Club /
    /// Elite Squad UI continues displaying the player's actual chosen characters rather than 0xE1..0xE3.
    /// </summary>
    public async Task RestoreTownSelectionAsync(
        GameConnectionState connection,
        long accountId,
        long characterId,
        CancellationToken ct)
    {
        connection.BoardAiRunId = null;
        connection.PendingAiCompanionDeployment = null;
        connection.AiCompanionDungeonSelectionArmed = false;
        if (characterId > 0)
        {
            _pendingDeploymentByLeader.TryRemove(characterId, out _);
        }
        if (accountId <= 0 || characterId <= 0
            || connection.Session.State != SessionState.CharacterSelected
            || connection.Cn115KeyMaterial is not { Length: 334 })
        {
            return;
        }
        AiCompanionConfig cfg = GetConfig(accountId);
        bool hadVisitors = OrdinaryParties?.Find(connection)?.Members.Any(m => m.TownBot != null) == true;
        if (cfg.Enabled || hadVisitors)
        {
            int[] realSlots = cfg.Enabled ? _eliteStore.LoadSelectionSlots(accountId, characterId, EliteCompanionWireCn115.Mode) : [];
            if (hadVisitors || realSlots.Any(s => s >= 0))
            {
                await Cn115EliteCompanionWire.SendSync522Async(
                    connection,
                    EliteCompanionWireCn115.BuildSelection522(EliteCompanionWireCn115.Mode, realSlots),
                    "AI-PARTY-TOWN-RESTORE",
                    _log,
                    ct).ConfigureAwait(false);
            }
        }

        // Automatically restore the native left-side town party HUD if it was suspended before dungeon gate/entry.
        await RestoreSuspendedTownPartyAsync(connection, ct).ConfigureAwait(false);

        // Refresh L-key social friend list so newly leveled companions display their updated levels immediately.
        if (NativeFriends != null)
        {
            try
            {
                await NativeFriends.SyncAsync(connection, ct, force: true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", "Town social companion refresh skipped: " + ex.Message, connection.ConnectionId);
            }
        }
    }

    /// <summary>
    /// Restores the native town N9 companion party HUD (and reconciles live town companion models)
    /// after cancelling a dungeon gate (C132) or returning from a dungeon to town.
    /// </summary>
    public async Task RestoreSuspendedTownPartyAsync(GameConnectionState connection, CancellationToken ct)
    {
        if (!connection.CompanionTownPartySuspended)
        {
            return;
        }
        connection.CompanionTownPartySuspended = false;
        if (IsRaidChannel?.Invoke(connection) == true)
        {
            return;
        }
        if (OrdinaryParties?.Find(connection) is { } suspendedParty
            && Cn115PartyDirectory.IsCompanionOnlyParty(suspendedParty)
            && PartyCreate != null)
        {
            try
            {
                if (TownPresence != null)
                {
                    await TownPresence.ReconcileAsync(ct).ConfigureAwait(false);
                }
                await PartyCreate.PublishAsync(suspendedParty, ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", "Town companion party HUD restore skipped: " + ex.Message, connection.ConnectionId);
            }
        }
    }

    // ==================== EXP & LEVELING PROGRESSION ====================

    /// <summary>
    /// Awards persistent, idempotent monster kill XP and advances hunt quests for active AI companions.
    /// </summary>
    public IReadOnlyList<AiCompanionXpAwardResult> OnLeaderMonsterKill(
        CharacterRecord leader,
        QuestAdventureState run,
        ushort monsterInstance,
        int monsterTemplateId,
        byte monsterLevel,
        byte monsterGrade)
    {
        if (run.Profile.IsPractice || run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }
        if (monsterTemplateId > 0)
        {
            _dungeonLearning?.OnMonsterKilled((int)run.Profile.Id, monsterTemplateId, monsterGrade);
        }
        IReadOnlyList<CharacterRecord> companions = GetFrozenCompanionsForRun(leader, run);
        if (companions.Count == 0)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }
        AiCompanionConfig cfg = GetConfig(leader.AccountId);

        // 1. Sync hunt quest kill progress if enabled.
        if (cfg.AutoQuestSync && _questRuntime != null && monsterTemplateId > 0)
        {
            var questRun = new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)run.CurrentRoom.Map.MapId);
            string huntKey = $"ai:{run.RunId}:kill:{run.Room}:{run.Layer}:{monsterInstance}";
            foreach (CharacterRecord comp in companions)
            {
                try
                {
                    _questRuntime.Monster(comp, questRun, monsterTemplateId, huntKey);
                }
                catch (Exception ex)
                {
                    _log.Write(ProtocolLogLevel.Warn, "AI-QUEST", $"Monster quest sync failed char={comp.Id}: {ex.Message}");
                }
            }
        }

        // 2. Award monster XP if enabled.
        if (!cfg.AutoXpSync || run.Profile.DisableExperience || run.Abyss != null || _ordinaryRewards == null || _questRewards == null)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }
        if ((uint)(monsterGrade - 5) <= 4u)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }

        uint baseXp = _ordinaryRewards.Experience(monsterLevel);
        uint monsterXp = run.Profile.IsWeiyang
            ? baseXp
            : (_settlement?.MonsterExperience(baseXp, run.Profile, leader.AccountId) ?? baseXp);
        if (monsterXp == 0)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }

        string xpKey = $"kill:{run.RunId}:{run.Room}:{run.Layer}:{monsterInstance}";
        var awards = new List<AiCompanionXpAwardResult>(companions.Count);
        foreach (CharacterRecord comp in companions)
        {
            AiCompanionXpAwardResult award = AwardCompanionExperience(comp, xpKey, monsterXp, cfg, unlockTutorialOnLevelUp: true);
            if (award.Applied)
            {
                awards.Add(award);
            }
        }
        return awards;
    }

    /// <summary>
    /// Awards persistent, idempotent dungeon-clear XP and advances clear-room/clear-dungeon quests for active AI companions.
    /// Returns optional concise Chinese notification lines when any companion leveled up or awakened.
    /// </summary>
    public IReadOnlyList<AiCompanionXpAwardResult> OnLeaderDungeonClear(
        CharacterRecord leader,
        QuestAdventureState run,
        int? clearedLayerMap = null)
    {
        if (run.Profile.IsPractice || run.Profile.IsBoostUpTraining || run.Profile.IsTrainingRoom)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }
        _dungeonLearning?.OnDungeonCleared(leader.Id, (int)run.Profile.Id);
        IReadOnlyList<CharacterRecord> companions = GetFrozenCompanionsForRun(leader, run);
        if (companions.Count == 0)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }
        AiCompanionConfig cfg = GetConfig(leader.AccountId);

        // 1. Advance ClearMap / ClearDungeon / ClearRooms quest objectives for companions.
        if (cfg.AutoQuestSync && _questRuntime != null)
        {
            var questRun = new PvfQuestObjectives.Run((int)run.Profile.Id, run.Profile.Difficulty, (int)run.CurrentRoom.Map.MapId);
            foreach (CharacterRecord comp in companions)
            {
                try
                {
                    DungeonQuestProgress[] plan = _questRuntime.ClearPlan(comp, questRun, clearedLayerMap);
                    foreach (DungeonQuestProgress item in plan)
                    {
                        if (item.Remaining == 0)
                        {
                            _characters.CompleteQuestObjective(comp.AccountId, comp.Id, item.Quest);
                        }
                        else
                        {
                            _characters.RecordQuestEvent(comp.AccountId, comp.Id, item.Quest, $"ai:clear:{run.RunId}", item.Expected);
                        }
                    }
                    _questRuntime.ClearedRooms(comp, questRun, Math.Max(1, run.ClearedPhysicalRooms.Count));
                    _questRuntime.SideRoomCleared(comp, questRun);
                }
                catch (Exception ex)
                {
                    _log.Write(ProtocolLogLevel.Warn, "AI-QUEST", $"Dungeon clear quest sync failed char={comp.Id}: {ex.Message}");
                }
            }
        }

        // 2. Award dungeon clear XP if enabled.
        if (!cfg.AutoXpSync || run.Profile.DisableExperience || _questRewards == null)
        {
            return Array.Empty<AiCompanionXpAwardResult>();
        }

        var results = new List<AiCompanionXpAwardResult>(companions.Count);
        string clearKey = $"clear:{run.RunId}";
        foreach (CharacterRecord comp in companions)
        {
            uint clearXp = ComputeClearExperience(comp, run.Profile);
            if (clearXp == 0)
            {
                continue;
            }
            AiCompanionXpAwardResult award = AwardCompanionExperience(comp, clearKey, clearXp, cfg, unlockTutorialOnLevelUp: true);
            if (award.Applied)
            {
                results.Add(award);
            }
        }
        return results;
    }

    private uint ComputeClearExperience(CharacterRecord companion, QuestAdventureProfile profile)
    {
        if (companion.Level >= _maxLevel || profile.DisableExperience || profile.IsWeiyang)
        {
            return 0u;
        }
        if (_settlement != null)
        {
            try
            {
                SpecialDungeonExperience? prepared = _settlement.PrepareSpecial(companion, profile);
                if (prepared != null && prepared.Amount > 0)
                {
                    return prepared.Amount;
                }
            }
            catch
            {
                // Fall back to profile base experience when account experience source is absent (e.g. minimal unit test fixtures).
            }
        }
        if (profile.Experience > 0)
        {
            return profile.Experience;
        }
        if (_ordinaryRewards != null)
        {
            return _ordinaryRewards.Experience(Math.Max((byte)1, profile.BasisLevel)) * 4u;
        }
        return 0u;
    }

    private sealed record CompanionProgressRow(long Id, long AccountId, string Name, byte Level, long Experience, byte Awakening, bool TutorialCompleted);

    private AiCompanionXpAwardResult AwardCompanionExperience(
        CharacterRecord companion,
        string eventKey,
        uint rawAmount,
        AiCompanionConfig cfg,
        bool unlockTutorialOnLevelUp)
    {
        EnsureSchema();
        if (rawAmount == 0 || _questRewards == null || IsCharacterOnline?.Invoke(companion.Id) == true)
        {
            return new AiCompanionXpAwardResult(companion.Id, companion.Name, companion.Level, companion.Level, companion.Awakening, companion.Awakening, 0, false);
        }

        long maxExp = _questRewards.MaximumExperience(_maxLevel);
        byte oldLevel;
        byte newLevel;
        byte oldAwak;
        uint granted;
        bool applied;

        using (SqliteConnection conn = _factory.Open())
        using (SqliteTransaction tx = conn.BeginTransaction(deferred: false))
        {
            CompanionProgressRow? fresh = ReadProgressRow(conn, tx, companion.AccountId, companion.Id);
            if (fresh == null)
            {
                tx.Rollback();
                return new AiCompanionXpAwardResult(companion.Id, companion.Name, companion.Level, companion.Level, companion.Awakening, companion.Awakening, 0, false);
            }

            oldLevel = fresh.Level;
            oldAwak = fresh.Awakening;
            long room = Math.Max(0L, maxExp - fresh.Experience);
            granted = (uint)Math.Min(rawAmount, room);

            using (SqliteCommand rec = conn.CreateCommand())
            {
                rec.Transaction = tx;
                rec.CommandText = "INSERT OR IGNORE INTO ai_companion_xp_receipt(character_id, event_key, experience) VALUES($c, $k, $x)";
                rec.Parameters.AddWithValue("$c", fresh.Id);
                rec.Parameters.AddWithValue("$k", eventKey);
                rec.Parameters.AddWithValue("$x", (long)granted);
                applied = rec.ExecuteNonQuery() > 0;
            }

            if (!applied)
            {
                tx.Rollback();
                return new AiCompanionXpAwardResult(fresh.Id, fresh.Name, oldLevel, oldLevel, oldAwak, oldAwak, 0, false);
            }

            long totalExp = checked(fresh.Experience + granted);
            newLevel = granted == 0 ? oldLevel : Math.Min(_maxLevel, Math.Max(oldLevel, _questRewards.Level(totalExp)));
            bool markTutorial = unlockTutorialOnLevelUp && !fresh.TutorialCompleted && newLevel >= 2;

            using (SqliteCommand upd = conn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = markTutorial
                    ? "UPDATE character SET experience=$e, level=$l, tutorial_completed=1 WHERE character_id=$c AND account_id=$a"
                    : "UPDATE character SET experience=$e, level=$l WHERE character_id=$c AND account_id=$a";
                upd.Parameters.AddWithValue("$e", totalExp);
                upd.Parameters.AddWithValue("$l", newLevel);
                upd.Parameters.AddWithValue("$c", fresh.Id);
                upd.Parameters.AddWithValue("$a", fresh.AccountId);
                upd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        byte newAwak = oldAwak;
        if (newLevel > oldLevel && (cfg.AutoSkill || cfg.AutoAwaken))
        {
            CharacterRecord? updated = _characters.Find(companion.AccountId, companion.Id);
            if (updated != null)
            {
                CharacterRecord afterOpt = TryAutoOptimizeSkills(updated, cfg);
                newAwak = afterOpt.Awakening;
            }
            TryWriteLocalTacticsLua(companion.AccountId);
        }

        return new AiCompanionXpAwardResult(companion.Id, companion.Name, oldLevel, newLevel, oldAwak, newAwak, granted, true);
    }

    // ==================== JOINT QUEST PROGRESSION (A2: PRESERVES PREREQUISITES) ====================

    public int OnLeaderAcceptQuest(long accountId, long leaderCharacterId, ushort questId)
    {
        AiCompanionConfig cfg = GetConfig(accountId);
        PvfQuestChain? chain = _progression?.Chain;
        if (!cfg.Enabled || !cfg.AutoQuestSync || chain == null || !chain.Supports(questId))
        {
            return 0;
        }

        int accepted = 0;
        foreach (CharacterRecord comp in GetActiveCompanions(accountId, leaderCharacterId))
        {
            if (TryAcceptQuestForCompanion(comp, questId, chain))
            {
                accepted++;
            }
        }
        return accepted;
    }

    public int OnLeaderQuestProgress(long accountId, long leaderCharacterId, ushort questId, byte mode)
    {
        AiCompanionConfig cfg = GetConfig(accountId);
        PvfQuestChain? chain = _progression?.Chain;
        if (!cfg.Enabled || !cfg.AutoQuestSync || chain == null || !chain.Supports(questId))
        {
            return 0;
        }

        PvfQuestObjectives.Objective? objective = chain.Objective(questId);
        int progressed = 0;
        foreach (CharacterRecord comp in GetActiveCompanions(accountId, leaderCharacterId))
        {
            // Ensure companion has accepted it first (only if prerequisites are met!).
            TryAcceptQuestForCompanion(comp, questId, chain);
            IReadOnlyList<QuestRecord> active = _characters.ActiveQuests(comp.AccountId, comp.Id);
            QuestRecord? row = active.FirstOrDefault(q => q.Id == questId);
            if (row == null)
            {
                continue;
            }
            if (objective is PvfQuestObjectives.Question { Choices: > 0 })
            {
                _characters.AnswerQuest(comp.AccountId, comp.Id, questId, mode);
            }
            if (row.Remaining > 0 && objective is not PvfQuestObjectives.Collect)
            {
                if (_characters.CompleteQuestObjective(comp.AccountId, comp.Id, questId))
                {
                    progressed++;
                }
            }
        }
        return progressed;
    }

    public AiCompanionQuestSyncSummary OnLeaderFinishQuest(long accountId, long leaderCharacterId, ushort questId)
    {
        AiCompanionConfig cfg = GetConfig(accountId);
        PvfQuestChain? chain = _progression?.Chain;
        if (!cfg.Enabled || !cfg.AutoQuestSync || chain == null || _questRewards == null || !chain.Supports(questId))
        {
            return new AiCompanionQuestSyncSummary(0, 0, 0, Array.Empty<string>());
        }

        IReadOnlyDictionary<ushort, byte> leaderAnswers = _characters.QuestAnswers(accountId, leaderCharacterId);
        PvfQuestObjectives.Objective? objective = chain.Objective(questId);
        int accepted = 0;
        int progressed = 0;
        int completed = 0;
        var levelUps = new List<string>();

        foreach (CharacterRecord comp in GetActiveCompanions(accountId, leaderCharacterId))
        {
            if (IsCharacterOnline?.Invoke(comp.Id) == true)
            {
                continue;
            }
            IReadOnlyList<uint> compCompleted = _characters.CompletedQuests(comp.AccountId, comp.Id);
            if (compCompleted.Contains(questId))
            {
                continue;
            }

            // Strict A2 rule: NEVER skip unmet prerequisites — check chain.CanAccept!
            IReadOnlyList<QuestRecord> compActive = _characters.ActiveQuests(comp.AccountId, comp.Id);
            QuestRecord? activeRow = compActive.FirstOrDefault(q => q.Id == questId);
            if (activeRow == null)
            {
                if (!TryAcceptQuestForCompanion(comp, questId, chain))
                {
                    continue;
                }
                accepted++;
                compActive = _characters.ActiveQuests(comp.AccountId, comp.Id);
                activeRow = compActive.FirstOrDefault(q => q.Id == questId);
                if (activeRow == null)
                {
                    continue;
                }
            }

            // Do not force-finish item collection quests that would require consuming companion's bag items.
            if (objective is PvfQuestObjectives.Collect && activeRow.Remaining > 0)
            {
                continue;
            }

            // Mirror Question answer from leader when needed.
            if (objective is PvfQuestObjectives.Question { Choices: > 0 })
            {
                if (leaderAnswers.TryGetValue(questId, out byte answer))
                {
                    _characters.AnswerQuest(comp.AccountId, comp.Id, questId, answer);
                }
                else
                {
                    continue;
                }
            }

            if (activeRow.Remaining > 0)
            {
                if (_characters.CompleteQuestObjective(comp.AccountId, comp.Id, questId))
                {
                    progressed++;
                }
            }

            // Finish quest and grant real PVF quest EXP ONLY (zero inventory/equipment modification!).
            CharacterRecord fresh = _characters.Find(comp.AccountId, comp.Id) ?? comp;
            PvfQuestRewards.Reward reward = _questRewards.Read(questId, fresh);
            uint expGrant = reward.Experience;
            if (_options.StoryExperienceHandoffEnabled)
            {
                expGrant = chain.CompletionExperience(
                    questId,
                    fresh,
                    _characters.CompletedQuests(fresh.AccountId, fresh.Id),
                    _characters.ActiveQuests(fresh.AccountId, fresh.Id),
                    expGrant,
                    _questRewards,
                    _maxLevel);
            }
            expGrant = Cn110CharacterBulk.QuestExperience(fresh.Experience, expGrant, _questRewards.MaximumExperience(_maxLevel));
            long nextExp = checked(fresh.Experience + expGrant);
            byte nextLv = Math.Max(fresh.Level, Math.Min(_maxLevel, _questRewards.Level(nextExp)));

            byte[] minimalReply = new byte[1] { 1 };
            QuestFinishResult? finished = _characters.FinishQuest(
                fresh.AccountId,
                fresh.Id,
                questId,
                expGrant,
                nextLv,
                minimalReply,
                Array.Empty<QuestRewardRecord>());

            if (finished != null && finished.FirstDelivery)
            {
                completed++;
                if (finished.Character.Level > fresh.Level)
                {
                    byte prevAwak = fresh.Awakening;
                    CharacterRecord afterOpt = (cfg.AutoSkill || cfg.AutoAwaken)
                        ? TryAutoOptimizeSkills(finished.Character, cfg)
                        : finished.Character;
                    string awakNote = afterOpt.Awakening > prevAwak ? $" 并完成{afterOpt.Awakening}觉" : string.Empty;
                    levelUps.Add($"[假人陪玩] {afterOpt.Name} 同步完成任务升至 Lv.{afterOpt.Level}{awakNote}（已自动加点）");
                }
            }
        }

        if (levelUps.Count > 0)
        {
            TryWriteLocalTacticsLua(accountId);
        }

        return new AiCompanionQuestSyncSummary(accepted, progressed, completed, levelUps);
    }

    private bool TryAcceptQuestForCompanion(CharacterRecord comp, ushort questId, PvfQuestChain chain)
    {
        if (IsCharacterOnline?.Invoke(comp.Id) == true)
        {
            return false;
        }
        IReadOnlyList<uint> completed = _characters.CompletedQuests(comp.AccountId, comp.Id);
        IReadOnlyList<QuestRecord> active = _characters.ActiveQuests(comp.AccountId, comp.Id);
        if (completed.Contains(questId) || active.Any(q => q.Id == questId))
        {
            return false;
        }
        if (!chain.CanAccept(comp, questId, completed, active))
        {
            return false;
        }
        uint initialRemaining = chain.InitialRemaining(questId);
        return _characters.AcceptQuest(comp.AccountId, comp.Id, questId, initialRemaining);
    }

    // ==================== #ai CHAT COMMANDS ====================

    public async Task<string?> TryHandleChatCommandAsync(
        GameConnectionState connection,
        long accountId,
        long leaderCharacterId,
        string rawText,
        CancellationToken ct)
    {
        string trimmed = rawText.Trim();
        if (!trimmed.Equals("#ai", StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith("#ai ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        EnsureSchema();
        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string sub = parts.Length >= 2 ? parts[1].ToLowerInvariant() : "help";
        AiCompanionConfig cfg = GetConfig(accountId);

        switch (sub)
        {
            case "help" or "?":
                return "[假人陪玩] 指令：#ai list | #ai add <槽位或角色名> | #ai remove <槽位或角色名> | #ai clear | #ai mode <smart/aggressive/support/native> | #ai on/off | #ai toggle <xp/quest/skill/awaken> | #ai sync";

            case "list" or "status":
                return FormatRosterStatus(accountId, leaderCharacterId, cfg);

            case "on" or "enable":
                SaveConfig(accountId, cfg with { Enabled = true });
                TryWriteLocalTacticsLua(accountId);
                return "[假人陪玩] 已开启全等级 AI 假人组队刷图。进图自动随行，用 #ai list 查看当前队伍。";

            case "off" or "disable":
                SaveConfig(accountId, cfg with { Enabled = false });
                return "[假人陪玩] 已暂时关闭 AI 假人进图随行（已选名单保留，输入 #ai on 重新开启）。";

            case "mode":
                if (parts.Length < 3)
                {
                    return $"[假人陪玩] 当前战术模式：{cfg.TacticsMode}。可选：smart（智能省觉醒）/ aggressive（全力倾泻）/ support（辅助优先）/ native（游戏原生AI）";
                }
                string newMode = Cn115AiCompanionTacticsBuilder.NormalizeMode(parts[2]);
                SaveConfig(accountId, cfg with { TacticsMode = newMode });
                TryWriteLocalTacticsLua(accountId);
                return $"[假人陪玩] 战术模式已切换为：{newMode}（下次进图自动生效）。";

            case "toggle":
                if (parts.Length < 3)
                {
                    return $"[假人陪玩] 当前开关：经验={(cfg.AutoXpSync ? "开" : "关")} 任务={(cfg.AutoQuestSync ? "开" : "关")} 加点={(cfg.AutoSkill ? "开" : "关")} 觉醒={(cfg.AutoAwaken ? "开" : "关")}";
                }
                AiCompanionConfig toggled = parts[2].ToLowerInvariant() switch
                {
                    "xp" or "exp" => cfg with { AutoXpSync = !cfg.AutoXpSync },
                    "quest" or "q" => cfg with { AutoQuestSync = !cfg.AutoQuestSync },
                    "skill" or "sp" => cfg with { AutoSkill = !cfg.AutoSkill },
                    "awaken" or "awak" => cfg with { AutoAwaken = !cfg.AutoAwaken },
                    _ => cfg
                };
                SaveConfig(accountId, toggled);
                return $"[假人陪玩] 开关已更新：经验={(toggled.AutoXpSync ? "开" : "关")} 任务={(toggled.AutoQuestSync ? "开" : "关")} 加点={(toggled.AutoSkill ? "开" : "关")} 觉醒={(toggled.AutoAwaken ? "开" : "关")}";

            case "add":
                if (parts.Length < 3)
                {
                    return "[假人陪玩] 用法：#ai add <槽位号或角色名>（支持任意等级，最多3名，可一次填多个，用空格隔开）";
                }
                return await HandleAddCommandAsync(connection, accountId, leaderCharacterId, parts.Skip(2).ToArray(), cfg, ct).ConfigureAwait(false);

            case "remove" or "del" or "rm":
                if (parts.Length < 3)
                {
                    return "[假人陪玩] 用法：#ai remove <槽位号或角色名>";
                }
                return await HandleRemoveCommandAsync(connection, accountId, leaderCharacterId, parts.Skip(2).ToArray(), ct).ConfigureAwait(false);

            case "clear":
                var (_, emptySlots, _) = _eliteStore.SaveSelection(accountId, leaderCharacterId, EliteCompanionWireCn115.Mode, Array.Empty<int>());
                if (connection.QuestAdventure == null)
                {
                    await SyncTownCompanionPartyHudAsync(connection, accountId, leaderCharacterId, Array.Empty<long>(), ct).ConfigureAwait(false);
                }
                await Cn115EliteCompanionWire.SendSync522Async(
                    connection,
                    Cn115EliteCompanionWire.BuildSync522(EliteCompanionWireCn115.Mode, emptySlots),
                    "AI-PARTY-CLEAR",
                    _log,
                    ct).ConfigureAwait(false);
                if (connection.QuestAdventure == null && TownPresence != null)
                {
                    await TownPresence.ReconcileAsync(ct).ConfigureAwait(false);
                }
                if (connection.QuestAdventure == null && NativeFriends != null)
                {
                    await NativeFriends.SyncAsync(connection, ct, force: true).ConfigureAwait(false);
                }
                return "[假人陪玩] 已清空所有 AI 假人队友。";

            case "sync":
                return HandleManualSyncCommand(accountId, leaderCharacterId, cfg);

            default:
                return "[假人陪玩] 未知子命令，输入 #ai help 查看全部指令。";
        }
    }

    private string FormatRosterStatus(long accountId, long leaderId, AiCompanionConfig cfg)
    {
        IReadOnlyList<CharacterRecord> all = _characters.List(accountId);
        int[] activeSlots = _eliteStore.LoadSelectionSlots(accountId, leaderId, EliteCompanionWireCn115.Mode);
        var activeSet = activeSlots.Where(s => s >= 0).ToHashSet();

        var activeNames = all
            .Where(c => activeSet.Contains(c.Slot) && c.Id != leaderId)
            .Select(c => $"[{c.Slot}]{c.Name}(Lv{c.Level}/觉{c.Awakening})")
            .ToArray();
        var benchNames = all
            .Where(c => !activeSet.Contains(c.Slot) && c.Id != leaderId)
            .Take(8)
            .Select(c => $"[{c.Slot}]{c.Name}(Lv{c.Level})")
            .ToArray();

        string activeText = activeNames.Length > 0 ? string.Join("、", activeNames) : "无";
        string benchText = benchNames.Length > 0 ? string.Join("、", benchNames) : "无";
        return $"[假人陪玩] 状态={(cfg.Enabled ? "开" : "关")} 模式={cfg.TacticsMode} | 出战({activeNames.Length}/3)：{activeText} | 可选小号：{benchText}";
    }

    private async Task<string> HandleAddCommandAsync(
        GameConnectionState connection,
        long accountId,
        long leaderId,
        string[] queries,
        AiCompanionConfig cfg,
        CancellationToken ct)
    {
        IReadOnlyList<CharacterRecord> all = _characters.List(accountId);
        List<int> slots = _eliteStore.LoadSelectionSlots(accountId, leaderId, EliteCompanionWireCn115.Mode)
            .Where(s => s >= 0)
            .ToList();

        var addedChars = new List<CharacterRecord>();
        foreach (string q in queries)
        {
            if (slots.Count >= EliteCompanionWireCn115.MaxCompanions)
            {
                break;
            }
            CharacterRecord? match = ResolveCharacterQuery(all, leaderId, q);
            if (match == null)
            {
                return $"[假人陪玩] 找不到可出战的同账号角色：{q}（输入 #ai list 查看槽位和名字）";
            }
            if (!slots.Contains(match.Slot))
            {
                slots.Add(match.Slot);
                addedChars.Add(match);
            }
        }

        var (applied, compacted, reason) = _eliteStore.SaveSelection(accountId, leaderId, EliteCompanionWireCn115.Mode, slots.ToArray());
        if (!applied)
        {
            return $"[假人陪玩] 保存假人名单失败：{reason}";
        }

        var added = new List<string>(addedChars.Count);
        foreach (CharacterRecord match in addedChars)
        {
            CharacterRecord afterOpt = (cfg.AutoSkill || cfg.AutoAwaken) ? TryAutoOptimizeSkills(match, cfg) : match;
            added.Add($"[{afterOpt.Slot}]{afterOpt.Name}(Lv{afterOpt.Level})");
        }

        if (connection.QuestAdventure == null)
        {
            await Cn115EliteCompanionWire.SendSync522Async(
                connection,
                Cn115EliteCompanionWire.BuildSync522(EliteCompanionWireCn115.Mode, compacted),
                "AI-PARTY-ADD",
                _log,
                ct).ConfigureAwait(false);
            if (TownPresence != null)
            {
                await TownPresence.ReconcileAsync(ct).ConfigureAwait(false);
            }
            long[] activeIds = GetActiveCompanions(accountId, leaderId).Select(ch => ch.Id).ToArray();
            await SyncTownCompanionPartyHudAsync(connection, accountId, leaderId, activeIds, ct).ConfigureAwait(false);
            if (NativeFriends != null)
            {
                await NativeFriends.SyncAsync(connection, ct, force: true).ConfigureAwait(false);
            }
        }
        TryWriteLocalTacticsLua(accountId);

        return added.Count > 0
            ? $"[假人陪玩] 已加入出战：{string.Join("、", added)}（当前 {compacted.Count(s => s >= 0)}/3 人，已自动配好技能，进图即随行！）"
            : "[假人陪玩] 这些角色已在出战名单中或队伍已满（最多3名）。";
    }

    private async Task<string> HandleRemoveCommandAsync(
        GameConnectionState connection,
        long accountId,
        long leaderId,
        string[] queries,
        CancellationToken ct)
    {
        IReadOnlyList<CharacterRecord> all = _characters.List(accountId);
        List<int> slots = _eliteStore.LoadSelectionSlots(accountId, leaderId, EliteCompanionWireCn115.Mode)
            .Where(s => s >= 0)
            .ToList();

        int removed = 0;
        foreach (string q in queries)
        {
            CharacterRecord? match = ResolveCharacterQuery(all, leaderId, q);
            if (match != null && slots.Remove(match.Slot))
            {
                removed++;
            }
            else if (int.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedSlot) && slots.Remove(parsedSlot))
            {
                removed++;
            }
        }

        var (applied, compacted, reason) = _eliteStore.SaveSelection(accountId, leaderId, EliteCompanionWireCn115.Mode, slots.ToArray());
        if (!applied)
        {
            return $"[假人陪玩] 移除失败：{reason}";
        }

        if (connection.QuestAdventure == null)
        {
            long[] activeIds = GetActiveCompanions(accountId, leaderId).Select(ch => ch.Id).ToArray();
            await SyncTownCompanionPartyHudAsync(connection, accountId, leaderId, activeIds, ct).ConfigureAwait(false);
            await Cn115EliteCompanionWire.SendSync522Async(
                connection,
                Cn115EliteCompanionWire.BuildSync522(EliteCompanionWireCn115.Mode, compacted),
                "AI-PARTY-REMOVE",
                _log,
                ct).ConfigureAwait(false);
            if (TownPresence != null)
            {
                await TownPresence.ReconcileAsync(ct).ConfigureAwait(false);
            }
            if (NativeFriends != null)
            {
                await NativeFriends.SyncAsync(connection, ct, force: true).ConfigureAwait(false);
            }
        }

        return removed > 0
            ? $"[假人陪玩] 已移除 {removed} 名假人，当前剩余 {compacted.Count(s => s >= 0)}/3 人。"
            : "[假人陪玩] 未在当前出战名单中找到对应角色。";
    }

    private async Task SyncTownCompanionPartyHudAsync(
        GameConnectionState connection,
        long accountId,
        long leaderId,
        IReadOnlyList<long> companionIds,
        CancellationToken ct)
    {
        if (OrdinaryParties == null || PartyCreate == null
            || connection.QuestAdventure != null
            || IsInOtherGroup?.Invoke(accountId, leaderId) == true
            || IsRaidChannel?.Invoke(connection) == true
            || connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            return;
        }
        Cn115PartyDirectory.Snapshot? existing = OrdinaryParties.Find(connection);
        if (existing != null && !Cn115PartyDirectory.IsCompanionOnlyParty(existing))
        {
            // Keep existing non-companion party untouched via #ai commands.
            return;
        }
        try
        {
            if (existing != null)
            {
                OrdinaryParties.Leave(connection);
                connection.CompanionTownPartySuspended = false;
            }
            if (companionIds.Count == 0)
            {
                if (existing != null)
                {
                    byte[] disband = new byte[16];
                    PartyCn115.EncodeDisband(existing.Id, existing.Server, existing.Channel).CopyTo(disband, 0);
                    await connection.Sink.SendAsync(
                        GamePacketCn115.Seal(0, PartyCn115.Roster, Cn115PacketCipher.Transform(keys, PartyCn115.Roster, disband, encrypt: true)),
                        "CN115 ai command disband town party N9",
                        ct).ConfigureAwait(false);
                    await PartyCreate.ReconcilePartyInfoListAsync(ct).ConfigureAwait(false);
                }
                return;
            }
            Cn115PartyDirectory.Snapshot? rebuilt = null;
            PartyCn115.CreateRequest recruitment = Cn110DirectPartyInvitations.Recruitment(_options.PartyWire.InfoHex);
            foreach (long cid in companionIds.Take(EliteCompanionWireCn115.MaxCompanions))
            {
                if (cid != leaderId)
                {
                    rebuilt = OrdinaryParties.AttachCompanionR121(connection, accountId, cid, recruitment);
                }
            }
            if (rebuilt != null)
            {
                connection.CompanionTownPartySuspended = false;
                await PartyCreate.PublishAsync(rebuilt, ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", "Town companion party HUD sync skipped: " + ex.Message, connection.ConnectionId);
        }
    }

    private string HandleManualSyncCommand(long accountId, long leaderId, AiCompanionConfig cfg)
    {
        IReadOnlyList<CharacterRecord> companions = GetActiveCompanions(accountId, leaderId);
        if (companions.Count == 0)
        {
            return "[假人陪玩] 当前没有出战假人，请先用 #ai add <槽位或角色名> 添加。";
        }

        IReadOnlyList<QuestRecord> leaderActive = _characters.ActiveQuests(accountId, leaderId);
        PvfQuestChain? chain = _progression?.Chain;
        int syncedQuests = 0;
        var summaries = new List<string>(companions.Count);

        foreach (CharacterRecord comp in companions)
        {
            CharacterRecord afterOpt = (cfg.AutoSkill || cfg.AutoAwaken) ? TryAutoOptimizeSkills(comp, cfg) : comp;
            if (cfg.AutoQuestSync && chain != null)
            {
                foreach (QuestRecord q in leaderActive)
                {
                    if (TryAcceptQuestForCompanion(afterOpt, q.Id, chain))
                    {
                        syncedQuests++;
                    }
                }
            }
            summaries.Add($"{afterOpt.Name}(Lv{afterOpt.Level}/觉{afterOpt.Awakening})");
        }
        TryWriteLocalTacticsLua(accountId);
        return $"[假人陪玩] 已完成技能优化与任务同步（新同步接取 {syncedQuests} 个前置满足的任务）：{string.Join("、", summaries)}";
    }

    private static CharacterRecord? ResolveCharacterQuery(IReadOnlyList<CharacterRecord> all, long leaderId, string query)
    {
        if (int.TryParse(query, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot))
        {
            return all.FirstOrDefault(c => c.Slot == slot && c.Id != leaderId);
        }
        return all.FirstOrDefault(c => c.Id != leaderId && c.Name.Equals(query, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(c => c.Id != leaderId && c.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
    }

    // ==================== SNAPSHOT & WIRE HELPERS ====================

    private static ushort SafeWireUid(long characterId, ushort reservedOther)
    {
        if (characterId > 0 && characterId < ushort.MaxValue)
        {
            return (ushort)characterId;
        }
        ushort mapped = (ushort)((Math.Abs(characterId) % 60000) + 1000);
        if (mapped == 0 || mapped == ushort.MaxValue || mapped == reservedOther)
        {
            mapped = reservedOther == 1001 ? (ushort)1002 : (ushort)1001;
        }
        return mapped;
    }

    private static ushort AllocateUniqueWireUid(long characterId, HashSet<ushort> used)
    {
        ushort cand = SafeWireUid(characterId, 0);
        while (cand == 0 || cand == ushort.MaxValue || !used.Add(cand))
        {
            cand = cand >= 65530 ? (ushort)1000 : (ushort)(cand + 1);
        }
        return cand;
    }

    public EliteCompanionWireCn115.CompanionSnapshot BuildCompanionSnapshot(CharacterRecord companion, byte slotIndex)
        => BuildCompanionSnapshot(companion, slotIndex, SafeWireUid(companion.Id, 0));

    public EliteCompanionWireCn115.CompanionSnapshot BuildCompanionSnapshot(CharacterRecord companion, byte slotIndex, ushort wireUid)
        => BuildCompanionSnapshot(companion, slotIndex, wireUid, null);

    private EliteCompanionWireCn115.CompanionSnapshot BuildCompanionSnapshot(
        CharacterRecord companion, byte slotIndex, ushort wireUid, TownBotLoadout? visitor)
    {
        byte[]? combatStats = null;
        try
        {
            if (visitor != null)
            {
                combatStats = visitor.Combat;
            }
            else if (_inventory != null)
            {
                combatStats = _inventory.BuildCombatVector(companion, out _);
            }
            else if (!string.IsNullOrWhiteSpace(_options.TownCombatHex))
            {
                combatStats = PvfCharacterStats.Default.Build(
                    companion,
                    Convert.FromHexString(_options.TownCombatHex),
                    Cn110GuildCombatBonus.Zero);
            }
        }
        catch
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(_options.TownCombatHex))
                {
                    combatStats = PvfCharacterStats.Default.Build(
                        companion,
                        Convert.FromHexString(_options.TownCombatHex),
                        Cn110GuildCombatBonus.Zero);
                }
            }
            catch
            {
                combatStats = null;
            }
        }

        EliteCompanionWireCn115.AvatarItem[] avatars = Array.Empty<EliteCompanionWireCn115.AvatarItem>();
        byte[][] worn = Array.Empty<byte[]>();
        EliteCompanionWireCn115.OddItem[]? oddItems = null;
        byte[]? nameTag8 = null;

        if (_inventory != null)
        {
            try
            {
                TownSlayerEntityCn115.Equipment[] app = visitor?.Appearance ?? _inventory.Appearance(companion);
                avatars = app.Select(a =>
                {
                    byte[] data = a.Data is { Length: <= 4 } ? a.Data : new byte[4];
                    byte[] tail = a.Tail.ToArray();
                    if (a.Slot == 9 && tail.Length >= 17)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(tail.AsSpan(13, 4), 0u);
                    }
                    return new EliteCompanionWireCn115.AvatarItem(a.Slot, a.ItemId, data, tail);
                }).ToArray();
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"Avatar snapshot fallback char={companion.Id}: {ex.Message}");
            }
            try
            {
                worn = (visitor?.Worn ?? _inventory.Worn(companion)).Select(raw =>
                {
                    if (raw.Length >= 40 && raw[0] == 9 && BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(24, 4)) != 0)
                    {
                        byte[] copy = raw.ToArray();
                        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(24, 4), 0u);
                        return copy;
                    }
                    return raw;
                }).ToArray();
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"Worn gear snapshot fallback char={companion.Id}: {ex.Message}");
            }
            try
            {
                TownSlayerStatsCn115.OddItem[] rawOdds = visitor == null ? _inventory.WornOdds(companion) : [];
                if (rawOdds.Length > 0)
                {
                    oddItems = rawOdds
                        .Where(o => o.Slot is >= 200 and <= 208 && o.ItemId != 0 && o.ItemId != uint.MaxValue && o.Data is { Length: 16 })
                        .Take(9)
                        .Select(o => new EliteCompanionWireCn115.OddItem(o.Slot, o.ItemId, o.Data))
                        .ToArray();
                }
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"OddItem snapshot fallback char={companion.Id}: {ex.Message}");
            }
            try
            {
                byte[] nt25 = visitor == null ? _inventory.NameTagStats(companion) : [];
                if (nt25 is { Length: >= 8 } && nt25.AsSpan(0, 8).IndexOfAnyExcept((byte)0) >= 0)
                {
                    nameTag8 = nt25.AsSpan(0, 8).ToArray();
                }
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"NameTag snapshot fallback char={companion.Id}: {ex.Message}");
            }
        }

        byte selectedPageIndex = 0;
        EliteCompanionWireCn115.SkillEntry[] skillEntries = Array.Empty<EliteCompanionWireCn115.SkillEntry>();
        EliteCompanionWireCn115.EnhancementEntry[] enhancements = new EliteCompanionWireCn115.EnhancementEntry[3]
        {
            new(0, 3), new(0, 3), new(0, 3)
        };
        EliteCompanionWireCn115.EvolutionEntry[] evolutions = new EliteCompanionWireCn115.EvolutionEntry[5]
        {
            new(0, 3, 0), new(0, 3, 0), new(0, 3, 0), new(0, 3, 0), new(0, 3, 0)
        };

        if (_skills != null)
        {
            try
            {
                SkillPageRecord[] pages = visitor == null ? _skills.ReadReadOnly(companion) : [visitor.Skills];
                if (pages.Length > 0)
                {
                    selectedPageIndex = _skills.SelectPreferredSkillPageIndex(companion, pages);
                    SkillPageRecord page = pages[selectedPageIndex];

                    ushort swapSkillId = 0;
                    byte swapBonusLv = 0;
                    if (visitor == null && BuffSwap != null)
                    {
                        BuffSwapRecord? swapRec = BuffSwap.ReadValid(companion);
                        if (swapRec != null && swapRec.Skill != 0)
                        {
                            swapSkillId = swapRec.Skill;
                            swapBonusLv = BuffSwap.EstimateSwapBonusLevels(companion, swapSkillId);
                        }
                    }

                    LearnedSkillRecord[] projectedSkills = _skills.ProjectSkillsForAiSnapshot(companion, page, swapSkillId, swapBonusLv);
                    skillEntries = projectedSkills
                        .Take(255)
                        .Select(s => new EliteCompanionWireCn115.SkillEntry(s.Slot, s.Id, s.Level))
                        .ToArray();

                    if (page.Enhancement.Length >= 21)
                    {
                        for (int i = 0; i < 3; i++)
                        {
                            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(page.Enhancement.AsSpan(i * 7, 2));
                            uint opt = BinaryPrimitives.ReadUInt32LittleEndian(page.Enhancement.AsSpan(i * 7 + 2, 4));
                            enhancements[i] = new EliteCompanionWireCn115.EnhancementEntry(id, opt);
                        }
                    }
                    if (page.Evolution.Length >= 40)
                    {
                        for (int j = 0; j < 5; j++)
                        {
                            ushort id = BinaryPrimitives.ReadUInt16LittleEndian(page.Evolution.AsSpan(j * 8, 2));
                            uint opt = BinaryPrimitives.ReadUInt32LittleEndian(page.Evolution.AsSpan(j * 8 + 2, 4));
                            byte flag = page.Evolution[j * 8 + 6];
                            evolutions[j] = new EliteCompanionWireCn115.EvolutionEntry(id, opt, flag);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.Write(ProtocolLogLevel.Warn, "AI-PARTY", $"Skill snapshot fallback char={companion.Id}: {ex.Message}");
            }
        }

        return new EliteCompanionWireCn115.CompanionSnapshot(
            slotIndex,
            companion.NameBytes,
            wireUid,
            companion.Level,
            companion.Job,
            companion.Growth,
            companion.Awakening,
            combatStats,
            avatars,
            worn,
            selectedPageIndex,
            skillEntries,
            enhancements,
            evolutions,
            oddItems,
            nameTag8);
    }

    private CharacterRecord TryAutoOptimizeSkills(CharacterRecord companion, AiCompanionConfig cfg)
    {
        if (_skills == null || (!cfg.AutoSkill && !cfg.AutoAwaken) || IsCharacterOnline?.Invoke(companion.Id) == true)
        {
            return companion;
        }
        try
        {
            AiSkillAllocationReport report = _skills.OptimizeForAiCompanion(
                companion.AccountId,
                companion.Id,
                autoAwaken: cfg.AutoAwaken,
                autoAllocateSkills: cfg.AutoSkill);
            return report.Character;
        }
        catch (Exception ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-SKILL", $"Auto skill optimization skipped char={companion.Id}: {ex.Message}");
            return companion;
        }
    }

    private static async Task SendNotificationAsync(
        GameConnectionState connection,
        ushort opCode,
        byte[] plain,
        bool compressed,
        string label,
        CancellationToken ct)
    {
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        byte[] payload = plain;
        if (compressed)
        {
            using var ms = new MemoryStream();
            using (var zs = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zs.Write(plain);
            }
            payload = ms.ToArray();
        }
        int block = Cn115CipherDispatch.Slots[opCode % Cn115CipherDispatch.AlgoCount].BlockSize;
        byte[] padded = new byte[(payload.Length + block - 1) / block * block];
        payload.CopyTo(padded, 0);
        byte[] encrypted = Cn115PacketCipher.Transform(keys, opCode, padded, encrypt: true);
        byte[] frame = GamePacketCn115.Seal(0, opCode, encrypted, compressed);
        await connection.Sink.SendAsync(frame, $"CN115 {label} op={opCode}", ct).ConfigureAwait(false);
    }

    private static async Task SendReplyAsync(
        GameConnectionState connection,
        ushort opCode,
        byte[] plain,
        string label,
        CancellationToken ct)
    {
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334)
        {
            return;
        }
        int block = Cn115CipherDispatch.Slots[opCode % Cn115CipherDispatch.AlgoCount].BlockSize;
        byte[] padded = new byte[(plain.Length + block - 1) / block * block];
        plain.CopyTo(padded, 0);
        byte[] encrypted = Cn115PacketCipher.Transform(keys, opCode, padded, encrypt: true);
        byte[] frame = GamePacketCn115.Seal(1, opCode, encrypted);
        await connection.Sink.SendAsync(frame, $"CN115 {label} op={opCode}", ct).ConfigureAwait(false);
    }

    private static CompanionProgressRow? ReadProgressRow(SqliteConnection conn, SqliteTransaction tx, long accountId, long characterId)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT character_id, account_id, name, level, experience, awakening, tutorial_completed FROM character WHERE character_id=$id AND account_id=$account";
        cmd.Parameters.AddWithValue("$id", characterId);
        cmd.Parameters.AddWithValue("$account", accountId);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read())
        {
            return null;
        }
        return new CompanionProgressRow(
            r.GetInt64(0),
            r.GetInt64(1),
            r.GetString(2),
            checked((byte)r.GetInt32(3)),
            r.GetInt64(4),
            checked((byte)r.GetInt32(5)),
            r.GetInt32(6) != 0);
    }
}
