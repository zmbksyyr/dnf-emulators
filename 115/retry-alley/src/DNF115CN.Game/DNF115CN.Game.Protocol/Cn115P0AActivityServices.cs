using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// P0A activity state owners.  The wire layouts are pinned by the current
/// client codecs; reward policy is intentionally explicit and deterministic
/// rather than silently returning a zero placeholder.
/// </summary>
public sealed class Cn115P0AActivityServices
{
    public const int AnotherWorldEvent = 2724;
    public const int PurifyEvent = 2717;

    private const string MissionEdition = "p0a-v1";
    private static readonly JsonSerializerOptions MissionJson = new() { AllowDuplicateProperties = false };

    private sealed class MissionState
    {
        [JsonRequired] public Dictionary<int, uint> Progress { get; set; } = new();
        [JsonRequired] public HashSet<int> Claimed { get; set; } = new();
        [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalFields { get; set; }
    }

    private sealed class PurifyState
    {
        [JsonRequired] public string DailyPeriod { get; set; } = "";
        [JsonRequired] public string WeeklyPeriod { get; set; } = "";
        [JsonRequired] public Dictionary<int, uint> Progress { get; set; } = new();
        [JsonRequired] public HashSet<int> Claimed { get; set; } = new();
        public HashSet<long> ReceivedBeastBreathCharacters { get; set; } = new();
        public Dictionary<uint, byte> PurifyBestRatings { get; set; } = new();
        [JsonExtensionData] public Dictionary<string, JsonElement>? AdditionalFields { get; set; }
    }

    private readonly SqliteActivityEventStore store;
    private readonly PvfPurifyMaleficEnergyCatalog purify;
    private readonly HashSet<int> anotherWorldMissionIds;
    private readonly Func<uint, uint, IReadOnlyList<MailAttachment>?> planReward;
    private readonly IProtocolLog log;
    private readonly Cn115MiracleMissionService? miracle;

#nullable enable annotations
    public Func<long, long, DateTimeOffset?>? IsolatedFixtureUtc { get; init; }
#nullable restore annotations

    public Cn115P0AActivityServices(SqliteActivityEventStore store, PvfPurifyMaleficEnergyCatalog purify,
        Func<uint, uint, IReadOnlyList<MailAttachment>?> planReward, IProtocolLog log,
        PvfAnotherWorldMissionCatalog? anotherWorld = null, PvfMiracleMissionCatalog? miracleMissions = null)
    {
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.purify = purify ?? throw new ArgumentNullException(nameof(purify));
        this.planReward = planReward ?? throw new ArgumentNullException(nameof(planReward));
        this.log = log ?? throw new ArgumentNullException(nameof(log));
        anotherWorldMissionIds = anotherWorld?.Data.Missions.Select(m => m.Index).ToHashSet() ?? new HashSet<int>();
        miracle = miracleMissions is null ? null : new Cn115MiracleMissionService(store, miracleMissions, planReward, log)
        {
            IsolatedFixtureUtc = (account, character) => IsolatedFixtureUtc?.Invoke(account, character)
        };
    }

    /// <summary>Build the 0/2592 notification from durable mission progress.</summary>
    public byte[] BuildAnotherWorldNotification(long account)
        => BuildAnotherWorldNotification(account, out _);

    private byte[] BuildAnotherWorldNotification(long account, out bool readable)
    {
        MissionState? stored = ReadMissionState(store.Find(account, AnotherWorldEvent));
        readable = stored is not null;
        if (!readable)
            log.Write(ProtocolLogLevel.Warn, "ACTIVITY", "event2724 state unreadable or unsupported edition; stored row preserved");
        MissionState state = stored ?? new MissionState();
        var rows = new List<AnotherWorldMissionNotificationCn115.Record>(state.Progress.Count);
        foreach (var pair in state.Progress)
            if (anotherWorldMissionIds.Contains(pair.Key))
                rows.Add(new(pair.Key, checked((ushort)Math.Min(pair.Value, ushort.MaxValue)), 0, pair.Value));
        rows.Sort((a, b) => a.Key.CompareTo(b.Key));
        return AnotherWorldMissionNotificationCn115.Build(rows.Count, rows, 0);
    }

    /// <summary>
    /// Handles C680/C681 for event 2724. C681 is a state request; C680 marks
    /// the requested current-PVF mission complete exactly once and returns the normal
    /// activity acknowledgement. The state is CAS-protected by the store.
    /// </summary>
    public async Task<bool> HandleAnotherWorldAsync(GameConnectionState connection, CharacterRecord character,
        ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
    {
        if (command.Event != AnotherWorldEvent || (opcode != ActivityEventCn115.RequestCommand && opcode != ActivityEventCn115.RewardCommand))
            return false;
        uint mission = command.Word(0);
        bool accepted = opcode == ActivityEventCn115.RequestCommand;
        if (opcode == ActivityEventCn115.RewardCommand && mission <= int.MaxValue && anotherWorldMissionIds.Contains((int)mission))
            accepted = TryCompleteAnotherWorldMission(character.AccountId, (int)mission);

        byte[] notification = BuildAnotherWorldNotification(character.AccountId, out bool readable);
        accepted &= readable;
        await connection.Sink.SendAsync(GamePacketCn115.Seal(AnotherWorldMissionNotificationCn115.Category,
            AnotherWorldMissionNotificationCn115.Notification, Cn115PacketCipher.Transform(connection.Cn115KeyMaterial,
                AnotherWorldMissionNotificationCn115.Notification, notification, true)), "CN115 activity2724 state", ct).ConfigureAwait(false);
        byte[] reply = !accepted
            ? ActivityEventCn115.Failure(opcode, ActivityEventCn115.SilentError, (uint)AnotherWorldEvent)
            : opcode == ActivityEventCn115.RequestCommand
                ? ActivityEventCn115.Success(opcode, (uint)AnotherWorldEvent, ReadOnlySpan<uint>.Empty)
                : ActivityEventCn115.Success(opcode, (uint)AnotherWorldEvent, new[] { mission });
        await SendAsync(connection, opcode, reply, "CN115 activity2724 reply", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2724 C{opcode} mission={mission} accepted={accepted} catalogMissions={anotherWorldMissionIds.Count}", connection.ConnectionId);
        return true;
    }

    /// <summary>Build the exact 18×6-byte 0/2556 state notification.</summary>
    public byte[] BuildPurifyNotification(long account)
    {
        PurifyState state = ReadPurify(account);
        var rows = new PurifyMaleficEnergyCn115.StateRecord[PurifyMaleficEnergyCn115.SlotCount];
        for (int i = 0; i < rows.Length; i++)
        {
            PvfPurifyMaleficEnergyCatalog.Mission mission = purify.Missions[i];
            uint value = Math.Min(state.Progress.GetValueOrDefault(i), checked((uint)mission.Goal));
            bool claimed = state.Claimed.Contains(i);
            bool eligible = value >= mission.Goal;
            rows[i] = new(value, (byte)(eligible && !claimed ? 1 : 0), (byte)(claimed ? 1 : 0));
        }
        return PurifyMaleficEnergyCn115.BuildState(rows);
    }

    /// <summary>
    /// Handles event 2717 using the proven C680 three-word request shape:
    /// words[0]=mission id and words[1]=group. Progress and claim receipt are
    /// persisted before the 108-byte S2C state is emitted.
    /// </summary>
    public async Task<bool> HandlePurifyAsync(GameConnectionState connection, CharacterRecord character,
        ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
    {
        if (command.Event != PurifyEvent || opcode != ActivityEventCn115.RewardCommand)
            return false;
        uint id = command.Word(0), group = command.Word(1);
        int baseIndex = group switch { 1u => 0, 2u => PurifyMaleficEnergyCn115.DailySlots, 3u => PurifyMaleficEnergyCn115.DailySlots + PurifyMaleficEnergyCn115.WeeklySlots, _ => -1 };
        int capacity = group switch { 1u => PurifyMaleficEnergyCn115.DailySlots, 2u => PurifyMaleficEnergyCn115.WeeklySlots, 3u => PurifyMaleficEnergyCn115.AccumulatedSlots, _ => 0 };
        bool valid = baseIndex >= 0 && id < (uint)capacity;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ActivityEventRecord? stored = valid ? store.Find(character.AccountId, PurifyEvent) : null;
        PurifyState? state = NormalizePurify(stored, now);
        int index = valid ? checked(baseIndex + (int)id) : -1;
        ActivityClaimStatus status = ActivityClaimStatus.Conflict;
        string detail = "invalid slot";
        if (valid && state is not null)
        {
            PvfPurifyMaleficEnergyCatalog.Mission mission = purify.Missions[index];
            uint progress = state.Progress.GetValueOrDefault(index);
            if (state.Claimed.Contains(index))
            {
                status = ActivityClaimStatus.Replayed;
                detail = "already claimed";
            }
            else if (progress < (uint)mission.Goal)
            {
                status = ActivityClaimStatus.Conflict;
                detail = $"progress {progress} below PVF goal {mission.Goal}";
            }
            else
            {
                IReadOnlyList<MailAttachment>? attachments = planReward(mission.RewardItem, mission.RewardCount);
                if (attachments is null || attachments.Count == 0)
                {
                    status = ActivityClaimStatus.MailboxFull;
                    detail = "PVF reward is not deliverable";
                }
                else
                {
                    PurifyState next = ClonePurify(state);
                    next.Claimed.Add(index);
                    string claimKey = $"{PeriodFor(mission, state)}:{mission.Group}:{mission.Id}";
                    string fingerprint = PurifyFingerprint(mission, attachments);
                    var mail = new ActivityRewardMail(
                        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"activity|{character.AccountId}|{PurifyEvent}|{PurifyEdition}|{claimKey}")).AsSpan(0, 16)),
                        Cn115ActivityEvents.Sender(purify.MailTitle, PurifyEvent), attachments,
                        checked(now + 2592000), purify.MailMessage);
                    status = store.Claim(character.AccountId, character.Id, PurifyEvent, PurifyEdition,
                        stored?.Revision ?? 0, JsonSerializer.Serialize(next), claimKey, fingerprint, mail,
                        now);
                    detail = status.ToString();
                }
            }
        }
        await SendPurifyStateAsync(connection, character.AccountId, ct).ConfigureAwait(false);
        bool success = status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed;
        byte[] reply = success
            ? ActivityEventCn115.Success(opcode, (uint)PurifyEvent, new[] { id, group })
            : ActivityEventCn115.Failure(opcode, (ushort)(status == ActivityClaimStatus.MailboxFull ? ActivityEventCn115.SpaceError : ActivityEventCn115.SilentError), (uint)PurifyEvent);
        await SendAsync(connection, opcode, reply, "CN115 activity2717 reply", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "ACTIVITY", $"event2717 C680 group={group} id={id} valid={valid} result={status} detail={detail}", connection.ConnectionId);
        return true;
    }

    public Task<bool> HandleMiracleAsync(GameConnectionState connection, CharacterRecord character, ushort opcode, ActivityEventCn115.Command command, CancellationToken ct)
        => miracle?.HandleAsync(connection, character, opcode, command, ct) ?? Task.FromResult(false);
    public SpecialDungeonActivityGrant? BuildMiracleLegionClearGrant(SpecialDungeonOwner owner, string runId,
        long attempt, string content, DateTimeOffset now)
    {
        if (attempt <= 0 || string.IsNullOrWhiteSpace(runId) || string.IsNullOrWhiteSpace(content)) return null;
        ActivityStateGrant? grant = miracle?.BuildLegionRaidClearGrant(owner.Account, owner.Character,
            $"legion-terminal:{runId}:{attempt}:{content}", now);
        return grant is null ? null : new SpecialDungeonActivityGrant(owner, grant);
    }
    public SpecialDungeonActivityGrant? BuildMiracleRaidClearGrant(SpecialDungeonOwner owner, Guid runId,
        int raidId, int phase, DateTimeOffset now)
    {
        if (runId == Guid.Empty || raidId <= 0 || phase < 0) return null;
        ActivityStateGrant? grant = miracle?.BuildLegionRaidClearGrant(owner.Account, owner.Character,
            $"raid-terminal:{runId:N}:{raidId}:{phase}", now);
        return grant is null ? null : new SpecialDungeonActivityGrant(owner, grant);
    }
    public ActivityStateGrant? BuildMiracleDfMissionCompletionGrant(long account, long character, string sourceKey,
        int dailyCompleted, int weeklyCompleted, long nowMs)
        => miracle?.BuildDfMissionCompletionGrant(account, character, sourceKey, dailyCompleted, weeklyCompleted, nowMs);
    public ActivityStateGrant? BuildMiracleProperDungeonGrant(long account, long character, string runId, uint dungeonId, DateTimeOffset now)
        => miracle?.BuildProperDungeonClearGrant(account, character, runId, dungeonId, now);

    private const string PurifyEdition = "pvf-purify-2717-current-v1";

    /// <summary>Record a server-observed Purify progress fact with a stable source receipt.</summary>
    public ActivityClaimStatus RecordPurifyProgress(long account, int group, int missionId, uint increment,
        string sourceKey, string sourceFingerprint, long now)
    {
        if (increment == 0 || string.IsNullOrWhiteSpace(sourceKey) || string.IsNullOrWhiteSpace(sourceFingerprint))
            return ActivityClaimStatus.Conflict;
        PvfPurifyMaleficEnergyCatalog.Mission? mission = purify.Missions.FirstOrDefault(m => m.Group == group && m.Id == missionId);
        if (mission is null) return ActivityClaimStatus.Conflict;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ActivityEventRecord? stored = store.Find(account, PurifyEvent);
            PurifyState? state = NormalizePurify(stored, now);
            if (state is null) return ActivityClaimStatus.Conflict;
            int slot = SlotIndex(mission);
            state.Progress[slot] = Math.Min(checked(state.Progress.GetValueOrDefault(slot) + increment), checked((uint)mission.Goal));
            ActivityClaimStatus result = store.RecordProgress(account, PurifyEvent, PurifyEdition,
                stored?.Revision ?? 0, JsonSerializer.Serialize(state), sourceKey, sourceFingerprint, now);
            if (result != ActivityClaimStatus.Stale) return result;
        }
        return ActivityClaimStatus.Stale;
    }

    /// <summary>
    /// [SERVER_POLICY] The pinned current-PVF Asrahan runtime raises "mist beast earned"
    /// only after its authored grant validates, and ModernRaidRun assigns MistElement
    /// (0..4) to the affected character while 5 means no receipt. Persist that
    /// server-owned receipt in the event state, keyed by character, before the run-local
    /// state can be cleared by "init divine beast".
    /// </summary>
    public SpecialDungeonActivityGrant BuildPurifyBeastBreathReceiptGrant(
        SpecialDungeonOwner owner, string runId, long pulseSerial, byte element)
    {
        if (owner.Account <= 0 || owner.Character <= 0 || string.IsNullOrWhiteSpace(runId)
            || pulseSerial <= 0 || element > 4)
            throw new ArgumentException("Invalid server-owned Purify beast-breath receipt");

        string recordKey = $"purify-beast-breath:asrahan:{runId}:{owner.Character}:{pulseSerial}";
        string fingerprint = $"{PurifyEdition}|raid=11|mist-beast-earned|character={owner.Character}|element={element}|pulse={pulseSerial}";
        var grant = new ActivityStateGrant(PurifyEvent, PurifyEdition, serialized =>
        {
            PurifyState? state = DeserializePurifyState(serialized);
            if (state is null) return null;
            state.ReceivedBeastBreathCharacters.Add(owner.Character);

            // [SERVER_POLICY] Current PVF says this accumulated mission is to designate a
            // character to receive beast breath. The producer is the validated server-owned
            // Mist-beast grant above; apply it in the same idempotent activity transaction.
            PvfPurifyMaleficEnergyCatalog.Mission? choiceMission = purify.Missions.SingleOrDefault(m =>
                m.Group == 3 && m.Id == 9 && m.Type == "Choice Cryptid Character"
                && m.Goal == 1 && m.Conditions.Count == 0);
            if (choiceMission is not null)
            {
                int slot = SlotIndex(choiceMission);
                state.Progress[slot] = Math.Min(
                    checked(state.Progress.GetValueOrDefault(slot) + 1u), checked((uint)choiceMission.Goal));
            }
            return JsonSerializer.Serialize(state);
        }, recordKey, fingerprint) { RequireMatchingEdition = true };
        return new SpecialDungeonActivityGrant(owner, grant);
    }

    public bool HasPurifyBeastBreathReceipt(long account, long character)
    {
        if (account <= 0 || character <= 0) return false;
        ActivityEventRecord? stored = store.Find(account, PurifyEvent);
        return stored?.Edition == PurifyEdition
            && DeserializePurifyState(stored.State)?.ReceivedBeastBreathCharacters.Contains(character) == true;
    }

    public bool IsPurifyLegionMode(byte mode)
    {
        if (mode is not (11 or 13 or 16)) return false;
        PvfPurifyMaleficEnergyCatalog.Mission? mission = purify.Missions.FirstOrDefault(m =>
            m.Group == 2 && m.Id == 2
            && string.Equals(m.Type, "Clear Legion Dungeon", StringComparison.OrdinalIgnoreCase)
            && m.Goal == 1
            && m.Conditions.Count == 3
            && m.Conditions.Any(c => c.Count == 2
                && c[0].Operator == "==" && c[0].Value == 1
                && c[1].Operator == "==" && c[1].Value == mode));
        return mission is not null;
    }

    /// <summary>
    /// [SERVER_POLICY] The current-PVF mission is group 2/id 2, goal 1, with alternatives
    /// (received-beast-breath predicate == 1, Legion mode == 11/13/16). Credit only from a
    /// committed successful Legion reward transaction, and only if this character has the
    /// server-owned receipt. The stable special-dungeon grant makes the update atomic.
    /// </summary>
    public SpecialDungeonActivityGrant? BuildPurifyLegionClearGrant(
        SpecialDungeonOwner owner, string runId, long attempt, string content, long now)
    {
        byte mode;
        try { mode = Cn115LegionState.Mode(content); }
        catch (InvalidDataException) { return null; }
        if (owner.Account <= 0 || owner.Character <= 0 || string.IsNullOrWhiteSpace(runId)
            || attempt <= 0 || !IsPurifyLegionMode(mode)
            || !HasPurifyBeastBreathReceipt(owner.Account, owner.Character))
            return null;

        PvfPurifyMaleficEnergyCatalog.Mission mission = purify.Missions.Single(m => m.Group == 2 && m.Id == 2);
        int slot = SlotIndex(mission);
        string recordKey = $"purify-legion-clear:{runId}:{attempt}:{owner.Character}:2:2";
        string fingerprint = $"{PurifyEdition}|committed-legion-clear|content={content}|mode={mode}|character={owner.Character}|breath-receipt=true";
        var grant = new ActivityStateGrant(PurifyEvent, PurifyEdition, serialized =>
        {
            PurifyState? state = DeserializePurifyState(serialized);
            if (state is null || !state.ReceivedBeastBreathCharacters.Contains(owner.Character)) return null;
            state = NormalizePurify(state, now);
            state.Progress[slot] = Math.Min(
                checked(state.Progress.GetValueOrDefault(slot) + 1u), checked((uint)mission.Goal));
            return JsonSerializer.Serialize(state);
        }, recordKey, fingerprint) { RequireMatchingEdition = true };
        return new SpecialDungeonActivityGrant(owner, grant);
    }

    public Task SendPurifyStateAsync(GameConnectionState connection, long account, CancellationToken ct)
        => connection.Sink.SendAsync(GamePacketCn115.Seal(0, PurifyMaleficEnergyCn115.StateNotification,
            Cn115PacketCipher.Transform(connection.Cn115KeyMaterial, PurifyMaleficEnergyCn115.StateNotification,
                BuildPurifyNotification(account), true)), "CN115 activity2717 state", ct);

    /// <summary>
    /// [SERVER_POLICY] A committed ordinary dungeon settlement is the authoritative
    /// source for the PVF "Today Dungeon Clear" accumulation family. Stable run IDs
    /// make retries idempotent; this never trusts a client-provided progress value.
    /// </summary>
    public void RecordOrdinaryDungeonClear(long account, string runId, uint dungeonId, long now)
    {
        if (string.IsNullOrWhiteSpace(runId)) return;
        string fingerprint = $"ordinary-clear|dungeon={dungeonId}";
        foreach (int missionId in new[] { 0, 1, 2 })
        {
            ActivityClaimStatus status = RecordPurifyProgress(account, 3, missionId, 1,
                $"ordinary-clear:{runId}:3:{missionId}", fingerprint, now);
            if (status is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed))
                log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2717 ordinary clear progress mission={missionId} run={runId} result={status}");
        }
    }

    /// <summary>
    /// [SERVER_POLICY] A committed clear of a dungeon whose current PVF authored
    /// type is "arcade purify malefic energy" advances the PVF weekly "Clear
    /// Dungeon" slot. Its current-PVF localized explanation names that exact
    /// dungeon type. The separate "Purify Dungeon Clear" mission means the
    /// purification rate reached three stars; a committed clear alone does not
    /// prove that grade, so this method deliberately does not advance it.
    /// </summary>
    public void RecordPurifyDungeonClear(long account, string runId, uint dungeonId, string? dungeonType, long now)
    {
        const string purifyType = "arcade purify malefic energy";
        if (string.IsNullOrWhiteSpace(runId)
            || !string.Equals(dungeonType, purifyType, StringComparison.OrdinalIgnoreCase)
            || !purify.Missions.Any(m => m.Group == 2 && m.Id == 0
                && string.Equals(m.Type, "Clear Dungeon", StringComparison.OrdinalIgnoreCase)
                && m.Goal == 10
                && m.Explain == "<23::chn_Purify_MaleficEnergy_mission_01>"))
            return;

        string sourceKey = $"purify-clear:{runId}:2:0";
        string fingerprint = $"pvf-type={purifyType}|dungeon={dungeonId}";
        ActivityClaimStatus status = RecordPurifyProgress(account, 2, 0, 1, sourceKey, fingerprint, now);
        if (status is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed))
            log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2717 purify clear-count progress dungeon={dungeonId} run={runId} result={status}");
    }

    /// <summary>
    /// [SERVER_POLICY] Current-client C2S46 reports a per-participant Purify result rank
    /// and an aggregate rank. For the server's single-connection ordinary run, credit
    /// the PVF weekly three-star mission only after settlement commits and only when the
    /// reported rank satisfies the pinned PVF condition. A stable run receipt makes the
    /// result idempotent; the notification contains the updated 18-slot state.
    /// </summary>
    /// <summary>
    /// Current C2S46 rank bytes are PVF [rank grade] values (99/90/80/60/50/30/20/10),
    /// not 0..8 buckets. [SERVER_POLICY] Map ordered grades to 3/2/1/0 stars
    /// (top three, next two, next two, lowest one), keep each dungeon's best, and sum
    /// against PVF stage thresholds. Native stage aggregation remains unproven.
    /// The production caller invokes this only after settlement commits.
    /// </summary>
    public ActivityClaimStatus RecordPurifyStageRating(long account, string runId, uint dungeonId,
        string? dungeonType, byte rating, long now)
    {
        if (account <= 0 || string.IsNullOrWhiteSpace(runId) || runId.Length > 180 || rating > 3
            || !string.Equals(dungeonType, "arcade purify malefic energy", StringComparison.OrdinalIgnoreCase))
            return ActivityClaimStatus.Conflict;
        (uint first, uint last, int selector) = dungeonId switch
        {
            >= 400002195 and <= 400002202 => (400002195u, 400002202u, 0),
            >= 400002203 and <= 400002210 => (400002203u, 400002210u, 1),
            >= 400002211 and <= 400002218 => (400002211u, 400002218u, 2),
            >= 400002219 and <= 400002227 => (400002219u, 400002227u, 3),
            _ => (0u, 0u, -1)
        };
        if (selector < 0) return ActivityClaimStatus.Conflict;
        var mission = purify.Missions.SingleOrDefault(m => m.Group == 3 && m.Id == 5 + selector
            && m.Type == "All Purification" && m.Goal == 1);
        if (mission is null || mission.Conditions.Count != 1 || mission.Conditions[0].Count != 2
            || mission.Conditions[0][0].Operator != "==" || mission.Conditions[0][0].Value != selector
            || mission.Conditions[0][1].Operator != ">="
            || mission.Conditions[0][1].Value != (last - first + 1) * 3)
            return ActivityClaimStatus.Conflict;
        string receipt = $"purify-stage-rating:{runId}";
        string fingerprint = $"policy=pvf-rank-grade-star-bands-v1|dungeon={dungeonId}|stars={rating}|stage={selector}";
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ActivityEventRecord? stored = store.Find(account, PurifyEvent);
            PurifyState? state = NormalizePurify(stored, now);
            if (state is null) return ActivityClaimStatus.Conflict;
            byte stars = rating;
            state.PurifyBestRatings[dungeonId] = Math.Max(state.PurifyBestRatings.GetValueOrDefault(dungeonId), stars);
            uint sum = 0;
            for (uint id = first; id <= last; id++) sum += Math.Min((uint)state.PurifyBestRatings.GetValueOrDefault(id), 3u);
            if (sum >= mission.Conditions[0][1].Value)
                state.Progress[SlotIndex(mission)] = 1;
            ActivityClaimStatus status = store.RecordProgress(account, PurifyEvent, PurifyEdition,
                stored?.Revision ?? 0, JsonSerializer.Serialize(state), receipt, fingerprint, now);
            if (status != ActivityClaimStatus.Stale) return status;
        }
        return ActivityClaimStatus.Stale;
    }

    public async Task<ActivityClaimStatus> RecordPurifyDungeonRatingAsync(GameConnectionState connection,
        CharacterRecord character, string runId, uint dungeonId, string? dungeonType, byte rating, long now,
        CancellationToken ct)
    {
        ActivityClaimStatus stageStatus = RecordPurifyStageRating(character.AccountId, runId, dungeonId, dungeonType, rating, now);
        if (stageStatus is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
            await SendPurifyStateAsync(connection, character.AccountId, ct).ConfigureAwait(false);
        const string purifyType = "arcade purify malefic energy";
        PvfPurifyMaleficEnergyCatalog.Mission? mission = purify.Missions.FirstOrDefault(m =>
            m.Group == 2 && m.Id == 1
            && string.Equals(m.Type, "Purify Dungeon Clear", StringComparison.OrdinalIgnoreCase)
            && m.Goal == 3
            && m.Explain == "<23::chn_Purify_MaleficEnergy_mission_02>");
        if (string.IsNullOrWhiteSpace(runId)
            || !string.Equals(dungeonType, purifyType, StringComparison.OrdinalIgnoreCase)
            || mission is null
            || mission.Conditions.Count != 1
            || mission.Conditions[0].Count != 1
            || mission.Conditions[0][0].Operator != ">="
            || rating > 3
            || rating < mission.Conditions[0][0].Value)
            return ActivityClaimStatus.Conflict;

        string sourceKey = $"purify-three-star:{runId}:2:1";
        string fingerprint = $"pvf-type={purifyType}|dungeon={dungeonId}|c2s46-rank={rating}|rule=single-run-rank-v1";
        ActivityClaimStatus status = RecordPurifyProgress(character.AccountId, 2, 1, 1, sourceKey, fingerprint, now);
        if (status is ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed)
            await SendPurifyStateAsync(connection, character.AccountId, ct).ConfigureAwait(false);
        else
            log.Write(ProtocolLogLevel.Warn, "ACTIVITY",
                $"event2717 purify three-star progress dungeon={dungeonId} run={runId} rank={rating} result={status}", connection.ConnectionId);
        return status;
    }

    /// <summary>
    /// [SERVER_POLICY] The pinned CN region file lists runtime event town 201;
    /// the corresponding authored town script permits area 0 only after quest
    /// 26553 and level 110. The caller invokes this only after the normal C36
    /// admission, quest, level and location persistence path accepts that exact
    /// town/area tuple. One stable receipt per server-local activity day makes
    /// repeated area reports idempotent without trusting a client progress field.
    /// </summary>
    public void RecordPurifyRegionalEntry(long account, uint townId, uint areaId, long now)
    {
        if (townId != 201 || areaId != 0) return;
        DateTimeOffset local = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(8));
        DateOnly activityDay = DateOnly.FromDateTime(local.DateTime.AddHours(-6));
        string day = activityDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string sourceKey = $"purify-region-entry:{day}:1:0";
        ActivityClaimStatus status = RecordPurifyProgress(account, 1, 0, 1, sourceKey,
            $"pvf-region-town=201|town-area=0|required-quest=26553|minimum-level=110|day={day}", now);
        if (status is not (ActivityClaimStatus.Applied or ActivityClaimStatus.Replayed))
            log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"event2717 purify regional-entry progress town={townId} area={areaId} day={day} result={status}");
    }

    private PurifyState ReadPurify(long account)
    {
        PurifyState? state = NormalizePurify(store.Find(account, PurifyEvent), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        if (state is not null) return state;
        log.Write(ProtocolLogLevel.Warn, "ACTIVITY", "event2717 state unreadable or unsupported edition; stored row preserved");
        return new PurifyState();
    }

    private static PurifyState? DeserializePurifyState(string? serialized)
    {
        if (serialized is null) return new PurifyState();
        try
        {
            PurifyState? state = JsonSerializer.Deserialize<PurifyState>(serialized, MissionJson);
            return state is not null && state.DailyPeriod is not null && state.WeeklyPeriod is not null
                && state.Progress is not null && state.Claimed is not null
                && state.ReceivedBeastBreathCharacters is not null && state.PurifyBestRatings is not null
                ? state : null;
        }
        catch (JsonException) { return null; }
    }

    private static PurifyState? NormalizePurify(ActivityEventRecord? stored, long now)
    {
        if (stored is not null && stored.Edition != PurifyEdition) return null;
        PurifyState? state = DeserializePurifyState(stored?.State);
        return state is null ? null : NormalizePurify(state, now);
    }

    private static PurifyState NormalizePurify(PurifyState state, long now)
    {
        DateTimeOffset local = DateTimeOffset.FromUnixTimeSeconds(now).ToOffset(TimeSpan.FromHours(8));
        DateOnly day = DateOnly.FromDateTime(local.DateTime.AddHours(-6));
        int daysSinceThursday = ((int)day.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
        DateOnly week = day.AddDays(-daysSinceThursday);
        string dayKey = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string weekKey = week.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (state.DailyPeriod != dayKey)
        {
            state.Progress.Remove(0);
            state.Claimed.Remove(0);
            int todayDungeonSlot = PurifyMaleficEnergyCn115.DailySlots + PurifyMaleficEnergyCn115.WeeklySlots;
            state.Progress.Remove(todayDungeonSlot);
            state.Claimed.Remove(todayDungeonSlot);
            state.DailyPeriod = dayKey;
        }
        if (state.WeeklyPeriod != weekKey)
        {
            for (int slot = 1; slot < 1 + PurifyMaleficEnergyCn115.WeeklySlots; slot++)
            {
                state.Progress.Remove(slot);
                state.Claimed.Remove(slot);
            }
            state.WeeklyPeriod = weekKey;
        }
        return state;
    }

    private static int SlotIndex(PvfPurifyMaleficEnergyCatalog.Mission mission) => mission.Group switch
    {
        1 => 0,
        2 => PurifyMaleficEnergyCn115.DailySlots + mission.Id,
        3 => PurifyMaleficEnergyCn115.DailySlots + PurifyMaleficEnergyCn115.WeeklySlots + mission.Id,
        _ => throw new ArgumentOutOfRangeException(nameof(mission))
    };

    private static string PeriodFor(PvfPurifyMaleficEnergyCatalog.Mission mission, PurifyState state)
        => mission.Group switch { 1 => "daily:" + state.DailyPeriod, 2 => "weekly:" + state.WeeklyPeriod, _ => "accum" };

    private static PurifyState ClonePurify(PurifyState state) => new()
    {
        DailyPeriod = state.DailyPeriod,
        WeeklyPeriod = state.WeeklyPeriod,
        Progress = new Dictionary<int, uint>(state.Progress),
        Claimed = new HashSet<int>(state.Claimed),
        ReceivedBeastBreathCharacters = new HashSet<long>(state.ReceivedBeastBreathCharacters),
        PurifyBestRatings = new Dictionary<uint, byte>(state.PurifyBestRatings),
        AdditionalFields = state.AdditionalFields is null ? null : new Dictionary<string, JsonElement>(state.AdditionalFields)
    };

    private static string PurifyFingerprint(PvfPurifyMaleficEnergyCatalog.Mission mission, IReadOnlyList<MailAttachment> attachments)
    {
        StringBuilder text = new StringBuilder($"{PurifyEdition}|{mission.Group}|{mission.Id}|{mission.Goal}|{mission.RewardItem}|{mission.RewardCount}");
        foreach (MailAttachment attachment in attachments)
            text.Append('|').Append(attachment.Item).Append(':').Append(attachment.Quantity).Append(':').Append(Convert.ToHexString(SHA256.HashData(attachment.State)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
    }

    // A missing row can be initialized. An existing row must be understood before
    // it can be rewritten, including after a concurrent revision change.
    private static MissionState? ReadMissionState(ActivityEventRecord? row)
    {
        if (row is null) return new MissionState();
        if (row.Edition != MissionEdition) return null;
        try
        {
            var state = JsonSerializer.Deserialize<MissionState>(row.State, MissionJson);
            return state is { Progress: not null, Claimed: not null } ? state : null;
        }
        catch (JsonException) { return null; }
    }

    private bool TryCompleteAnotherWorldMission(long account, int mission)
    {
        // Preserve the existing explicit completion policy. The PVF supplies valid
        // mission indices only; its opaque goal fields do not define reward rules.
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var current = store.Find(account, AnotherWorldEvent);
            MissionState? state = ReadMissionState(current);
            if (state is null) return false;
            if (state.Claimed.Contains(mission) && state.Progress.GetValueOrDefault(mission) >= 1)
                return true;
            state.Progress[mission] = Math.Max(state.Progress.GetValueOrDefault(mission), 1u);
            state.Claimed.Add(mission);
            if (store.Save(account, AnotherWorldEvent, MissionEdition, current?.Revision ?? 0,
                JsonSerializer.Serialize(state, MissionJson), DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                return true;
        }
        return false;
    }
    private Task SendAsync(GameConnectionState c, ushort op, byte[] body, string description, CancellationToken ct)
        => c.Sink.SendAsync(GamePacketCn115.Seal(1, op, Cn115PacketCipher.Transform(c.Cn115KeyMaterial, op, body, true)), description, ct);
}
