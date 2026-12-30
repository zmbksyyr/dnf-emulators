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
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110OrdinaryPartyCohortR175(
        string runId, Cn110OrdinaryPartyR175 team, byte server, byte channel, long leader,
        PartyCn115.CreateRequest options, byte[] selection, string pvf, string rules,
        QuestAdventureState.Cn110OrdinaryPartyOwnerR175[] roster)
    {
        internal object Gate { get; } = new();
        internal string RunId { get; } = runId;
        internal Cn110OrdinaryPartyR175 Team { get; } = team;
        internal byte Server { get; } = server;
        internal byte Channel { get; } = channel;
        internal long Leader { get; } = leader;
        internal PartyCn115.CreateRequest Options { get; } = options;
        internal byte[] Selection { get; } = selection;
        internal string Pvf { get; } = pvf;
        internal string Rules { get; } = rules;
        internal QuestAdventureState.Cn110OrdinaryPartyOwnerR175[] Roster { get; } = roster;
        internal Dictionary<(long Account, long Character), QuestAdventureState> States { get; } = new();
        internal Dictionary<(long Account, long Character), CancellationTokenRegistration> DisconnectHooks { get; } = new();
        internal bool Released;
        internal bool SyncingRoom;
        internal bool SharingDeath;
    }

    private sealed class Cn110OrdinaryPartyBindingR175(
        SqliteAdventureStore store, Cn110OrdinaryPartyCohortR175 cohort,
        long account, long character, byte seat, long revision)
    {
        internal SqliteAdventureStore Store { get; } = store;
        internal Cn110OrdinaryPartyCohortR175 Cohort { get; } = cohort;
        internal long Account { get; } = account;
        internal long Character { get; } = character;
        internal byte Seat { get; } = seat;
        internal long Revision { get; set; } = revision;
        internal bool Writable { get; set; } = true;
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110OrdinaryPartyBindingR175>
        Cn110OrdinaryPartyPersistenceR175 = new();
    private readonly ConcurrentDictionary<string, Cn110OrdinaryPartyCohortR175> Cn110OrdinaryPartyCohortsR175 = new();

    public Cn115PartyCreateHandler? OrdinaryPartyPublisher { get; set; }
    public Cn115PartyDirectory? OrdinaryPartiesR175 { get; set; }
    public SqliteAdventureStore? OrdinaryPartyStoreR175 { get; set; }
    public string? OrdinaryPartyPvfR175 { get; set; }

    private async Task<bool> TryEnterOrdinaryPartyR175Async(
        GameConnectionState leaderConnection,
        CharacterRecord leaderPlayer,
        QuestAdventureProfile source,
        Cn115DungeonEntry selection,
        byte[] request,
        CancellationToken ct)
    {
        Cn115PartyDirectory? parties = OrdinaryPartiesR175;
        Cn115PartyDirectory.Snapshot? party = parties?.Find(leaderConnection);
        if (party?.RunId is { } existingRunId &&
            Cn110OrdinaryPartyCohortsR175.TryGetValue(existingRunId, out var existingCohort))
        {
            TryReleaseInactiveOrdinaryPartyRunR175(existingCohort);
            party = parties?.Find(leaderConnection);
        }
        if (party == null || Cn115PartyDirectory.HumanMemberCount(party) <= 1) return false;
        try
        {
            bool moonLakeParty = party.Options.Mode == 32 &&
                SpecialChannelTown?.IsMoonLakeTarget(leaderConnection, source.Id) == true;
            if (party.Leader != leaderPlayer.Id || (party.Options.Mode != 0 && !moonLakeParty) || party.RunId != null ||
                source.IsWeiyang || source.IsBoostUpTraining || source.IsTrainingRoom || source.IsPractice ||
                source.Tournament != null || selection.Mode != 0 || source.Quest != selection.Quest)
                throw new InvalidDataException("This ordinary party route is not eligible for shared entry");
            bool relayEntry = OrdinaryPartyPublisher?.PeerRelay != null &&
                Cn110OrdinaryPartyR175.SharesRoom(party.Options.Mode, source);
            if (relayEntry && !OrdinaryPartyPublisher!.PeerRelay!.Matches(party))
                throw new InvalidDataException("Party relay unavailable; regroup before entering");
            Cn110PartyDungeonSettlement.CheckAdmission(leaderConnection, party.Members);
            if (!Cn110SubjugationPartyGuard.Ready(party, leaderConnection))
                throw new InvalidDataException("Ordinary party roster is no longer ready");
            QuestAdventureProfile profile = RemapActors(leaderConnection, source,
                party.Members.Max(member => member.Character))
                ?? throw new InvalidDataException("Ordinary party actor budget exhausted");
            Cn110FrozenAccessSnapshot frozenAccess = CaptureOrdinaryFrozenAccess();
            Cn110OrdinaryFatigue.Rule? fatigueRule = OrdinaryFatigue?.Find(profile);
            var players = new List<CharacterRecord>();
            foreach (Cn115PartyDirectory.Member member in party.Members.OrderBy(member => member.Seat))
            {
                CharacterRecord player = _characters.Find(member.Account, member.Character)
                    ?? throw new InvalidDataException("Ordinary party member disappeared");
                string? memberSpecialRefusal = member.Connection != null
                    ? ValidateSpecialSharedR118(member.Connection, player, profile)
                    : null;
                if (memberSpecialRefusal != null)
                    throw new InvalidDataException($"成员 {player.Name} 不满足准入条件：{memberSpecialRefusal}");
                if (player.Level < profile.MinimumLevel ||
                    (fatigueRule != null && (OrdinaryFatigue == null || !OrdinaryFatigue.CanEnter(player, fatigueRule, Clock.GetUtcNow(), frozenAccess.Access))))
                    throw new InvalidDataException("Ordinary party member level or fatigue is insufficient");
                players.Add(player);
            }
            var team = new Cn110OrdinaryPartyR175() { OrdinaryMode = party.Options.Mode };
            string runId = Guid.NewGuid().ToString("N");
            Cn115PartyDirectory.Member[] ordered = party.Members.OrderBy(member => member.Seat).ToArray();
            for (int index = 0; index < ordered.Length; index++)
            {
                Cn115PartyDirectory.Member member = ordered[index];
                QuestAdventureState state = new(profile)
                {
                    RunId = runId,
                    PartySeat = member.Seat,
                    OrdinaryPartyR175 = team,
                    OrdinaryFatigue = fatigueRule,
                    FrozenAccess = frozenAccess,
                    Abyss = _abyssRewards?.Dungeon == profile.Id && _inventory != null
                        ? _abyssRewards.Prepare(_inventory, Random.Shared) : null
                };
                team.Members.Add(new(member.Account, member.Character, member.Seat, member.Connection!,
                    players[index], state, member.Identity!.Value));
            }
            long[]? couple = null;
            if (profile.Id == Cn115Marriage.CoupleDungeonId)
            {
                string? error = null;
                couple = ordered.Select(m => (long)m.Character).ToArray();
                if (Marriage == null || Cn115PartyDirectory.HumanMemberCount(party) != 2 ||
                    selection.Practice || selection.Difficulty != 2 || !Marriage.CheckCoupleDungeonMembers(couple, out error))
                    throw new InvalidDataException(error ?? "夫妻副本需要恰好两名在线夫妻。");
            }
            bool started = parties!.TryStartOrdinaryR175(leaderConnection, party, runId, () =>
            {
                // Party identity has been rechecked under the directory lock; only now take both tickets.
                if (couple != null && !Marriage!.ChargeCoupleDungeonTickets(couple, out var chargeError))
                    throw new InvalidDataException(chargeError ?? "夫妻副本入场券不足。");
                foreach (Cn110OrdinaryPartyR175.Participant member in team.Members)
                {
                    member.Connection.QuestAdventure = member.State;
                    member.Connection.QuestDungeonMenu = false;
                    member.Connection.PendingQuestContinuation = null;
                    member.Connection.PreviousQuestSettlement = null;
                    member.Connection.QuestContinuationRetryRequested = false;
                    member.Connection.ReturnedQuestCinematic = null;
                    RememberOrdinaryEntryR98(member.State, selection);
                    BindSpecialSharedR118(member.Connection, member.Player, member.State);
                }
                return true;
            });
            if (!started) throw new InvalidDataException("Ordinary party changed before shared entry");
            RememberDurableOrdinaryPartyR175(team, party, request);
            foreach (Cn110OrdinaryPartyR175.Participant member in team.Members)
            {
                try
                {
                    using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                    peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    if (relayEntry && member.Connection != leaderConnection)
                        await PrepareRelayMemberEntryAsync(member, peerTimeout.Token);
                    if (couple != null)
                        await Marriage!.RefreshBagsPublicAsync(member.Connection, member.Character, peerTimeout.Token);
                    await SendOrdinaryPartyEntryR175Async(member, peerTimeout.Token);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException oce && (Cn110PartyEntryProjectionR71.IsDisconnectedRecipient(oce, member.Connection, ct) || !ct.IsCancellationRequested)))
                {
                    _log.Write(ProtocolLogLevel.Warn, "PARTY", $"R175 entry fanout isolated for member={member.Character}: {ex.Message}", member.Connection.ConnectionId);
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or OverflowException)
        {
            await RefuseEntryAsync(leaderConnection, ex.Message, ct, 4);
            return true;
        }
    }

    private static byte[] OrdinaryPartyRequestR175(Cn115DungeonEntry selection)
    {
        var body = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(body, selection.Dungeon);
        body[4] = selection.Difficulty;
        body[7] = selection.Mode;
        body[8] = selection.Practice ? (byte)1 : (byte)0;
        body[9] = byte.MaxValue;
        body[10] = byte.MaxValue;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(16), selection.Quest);
        return body;
    }

    private async Task SendOrdinaryPartyEntryR175Async(Cn110OrdinaryPartyR175.Participant member, CancellationToken ct,
        bool rejoiningSharedRoom = false)
    {
        BindStoryPartyDeliveryR343(member);
        if (!member.Current) return;
        await Send(member.Connection, 0, 28, Convert.FromHexString(member.State.Profile.InfoHex), ct);
        if (!member.Current) return;
        await InstallRoom(member.Connection, member.State, ct,
            rejoiningSharedRoom && member.State.Layer >= 0 ? (byte)1 : (byte)0,
            forceFull: true, syncOrdinaryParty: !rejoiningSharedRoom);
        if (!member.Current) return;
        await SendDungeonUserStateAsync(member.Connection, member.Character, ct);
        ConfirmStoryPartyDeliveryR343(member.Connection, member.State, StoryPartyRoomR343);
        await ReplayOrdinaryPartyMemberResultR351Async(member, ct);
    }

    private void RememberDurableOrdinaryPartyR175(
        Cn110OrdinaryPartyR175 team, Cn115PartyDirectory.Snapshot party, byte[] request)
    {
        if (OrdinaryPartyStoreR175 == null || string.IsNullOrWhiteSpace(OrdinaryPartyPvfR175))
        {
            string memRunId = team.Members[0].State.RunId;
            foreach (var member in team.Members)
            {
                member.Connection.Disconnected.Register(() =>
                {
                    if (team.Members.All(m => !m.Current))
                        OrdinaryPartiesR175?.ReleaseRun(memRunId, disband: false);
                });
            }
            return;
        }
        string runId = team.Members[0].State.RunId;
        string rules = OrdinaryPartyRulesR175(team.Members[0].State.Profile);
        var roster = team.Members.Select(member => new QuestAdventureState.Cn110OrdinaryPartyOwnerR175(
            member.Account, member.Character, member.Seat)).OrderBy(owner => owner.Seat).ToArray();
        var cohort = new Cn110OrdinaryPartyCohortR175(runId, team, party.Server, party.Channel,
            party.Leader, party.Options, (byte[])request.Clone(), OrdinaryPartyPvfR175!, rules, roster);
        foreach (var member in team.Members) cohort.States.Add((member.Account, member.Character), member.State);
        var checkpoints = team.Members.Select(member => new SqliteAdventureStore.TunerCheckpointR167(
            new(member.Account, member.Character), new AdventureCheckpoint(runId, -1,
                CaptureOrdinaryPartyR175(member.State, cohort, member.Account, member.Character, member.Seat)))).ToArray();
        if (!OrdinaryPartyStoreR175.CreateTunerR167(checkpoints))
        {
            _log.Write(ProtocolLogLevel.Warn, "PARTY", $"R175 checkpoint create rejected run={runId}");
            return;
        }
        Cn110OrdinaryPartyCohortsR175[runId] = cohort;
        foreach (var member in team.Members)
        {
            Cn110OrdinaryPartyPersistenceR175.Remove(member.State);
            Cn110OrdinaryPartyPersistenceR175.Add(member.State, new(OrdinaryPartyStoreR175, cohort,
                member.Account, member.Character, member.Seat, 0));
            member.State.Revision = 0;
        }
        foreach (var member in team.Members)
        {
            RegisterOrdinaryPartyDisconnectHookR175(cohort, member.Account, member.Character, member.Connection);
        }
    }

    private static bool HasLiveWritableOrdinaryPartyMemberR175Locked(Cn110OrdinaryPartyCohortR175 cohort)
    {
        foreach (QuestAdventureState memberState in cohort.States.Values)
        {
            if (!Cn110OrdinaryPartyPersistenceR175.TryGetValue(memberState, out var current) || !current.Writable)
                continue;
            if (cohort.Team.Members.Any(m =>
                    m.Account == current.Account &&
                    m.Character == current.Character &&
                    ReferenceEquals(m.State, memberState) &&
                    m.Current))
            {
                return true;
            }
        }
        return false;
    }

    private void TryReleaseInactiveOrdinaryPartyRunR175(Cn110OrdinaryPartyCohortR175 cohort)
    {
        List<CancellationTokenRegistration>? toUnregister = null;
        lock (cohort.Gate)
        {
            if (cohort.Released || HasLiveWritableOrdinaryPartyMemberR175Locked(cohort))
                return;
            cohort.Released = true;
            if (cohort.DisconnectHooks.Count > 0)
            {
                toUnregister = cohort.DisconnectHooks.Values.ToList();
                cohort.DisconnectHooks.Clear();
            }
            OrdinaryPartiesR175?.ReleaseRun(cohort.RunId, disband: false);
            Cn110OrdinaryPartyCohortsR175.TryRemove(
                new KeyValuePair<string, Cn110OrdinaryPartyCohortR175>(cohort.RunId, cohort));
        }
        if (toUnregister != null)
        {
            foreach (CancellationTokenRegistration hook in toUnregister)
                hook.Unregister();
        }
    }

    private void RegisterOrdinaryPartyDisconnectHookR175(
        Cn110OrdinaryPartyCohortR175 cohort, long account, long character, GameConnectionState connection)
    {
        CancellationTokenRegistration? replaced = null;
        CancellationTokenRegistration registered = connection.Disconnected.Register(() =>
            TryReleaseInactiveOrdinaryPartyRunR175(cohort));
        bool unregisterImmediately = false;
        lock (cohort.Gate)
        {
            if (cohort.Released)
            {
                unregisterImmediately = true;
            }
            else
            {
                if (cohort.DisconnectHooks.TryGetValue((account, character), out var prior))
                    replaced = prior;
                cohort.DisconnectHooks[(account, character)] = registered;
            }
        }
        replaced?.Unregister();
        if (unregisterImmediately)
            registered.Unregister();
    }

    private static byte[] CaptureOrdinaryPartyR175(QuestAdventureState state,
        Cn110OrdinaryPartyCohortR175 cohort, long account, long character, byte seat)
    {
        var deaths = cohort.Team.Deaths.Select(pair => new QuestAdventureState.Cn110OrdinaryPartyDeathR175(
            pair.Key.Room, pair.Key.Layer, pair.Key.Actor, (byte[])pair.Value.Clone())).ToArray();
        return state.CaptureOrdinaryPartyR175(account, character, seat, cohort.Server, cohort.Channel,
            cohort.Leader, cohort.Options, cohort.Pvf, cohort.Rules, cohort.Selection, cohort.Roster, deaths,
            CaptureStoryPartyOverlayR327(state));
    }

    private static void SaveDurableOrdinaryPartyR175(QuestAdventureState trigger)
    {
        if (!Cn110OrdinaryPartyPersistenceR175.TryGetValue(trigger, out var origin)) return;
        lock (origin.Cohort.Gate)
        {
            if (origin.Cohort.SharingDeath) return;
            foreach (QuestAdventureState state in origin.Cohort.States.Values)
            {
                if (!Cn110OrdinaryPartyPersistenceR175.TryGetValue(state, out var binding) ||
                    !binding.Writable || binding.Revision < 0) continue;
                byte[] payload = CaptureOrdinaryPartyR175(state, binding.Cohort,
                    binding.Account, binding.Character, binding.Seat);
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

    private void CloseDurableOrdinaryPartyR175(QuestAdventureState? state)
        => CloseOrdinarySeatR175(state, null, out _);

    private void CloseOrdinarySeatR175(QuestAdventureState? state, GameConnectionState? leaver,
        out Cn115PartyDirectory.Snapshot? remaining)
    {
        remaining = null;
        if (state == null) return;
        if (!Cn110OrdinaryPartyPersistenceR175.TryGetValue(state, out var binding))
        {
            CloseBoostUpR246(state);
            CloseTournamentR254(state);
            CloseOrdinarySoloR302(state);
            CloseStorySoloR319(state);
            // Non-persistent / in-memory ordinary party run: release party.RunId once all members leave.
            Cn110OrdinaryPartyR175? memTeam = state.OrdinaryPartyR175;
            if (memTeam != null && !string.IsNullOrEmpty(state.RunId) &&
                memTeam.Members.All(m => ReferenceEquals(m.State, state) || m.Connection.QuestAdventure != m.State || !m.Current))
            {
                OrdinaryPartiesR175?.ReleaseRun(state.RunId, disband: false);
            }
            return;
        }
        if (!binding.Writable || binding.Revision < 0)
        {
            TryReleaseInactiveOrdinaryPartyRunR175(binding.Cohort);
            return;
        }
        CancellationTokenRegistration? memberHook = null;
        lock (binding.Cohort.Gate)
        {
            if (binding.Writable && binding.Revision >= 0)
            {
                byte[] payload = CaptureOrdinaryPartyR175(state, binding.Cohort,
                    binding.Account, binding.Character, binding.Seat);
                bool saved = binding.Store.Save(binding.Account, binding.Character,
                    new AdventureCheckpoint(state.RunId, binding.Revision, payload, Closed: true));
                binding.Writable = false;
                if (saved)
                {
                    binding.Revision++;
                    state.Revision = binding.Revision;
                    if (leaver != null && !state.Settled &&
                        Cn110OrdinaryPartyR175.SharesRoom(binding.Cohort.Options.Mode, state.Profile))
                    {
                        remaining = OrdinaryPartiesR175?.DetachOrdinaryMember(leaver, state);
                        if (remaining != null)
                        {
                            binding.Cohort.States.Remove((binding.Account, binding.Character));
                            binding.Cohort.Team.Members.RemoveAll(m => ReferenceEquals(m.State, state));
                        }
                    }
                }
            }
            if (binding.Cohort.DisconnectHooks.Remove((binding.Account, binding.Character), out var hook))
                memberHook = hook;
        }
        memberHook?.Unregister();
        TryReleaseInactiveOrdinaryPartyRunR175(binding.Cohort);
    }

    private async Task PublishOrdinaryRosterR175Async(string runId, CancellationToken ct)
    {
        if (OrdinaryPartyPublisher == null || OrdinaryPartiesR175?.FindRun(runId) is not { } current) return;
        try { await OrdinaryPartyPublisher.PublishAsync(current, ct); }
        catch (IOException ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "PARTY", "R175 roster delivery deferred: " + ex.Message);
        }
    }

    private async Task LeaveOrdinarySeatR175Async(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
    {
        CloseOrdinarySeatR175(run, c, out var remaining);
        if (remaining == null) return;
        await ReleaseRelayLoadAsync(run, ct);
        await PublishOrdinaryRosterR175Async(run.RunId, ct);
        if (c.QuestAdventure != run || c.Disconnected.IsCancellationRequested) return;
        try
        {
            await Cn115PartyCreateHandler.Send(c, 0, PartyCn115.Roster,
                PartyCn115.EncodeDisband(remaining.Id, remaining.Server, remaining.Channel), ct);
        }
        catch (IOException ex)
        {
            _log.Write(ProtocolLogLevel.Warn, "PARTY", "R175 departure notice failed: " + ex.Message);
        }
    }

    private async Task SyncOrdinaryPartyRoomR175Async(
        GameConnectionState source, QuestAdventureState run, CancellationToken ct)
    {
        Cn110OrdinaryPartyR175? team = run.OrdinaryPartyR175;
        if (team == null) return;
        Cn110OrdinaryPartyCohortR175? cohort = Cn110OrdinaryPartyPersistenceR175.TryGetValue(run, out var binding)
            ? binding.Cohort : null;
        if (cohort != null)
        {
            lock (cohort.Gate)
            {
                if (cohort.SyncingRoom) return;
                if (Cn110OrdinaryPartyR175.SharesRoom(cohort.Options.Mode, run.Profile))
                {
                    if (cohort.Released || !binding!.Writable) return;
                    // Persist offline seats too, before another disconnect can drop the last live owner.
                    // Never copy the moving character's kill, pickup or settlement ledgers.
                    foreach (var state in cohort.States.Values)
                        if (Cn110OrdinaryPartyPersistenceR175.TryGetValue(state, out var peer) && peer.Writable &&
                            !team.Members.Any(m => ReferenceEquals(m.State, state) && m.Current))
                            Cn110OrdinaryPartyR175.FollowRoom(state, run);
                }
                cohort.SyncingRoom = true;
            }
        }
        try
        {
            foreach (Cn110OrdinaryPartyR175.Participant member in team.Members.ToArray())
            {
                if (ReferenceEquals(member.Connection, source) || ReferenceEquals(member.State, run) ||
                    !member.Current || member.Connection.QuestAdventure != member.State) continue;
                if (member.State.Room == run.Room && member.State.Layer == run.Layer) continue;
                QuestAdventureState target = member.State;
                target.Room = run.Room;
                target.Layer = run.Layer;
                target.EntryDirection = run.EntryDirection;
                target.Clear = run.Clear;
                target.Loaded = false;
                try
                {
                    using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                    peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await InstallRoom(member.Connection, target, peerTimeout.Token,
                        target.Layer >= 0 ? (byte)1 : (byte)0, forceFull: true);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException oce && (Cn110PartyRoomMoveIsolationR65.IsDisconnectedRecipient(oce, member.Connection, ct) || !ct.IsCancellationRequested)))
                {
                    _log.Write(ProtocolLogLevel.Warn, "PARTY", $"R175 room sync isolated for member={member.Character}: {ex.Message}", member.Connection.ConnectionId);
                }
            }
            SaveDurableOrdinaryPartyR175(run);
        }
        finally
        {
            if (cohort != null)
            {
                lock (cohort.Gate) cohort.SyncingRoom = false;
            }
        }
    }

    private async Task<bool> ResumeOrdinaryPartyR175Async(
        GameConnectionState connection, CharacterRecord player, Cn115DungeonEntry selection,
        byte[] request, CancellationToken ct)
    {
        if (OrdinaryPartyStoreR175 == null || OrdinaryPartiesR175 == null ||
            string.IsNullOrWhiteSpace(OrdinaryPartyPvfR175)) return false;
        SavedAdventure? own = OrdinaryPartyStoreR175.Find(player.AccountId, player.Id);
        if (own == null || own.Closed || !QuestAdventureState.IsOrdinaryPartyR175(own.Payload)) return false;
        QuestAdventureState.Cn110OrdinaryPartyIdentityR175 identity;
        try { identity = QuestAdventureState.InspectOrdinaryPartyR175(own.Payload); }
        catch (InvalidDataException) { RejectIncompatibleOrdinaryPartyMemberR175(player.AccountId, player.Id, own.RunId); return false; }
        if (identity.Account != player.AccountId || identity.Character != player.Id ||
            identity.Dungeon != selection.Dungeon || identity.Quest != selection.Quest ||
            identity.Difficulty != selection.Difficulty || identity.PvfFingerprint != OrdinaryPartyPvfR175 ||
            !request.AsSpan().SequenceEqual(identity.Selection)) return false;
        string[] compatible = OrdinaryProfiles.Where(profile => profile.Id == selection.Dungeon &&
                profile.Quest == selection.Quest && profile.EntryDifficulties.Contains(selection.Difficulty))
            .Select(profile => OrdinaryPartyRulesR175(profile.SelectDifficulty(selection.Difficulty))).Distinct().ToArray();
        if (!compatible.Contains(identity.RulesHash, StringComparer.Ordinal) &&
            !QuestAdventureState.OrdinaryPartyPaidRulesR184(own.Payload, identity.RulesHash))
        { RejectIncompatibleOrdinaryPartyMemberR175(player.AccountId, player.Id, own.RunId); return false; }
        Cn110OrdinaryPartyCohortR175 cohort;
        while (true)
        {
            try { cohort = Cn110OrdinaryPartyCohortsR175.GetOrAdd(own.RunId,
                runId => RestoreOrdinaryPartyCohortR175(runId, identity)); }
            catch (InvalidDataException) { RejectIncompatibleOrdinaryPartyMemberR175(player.AccountId, player.Id, own.RunId); return false; }
            lock (cohort.Gate)
            {
                if (!cohort.Released) break;
                Cn110OrdinaryPartyCohortsR175.TryRemove(
                    new KeyValuePair<string, Cn110OrdinaryPartyCohortR175>(own.RunId, cohort));
            }
        }
        QuestAdventureState? state;
        Cn115PartyDirectory.SavedMember[] savedRoster;
        lock (cohort.Gate)
        {
            if (cohort.Released || !cohort.States.TryGetValue((player.AccountId, player.Id), out state) ||
                !Cn110OrdinaryPartyPersistenceR175.TryGetValue(state, out var binding) || !binding.Writable)
                return false;
            savedRoster = identity.Roster.Where(owner => cohort.States.ContainsKey((owner.Account, owner.Character)))
                .Select(owner => new Cn115PartyDirectory.SavedMember(owner.Account, owner.Character, owner.Seat)).ToArray();
        }
        bool shared = Cn110OrdinaryPartyR175.SharesRoom(cohort.Options.Mode, state.Profile);
        long activeLeader = shared
            ? Cn110OrdinaryPartyR175.ReturningLeader(OrdinaryPartiesR175.FindRun(own.RunId), player.Id)
            : savedRoster.Any(member => member.Character == identity.Leader)
                ? identity.Leader : savedRoster.OrderBy(member => member.Seat).First().Character;
        try
        {
            OrdinaryPartiesR175.RestoreRun(connection, own.RunId, identity.Server, identity.Channel,
                activeLeader, identity.Options, savedRoster);
        }
        catch (InvalidDataException ex)
        {
            await RefuseEntryAsync(connection, ex.Message, ct, 4);
            return true;
        }
        Cn110OrdinaryPartyR175.Participant participant;
        lock (cohort.Gate)
        {
            participant = new(player.AccountId, player.Id, state.PartySeat, connection, player,
                state, connection.Session.ReadIdentity());
            int prior = cohort.Team.Members.FindIndex(member => member.Account == player.AccountId && member.Character == player.Id);
            if (cohort.Released) return true;
            if (prior >= 0 && cohort.Team.Members[prior].Current &&
                !ReferenceEquals(cohort.Team.Members[prior].Connection, connection)) return true;
            // Stale saves can predate offline room tracking. Only move the arriving seat.
            if (shared) cohort.Team.AlignReturningSeat(state, activeLeader);
            if (prior >= 0) cohort.Team.Members[prior] = participant;
            else cohort.Team.Members.Add(participant);
            connection.QuestAdventure = state;
            connection.QuestDungeonMenu = false;
            connection.PendingQuestContinuation = null;
            connection.PreviousQuestSettlement = null;
            connection.QuestContinuationRetryRequested = false;
            connection.ReturnedQuestCinematic = null;
            connection.PendingNpcRangeCallbacks.Clear();
            uint nextDrop = cohort.States.Values.SelectMany(s => s.Drops.Keys).DefaultIfEmpty(0u).Max();
            connection.NextOrdinaryDrop = Math.Max(connection.NextOrdinaryDrop, checked(nextDrop + 1));
        }
        RegisterOrdinaryPartyDisconnectHookR175(cohort, player.AccountId, player.Id, connection);
        if (shared) await PublishOrdinaryRosterR175Async(own.RunId, ct);
        state.PrepareAiReconnect();
        await SendOrdinaryPartyEntryR175Async(participant, ct, rejoiningSharedRoom: shared);
        await ReplayStoryPartyReconnectR343Async(participant, ct);
        return true;
    }

    private void RejectIncompatibleOrdinaryPartyMemberR175(long account, long character, string runId)
    {
        if (OrdinaryPartyStoreR175 == null) return;
        if (Cn110OrdinaryPartyCohortsR175.TryGetValue(runId, out Cn110OrdinaryPartyCohortR175? active))
        {
            lock (active.Gate)
            {
                if (active.Team.Members.Any(member => member.Current))
                    return;
            }
        }
        OrdinaryPartyStoreR175.RejectPaidDungeonR159(account, character, runId);
    }

    private Cn110OrdinaryPartyCohortR175 RestoreOrdinaryPartyCohortR175(
        string runId, QuestAdventureState.Cn110OrdinaryPartyIdentityR175 requested)
    {
        IReadOnlyList<SqliteAdventureStore.TunerSavedR167> rows = OrdinaryPartyStoreR175!.FindTunerR167(runId);
        // One row per character: a closed leaver's next admission replaces their old row.
        // Missing data without a different run is still an invalid snapshot.
        bool replaced = rows.Count < requested.Roster.Length;
        if (rows.Count == 0 || rows.Count > requested.Roster.Length ||
            rows.Any(row => !requested.Roster.Any(o => o.Account == row.Account && o.Character == row.Character)))
            throw new InvalidDataException("R175 roster row mismatch");
        if (replaced)
        {
            foreach (var owner in requested.Roster)
            {
                if (rows.Any(row => row.Account == owner.Account && row.Character == owner.Character)) continue;
                var next = OrdinaryPartyStoreR175.Find(owner.Account, owner.Character);
                if (next == null || next.RunId == runId)
                    throw new InvalidDataException("R175 roster row missing");
            }
        }
        var team = new Cn110OrdinaryPartyR175() { OrdinaryMode = requested.Options.Mode };
        var cohort = new Cn110OrdinaryPartyCohortR175(runId, team, requested.Server, requested.Channel,
            requested.Leader, requested.Options, requested.Selection, requested.PvfFingerprint,
            requested.RulesHash, requested.Roster);
        var deaths = new Dictionary<(int Room, int Layer, ushort Actor), byte[]>();
        foreach (var row in rows)
        {
            if (!QuestAdventureState.IsOrdinaryPartyR175(row.Saved.Payload))
                throw new InvalidDataException("R175 member snapshot kind changed");
            if (row.Saved.Closed) continue;
            var entry = new Cn115DungeonEntry(requested.Dungeon, requested.Quest, requested.Difficulty, 0, false);
            QuestAdventureState state = QuestAdventureState.RestoreOrdinaryPartyR175(row.Saved,
                row.Account, row.Character, entry, requested.PvfFingerprint, requested.RulesHash,
                out var member, out var memberDeaths, out byte[]? storyOverlayR327);
            if (replaced && !Cn110OrdinaryPartyR175.SharesRoom(requested.Options.Mode, state.Profile))
                throw new InvalidDataException("R175 roster row count changed");
            RestoreStoryPartyOverlayR327(state, storyOverlayR327);
            if (!member.Roster.SequenceEqual(requested.Roster) || !member.Selection.AsSpan().SequenceEqual(requested.Selection))
                throw new InvalidDataException("R175 member metadata diverged");
            state.OrdinaryPartyR175 = team;
            state.PartySeat = member.Seat;
            if (state.OrdinaryFatigue == null && state.LegacySnapshotMissingFrozenAccess)
            {
                state.OrdinaryFatigue = OrdinaryFatigue?.Find(state.Profile);
            }
            cohort.States.Add((row.Account, row.Character), state);
            foreach (var death in memberDeaths)
            {
                var key = (death.Room, death.Layer, death.Actor);
                if (deaths.TryGetValue(key, out byte[]? prior) && !prior.AsSpan().SequenceEqual(death.Body))
                    throw new InvalidDataException("R175 shared death diverged");
                deaths[key] = death.Body;
            }
            Cn110OrdinaryPartyPersistenceR175.Remove(state);
            Cn110OrdinaryPartyPersistenceR175.Add(state, new(OrdinaryPartyStoreR175, cohort,
                row.Account, row.Character, member.Seat, row.Saved.Revision));
        }
        foreach (var death in deaths) team.Deaths.TryAdd(death.Key, death.Value);
        return cohort;
    }

    // Reconnect replaces seats and explicit leaves remove them under the cohort lock.
    // Keep network I/O and identity checks outside it.
    internal static Cn110OrdinaryPartyR175.Participant[] SnapshotMembersR175(
        QuestAdventureState run, Cn110OrdinaryPartyR175 team)
    {
        object gate = Cn110OrdinaryPartyPersistenceR175.TryGetValue(run, out var binding)
            ? binding.Cohort.Gate : team.Gate;
        lock (gate) return team.Members.ToArray();
    }

    private async Task OrdinaryPartyShareDeathR175(
        QuestAdventureState run, ushort actor, byte[] request, CancellationToken ct)
    {
        Cn110OrdinaryPartyR175? team = run.OrdinaryPartyR175;
        if (team == null || !team.Deaths.TryAdd((run.Room, run.Layer, actor), request.ToArray())) return;
        Cn110OrdinaryPartyCohortR175? cohort = Cn110OrdinaryPartyPersistenceR175.TryGetValue(run, out var binding)
            ? binding.Cohort : null;
        if (cohort != null) { lock (cohort.Gate) cohort.SharingDeath = true; }
        try
        {
            foreach (var member in SnapshotMembersR175(run, team).Where(member => member.Current && member.State.Loaded &&
                !ReferenceEquals(member.State, run) && member.State.Room == run.Room &&
                member.State.Layer == run.Layer && !member.State.Dead.Contains(actor)).ToArray())
            {
                try
                {
                    byte[] frame = new byte[13 + request.Length];
                    Cn115PacketCipher.Transform(member.Connection.Cn115KeyMaterial!, 39, request, true).CopyTo(frame, 13);
                    using CancellationTokenSource peerTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct, member.Connection.Disconnected);
                    peerTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await HandleAsync(member.Connection, 39, frame, peerTimeout.Token);
                }
                catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException oce && (Cn110SharedDeathFanoutR67.IsDisconnectedRecipient(oce, member.Connection, ct) || !ct.IsCancellationRequested)))
                {
                    _log.Write(ProtocolLogLevel.Warn, "PARTY", $"R175 shared death isolated for member={member.Character}: {ex.Message}", member.Connection.ConnectionId);
                }
            }
        }
        finally
        {
            if (cohort != null) { lock (cohort.Gate) cohort.SharingDeath = false; }
        }
        SaveDurableOrdinaryPartyR175(run);
    }

    private static string OrdinaryPartyRulesR175(QuestAdventureProfile profile)
    {
        var text = new StringBuilder($"cn110-ordinary-party-r175-v1/{profile.Id}/{profile.Quest}/{profile.Difficulty}");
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
