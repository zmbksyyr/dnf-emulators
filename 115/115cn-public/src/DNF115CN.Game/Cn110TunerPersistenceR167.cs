#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110TunerBindingR167(
        SqliteAdventureStore store,
        Cn110RestoredTunerR167 cohort,
        long account,
        long character,
        byte seat,
        long revision,
        TimeProvider clock)
    {
        internal SqliteAdventureStore Store { get; } = store;
        internal Cn110RestoredTunerR167 Cohort { get; } = cohort;
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal byte Seat { get; } = seat;
        internal long Revision { get; set; } = revision;
        internal TimeProvider Clock { get; } = clock;
        internal bool Writable { get; set; } = true;
    }

    private sealed class Cn110RestoredTunerR167(
        string runId,
        Cn110TunerBattle team,
        byte[] selection,
        string pvfFingerprint,
        string rulesHash,
        QuestAdventureState.Cn110TunerOwnerR167[] roster)
    {
        internal object Gate { get; } = new();
        internal string RunId { get; } = runId;
        internal Cn110TunerBattle Team { get; } = team;
        internal byte[] Selection { get; } = selection;
        internal string PvfFingerprint { get; } = pvfFingerprint;
        internal string RulesHash { get; } = rulesHash;
        internal QuestAdventureState.Cn110TunerOwnerR167[] Roster { get; } = roster;
        internal Dictionary<(long Account, long Character), QuestAdventureState> States { get; } = new();
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110TunerBindingR167>
        Cn110TunerPersistenceR167 = new();
    private readonly ConcurrentDictionary<string, Cn110RestoredTunerR167> Cn110TunerCohortsR167 = new();

    public SqliteAdventureStore? TunerAdventureStoreR167 { get; set; }
    public SqliteSpecialDungeonStore? TunerAdmissionStoreR167 { get; set; }
    public string? TunerPvfFingerprintR167 { get; set; }

    private void RememberDurableTunerR167(
        IReadOnlyList<Cn110TunerBattle.Participant> participants,
        byte[] selection)
    {
        if (participants.Count == 0 || TunerAdventureStoreR167 == null || TunerAdmissionStoreR167 == null ||
            string.IsNullOrWhiteSpace(TunerPvfFingerprintR167)) return;
        string runId = participants[0].State.RunId;
        if (participants.Any(member => member.State.RunId != runId || member.State.TunerBattle == null)) return;
        string rules = TunerRulesHashR167(participants[0].State.Profile);
        var roster = participants.Select(member => new QuestAdventureState.Cn110TunerOwnerR167(
            member.Player.AccountId, member.Player.Id, member.State.PartySeat)).OrderBy(owner => owner.Seat).ToArray();
        var cohort = new Cn110RestoredTunerR167(runId, participants[0].State.TunerBattle!,
            (byte[])selection.Clone(), TunerPvfFingerprintR167!, rules, roster);
        foreach (Cn110TunerBattle.Participant member in participants)
            cohort.States.Add((member.Player.AccountId, member.Player.Id), member.State);

        long touchedMs = Clock.GetUtcNow().ToUnixTimeMilliseconds();
        var checkpoints = new List<SqliteAdventureStore.TunerCheckpointR167>();
        foreach (Cn110TunerBattle.Participant member in participants)
        {
            byte[] payload = CaptureTunerR167(member.State, cohort, member.Player.AccountId,
                member.Player.Id, member.State.PartySeat, touchedMs);
            checkpoints.Add(new(new(member.Player.AccountId, member.Player.Id),
                new AdventureCheckpoint(runId, -1, payload)));
        }
        if (!TunerAdventureStoreR167.CreateTunerR167(checkpoints))
        {
            _log.Write(ProtocolLogLevel.Warn, "TUNER", $"R167 checkpoint create rejected run={runId}");
            return;
        }
        Cn110TunerCohortsR167[runId] = cohort;
        foreach (Cn110TunerBattle.Participant member in participants)
        {
            Cn110TunerPersistenceR167.Remove(member.State);
            Cn110TunerPersistenceR167.Add(member.State, new(TunerAdventureStoreR167, cohort,
                member.Player.AccountId, member.Player.Id, member.State.PartySeat, 0, Clock));
            member.State.Revision = 0;
        }
    }

    private static byte[] CaptureTunerR167(
        QuestAdventureState state,
        Cn110RestoredTunerR167 cohort,
        long account,
        long character,
        byte seat,
        long? touchedUnixMilliseconds)
    {
        QuestAdventureState.Cn110TunerDeathR167[] deaths = cohort.Team.Deaths
            .Select(pair => new QuestAdventureState.Cn110TunerDeathR167(
                pair.Key.Room, pair.Key.Layer, pair.Key.Actor, (byte[])pair.Value.Clone())).ToArray();
        return state.CaptureTunerR167(account, character, seat, cohort.PvfFingerprint,
            cohort.RulesHash, cohort.Selection, cohort.Roster, deaths, touchedUnixMilliseconds);
    }

    private static void SaveDurableTunerR167(QuestAdventureState trigger)
    {
        if (!Cn110TunerPersistenceR167.TryGetValue(trigger, out Cn110TunerBindingR167? origin)) return;
        lock (origin.Cohort.Gate)
        {
            long touchedMs = origin.Clock.GetUtcNow().ToUnixTimeMilliseconds();
            foreach (QuestAdventureState state in origin.Cohort.States.Values)
            {
                if (!Cn110TunerPersistenceR167.TryGetValue(state, out Cn110TunerBindingR167? binding) ||
                    !binding.Writable || binding.Revision < 0) continue;
                byte[] payload = CaptureTunerR167(state, binding.Cohort, binding.Account, binding.Character, binding.Seat, touchedMs);
                if (binding.Store.Save(binding.Account, binding.Character,
                    new AdventureCheckpoint(state.RunId, binding.Revision, payload)))
                {
                    binding.Revision++;
                    state.Revision = binding.Revision;
                }
                else binding.Writable = false;
            }
        }
    }

    private static void CloseDurableTunerR167(QuestAdventureState state)
    {
        if (!Cn110TunerPersistenceR167.TryGetValue(state, out Cn110TunerBindingR167? binding) ||
            !binding.Writable || binding.Revision < 0) return;
        lock (binding.Cohort.Gate)
        {
            byte[] payload = CaptureTunerR167(state, binding.Cohort, binding.Account, binding.Character, binding.Seat,
                binding.Clock.GetUtcNow().ToUnixTimeMilliseconds());
            bool saved = binding.Store.Save(binding.Account, binding.Character,
                new AdventureCheckpoint(state.RunId, binding.Revision, payload, Closed: true));
            binding.Writable = false;
            if (saved)
            {
                binding.Revision++;
                state.Revision = binding.Revision;
            }
        }
    }

    private async Task<bool> ResumeDurableTunerR167Async(
        GameConnectionState connection,
        uint dungeon,
        ReadOnlyMemory<byte> request,
        CancellationToken ct)
    {
        if (TunerAdventureStoreR167 == null || TunerAdmissionStoreR167 == null ||
            string.IsNullOrWhiteSpace(TunerPvfFingerprintR167) ||
            connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character ||
            Cn115DungeonEntry.Parse(request.Span) is not { Quest: 0, Mode: 0, Practice: false } selection ||
            selection.Dungeon != dungeon)
            return false;
        SavedAdventure? own = TunerAdventureStoreR167.Find(account, character);
        if (own == null || own.Closed || !QuestAdventureState.IsTunerR167(own.Payload)) return false;

        QuestAdventureState.Cn110TunerIdentityR167 identity;
        try { identity = QuestAdventureState.InspectTunerR167(own.Payload); }
        catch (InvalidDataException)
        {
            return false;
        }
        if (identity.Account != account || identity.Character != character ||
            identity.Dungeon != dungeon || identity.Difficulty != selection.Difficulty ||
            !request.Span.SequenceEqual(identity.Selection) || identity.PvfFingerprint != TunerPvfFingerprintR167)
            return false;
        if (identity.TouchedAt is DateTimeOffset touched && Clock.GetUtcNow() - touched > TunerRecoveryWindowR129)
            return false;

        SavedSpecialDungeon? admission = TunerAdmissionStoreR167.Find(account, character, own.RunId);
        var owners = identity.Roster.Select(owner => new SpecialDungeonOwner(owner.Account, owner.Character)).ToHashSet();
        if (admission == null || !admission.Closed || admission.Content != "endkeeper-admission" ||
            admission.RulesHash != identity.PvfFingerprint || !admission.Owners.ToHashSet().SetEquals(owners) ||
            TunerAdmissionStoreR167.FindReceipt(account, character, own.RunId, "entry", identity.Selection) == null)
        {
            return false;
        }

        string[] compatible = OrdinaryProfiles.Where(profile => profile.Id == dungeon &&
                profile.EntryDifficulties.Contains(selection.Difficulty))
            .Select(profile => TunerRulesHashR167(profile.SelectDifficulty(selection.Difficulty))).Distinct().ToArray();
        if (!compatible.Contains(identity.RulesHash, StringComparer.Ordinal))
        {
            return false;
        }

        Cn110RestoredTunerR167 cohort;
        try
        {
            cohort = Cn110TunerCohortsR167.GetOrAdd(own.RunId, runId => RestoreTunerCohortR167(runId, identity));
        }
        catch (InvalidDataException)
        {
            return false;
        }
        if (!cohort.States.TryGetValue((account, character), out QuestAdventureState? state)) return false;
        CharacterRecord player = _characters.Find(account, character)
            ?? throw new InvalidDataException("R167 tuner character unavailable");
        bool inMultiParty = TunerAdmission?.Parties.Find(connection) is { } tp && Cn115PartyDirectory.HumanMemberCount(tp) > 1;
        Cn110TunerBattle.Participant? participant = null;
        bool autoCloseCompleted = false;
        lock (cohort.Gate)
        {
            int prior = cohort.Team.Members.FindIndex(member =>
                member.Player.AccountId == account && member.Player.Id == character);
            if (prior >= 0 && cohort.Team.Members[prior].Current &&
                !ReferenceEquals(cohort.Team.Members[prior].Connection, connection))
                return true;
            if (CanAutoCloseCompletedTuner(state, identity.Roster.Length) ||
                CanAutoCloseSettledSoloTunerForParty(state, identity.Roster.Length, inMultiParty))
            {
                autoCloseCompleted = true;
            }
            else
            {
                participant = new(connection, player, state, connection.Session.ReadIdentity());
                if (prior >= 0) cohort.Team.Members[prior] = participant;
                else cohort.Team.Members.Add(participant);
                connection.NextOrdinaryMonster = Math.Max(connection.NextOrdinaryMonster,
                    cohort.Team.Members.Select(member => member.Connection.NextOrdinaryMonster).DefaultIfEmpty().Max());
                connection.PendingQuestContinuation = null;
                connection.PreviousQuestSettlement = null;
                connection.QuestContinuationRetryRequested = false;
                connection.ReturnedQuestCinematic = null;
                connection.PendingNpcRangeCallbacks.Clear();
                connection.QuestDungeonMenu = false;
                connection.QuestAdventure = state;
                Cn110TunerRecoveryR129[(account, character)] = new(cohort.Team, state,
                    state.Profile.Id, state.Profile.Difficulty, connection, Clock.GetUtcNow());
            }
        }
        if (autoCloseCompleted || participant == null)
        {
            CloseDurableTunerR167(state);
            CleanupReclaimedTunerRuntime(own.RunId, new(account, character));
            _log.Write(ProtocolLogLevel.Info, "TUNER",
                $"R167 closed completed solo tuner run={own.RunId} dungeon={dungeon}",
                connection.ConnectionId);
            return false;
        }
        SaveDurableTunerR167(state);
        await SendPaidTunerEntry(participant, ct);
        _log.Write(ProtocolLogLevel.Info, "TUNER",
            $"R167 durable restore run={own.RunId} dungeon={dungeon} room={state.Room} layer={state.Layer}",
            connection.ConnectionId);
        return true;
    }

    private Cn110RestoredTunerR167 RestoreTunerCohortR167(
        string runId,
        QuestAdventureState.Cn110TunerIdentityR167 requested)
    {
        IReadOnlyList<SqliteAdventureStore.TunerSavedR167> rows = TunerAdventureStoreR167!.FindTunerR167(runId);
        if (rows.Count != requested.Roster.Length) throw new InvalidDataException("R167 tuner roster row count changed");
        var team = new Cn110TunerBattle();
        var cohort = new Cn110RestoredTunerR167(rows[0].Saved.RunId, team, requested.Selection,
            requested.PvfFingerprint, requested.RulesHash, requested.Roster);
        var deaths = new Dictionary<(int Room, int Layer, ushort Actor), byte[]>();
        foreach (SqliteAdventureStore.TunerSavedR167 row in rows)
        {
            if (!QuestAdventureState.IsTunerR167(row.Saved.Payload))
                throw new InvalidDataException("R167 tuner member snapshot kind changed");
            if (row.Saved.Closed) continue;
            var entry = new Cn115DungeonEntry(requested.Dungeon, 0, requested.Difficulty, 0, false);
            QuestAdventureState state = QuestAdventureState.RestoreTunerR167(row.Saved, row.Account, row.Character,
                entry, requested.PvfFingerprint, requested.RulesHash, out var member, out var memberDeaths);
            if (!member.Selection.AsSpan().SequenceEqual(requested.Selection) ||
                !member.Roster.SequenceEqual(requested.Roster))
                throw new InvalidDataException("R167 tuner member metadata diverged");
            state.TunerBattle = team;
            state.PartySeat = member.Seat;
            cohort.States.Add((row.Account, row.Character), state);
            foreach (QuestAdventureState.Cn110TunerDeathR167 death in memberDeaths)
            {
                var key = (death.Room, death.Layer, death.Actor);
                if (deaths.TryGetValue(key, out byte[]? prior) && !prior.AsSpan().SequenceEqual(death.Body))
                    throw new InvalidDataException("R167 tuner death replay diverged");
                deaths[key] = death.Body;
            }
            Cn110TunerPersistenceR167.Remove(state);
            Cn110TunerPersistenceR167.Add(state, new(TunerAdventureStoreR167, cohort,
                row.Account, row.Character, member.Seat, row.Saved.Revision, Clock));
        }
        if (cohort.States.Count == 0)
            throw new InvalidDataException("R167 tuner cohort has no open members");
        foreach (var death in deaths) team.Deaths.TryAdd(death.Key, death.Value);
        return cohort;
    }

    internal AdventureReclaimTarget? EvaluateReclaimableAdventureLock(
        SpecialDungeonLockOccupancy block,
        DateTimeOffset now)
    {
        if (block.IsSpecialDungeon || block.Closed || TunerAdventureStoreR167 == null || TunerAdmissionStoreR167 == null)
            return null;
        if (!QuestAdventureState.IsTunerR167(block.Payload))
        {
            return IsReclaimableNonTunerAdventureLockAt(block, now)
                ? new AdventureReclaimTarget(block.Owner, block.RunId, block.Revision)
                : null;
        }

        QuestAdventureState.Cn110TunerIdentityR167 identity;
        try { identity = QuestAdventureState.InspectTunerR167(block.Payload); }
        catch (InvalidDataException) { return null; }

        if (identity.Account != block.Owner.Account || identity.Character != block.Owner.Character)
            return null;

        if (Cn110TunerCohortsR167.TryGetValue(block.RunId, out Cn110RestoredTunerR167? cohort))
        {
            lock (cohort.Gate)
            {
                if (cohort.Team.Members.Any(m => !m.Connection.StreamBroken &&
                    !m.Connection.Disconnected.IsCancellationRequested &&
                    ReferenceEquals(m.Connection.QuestAdventure, m.State)))
                    return null;
            }
        }

        bool hasDisconnectedLeaseInsideGrace = false;
        foreach (QuestAdventureState.Cn110TunerOwnerR167 member in identity.Roster)
        {
            if (Cn110TunerRecoveryR129.TryGetValue((member.Account, member.Character), out Cn110TunerRecoveryLeaseR129? lease) &&
                lease.State.RunId == block.RunId)
            {
                lock (lease.Gate)
                {
                    if (!lease.Owner.StreamBroken && !lease.Owner.Disconnected.IsCancellationRequested &&
                        ReferenceEquals(lease.Owner.QuestAdventure, lease.State))
                        return null;
                    if (now - lease.Touched <= TunerRecoveryWindowR129)
                        hasDisconnectedLeaseInsideGrace = true;
                }
            }
        }

        IReadOnlyList<SqliteAdventureStore.TunerSavedR167> rows = TunerAdventureStoreR167.FindTunerR167(block.RunId);
        if (rows.Count == 0) return null;

        bool allOpenSettled = true;
        bool allOpenExpired = true;
        foreach (SqliteAdventureStore.TunerSavedR167 row in rows)
        {
            if (row.Saved.Closed) continue;
            if (!QuestAdventureState.IsTunerR167(row.Saved.Payload)) return null;
            QuestAdventureState.Cn110TunerIdentityR167 rowIdentity;
            try { rowIdentity = QuestAdventureState.InspectTunerR167(row.Saved.Payload); }
            catch (InvalidDataException) { return null; }
            if (!IsSettledTunerPayload(row.Saved.Payload, row.Account, row.Character))
                allOpenSettled = false;
            if (rowIdentity.TouchedAt is not DateTimeOffset touched ||
                now - touched <= TunerRecoveryWindowR129)
            {
                allOpenExpired = false;
            }
        }

        if (allOpenSettled)
            return new AdventureReclaimTarget(block.Owner, block.RunId, block.Revision);

        return !hasDisconnectedLeaseInsideGrace && allOpenExpired
            ? new AdventureReclaimTarget(block.Owner, block.RunId, block.Revision)
            : null;
    }

    internal static bool IsSettledTunerPayload(byte[] payload, long expectedAccount, long expectedCharacter)
    {
        try
        {
            using JsonDocument outer = JsonDocument.Parse(payload);
            JsonElement root = outer.RootElement;
            if (!root.TryGetProperty("Version", out JsonElement versionEl) || versionEl.GetInt32() != 1 ||
                !root.TryGetProperty("Kind", out JsonElement kindEl) || kindEl.GetString() != "cn110-tuner-r167" ||
                !root.TryGetProperty("Account", out JsonElement accountEl) || accountEl.GetInt64() != expectedAccount ||
                !root.TryGetProperty("Character", out JsonElement charEl) || charEl.GetInt64() != expectedCharacter ||
                !root.TryGetProperty("State", out JsonElement stateEl) || stateEl.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            bool hasOmen = root.TryGetProperty("EndkeeperOmen", out JsonElement omenEl) &&
                           omenEl.ValueKind != JsonValueKind.Null && omenEl.ValueKind != JsonValueKind.Undefined;
            if (hasOmen &&
                (!root.TryGetProperty("EndkeeperOmenCommitted", out JsonElement committedEl) ||
                 committedEl.ValueKind != JsonValueKind.True))
            {
                return false;
            }
            byte[] innerBytes = stateEl.GetBytesFromBase64();
            using JsonDocument inner = JsonDocument.Parse(innerBytes);
            JsonElement s = inner.RootElement;
            return s.TryGetProperty("Account", out JsonElement sAcc) && sAcc.GetInt64() == expectedAccount &&
                   s.TryGetProperty("Character", out JsonElement sChar) && sChar.GetInt64() == expectedCharacter &&
                   s.TryGetProperty("Clear", out JsonElement clearEl) && clearEl.ValueKind == JsonValueKind.True &&
                   s.TryGetProperty("Settled", out JsonElement settledEl) && settledEl.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    internal bool IsReclaimableNonTunerAdventureLock(SpecialDungeonLockOccupancy block) =>
        IsReclaimableNonTunerAdventureLockAt(block, Clock.GetUtcNow());

    private bool IsReclaimableNonTunerAdventureLockAt(SpecialDungeonLockOccupancy block, DateTimeOffset now)
    {
        try
        {
            using JsonDocument outer = JsonDocument.Parse(block.Payload);
            JsonElement root = outer.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("Version", out JsonElement versionEl) || versionEl.GetInt32() != 1)
            {
                return false;
            }
            if (!root.TryGetProperty("Kind", out JsonElement kindEl))
            {
                // Dedicated Weiyang snapshot (QuestAdventureState.Snapshot) has no top-level Kind field.
                if (!root.TryGetProperty("RunId", out JsonElement runIdEl) || runIdEl.ValueKind != JsonValueKind.String ||
                    !string.Equals(runIdEl.GetString(), block.RunId, StringComparison.Ordinal) ||
                    !root.TryGetProperty("Weiyang", out JsonElement weiyangEl) || weiyangEl.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("Profile", out JsonElement profileEl) || profileEl.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }
                if (HasLiveOrdinaryPartyMemberR175(block.RunId))
                    return false;
                if (root.TryGetProperty("Clear", out JsonElement wClearEl) && wClearEl.ValueKind == JsonValueKind.True &&
                    root.TryGetProperty("Settled", out JsonElement wSettledEl) && wSettledEl.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
                if (root.TryGetProperty("TouchedUnixMilliseconds", out JsonElement wTouchedEl) &&
                    wTouchedEl.ValueKind == JsonValueKind.Number &&
                    wTouchedEl.TryGetInt64(out long wTouchedMs) &&
                    now - DateTimeOffset.FromUnixTimeMilliseconds(wTouchedMs) > TunerRecoveryWindowR129)
                {
                    return true;
                }
                try
                {
                    _ = QuestAdventureState.Restore(new SavedAdventure(block.RunId, block.Revision, block.Payload, Closed: false));
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException or FormatException or InvalidOperationException)
                {
                    return true;
                }
                return false;
            }
            if (!root.TryGetProperty("Account", out JsonElement accountEl) || accountEl.GetInt64() != block.Owner.Account ||
                !root.TryGetProperty("Character", out JsonElement charEl) || charEl.GetInt64() != block.Owner.Character)
            {
                return false;
            }
            string? kind = kindEl.GetString();
            if (kind == "cn110-paid-r159")
            {
                if (root.TryGetProperty("Clear", out JsonElement clearEl) && clearEl.ValueKind == JsonValueKind.True &&
                    root.TryGetProperty("Settled", out JsonElement settledEl) && settledEl.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
                if (root.TryGetProperty("TouchedUnixMilliseconds", out JsonElement pTouchedEl) &&
                    pTouchedEl.ValueKind == JsonValueKind.Number &&
                    pTouchedEl.TryGetInt64(out long pTouchedMs) &&
                    now - DateTimeOffset.FromUnixTimeMilliseconds(pTouchedMs) > TunerRecoveryWindowR129)
                {
                    return !HasLivePaidDungeonLeaseR121(block.Owner, block.RunId);
                }
                if (IsExpiredDetachedPaidLeaseR121(block.Owner, block.RunId, now))
                {
                    return true;
                }
                if (root.TryGetProperty("Paradox", out JsonElement paradoxEl) && paradoxEl.ValueKind == JsonValueKind.Object &&
                    ParadoxBattles != null && !HasLivePaidDungeonLeaseR121(block.Owner, block.RunId))
                {
                    try
                    {
                        var paidIdentity = QuestAdventureState.InspectPaidDungeonR159(block.Payload);
                        if (paidIdentity.ParadoxToken.HasValue)
                        {
                            var board = ParadoxBattles.BoardSnapshot(block.Owner.Account, block.Owner.Character);
                            if (board.Paid < 0 || board.PaidBy != block.Owner.Character ||
                                (paidIdentity.ParadoxCell.HasValue && board.Paid != paidIdentity.ParadoxCell.Value))
                            {
                                return true;
                            }
                        }
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
                    {
                    }
                }
                return false;
            }
            if (kind is not ("cn110-story-solo-r319" or "cn110-ordinary-solo-r302" or
                "cn110-boost-up-r246" or "cn110-tournament-r254" or "cn110-ordinary-party-r175"))
            {
                return false;
            }
            if (!root.TryGetProperty("State", out JsonElement stateEl) || stateEl.ValueKind != JsonValueKind.String)
                return false;
            byte[] innerBytes = stateEl.GetBytesFromBase64();
            using JsonDocument inner = JsonDocument.Parse(innerBytes);
            JsonElement s = inner.RootElement;
            if (!s.TryGetProperty("Account", out JsonElement sAcc) || sAcc.GetInt64() != block.Owner.Account ||
                !s.TryGetProperty("Character", out JsonElement sChar) || sChar.GetInt64() != block.Owner.Character)
            {
                return false;
            }
            if (kind == "cn110-ordinary-party-r175" && HasLiveOrdinaryPartyMemberR175(block.RunId))
                return false;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private bool HasLivePaidDungeonLeaseR121(SpecialDungeonOwner owner, string runId)
    {
        if (!Cn110DungeonRecoveryR121.TryGetValue((owner.Account, owner.Character), out Cn110DungeonRecoveryLeaseR121? lease) ||
            lease.Run.RunId != runId)
            return false;
        lock (lease.Gate)
        {
            return lease.Run.RunId == runId &&
                !lease.Owner.StreamBroken && !lease.Owner.Disconnected.IsCancellationRequested &&
                ReferenceEquals(lease.Owner.QuestAdventure, lease.Run);
        }
    }

    private bool IsExpiredDetachedPaidLeaseR121(SpecialDungeonOwner owner, string runId, DateTimeOffset now)
    {
        if (!Cn110DungeonRecoveryR121.TryGetValue((owner.Account, owner.Character), out Cn110DungeonRecoveryLeaseR121? lease) ||
            lease.Run.RunId != runId)
            return false;
        lock (lease.Gate)
        {
            if (lease.Run.RunId != runId)
                return false;
            if (!lease.Owner.StreamBroken && !lease.Owner.Disconnected.IsCancellationRequested &&
                ReferenceEquals(lease.Owner.QuestAdventure, lease.Run))
                return false;
            return now - lease.Touched > TunerRecoveryWindowR129;
        }
    }

    private bool HasLiveOrdinaryPartyMemberR175(string runId)
    {
        if (!Cn110OrdinaryPartyCohortsR175.TryGetValue(runId, out Cn110OrdinaryPartyCohortR175? cohort))
            return false;
        lock (cohort.Gate)
        {
            return cohort.Team.Members.Any(m => m.Current && ReferenceEquals(m.Connection.QuestAdventure, m.State));
        }
    }

    private void CleanupReclaimedOrdinaryPartyRuntime(string runId)
    {
        if (!Cn110OrdinaryPartyCohortsR175.TryGetValue(runId, out Cn110OrdinaryPartyCohortR175? cohort))
            return;
        lock (cohort.Gate)
        {
            if (cohort.Team.Members.Any(m => m.Current && ReferenceEquals(m.Connection.QuestAdventure, m.State)))
                return;
            foreach (QuestAdventureState s in cohort.States.Values)
            {
                if (Cn110OrdinaryPartyPersistenceR175.TryGetValue(s, out Cn110OrdinaryPartyBindingR175? b))
                    b.Writable = false;
            }
            Cn110OrdinaryPartyCohortsR175.TryRemove(runId, out _);
            OrdinaryPartiesR175?.ReleaseRun(runId, disband: false);
        }
    }

    public void CloseOnExplicitExit(GameConnectionState connection)
    {
        if (connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character ||
            connection.QuestAdventure is not { } run ||
            _characters.Find(account, character) is not { } player)
        {
            return;
        }
        if (run.Legion != null || run.Raid != null)
        {
            return;
        }
        if (!run.Clear || !run.Settled)
            return;
        if (run.LegacyHell != null || run.Wisdom != null || run.ParadoxBattle != null)
        {
            if (!CloseDurablePaidRecoveryR159(run))
            {
                PaidDungeonStoreR159?.RejectPaidDungeonR159(account, character, run.RunId);
            }
            ReleaseDungeonRecoveryR121(connection, player, run);
            _log.Write(ProtocolLogLevel.Info, "DUNGEON",
                $"Closed settled paid adventure run on explicit exit run={run.RunId} dungeon={run.Profile.Id}",
                connection.ConnectionId);
            return;
        }
        if (run.Profile.IsWeiyang)
        {
            bool closed = false;
            if (_weiyang != null && run.Weiyang != null && run.Abyss == null && run.Revision >= 0)
            {
                try
                {
                    closed = _weiyang.Save(player, run.Checkpoint(closed: true));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
                {
                    closed = false;
                }
            }
            if (closed)
            {
                run.Revision++;
                connection.WeiyangRequests.Clear();
            }
            else
            {
                SqliteAdventureStore? store = TunerAdventureStoreR167 ?? OrdinaryPartyStoreR175 ??
                    StorySoloStoreR319 ?? OrdinarySoloStoreR302 ?? PaidDungeonStoreR159;
                store?.RejectPaidDungeonR159(account, character, run.RunId);
            }
            CloseDurableOrdinaryPartyR175(run);
            _log.Write(ProtocolLogLevel.Info, "WEIYANG",
                $"Closed settled weiyang run on explicit exit run={run.RunId} dungeon={run.Profile.Id}",
                connection.ConnectionId);
            return;
        }
        if (run.TunerBattle != null)
        {
            if (run.EndkeeperOmen != null && !run.EndkeeperOmenCommitted)
                return;
            ReleaseTunerRecoveryR129(player, run);
            _log.Write(ProtocolLogLevel.Info, "TUNER",
                $"Closed settled tuner run on explicit exit run={run.RunId} dungeon={run.Profile.Id}",
                connection.ConnectionId);
            return;
        }
        CloseDurableOrdinaryPartyR175(run);
        _log.Write(ProtocolLogLevel.Info, "DUNGEON",
            $"Closed settled adventure run on explicit exit run={run.RunId} dungeon={run.Profile.Id}",
            connection.ConnectionId);
    }

    public string UnlockStaleAdventure(GameConnectionState connection)
    {
        if (connection.Session.AccountId is not long account ||
            connection.Session.SelectedCharacterId is not long character)
        {
            return "请先选择角色后再使用 #unlock。";
        }
        if (connection.QuestAdventure != null)
            return "你当前仍在副本内，请先返回城镇后再使用 #unlock。";

        SqliteAdventureStore? store = TunerAdventureStoreR167 ?? OrdinaryPartyStoreR175 ??
            StorySoloStoreR319 ?? OrdinarySoloStoreR302 ?? PaidDungeonStoreR159;
        if (store == null)
            return "当前服务端未启用副本状态存储。";

        SavedAdventure? saved = store.Find(account, character);
        if (saved == null || saved.Closed)
        {
            if (Cn110TunerRecoveryR129.TryGetValue((account, character), out Cn110TunerRecoveryLeaseR129? staleLease))
            {
                lock (staleLease.Gate)
                {
                    if (staleLease.Owner.StreamBroken || staleLease.Owner.Disconnected.IsCancellationRequested ||
                        !ReferenceEquals(staleLease.Owner.QuestAdventure, staleLease.State))
                    {
                        Cn110TunerRecoveryR129.TryRemove((account, character), out _);
                        return "已清理残留的离线调律副本恢复租约，现在可以正常进入副本了。";
                    }
                }
            }
            return "当前角色没有未关闭的副本记录。";
        }

        if (Cn110TunerCohortsR167.TryGetValue(saved.RunId, out Cn110RestoredTunerR167? tunerCohort))
        {
            lock (tunerCohort.Gate)
            {
                if (tunerCohort.Team.Members.Any(m => !m.Connection.StreamBroken &&
                    !m.Connection.Disconnected.IsCancellationRequested &&
                    ReferenceEquals(m.Connection.QuestAdventure, m.State)))
                {
                    return "该副本仍有在线连接正在进行中，无法强制解锁。";
                }
            }
        }
        if (Cn110TunerRecoveryR129.TryGetValue((account, character), out Cn110TunerRecoveryLeaseR129? activeLease) &&
            activeLease.State.RunId == saved.RunId)
        {
            lock (activeLease.Gate)
            {
                if (!activeLease.Owner.StreamBroken && !activeLease.Owner.Disconnected.IsCancellationRequested &&
                    ReferenceEquals(activeLease.Owner.QuestAdventure, activeLease.State))
                {
                    return "该副本仍有在线连接正在进行中，无法强制解锁。";
                }
            }
        }
        if (HasLiveOrdinaryPartyMemberR175(saved.RunId))
            return "该组队副本仍有在线队员正在进行中，无法强制解锁。";

        bool closed = store.RejectPaidDungeonR159(account, character, saved.RunId);
        CleanupReclaimedTunerRuntime(saved.RunId, new(account, character));
        if (!closed)
            return "未能清理副本记录，可能状态已变化，请重新尝试进入或稍后再试。";

        _log.Write(ProtocolLogLevel.Warn, "TUNER",
            $"Explicit #unlock closed stale adventure run={saved.RunId} char={character}",
            connection.ConnectionId);
        return $"已清理旧副本记录（{saved.RunId[..Math.Min(8, saved.RunId.Length)]}），现在可以正常进入副本了。";
    }

    internal static bool IsSettledSoloAdventureLock(SpecialDungeonLockOccupancy block)
    {
        try
        {
            using JsonDocument outer = JsonDocument.Parse(block.Payload);
            JsonElement root = outer.RootElement;
            if (!root.TryGetProperty("Version", out JsonElement versionEl) || versionEl.GetInt32() != 1 ||
                !root.TryGetProperty("Kind", out JsonElement kindEl) ||
                kindEl.GetString() is not ("cn110-story-solo-r319" or "cn110-ordinary-solo-r302") ||
                !root.TryGetProperty("Account", out JsonElement accountEl) || accountEl.GetInt64() != block.Owner.Account ||
                !root.TryGetProperty("Character", out JsonElement charEl) || charEl.GetInt64() != block.Owner.Character ||
                !root.TryGetProperty("State", out JsonElement stateEl) || stateEl.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            byte[] innerBytes = stateEl.GetBytesFromBase64();
            using JsonDocument inner = JsonDocument.Parse(innerBytes);
            JsonElement s = inner.RootElement;
            return s.TryGetProperty("Account", out JsonElement sAcc) && sAcc.GetInt64() == block.Owner.Account &&
                   s.TryGetProperty("Character", out JsonElement sChar) && sChar.GetInt64() == block.Owner.Character &&
                   s.TryGetProperty("Clear", out JsonElement clearEl) && clearEl.ValueKind == JsonValueKind.True &&
                   s.TryGetProperty("Settled", out JsonElement settledEl) && settledEl.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static SpecialDungeonOrphanReleasePlan? BuildOrphanReleasePlan(
        IReadOnlyList<SpecialDungeonLockOccupancy> blockingLocks,
        DateTimeOffset now,
        Func<SpecialDungeonLockOccupancy, DateTimeOffset, SpecialDungeonReclaimTarget?> evalSpecial,
        Func<SpecialDungeonLockOccupancy, DateTimeOffset, AdventureReclaimTarget?> evalAdventure)
    {
        if (blockingLocks.Count == 0)
            return null;
        var specialTargets = new Dictionary<string, SpecialDungeonReclaimTarget>(StringComparer.Ordinal);
        var adventureTargets = new Dictionary<(long Character, string RunId), AdventureReclaimTarget>();
        foreach (SpecialDungeonLockOccupancy block in blockingLocks)
        {
            if (block.IsSpecialDungeon)
            {
                SpecialDungeonReclaimTarget? target = evalSpecial(block, now);
                if (target == null)
                    return null;
                specialTargets.TryAdd(target.RunId, target);
            }
            else
            {
                AdventureReclaimTarget? target = evalAdventure(block, now);
                if (target == null)
                    return null;
                adventureTargets.TryAdd((target.Owner.Character, target.RunId), target);
            }
        }
        return specialTargets.Count == 0 && adventureTargets.Count == 0
            ? null
            : new SpecialDungeonOrphanReleasePlan(specialTargets.Values.ToArray(), adventureTargets.Values.ToArray());
    }

    private SpecialDungeonOrphanReleasePlan? TryBuildTunerOrphanReleasePlan(
        IReadOnlyList<SpecialDungeonLockOccupancy> blockingLocks,
        DateTimeOffset now) =>
        BuildOrphanReleasePlan(
            blockingLocks,
            now,
            (block, ts) => Legions?.EvaluateReclaimableLegionLock(block, ts)
                ?? Raids?.EvaluateReclaimableRaidLock(block, ts),
            EvaluateReclaimableAdventureLock);

    private void CleanupReclaimedTunerOrphanRuntime(SpecialDungeonOrphanReleasePlan plan)
    {
        foreach (AdventureReclaimTarget adv in plan.Adventures)
            CleanupReclaimedTunerRuntime(adv.RunId, adv.Owner);
        foreach (SpecialDungeonReclaimTarget sd in plan.SpecialDungeons)
        {
            Legions?.CleanupReclaimedLegionRuntime(sd.RunId);
            Raids?.CleanupReclaimedRaidRuntime(sd.RunId);
        }
    }

    internal void CleanupReclaimedTunerRuntime(string runId, SpecialDungeonOwner owner)
    {
        if (Cn110TunerCohortsR167.TryGetValue(runId, out Cn110RestoredTunerR167? cohort))
        {
            foreach (QuestAdventureState s in cohort.States.Values)
            {
                if (Cn110TunerPersistenceR167.TryGetValue(s, out Cn110TunerBindingR167? b))
                    b.Writable = false;
                Cn110TunerPersistenceR167.Remove(s);
            }
            Cn110TunerCohortsR167.TryRemove(runId, out _);
        }
        if (Cn110TunerRecoveryR129.TryGetValue((owner.Account, owner.Character), out Cn110TunerRecoveryLeaseR129? lease) &&
            lease.State.RunId == runId)
        {
            lock (lease.Gate)
            {
                if (lease.State.RunId == runId)
                    Cn110TunerRecoveryR129.TryRemove((owner.Account, owner.Character), out _);
            }
        }
        if (Cn110DungeonRecoveryR121.TryGetValue((owner.Account, owner.Character), out Cn110DungeonRecoveryLeaseR121? paidLease) &&
            paidLease.Run.RunId == runId)
        {
            lock (paidLease.Gate)
            {
                if (paidLease.Run.RunId == runId)
                    Cn110DungeonRecoveryR121.TryRemove((owner.Account, owner.Character), out _);
            }
        }
        CleanupReclaimedOrdinaryPartyRuntime(runId);
    }

    private static string TunerRulesHashR167(QuestAdventureProfile profile)
    {
        var text = new StringBuilder($"cn110-tuner-r167-v1/{profile.Id}/{profile.Quest}/{profile.Difficulty}");
        text.Append('/').Append(profile.SelectionHex).Append('/').Append(profile.RewardsHex);
        foreach (QuestAdventureRoom room in profile.Rooms)
        {
            text.Append('/').Append(room.Map.MapId).Append(':').Append(room.StatusHex);
            foreach (QuestAdventureRoom layer in room.Layers)
                text.Append('/').Append(layer.Map.MapId).Append(':').Append(layer.StatusHex);
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }
}
