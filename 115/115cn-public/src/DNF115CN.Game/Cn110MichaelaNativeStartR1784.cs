#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// CN 1.1.0 (56.0.21.0) Michaela official-parity start & world projection bridge.
/// Verified against Transparent Edition 1.1.0 (sub_140f3ec40 / sub_140f42120 / sub_140eeabc0 / sub_140eee1c0).
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    internal const string MichaelaParityLogTag = "michaela-parity-56.0.21.0-v2";

    private static byte EffectiveMichaelaParty(Cn115RaidDirectory.Snapshot group, long characterId)
    {
        byte raw = group.Members.FirstOrDefault(m => m.Character == characterId)?.Party ?? 0;
        return raw is >= 1 and <= 3 ? raw : (byte)1;
    }

    private static Cn115RaidDirectory.Snapshot WithMichaelaDefaultParty(Cn115RaidDirectory.Snapshot group)
    {
        if (group.Members.All(m => m.Party is >= 1 and <= 3)) return group;
        var updated = group.Members
            .OrderBy(m => m.Seat)
            .Select((m, idx) => m.Party is >= 1 and <= 3
                ? m
                : m with { Party = (byte)Math.Clamp((idx / 4) + 1, 1, 3) })
            .ToArray();
        return group with { Members = updated };
    }

    private byte[] BuildMichaelaSquadPartyRosterWire(Cn115RaidDirectory.Snapshot group, IReadOnlyList<Cn115RaidDirectory.Member> squadMembers, ushort fallbackActor)
    {
        if (squadMembers.Count <= 1)
            return DiregieNativeBootstrapR1780.PartyRoster(group, squadMembers.Count == 1 ? checked((ushort)squadMembers[0].Character) : fallbackActor);
        var capped = squadMembers.OrderBy(m => m.Seat).Take(4).ToArray();
        var options = new PartyCn115.CreateRequest(0, 0, group.Options.Title, 4, 0, 0, 0, 0, 0, 0, new byte[8], 0, 0, 0, 0, 0);
        PartyCn115.Member[] wireMembers = capped
            .Select((m, idx) => new PartyCn115.Member(checked((byte)idx), checked((ushort)m.Character), Convert.FromHexString(NabelPartyWire.MemberHex)))
            .ToArray();
        byte leaderSeat = ResolveRaidSquadLeaderSeat(capped, group.Leader);
        byte[] body = PartyCn115.EncodeRoster(
            unchecked((ushort)group.Key), group.Server, group.Channel, options, wireMembers, leaderSeat,
            Convert.FromHexString(NabelPartyWire.InfoHex), Convert.FromHexString(NabelPartyWire.TailHex),
            default, 0, default);
        return Cn110PartyRosterFatigue.FromMembers(body, 0, RosterFatigue,
            capped.Select(m => (m.Account, m.Character)).ToArray());
    }

    // Legacy compatibility helper for single-party callers (Diregie etc.)
    private byte[] BuildMichaelaPartyRosterWire(Cn115RaidDirectory.Snapshot group, ushort fallbackActor)
    {
        var projected = WithMichaelaDefaultParty(group);
        var firstSquad = projected.Members.Where(m => m.Party == EffectiveMichaelaParty(projected, fallbackActor)).ToArray();
        if (firstSquad.Length == 0) firstSquad = projected.Members.Take(4).ToArray();
        return BuildMichaelaSquadPartyRosterWire(projected, firstSquad, fallbackActor);
    }

    private async Task<bool> PublishMichaelaNativePartyR1784(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        if (c.Session.SelectedCharacterId is not long actor || actor <= 0 || actor > ushort.MaxValue)
            return false;

        var projectedGroup = WithMichaelaDefaultParty(group);
        byte[] stateBody = RaidCommandCn115.EncodeState8(1, 0);
        RaidRosterCn115.Record? prepRecord = projection != null
            ? projection.Record(projectedGroup, 1, 0)
            : null;
        byte[] legacyStartBody = RaidCommandCn115.LegacyStartResponse();
        byte[] startAckBody = RaidVoteCn115.StartResponse();

        // Group S9 party rosters by RYG squad (max 4 members per squad) so 5-12 player raids never overflow PartyCn115.
        var squadMembersByParty = projectedGroup.Members
            .GroupBy(m => m.Party)
            .ToDictionary(g => g.Key, g => g.OrderBy(m => m.Seat).Take(4).ToArray());
        var squadRosters = squadMembersByParty
            .ToDictionary(kv => kv.Key, kv => BuildMichaelaSquadPartyRosterWire(projectedGroup, kv.Value, checked((ushort)actor)));

        byte leaderParty = EffectiveMichaelaParty(projectedGroup, actor);
        byte[] leaderPartyWire = squadRosters[leaderParty];
        Cn115RaidDirectory.Member? leaderDirMember = projectedGroup.Members.FirstOrDefault(m => m.Character == actor && Current(m));

        byte[]? initial2948 = lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard
            ? MichaelaWorldCn115.Encode(MichaelaWorldCn115.BuffAvailability,
                [new MichaelaWorldCn115.BuffAvailability2948(4, 0, 0).Encode()])
            : null;

        // Verified against Transparent 1.1.0 sub_140f43040 / sub_140f44030 & live capture (#338..#348):
        bool leaderSent =
            (prepRecord == null || await SendMichaelaRosterBurstAsync(c, prepRecord, projectedGroup.Options.NativeFilter, ct)) &&
            await TrySend(c, 0, RaidCommandCn115.State, stateBody, ct) &&
            await TrySend(c, 0, 766, new byte[4], ct) &&
            (initial2948 == null || await TrySend(c, 0, MichaelaWorldCn115.BuffAvailability, initial2948, ct)) &&
            await TrySend(c, 0, RaidCommandCn115.Countdown, Array.Empty<byte>(), ct) &&
            await TrySend(c, 1, RaidCommandCn115.LegacyStart, legacyStartBody, ct) &&
            await TrySend(c, 1, RaidCommandCn115.Start, startAckBody, ct) &&
            (leaderDirMember == null || await SendRaidPartyNetworkPreludeAsync(squadMembersByParty[leaderParty], leaderDirMember, projectedGroup.Key, "MICHAELA", ct)) &&
            await TrySend(c, 0, PartyCn115.Roster, leaderPartyWire, ct);

        foreach (var member in projectedGroup.Members.Where(m => Current(m) && m.Connection != c))
        {
            var mc = member.Connection!;
            bool memberOk =
                (prepRecord == null || await SendMichaelaRosterBurstAsync(mc, prepRecord, projectedGroup.Options.NativeFilter, ct)) &&
                await TrySend(mc, 0, RaidCommandCn115.State, stateBody, ct) &&
                await TrySend(mc, 0, 766, new byte[4], ct) &&
                (initial2948 == null || await TrySend(mc, 0, MichaelaWorldCn115.BuffAvailability, initial2948, ct)) &&
                await TrySend(mc, 0, RaidCommandCn115.Countdown, Array.Empty<byte>(), ct) &&
                await TrySend(mc, 1, RaidCommandCn115.LegacyStart, legacyStartBody, ct) &&
                await SendRaidPartyNetworkPreludeAsync(squadMembersByParty[member.Party], member, projectedGroup.Key, "MICHAELA", ct) &&
                await TrySend(mc, 0, PartyCn115.Roster, squadRosters[member.Party], ct);
            if (!memberOk)
            {
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Michaela native party teammate send failed [tag={MichaelaParityLogTag}] group={group.Key} mode={lobby.Mode} char={member.Character}",
                    mc.ConnectionId);
            }
        }

        if (leaderSent)
        {
            lobby.CountdownSent = true;
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela native party projected [tag={MichaelaParityLogTag}] group={group.Key} mode={lobby.Mode} members={group.Members.Length} actor={actor}",
                c.ConnectionId);
        }
        else
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela native party projection failed [tag={MichaelaParityLogTag}] group={group.Key} mode={lobby.Mode} members={group.Members.Length} actor={actor}",
                c.ConnectionId);
        }
        return leaderSent;
    }

    public async Task<bool> HandleMichaelaPartyR1784(
        GameConnectionState c,
        ReadOnlyMemory<byte> frame,
        CancellationToken ct)
    {
        Cn115RaidDirectory.Snapshot? group = raids.Find(c);
        if (group == null ||
            c.Session.SelectedCharacterId is not long actor || actor <= 0 || actor > ushort.MaxValue ||
            group.Options.Raid != PvfMichaelaCatalog.RaidId ||
            !michaelaLobbies.TryGetValue(group.Key, out Lobby31? lobby) ||
            group.RunId != lobby.Id)
            return false;

        if (frame.Length <= 13 || c.Cn115KeyMaterial is not { Length: 334 } keys)
            return true;
        try
        {
            byte[] request = Cn115PacketCipher.Transform(
                keys, PartyCn115.Create, frame.Span[13..], false);
            _ = PartyCn115.ParseCreate(request);
            if (!await TrySend(c, 1, PartyCn115.Create, [1], ct))
                return true;
            if (lobby.NativeWorldProjectedR1784 || !lobby.NativePartyPendingR1784)
                return true;

            await AdvanceMichaelaNativeWorldR1794(c, group, lobby, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
        {
            lobby.NativePartyPendingR1784 = true;
            log.Write(ProtocolLogLevel.Warn, "RAID",
                "Michaela C12 rejected: " + ex.Message, c.ConnectionId);
            await TrySend(c, 1, PartyCn115.Create, [0], ct);
        }
        return true;
    }

    private async Task<bool> PublishMichaelaNativeWorldR1784(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        ushort actor,
        CancellationToken ct)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        lobby.WorldStartedAt ??= now;
        lobby.SanctuaryCycleStartedAt ??= lobby.WorldStartedAt;
        EnsureMichaelaPhaseNodesInitializedR2(lobby);
        if (!lobby.PhaseRuntimeInitialized)
            InitializeMichaelaPhaseRuntime(lobby, now, resetCoins: true);
        bool leaderSent = await PublishMichaelaWorldSnapshotR2Async(group, lobby, resetSymbols: true, ct, triggerTarget: c);
        if (leaderSent)
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela native world projected [tag={MichaelaParityLogTag}] group={group.Key} mode={lobby.Mode} phase={lobby.Phase} nodes={lobby.Nodes.Count} members={group.Members.Length}",
                c.ConnectionId);
        else
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela native world projection failed [tag={MichaelaParityLogTag}] group={group.Key} mode={lobby.Mode} phase={lobby.Phase} nodes={lobby.Nodes.Count} members={group.Members.Length}",
                c.ConnectionId);
        return leaderSent;
    }

    private void EnsureMichaelaPhaseNodesInitializedR2(Lobby31 lobby)
    {
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        if (lobby.Mode == MichaelaMode.Single)
        {
            if (lobby.SingleWeekDungeonId == 0)
            {
                var route = worldData.GetSingleRoute(Clock.GetUtcNow());
                lobby.SingleWeekDungeonId = route.DungeonId;
                lobby.SingleSavePoint = route.StartSavePoint;
                lobby.Nodes.Clear();
                lobby.Nodes[route.BossLocId] = new MichaelaNodeState(lobby.NextObjectInstanceId++, route.BossNode, lobby.ExtraHpPercent);
            }
            return;
        }

        if (lobby.Mode == MichaelaMode.Match)
        {
            if (lobby.Nodes.Count > 0) return;
            // Match mode summons all 7 objects at start: outer 101/102/103 open, inner 111/112/113 + boss 2 blocked!
            var matchPhases = worldData.PhaseNodesFor(MichaelaMode.Match);
            foreach (int phaseKey in new[] { 1, 2, 3 })
            {
                if (!matchPhases.TryGetValue(phaseKey, out var defs)) continue;
                foreach (var def in defs)
                {
                    var node = new MichaelaNodeState(lobby.NextObjectInstanceId++, def, lobby.ExtraHpPercent)
                    {
                        Blocked = phaseKey > 1,
                    };
                    lobby.Nodes[def.LocId] = node;
                }
            }
            return;
        }

        var variants = worldData.PresetVariantsFor(lobby.Mode, lobby.Phase);
        if (variants.Count == 0) return;
        IReadOnlyList<MichaelaPvfPresetNode> phaseDefs;
        if (lobby.SelectedPresets.TryGetValue(lobby.Phase, out int savedPreset))
        {
            phaseDefs = variants.FirstOrDefault(v => v.Count > 0 && v[0].PresetIndex == savedPreset) ?? variants[0];
        }
        else
        {
            int pickIdx = (MichaelaHardRules.RandomizeOpeningPresets && variants.Count > 1)
                ? Random.Shared.Next(variants.Count)
                : 0;
            phaseDefs = variants[pickIdx];
            if (phaseDefs.Count > 0)
                lobby.SelectedPresets[lobby.Phase] = phaseDefs[0].PresetIndex;
        }
        bool hasPhaseNodes = lobby.Nodes.Values.Any(n => phaseDefs.Any(d => d.ObjectIndex == n.ObjectIndex));
        if (hasPhaseNodes) return;
        lobby.Nodes.Clear();
        foreach (var def in phaseDefs)
        {
            var node = new MichaelaNodeState(lobby.NextObjectInstanceId++, def, lobby.ExtraHpPercent);
            // 1.1.0 Ch.1 #11: Vespera (281/381) in Normal P2/P3 stays unsummoned/locked until VesperaGauge >= 10!
            if (lobby.Mode == MichaelaMode.Normal && def.ObjectIndex is 281 or 381 && lobby.VesperaGauge < 10)
            {
                node.Blocked = true;
            }
            lobby.Nodes[def.LocId] = node;
        }
    }

    private async Task<bool> SendMichaelaRosterBurstAsync(
        GameConnectionState mc,
        RaidRosterCn115.Record record,
        uint nativeFilter,
        CancellationToken ct)
    {
        // Verified against Transparent 1.1.0 sub_140f25900 / sub_140ed4660: S578 burst (op=0 full, op=2 record, op=3 members)
        return await TrySend(mc, 0, RaidCommandCn115.Roster, RaidRosterCn115.EncodeFull(record), ct) &&
               await TrySend(mc, 0, RaidCommandCn115.Roster, RaidRosterCn115.EncodeRecord(record), ct) &&
               await TrySend(mc, 0, RaidCommandCn115.Roster, RaidRosterCn115.EncodeMembers(record.Key, record.Members, nativeFilter, Array.Empty<RaidRosterCn115.Auxiliary>()), ct);
    }

    private static byte[] EncodeMichaelaObject2945(MichaelaNodeState node, int op, MichaelaMode mode)
    {
        bool remove = op != 0;
        return new MichaelaWorldCn115.RuntimeObject2945(
            InstanceId: node.InstanceId,
            Operation: remove ? 1 : 0,
            ResourceObjectIndex: remove ? -1 : node.ObjectIndex,
            ResourceLocationIndex: node.LocId,
            FaceImageIndex: remove ? -1 : node.FaceImageIndex,
            NativeState: remove ? (mode == MichaelaMode.Single ? 4 : 0) : 0).Encode();
    }

    private static byte[] EncodeMichaelaObjectHp2946(MichaelaNodeState node, bool singleMode = false)
    {
        // Verified against Transparent 1.1.0 sub_14173bd00 + sub_140ee5930 + batch4 L5314 + DNF(1).exe sub_145e1f9a0:
        // +0: ResourceObjectIndex, +4: StaticHp (MaxHp), +12: NativeHp12 (0),
        // +20..+44: partyDmg[0..3] (unassigned/solo, Red P1, Yellow P2, Green P3),
        // +84 (tail[32]): sbyte NativeHpLockIndex (0 while [HP LOCK] active, -1 otherwise), +93 (tail[41]): bool Locked.
        if (singleMode)
        {
            return new MichaelaWorldCn115.ObjectGauge2946(
                ResourceObjectIndex: node.ObjectIndex,
                StaticHp: 0,
                NativeHp12: 0,
                NativeHpLockIndex: -1,
                NativeObjectLocked: false).Encode();
        }
        long partySum = node.Party1Contribution + node.Party2Contribution + node.Party3Contribution;
        long baseDmg0 = node.Removed
            ? Math.Max(0L, node.StaticHp - partySum)
            : Math.Max(0L, node.TotalContribution - partySum);
        return new MichaelaWorldCn115.ObjectGauge2946(
            ResourceObjectIndex: node.ObjectIndex,
            StaticHp: Math.Max(1, node.StaticHp),
            NativeHp12: 0,
            NativeContribution20: baseDmg0,
            Party1Contribution: node.Party1Contribution,
            Party2Contribution: node.Party2Contribution,
            Party3Contribution: node.Party3Contribution,
            NativeHpLockIndex: (!node.Removed && node.HpLockActive) ? (sbyte)0 : (sbyte)-1,
            GroggyVal: node.GroggyVal,
            GroggyType: node.GroggyType,
            NativeObjectLocked: node.Blocked).Encode();
    }

    private static byte[] EncodeMichaelaObjectBuffs2947(MichaelaNodeState node, MichaelaMode mode)
    {
        // Verified against Transparent 1.1.0 live capture (#379 Hard, #2862 Normal):
        // Normal & Hard use BuffType=11 (0x0B) for empty slots; Single & Match use BuffType=13 (0x0D).
        // Active Normal P1 / Hard P2 nodes carry their initial Slot0 support/lock buffs until cleared.
        int emptyType = mode is MichaelaMode.Normal or MichaelaMode.Hard ? 11 : 13;
        int slot0Type = emptyType;
        byte slot0Count = 0;
        if (!node.Removed)
        {
            if (mode == MichaelaMode.Hard)
            {
                (slot0Type, slot0Count) = node.ObjectIndex switch
                {
                    261 or 262 => (0, (byte)1),
                    _ => (emptyType, (byte)0),
                };
            }
            else if (mode == MichaelaMode.Normal)
            {
                (slot0Type, slot0Count) = node.ObjectIndex switch
                {
                    161 => (2, (byte)1),
                    162 => (1, (byte)1),
                    163 => (4, (byte)2),
                    164 => (3, (byte)1),
                    172 or 173 => (0, (byte)1),
                    261 or 262 => (0, (byte)1),
                    _ => (emptyType, (byte)0),
                };
            }
        }
        return new MichaelaWorldCn115.ObjectBuffs2947(
            ResourceObjectIndex: node.ObjectIndex,
            Slot0Type: slot0Type, Slot0Count: slot0Count,
            Slot1Type: emptyType, Slot1Count: 0,
            Slot2Type: emptyType, Slot2Count: 0,
            NativeCell19: 0,
            NativeCell20: 0,
            NativeCell24: 0).Encode();
    }

    private async Task BroadcastMichaelaMemberLocationsR2Async(
        Cn115RaidDirectory.Snapshot group,
        IReadOnlyList<(long CharId, int PrevLoc)> movedMembers,
        int targetLoc,
        CancellationToken ct)
    {
        if (movedMembers.Count == 0) return;
        var recipients = group.Members.Where(Current).Select(m => m.Connection!).ToArray();
        foreach (var (charId, prevLoc) in movedMembers)
        {
            byte[] loc2781 = new MichaelaWorldCn115.MemberLocation2781(
                ActorId: checked((int)charId),
                PrevLocationIndex: prevLoc,
                LocationIndex: targetLoc,
                Cell12: 0,
                Cell13: 200000).Encode();
            foreach (var mc in recipients)
                await TrySend(mc, 0, MichaelaWorldCn115.MemberLocation, loc2781, ct);
        }
    }

    private async Task BroadcastMichaelaParticipantOpR2Async(
        Cn115RaidDirectory.Snapshot group,
        int dungeonId,
        byte operation,
        ushort[] characters,
        CancellationToken ct)
    {
        if (dungeonId <= 0 || characters.Length == 0) return;
        byte[] body = LegacyRaidWorldCn115.EncodeParticipants(
            [new LegacyRaidWorldCn115.Party(dungeonId, operation, characters)]);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, LegacyRaidWorldCn115.Participants, body, ct);
    }

    private async Task BroadcastMichaelaRosterUpdateR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        if (projection == null) return;
        DateTimeOffset now = Clock.GetUtcNow();
        var projectedGroup = WithMichaelaDefaultParty(group);
        var record = projection.Record(
            projectedGroup, 2, 0,
            michaelaMemberLocations: lobby.MemberLocations,
            michaelaMemberRetries: BuildMichaelaProjectionRetries(lobby, now),
            michaelaMemberRecovery: BuildMichaelaProjectionRecovery(lobby, now));
        byte[] recBody = RaidRosterCn115.EncodeRecord(record);
        byte[] memBody = RaidRosterCn115.EncodeMembers(record.Key, record.Members, projectedGroup.Options.NativeFilter, Array.Empty<RaidRosterCn115.Auxiliary>());
        foreach (var mc in projectedGroup.Members.Where(Current).Select(m => m.Connection!))
        {
            await TrySend(mc, 0, RaidCommandCn115.Roster, recBody, ct);
            await TrySend(mc, 0, RaidCommandCn115.Roster, memBody, ct);
        }
    }

    private async Task BroadcastMichaelaParticipantsR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        var activeParties = group.Members
            .Where(m => Current(m) && m.Connection!.QuestAdventure is { } sc && sc.MichaelaLobbyId == lobby.Id)
            .GroupBy(m => checked((int)m.Connection!.QuestAdventure!.Profile.Id))
            .Select(g => new LegacyRaidWorldCn115.Party(
                g.Key, 1, g.Select(m => checked((ushort)m.Character)).ToArray()))
            .ToArray();
        byte[] body = LegacyRaidWorldCn115.EncodeParticipants(activeParties);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, LegacyRaidWorldCn115.Participants, body, ct);
    }

    private async Task BroadcastMichaelaEngagedEventR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        MichaelaNodeState node,
        byte partyNo,
        CancellationToken ct)
    {
        DateTimeOffset origin = lobby.WorldStartedAt ?? Clock.GetUtcNow();
        int elapsed = (int)Math.Max(0L, (long)(Clock.GetUtcNow() - origin).TotalSeconds);
        byte[] evt2785 = MichaelaWorldCn115.EncodeObjectEvents2785(
            [new MichaelaWorldCn115.ObjectEvent2785(elapsed, 0, node.ObjectIndex, -1, partyNo)]);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectEvent, evt2785, ct);
    }

    private async Task<bool> BroadcastMichaelaScoresR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct,
        GameConnectionState? targetOnly = null)
    {
        var ranked = group.Members
            .OrderByDescending(m => lobby.MemberScores.GetValueOrDefault(m.Character))
            .ThenBy(m => m.Seat)
            .Select(m => new MichaelaWorldCn115.Score2950(checked((int)m.Character), lobby.MemberScores.GetValueOrDefault(m.Character)))
            .ToArray();
        var recipients = targetOnly != null
            ? [targetOnly]
            : group.Members.Where(Current).Select(m => m.Connection!).ToArray();
        if (recipients.Length == 0) return false;
        bool allOk = true;
        foreach (var mc in recipients)
        {
            long cid = mc.Session.SelectedCharacterId ?? 0;
            var self = new MichaelaWorldCn115.Score2950(checked((int)cid), lobby.MemberScores.GetValueOrDefault(cid));
            byte[] score2950 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Score, [self.Encode()]);
            byte[] rank2951 = MichaelaWorldCn115.EncodeRanking2951(self, ranked);
            bool sent = await TrySend(mc, 0, MichaelaWorldCn115.Score, score2950, ct) &&
                        await TrySend(mc, 0, MichaelaWorldCn115.Ranking, rank2951, ct);
            if (!sent)
                allOk = false;
        }
        return allOk;
    }

    private static int CurrentMichaelaSanctuaryElapsedMs(Lobby31 lobby, DateTimeOffset now)
    {
        if (lobby.SanctuaryStopped) return 0;
        int rpmMaxMs = lobby.Mode == MichaelaMode.Hard ? 330000 : 690000;
        DateTimeOffset origin = lobby.SanctuaryCycleStartedAt ?? lobby.WorldStartedAt ?? now;
        long elapsedMs = Math.Max(0L, (long)(now - origin).TotalMilliseconds);
        return (int)(elapsedMs % rpmMaxMs);
    }

    private async Task BroadcastMichaelaSanctuaryTickR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct,
        GameConnectionState? targetOnly = null)
    {
        if (lobby.Mode is not (MichaelaMode.Normal or MichaelaMode.Hard))
            return;
        byte[] symBody = RaidWorldCn115.EncodeSymbols(
            [
                new RaidWorldCn115.Symbol(981, CurrentMichaelaSanctuaryElapsedMs(lobby, now)),
                new RaidWorldCn115.Symbol(995, lobby.SanctuaryStopped ? 1 : 0),
            ],
            reset: false);
        var recipients = targetOnly != null
            ? [targetOnly]
            : group.Members.Where(Current).Select(m => m.Connection!).ToArray();
        foreach (var mc in recipients)
            await TrySend(mc, 0, RaidWorldCn115.Symbols, symBody, ct);
    }

    private async Task<bool> PublishMichaelaWorldSnapshotR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        bool resetSymbols,
        CancellationToken ct,
        GameConnectionState? targetOnly = null,
        GameConnectionState? triggerTarget = null)
    {
        DateTimeOffset now = Clock.GetUtcNow();
        lobby.WorldStartedAt ??= now;
        lobby.SanctuaryCycleStartedAt ??= lobby.WorldStartedAt;
        EnsureMichaelaPhaseNodesInitializedR2(lobby);
        if (!lobby.PhaseRuntimeInitialized && lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard)
            InitializeMichaelaPhaseRuntime(lobby, now, resetCoins: true);
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        int baseDuration = SquadFriendly.EffectiveRaidDurationSeconds(
            lobby.Mode is MichaelaMode.Single or MichaelaMode.Match ? 3600 : 9999);
        int elapsedSec = (int)Math.Max(0L, (long)(now - lobby.WorldStartedAt.Value).TotalSeconds);
        int remaining = Math.Max(1, baseDuration - elapsedSec);
        int deadline = checked((int)now.AddSeconds(remaining).ToUnixTimeSeconds());
        var projectedGroup = WithMichaelaDefaultParty(group);
        int defaultHomeLoc = lobby.Mode == MichaelaMode.Single ? 0 : 1;
        foreach (var m in projectedGroup.Members)
            lobby.MemberLocations.TryAdd(m.Character, defaultHomeLoc);

        // Transparent 1.1.0 emits S574(2, 0) & S578(state=2, phase=0) across all 4 modes; logical phase is driven by S570 102/105.
        // Preserve Open-Source 8B EncodeState8 for parity with DiregieNormalBoardAndMichaelaParityTests.
        byte[] worldState = RaidCommandCn115.EncodeState8(2, 0);
        RaidRosterCn115.Record? rosterRecord = projection != null
            ? projection.Record(
                projectedGroup, 2, 0,
                michaelaMemberLocations: lobby.MemberLocations,
                michaelaMemberRetries: BuildMichaelaProjectionRetries(lobby, now),
                michaelaMemberRecovery: BuildMichaelaProjectionRecovery(lobby, now))
            : null;
        byte[] reset = resetSymbols ? RaidWorldCn115.EncodeSymbols(Array.Empty<RaidWorldCn115.Symbol>(), reset: true) : Array.Empty<byte>();

        var syms = BuildMichaelaSymbolsR2(lobby, now);
        // Verified against DNF(1).exe sub_145e17110 -> sub_145e101b0:
        // Both Normal & Hard PVF define [PHASE SHIFT FADE OUT] "[UI PHASE]" 3 500, which locks a0+0x698=1
        // (solid black screen + UI lock) whenever Symbol 105 transitions to 3; ONLY Symbol 969=2 ([INCOMING])
        // invokes sub_145e101b0 to lift the black screen. Whenever Intrude is already completed (AutoIntrude=false,
        // fast-clear skip, or Phase 3+ reconnect with resetSymbols=true), emit (969, 2) in the primary S570
        // right after (105, 3), followed immediately by a separate S570 carrying (969, 6) so RaidWorldCn115.EncodeSymbols
        // stays strictly duplicate-free while the client never strands behind a permanent black overlay.
        byte[]? deferredIntrudeEnd = null;
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard &&
            lobby.Phase >= 3 &&
            lobby.IntrudeCompleted &&
            (resetSymbols || !lobby.IntrudeFadeCleared))
        {
            int idx969 = syms.FindIndex(s => s.Id == 969);
            int final969 = idx969 >= 0 ? syms[idx969].Value : 6;
            if (idx969 >= 0)
                syms[idx969] = new RaidWorldCn115.Symbol(969, 2);
            else
                syms.Add(new RaidWorldCn115.Symbol(969, 2));
            if (final969 != 2)
                deferredIntrudeEnd = RaidWorldCn115.EncodeSymbols([new RaidWorldCn115.Symbol(969, final969)], reset: false);
            if (targetOnly == null)
                lobby.IntrudeFadeCleared = true;
        }
        // On reconnect, 960=4 opens the portrait immediately. Keep the rest of the
        // snapshot in its normal order, but deliver the trigger only after the pick.
        byte[]? deferredShow = null;
        if (lobby.PickedDemiGodActorId > 0 && syms.RemoveAll(s => s.Id == 960 && s.Value == 4) > 0)
            deferredShow = RaidWorldCn115.EncodeSymbols([new RaidWorldCn115.Symbol(960, 4)], reset: false);
        byte[] symbolUpdate = RaidWorldCn115.EncodeSymbols(syms, reset: false);

        // S572: Authored dungeon board (focus=0 per Transparent 1.1.0 live capture: 21 Hard / 30 Normal dungeons upfront)
        int[] boardDungeons = lobby.Mode switch
        {
            MichaelaMode.Single => [100005226, 100005227, 100005228, 100005229],
            MichaelaMode.Match => [100005122, 100005126, 100005127, 100005128, 100005129, 100005130, 100005131, 100005132, 100005133, 100005142, 100005143, 100005155, 100005144],
            _ => worldData.PhaseNodesFor(lobby.Mode).Values
                .SelectMany(list => list)
                .Select(n => n.DungeonId)
                .Concat(lobby.Nodes.Values.Select(n => n.DungeonId))
                .Prepend(worldData.FieldDungeonId)
                .Prepend(checked((int)lobby.Home.Id))
                .Where(d => d > 0)
                .Distinct()
                .OrderBy(d => d)
                .ToArray(),
        };
        byte[] board = LegacyRaidWorldCn115.EncodeBoard(0,
            boardDungeons.Select(d => new LegacyRaidWorldCn115.DungeonState(d, 0)).ToArray(), 0);

        // S571: Empty at world open, Operation=1 for squads currently inside a Michaela dungeon
        var activeCombatParties = projectedGroup.Members
            .Where(m => Current(m) && m.Connection!.QuestAdventure is { } sc && sc.MichaelaLobbyId == lobby.Id)
            .GroupBy(m => checked((int)m.Connection!.QuestAdventure!.Profile.Id))
            .Select(g => new LegacyRaidWorldCn115.Party(g.Key, 1, g.Select(m => checked((ushort)m.Character)).ToArray()))
            .ToArray();
        byte[] participants = LegacyRaidWorldCn115.EncodeParticipants(activeCombatParties);

        byte[] phaseClock = LegacyRaidWorldCn115.EncodeClock(0, remaining, 0);
        // Verified against Transparent 1.1.0 sub_140f3ec40: main timer uses Kind=4 ([TIMER : INTER PHASE]), NOT Kind=3!
        byte[] timer = RaidWorldCn115.EncodeTimer(new RaidWorldCn115.TimerValue(4, 0, deadline, remaining));
        byte[][] runtimeTimers = BuildActiveMichaelaRuntimeTimers(lobby, now)
            .Select(RaidWorldCn115.EncodeTimer)
            .ToArray();

        // S2944: Record2944 — offset +4 MUST be RuntimeInstanceId (matching S2945, or -1 if empty/cleared),
        // offset +8 (Cell8) = 4 for active Normal/Hard/Single locations, 5=locked, 6=destroyed, or 0(open)/2(blocked)/3(cleared) in Match!
        byte[][] locationRows = BuildMichaelaLocations2944(worldData, lobby, now);
        byte[] michaelaLocations = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Locations, locationRows);

        // S2945 / S2946 / S2947: Active runtime objects, 94B gauges, and 25B object buffs (emptyType=11 Normal/Hard, 13 Single/Match)
        var visibleNodes = lobby.Nodes.Values.Where(n => !n.Removed).ToArray();
        byte[] michaelaObjects = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
            visibleNodes.Select(n => EncodeMichaelaObject2945(n, 0, lobby.Mode)).ToArray());
        byte[] michaelaHps = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges,
            visibleNodes.Select(n => EncodeMichaelaObjectHp2946(n, singleMode: lobby.Mode == MichaelaMode.Single)).ToArray());
        byte[] michaelaObjBuffs = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectBuffs,
            visibleNodes.Select(n => EncodeMichaelaObjectBuffs2947(n, lobby.Mode)).ToArray());

        // S2948: BuffAvailability2948 — chains_of_precepts is ALWAYS scope=4 (raid-wide), buffType=0!
        byte[]? michaelaRaidBuffs = lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard
            ? MichaelaWorldCn115.Encode(MichaelaWorldCn115.BuffAvailability,
                [new MichaelaWorldCn115.BuffAvailability2948(4, 0, (byte)Math.Clamp(lobby.ChainsStock, 0, 255)).Encode()])
            : null;

        // S2781: MemberLocation2781 (17B) for every member so client binds R/Y/G squads on the Tactical Map.
        // On initial open / reconnect (resetSymbols=true), PrevLocationIndex=0 matches Transparent 1.1.0 so client never drops first placement.
        byte[][] memberLocPackets = projectedGroup.Members
            .Select(m =>
            {
                int curLoc = lobby.MemberLocations.GetValueOrDefault(m.Character, defaultHomeLoc);
                return new MichaelaWorldCn115.MemberLocation2781(
                    ActorId: checked((int)m.Character),
                    PrevLocationIndex: resetSymbols ? 0 : curLoc,
                    LocationIndex: curLoc,
                    Cell12: 0,
                    Cell13: 200000).Encode();
            })
            .ToArray();

        var recipients = targetOnly != null
            ? [targetOnly]
            : projectedGroup.Members.Where(Current).Select(m => m.Connection!).ToArray();
        if (recipients.Length == 0) return false;

        // Official Transparent 1.1.0 first-frame world open order (sub_140f09e80 / sub_140ecce40):
        // S570(reset) -> S572 -> S571 -> S574(2,0) -> S578(0/2/3) -> S584 -> S570(syms incl. UI PHASE & RPM MAX) -> S583 ->
        // S2944 -> S2945 -> S2946 -> S2947 -> S2948 -> S2781 -> S2950/2951
        bool targetSent = false;
        GameConnectionState? requiredTarget = triggerTarget ?? targetOnly ?? recipients.FirstOrDefault();
        foreach (var mc in recipients)
        {
            bool ok =
                (!resetSymbols || await TrySend(mc, 0, RaidWorldCn115.Symbols, reset, ct)) &&
                await TrySend(mc, 0, LegacyRaidWorldCn115.Board, board, ct) &&
                await TrySend(mc, 0, LegacyRaidWorldCn115.Participants, participants, ct) &&
                await TrySend(mc, 0, RaidCommandCn115.State, worldState, ct) &&
                (rosterRecord == null || await SendMichaelaRosterBurstAsync(mc, rosterRecord, projectedGroup.Options.NativeFilter, ct)) &&
                await TrySend(mc, 0, LegacyRaidWorldCn115.PhaseClock, phaseClock, ct) &&
                await TrySend(mc, 0, RaidWorldCn115.Symbols, symbolUpdate, ct) &&
                (deferredIntrudeEnd == null || await TrySend(mc, 0, RaidWorldCn115.Symbols, deferredIntrudeEnd, ct)) &&
                await TrySend(mc, 0, RaidWorldCn115.Timer, timer, ct) &&
                await TrySend(mc, 0, MichaelaWorldCn115.Locations, michaelaLocations, ct) &&
                await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, michaelaObjects, ct) &&
                await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, michaelaHps, ct) &&
                await TrySend(mc, 0, MichaelaWorldCn115.ObjectBuffs, michaelaObjBuffs, ct) &&
                (michaelaRaidBuffs == null || await TrySend(mc, 0, MichaelaWorldCn115.BuffAvailability, michaelaRaidBuffs, ct));

            if (ok)
            {
                foreach (byte[] rtTimer in runtimeTimers)
                    if (!await TrySend(mc, 0, RaidWorldCn115.Timer, rtTimer, ct)) { ok = false; break; }
            }

            if (ok)
            {
                foreach (byte[] locPkt in memberLocPackets)
                    if (!await TrySend(mc, 0, MichaelaWorldCn115.MemberLocation, locPkt, ct)) { ok = false; break; }
            }

            if (ok)
                ok = await BroadcastMichaelaScoresR2Async(projectedGroup, lobby, ct, targetOnly: mc);

            if (ok && lobby.PickedDemiGodActorId > 0)
                ok = await BroadcastMichaelaDemiGodPickR2Async(projectedGroup, lobby.PickedDemiGodActorId, ct, targetOnly: mc);

            if (ok && deferredShow != null)
                ok = await TrySend(mc, 0, RaidWorldCn115.Symbols, deferredShow, ct);

            if (!ok)
            {
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Michaela world snapshot delivery failed [tag={MichaelaParityLogTag}] group={group.Key} mode={lobby.Mode} phase={lobby.Phase}",
                    mc.ConnectionId);
            }

            if (mc == requiredTarget)
                targetSent = ok;
        }
        return targetSent;
    }

    private static List<RaidWorldCn115.Symbol> BuildMichaelaSymbolsR2(Lobby31 lobby, DateTimeOffset now)
    {
        if (lobby.Mode == MichaelaMode.Single)
        {
            return
            [
                new(600, lobby.SingleWeekDungeonId), // [CUR WEEK DUNGEON] = 100005226..100005229
                new(101, 1),                         // [RAID INIT]
                new(102, 1),                         // [PHASE]
                new(105, 1),                         // [UI PHASE]
                new(601, lobby.SingleSavePoint),     // [SAVE POINT] = 100/110/120/130..
            ];
        }

        if (lobby.Mode == MichaelaMode.Match)
        {
            var matchSyms = new List<RaidWorldCn115.Symbol>
            {
                new(101, 1),
                new(102, 1),
                new(105, 1),
                new(700, lobby.MatchSanctuaryRadius[0]), // [SANCTUARY RADIUS LEVEL R]
                new(701, lobby.MatchSanctuaryRadius[1]), // [SANCTUARY RADIUS LEVEL Y]
                new(702, lobby.MatchSanctuaryRadius[2]), // [SANCTUARY RADIUS LEVEL G]
                new(703, 90),                            // [SANCTUARY START DEGREE R]
                new(704, 210),                           // [SANCTUARY START DEGREE Y]
                new(705, 330),                           // [SANCTUARY START DEGREE G]
                new(706, lobby.MatchBossUnlockCount),    // [BOSS UNLOCK COUNT]
            };
            foreach (var node in lobby.Nodes.Values)
                matchSyms.Add(new(node.StateSymbolId, node.Removed ? 2 : 0));
            return matchSyms;
        }

        bool isHard = lobby.Mode == MichaelaMode.Hard;
        var syms = new List<RaidWorldCn115.Symbol>
        {
            new(101, 1),                                  // [RAID INIT]
            new(102, lobby.Phase),                        // [PHASE] (Normal starts 1, Hard starts 2!)
            new(103, lobby.FailGauge),                    // [RAID FAIL GAUGE]
            new(104, lobby.MaxFailGauge),                 // [MAX RAID FAIL GAUGE] (10000 Normal / 7500 Hard)
            new(105, lobby.Phase),                        // [UI PHASE]
            new(191, lobby.AngryTimerOn ? 1 : 0),         // [ANGRY OBJECT TIMER ON]
            new(963, lobby.ChainsStock),                  // [BINDING COUNT SYMBOL]
            new(964, 5),                                  // [MAX BINDING COUNT SYMBOL]
            new(971, lobby.VesperaGauge),                 // [VESPERA GAUGE]
            new(972, 10),                                 // [MAX VESPERA GAUGE]
            new(976, lobby.BlockTeleportFlag ? 1 : 0),    // [BLOCK TELEPORT FLAG]
            new(977, lobby.SelectedPresets.GetValueOrDefault(lobby.Phase, lobby.Phase switch { 1 => 11, 2 => 21, 3 => 31, 4 => 41, _ => 51 })),
            new(981, CurrentMichaelaSanctuaryElapsedMs(lobby, now)), // [SANCTUARY ELAPSED MS]
            new(982, isHard ? 120 : 112),                 // [SANCTUARY START DEGREE]
            new(983, isHard ? 330000 : 690000),           // [SANCTUARY RPM MAX MS] (MUST BE > 0!)
            new(991, lobby.SanctuaryLevel),               // [SANCTUARY LEVEL]
            new(992, isHard ? 6 : 10),                    // [MAX SANCTUARY LEVEL]
            new(993, 4),                                  // [SANCTUARY RADIUS LEVEL]
            new(994, 4),                                  // [MAX SANCTUARY RADIUS LEVEL]
            new(995, lobby.SanctuaryStopped ? 1 : 0),     // [SANCTUARY STOP FLAG]
            new(999, lobby.FailGuardFlag ? 1 : 0),        // [FAIL GUARD FLAG]
        };
        if (isHard)
        {
            // Verified against Transparent 1.1.0 Hard live capture (#360 / #369) & michaelaraid.hard.ctp
            syms.Add(new(975, 0));
            syms.Add(new(360, lobby.ArkAngelKillStack));
            syms.Add(new(920, lobby.ApocalypseGauge));
            syms.Add(new(921, 10000));
            syms.Add(new(922, lobby.ApocalypseActive ? 1 : 0));
            syms.Add(new(290, lobby.Phase == 2 && lobby.AngryObjectIndex > 0 ? lobby.AngryObjectIndex : 12));
            if (lobby.Phase >= 3)
            {
                syms.Add(new(390, lobby.Phase == 3 ? lobby.AngryObjectIndex : 0));
                syms.Add(new(930, lobby.UiExecutionTarget));
                syms.Add(new(965, lobby.DungeonRetryResetFlag ? 1 : 0));
                syms.Add(new(968, lobby.IntrudeRemainSec));
                syms.Add(new(969, lobby.IntrudeProgress));
                syms.Add(new(950, lobby.BattleValues[0]));
                syms.Add(new(951, lobby.BattleValues[1]));
                syms.Add(new(952, lobby.BattleValues[2]));
                syms.Add(new(960, lobby.ConvergeProgress));
            }
            if (lobby.Phase >= 4)
            {
                syms.Add(new(925, lobby.TruthGauge));
                syms.Add(new(926, 250));
                syms.Add(new(935, lobby.DemiGodSystemActive ? 1 : 0));
            }
            for (int p = 0; p < 3; p++)
            {
                if (lobby.LossCounts[p] > 0) syms.Add(new(940 + p, lobby.LossCounts[p]));
                if (lobby.BurstCounts[p] > 0) syms.Add(new(943 + p, lobby.BurstCounts[p]));
            }
        }
        else
        {
            // Verified against Transparent 1.1.0 Normal live capture (#2847 / #2892) & michaelaraid.normal.ctp
            syms.Add(new(190, 2));
            if (lobby.Phase >= 3)
            {
                syms.Add(new(390, lobby.Phase == 3 ? lobby.AngryObjectIndex : 0));
                syms.Add(new(968, lobby.IntrudeRemainSec));
                syms.Add(new(969, lobby.IntrudeProgress));
            }
        }
        foreach (var node in lobby.Nodes.Values)
            syms.Add(new(node.StateSymbolId, node.Removed ? 2 : 0));
        return syms;
    }

    private static byte[][] BuildMichaelaLocations2944(MichaelaPvfWorldData worldData, Lobby31 lobby, DateTimeOffset now)
    {
        if (lobby.Mode == MichaelaMode.Single)
        {
            return lobby.Nodes.Values
                .Select(n => new MichaelaWorldCn115.Record2944(
                    ResourceLocationIndex: n.LocId,
                    RuntimeInstanceId: n.Removed ? -1 : n.InstanceId,
                    Cell8: n.Removed ? 0 : 4,
                    DeadlineUnixSeconds: 0,
                    TotalDurationSeconds: 0,
                    Cell24: n.Removed ? (byte)1 : (byte)0).Encode())
                .ToArray();
        }

        if (lobby.Mode == MichaelaMode.Match)
        {
            return lobby.Nodes.Values
                .Select(n => new MichaelaWorldCn115.Record2944(
                    ResourceLocationIndex: n.LocId,
                    RuntimeInstanceId: n.Removed ? -1 : n.InstanceId,
                    Cell8: n.Removed ? 3 : (n.Blocked ? 2 : 0), // Match: 0=open, 2=blocked, 3=cleared
                    DeadlineUnixSeconds: 0,
                    TotalDurationSeconds: 0,
                    Cell24: n.Removed ? (byte)1 : (byte)0).Encode())
                .ToArray();
        }

        // Verified against Transparent 1.1.0 live capture (#376 Hard, #2876 Normal) & DNF(1).exe sub_145e4cc40/sub_145e46c50:
        // Emit all 31 locations (0..28, 91, 100). Active nodes=4, locked/destroyed=5 (deadline=-1 permanent), reserved-lock=6, empty/cleared=0 (Cell24=1 when cleared).
        var locs = worldData.LocationsFor(lobby.Mode)
            .Where(l => l.LocId >= 0)
            .OrderBy(l => l.LocId)
            .ToArray();
        var rows = new List<byte[]>(locs.Length);
        foreach (var loc in locs)
        {
            if (lobby.LocationLocks.TryGetValue(loc.LocId, out var lk) && (!lk.ExpiresAt.HasValue || now < lk.ExpiresAt.Value))
            {
                rows.Add(new MichaelaWorldCn115.Record2944(
                    ResourceLocationIndex: loc.LocId,
                    RuntimeInstanceId: -1,
                    Cell8: lk.Cell8State,
                    DeadlineUnixSeconds: lk.ExpiresAt.HasValue ? lk.ExpiresAt.Value.ToUnixTimeSeconds() : -1L,
                    TotalDurationSeconds: lk.TotalDurationSeconds,
                    Cell24: 0).Encode());
            }
            else if (lobby.Nodes.TryGetValue(loc.LocId, out var node))
            {
                rows.Add(new MichaelaWorldCn115.Record2944(
                    ResourceLocationIndex: loc.LocId,
                    RuntimeInstanceId: node.Removed ? -1 : node.InstanceId,
                    Cell8: node.Removed ? 0 : 4, // locationNativeCell8 = 4 when active, 0 when cleared
                    DeadlineUnixSeconds: 0,
                    TotalDurationSeconds: 0,
                    Cell24: node.Removed ? (byte)1 : (byte)0).Encode());
            }
            else
            {
                rows.Add(new MichaelaWorldCn115.Record2944(
                    ResourceLocationIndex: loc.LocId,
                    RuntimeInstanceId: -1,
                    Cell8: 0,
                    DeadlineUnixSeconds: 0,
                    TotalDurationSeconds: 0,
                    Cell24: lobby.ClearedFieldLocations.Contains(loc.LocId) ? (byte)1 : (byte)0).Encode());
            }
        }
        return rows.ToArray();
    }

    private MichaelaNodeState? ResolveMichaelaCombatNodeR2(
        Lobby31 lobby,
        long actorChar,
        QuestAdventureState? scene,
        bool includeRemoved)
    {
        if (actorChar != 0 && lobby.MemberLocations.TryGetValue(actorChar, out int memberLoc) &&
            lobby.Nodes.TryGetValue(memberLoc, out var byMember) &&
            (includeRemoved || !byMember.Removed) &&
            (scene == null || scene.Profile.Id == lobby.Home.Id || byMember.DungeonId == (int)scene.Profile.Id))
        {
            return byMember;
        }
        if (lobby.ActiveLocationId is int activeLoc && lobby.Nodes.TryGetValue(activeLoc, out var byActive) &&
            (includeRemoved || !byActive.Removed) &&
            (scene == null || scene.Profile.Id == lobby.Home.Id || byActive.DungeonId == (int)scene.Profile.Id))
        {
            return byActive;
        }
        if (scene != null && scene.Profile.Id != lobby.Home.Id)
        {
            return lobby.Nodes.Values.FirstOrDefault(n => (includeRemoved || !n.Removed) && n.DungeonId == (int)scene.Profile.Id);
        }
        return null;
    }

    private async Task PublishMichaelaClearedNodeNoticeR2Async(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        QuestAdventureState? scene,
        CancellationToken ct,
        MichaelaNodeState? explicitNode = null)
    {
        long actorChar = c.Session.SelectedCharacterId ?? 0;
        MichaelaNodeState? node = explicitNode ?? ResolveMichaelaCombatNodeR2(lobby, actorChar, scene, includeRemoved: false);
        if (node == null || node.Removed) return;
        node.Removed = true;
        if (node.ObjectIndex != 350)
        {
            node.CurrentHp = 0;
            node.TotalContribution = Math.Max(node.TotalContribution, node.StaticHp);
        }

        byte party = EffectiveMichaelaParty(group, actorChar);
        // Verified against Transparent 1.1.0 sub_140f41af0:
        // S2949(ClearEvent) -> S2947(empty buffs) -> S2944(instanceId=-1, Cell8=0, Cell24=1) -> S2945(Op=1, -1, -1, state=4) -> S2946 -> S570
        byte[] encoded2949 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ClearEvent,
            [new MichaelaWorldCn115.ClearEvent2949(node.InstanceId, node.ObjectIndex, node.LocId, party).Encode()]);
        byte[] buffs2947 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectBuffs, [EncodeMichaelaObjectBuffs2947(node, lobby.Mode)]);
        byte[] loc2944 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Locations,
            [new MichaelaWorldCn115.Record2944(node.LocId, -1, lobby.Mode == MichaelaMode.Match ? 3 : 0, 0, 0, 1).Encode()]);
        byte[] remove2945 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects, [EncodeMichaelaObject2945(node, 1, lobby.Mode)]);
        byte[] hp2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges, [EncodeMichaelaObjectHp2946(node, lobby.Mode == MichaelaMode.Single)]);
        var symList = new List<RaidWorldCn115.Symbol> { new(node.StateSymbolId, 2) };
        if ((lobby.Mode == MichaelaMode.Hard && node.ObjectIndex == 451) ||
            (lobby.Mode == MichaelaMode.Normal && node.ObjectIndex == 351))
        {
            // Official PVF: [ON CHANGE SYMBOL] 4P_MICHAELA / Normal 3P_MICHAELA == pending_remove -> [SET] [FAIL GUARD FLAG] 1
            lobby.FailGuardFlag = true;
            symList.Add(new RaidWorldCn115.Symbol(999, 1));
        }
        byte[] symUpdate = RaidWorldCn115.EncodeSymbols(symList, reset: false);

        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
        {
            await TrySend(mc, 0, MichaelaWorldCn115.ClearEvent, encoded2949, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectBuffs, buffs2947, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.Locations, loc2944, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, remove2945, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, hp2946, ct);
            await TrySend(mc, 0, RaidWorldCn115.Symbols, symUpdate, ct);
        }
    }

    private async Task AdvanceMichaelaClearedCombatR2Async(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        if (lobby.PhaseTransitioning) return;
        lobby.PhaseTransitioning = true;
        try
        {
            long actorChar = c.Session.SelectedCharacterId ?? 0;
            byte clearingParty = EffectiveMichaelaParty(group, actorChar);
            QuestAdventureState? driverScene = c.QuestAdventure;
            uint? clearedDungeonId = driverScene != null && driverScene.Profile.Id != lobby.Home.Id
                ? driverScene.Profile.Id
                : lobby.ActiveDungeonId;
            MichaelaNodeState? clearedNode = ResolveMichaelaCombatNodeR2(lobby, actorChar, driverScene, includeRemoved: true);
            int? clearedLocId = clearedNode?.LocId ?? lobby.ActiveLocationId;
            if (clearedNode is { Removed: false } && driverScene is { Clear: true })
            {
                await PublishMichaelaClearedNodeNoticeR2Async(c, group, lobby, driverScene, ct, clearedNode);
            }

            bool clearedEmptyFieldSpot = clearedNode == null &&
                clearedDungeonId.HasValue &&
                clearedDungeonId.Value == (uint)Cn110MichaelaFieldR32.GetWorldData().FieldDungeonId;
            if (clearedEmptyFieldSpot)
            {
                if (clearedLocId is int fieldLoc)
                    lobby.ClearedFieldLocations.Add(fieldLoc);
            }
            else
            {
                lobby.TotalClears++;
                foreach (var activeMember in group.Members.Where(m => Current(m) &&
                    (m.Character == actorChar ||
                     (clearedDungeonId.HasValue && m.Connection?.QuestAdventure is { } msc && msc.MichaelaLobbyId == lobby.Id && msc.Profile.Id == clearedDungeonId.Value))))
                {
                    lobby.MemberClearedSites[activeMember.Character] = lobby.MemberClearedSites.GetValueOrDefault(activeMember.Character) + 1;
                }
            }
            clearedNode?.PartySessionOffset.Remove(clearingParty);

            // Mode-specific progression check (verified against michaelaraid.normal.ctp & michaelaraid.hard.ctp)
            bool shouldFinish = false;
            bool phaseAdvanced = false;
            bool autoEnterHardLastShow = false;
            if (clearedEmptyFieldSpot)
            {
                // Empty Astrolabe field spot cleared: mark field clear & return squad to waiting room without resetting sanctuary or advancing phase.
            }
            else if (lobby.Mode == MichaelaMode.Single)
            {
                lobby.SingleSavePoint = Math.Min(lobby.SingleSavePoint + 4, lobby.Nodes.Keys.DefaultIfEmpty(lobby.SingleSavePoint).Max());
                shouldFinish = true;
            }
            else if (lobby.Mode == MichaelaMode.Match)
            {
                if (clearedLocId == 101 && lobby.Nodes.TryGetValue(111, out var n111)) { lobby.MatchSanctuaryRadius[0] = 2; n111.Blocked = false; }
                else if (clearedLocId == 102 && lobby.Nodes.TryGetValue(112, out var n112)) { lobby.MatchSanctuaryRadius[1] = 2; n112.Blocked = false; }
                else if (clearedLocId == 103 && lobby.Nodes.TryGetValue(113, out var n113)) { lobby.MatchSanctuaryRadius[2] = 2; n113.Blocked = false; }
                else if (clearedLocId is 111 or 112 or 113)
                {
                    int laneIdx = clearedLocId.Value - 111;
                    lobby.MatchSanctuaryRadius[laneIdx] = 3;
                    lobby.MatchBossUnlockCount++;
                    if (lobby.Nodes.TryGetValue(2, out var boss2))
                        boss2.Blocked = false;
                }
                else if (clearedLocId == 2)
                {
                    shouldFinish = true;
                }
            }
            else
            {
                int objIdx = clearedNode?.ObjectIndex ?? 0;
                bool viaC2305 = clearedNode?.ClearedByObjectDamage == true;
                int maxSanctuary = lobby.Mode == MichaelaMode.Hard ? 6 : 10;

                if (lobby.Phase == 1)
                {
                    if (objIdx is 161 or 162 or 163 or 164)
                    {
                        lobby.ChainsStock = Math.Min(5, lobby.ChainsStock + 1);
                        foreach (var sanc in lobby.Nodes.Values.Where(n => n.ObjectIndex is 172 or 173))
                            sanc.HpLockActive = false;
                    }
                    else if (objIdx is 151 or 152 or 153 or 154)
                    {
                        lobby.SanctuaryLevel = Math.Min(maxSanctuary, lobby.SanctuaryLevel + 1);
                    }
                    else if (objIdx == 171 && viaC2305 && clearedNode != null)
                    {
                        // [1P_REILLUMINED_NARTHEX] resets to normal after granting sanctuary bonus (and resets 120s->300s penalty timer)
                        lobby.SanctuaryLevel = Math.Min(maxSanctuary, lobby.SanctuaryLevel + 1);
                        lobby.NarthexPenaltyActive = false;
                        lobby.NarthexPenaltyEndAt = null;
                        lobby.NarthexSwitchDueAt = Clock.GetUtcNow().AddSeconds(EffectiveMichaelaWipeSeconds(120));
                        clearedNode.Removed = false;
                        clearedNode.ClearedByObjectDamage = false;
                        clearedNode.CurrentHp = clearedNode.StaticHp;
                        clearedNode.TotalContribution = 0;
                        clearedNode.Party1Contribution = 0;
                        clearedNode.Party2Contribution = 0;
                        clearedNode.Party3Contribution = 0;
                        clearedNode.PartySessionOffset.Clear();
                    }

                    var p1Archangels = lobby.Nodes.Values.Where(n => n.ObjectIndex is 151 or 152 or 153 or 154).ToArray();
                    bool p1Complete = (p1Archangels.Length > 0 && p1Archangels.All(n => n.Removed)) ||
                                      (!viaC2305 && objIdx is 151 or 152 or 153 or 154 or 171);
                    if (p1Complete)
                    {
                        lobby.Phase = 2;
                        lobby.ArkAngelKillStack = 0;
                        lobby.ChainsStock = Math.Min(5, lobby.ChainsStock + 1);
                        lobby.Nodes.Clear();
                        EnsureMichaelaPhaseNodesInitializedR2(lobby);
                        phaseAdvanced = true;
                    }
                }
                else if (lobby.Phase == 2)
                {
                    bool isPhase2Boss = objIdx == 251 ||
                        (objIdx == 0 && clearedLocId == 2 && !lobby.Nodes.Values.Any(n => n.ObjectIndex == 251 && !n.Removed));
                    if (isPhase2Boss)
                    {
                        lobby.Phase = 3;
                        lobby.ArkAngelKillStack = 0;
                        lobby.ChainsStock = lobby.Mode == MichaelaMode.Hard ? 2 : Math.Min(5, lobby.ChainsStock + 2);
                        lobby.Nodes.Clear();
                        lobby.LocationLocks.Clear();
                        lobby.ReservedLocationLocks.Clear();
                        lobby.MemberDungeonRetries.Clear();
                        lobby.MemberRecoveryUntil.Clear();
                        EnsureMichaelaPhaseNodesInitializedR2(lobby);
                        InitializeMichaelaPhaseRuntime(lobby, Clock.GetUtcNow());
                        phaseAdvanced = true;
                    }
                    else
                    {
                        if (objIdx is 261 or 262)
                        {
                            lobby.ArkAngelKillStack++;
                            lobby.ChainsStock = Math.Min(5, lobby.ChainsStock + 1);
                            if (lobby.AngryObjectIndex == objIdx)
                                lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [261, 262]);
                        }
                        else if (objIdx is 271 or 272 or 273 or 274)
                        {
                            lobby.SanctuaryLevel = Math.Min(maxSanctuary, lobby.SanctuaryLevel + 1);
                        }
                        if (lobby.Mode == MichaelaMode.Normal)
                        {
                            lobby.VesperaGauge = Math.Min(10, lobby.VesperaGauge + 1);
                            if (lobby.VesperaGauge >= 10)
                            {
                                foreach (var vesp in lobby.Nodes.Values.Where(n => n.ObjectIndex == 281 && !n.Removed && n.Blocked))
                                    vesp.Blocked = false;
                            }
                        }

                        bool breakP2Lock = lobby.ArkAngelKillStack >= 2 ||
                            !lobby.Nodes.Values.Any(n => n.ObjectIndex is 261 or 262 && !n.Removed);
                        if (breakP2Lock)
                        {
                            foreach (var m251 in lobby.Nodes.Values.Where(n => n.ObjectIndex == 251))
                                m251.HpLockActive = false;
                        }
                    }
                }
                else if (lobby.Phase == 3)
                {
                    bool isPhase3Boss = objIdx == 351 ||
                        (objIdx == 0 && clearedLocId == 2 && !lobby.Nodes.Values.Any(n => n.ObjectIndex == 351 && !n.Removed));
                    if (isPhase3Boss)
                    {
                        if (lobby.Mode == MichaelaMode.Hard)
                        {
                            if (lobby.PickedDemiGodActorId > 0)
                                await BroadcastMichaelaDemiGodPickR2Async(group, 0, ct);
                            lobby.Phase = 4;
                            lobby.ArkAngelKillStack = 0;
                            lobby.ChainsStock = 1;
                            lobby.Nodes.Clear();
                            lobby.LocationLocks.Clear();
                            lobby.ReservedLocationLocks.Clear();
                            lobby.MemberDungeonRetries.Clear();
                            lobby.MemberRecoveryUntil.Clear();
                            EnsureMichaelaPhaseNodesInitializedR2(lobby);
                            InitializeMichaelaPhaseRuntime(lobby, Clock.GetUtcNow());
                            phaseAdvanced = true;
                        }
                        else
                        {
                            shouldFinish = true;
                        }
                    }
                    else
                    {
                        DateTimeOffset clearNow = Clock.GetUtcNow();
                        if (objIdx == 350)
                        {
                            // [3P_MICHAELA_INTRUDE]: sync up to 20% HP damage onto [3P_MICHAELA], reset sanctuary cycle,
                            // unlock teleport, clear black-screen fade if early-killed, and (in Hard) execute [MICHAEL EXECUTION]!
                            await ApplyMichaelaP3IntrudeCompletionEffectsAsync(group, lobby, clearedNode, clearingParty, clearNow, ct);
                        }
                        else if (objIdx is 361 or 362 or 363 or 358 or 359 or 360)
                        {
                            lobby.ArkAngelKillStack = Math.Min(3, lobby.ArkAngelKillStack + 1);
                            lobby.ChainsStock = Math.Min(5, lobby.ChainsStock + 1);
                            if (objIdx == 363)
                            {
                                lobby.SanctuaryLevel = Math.Min(maxSanctuary, lobby.SanctuaryLevel + 2);
                                if (lobby.Mode == MichaelaMode.Normal)
                                    lobby.VesperaGauge = Math.Min(10, lobby.VesperaGauge + 5);
                            }
                            if (lobby.AngryObjectIndex == objIdx)
                                lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);

                            bool triggerConverge = lobby.ArkAngelKillStack >= 3 ||
                                !lobby.Nodes.Values.Any(n => n.ObjectIndex is 361 or 362 or 363 or 358 or 359 or 360 && !n.Removed);
                            if (lobby.Mode == MichaelaMode.Hard && clearedNode != null && !triggerConverge && !lobby.ConvergeActive)
                            {
                                await ConvertHardP3ArchangelToReserveAsync(group, lobby, clearedNode, countAsKillStack: false, setExecutionUi: true, ct);
                            }
                        }
                        else if (objIdx is 371 or 372)
                        {
                            if (lobby.Mode == MichaelaMode.Hard)
                            {
                                // Official PVF: 3P_LUTARIEL_A/B breaks lock on 3P_URIEL/3P_RAPHAEL/3P_MICHAEL (NOT SanctuaryLevel!)
                                await UnlockHardP3GatekeepersAsync(group, lobby, 3, ct);
                            }
                            else
                            {
                                lobby.SanctuaryLevel = Math.Min(maxSanctuary, lobby.SanctuaryLevel + 1);
                            }
                        }
                        if (lobby.Mode == MichaelaMode.Normal)
                        {
                            lobby.VesperaGauge = Math.Min(10, lobby.VesperaGauge + 1);
                            if (lobby.VesperaGauge >= 10)
                            {
                                foreach (var vesp in lobby.Nodes.Values.Where(n => n.ObjectIndex == 381 && !n.Removed && n.Blocked))
                                    vesp.Blocked = false;
                            }
                        }

                        bool breakP3Lock = lobby.ArkAngelKillStack >= 3 ||
                            !lobby.Nodes.Values.Any(n => n.ObjectIndex is 361 or 362 or 363 or 358 or 359 or 360 && !n.Removed);
                        if (breakP3Lock)
                        {
                            foreach (var m351 in lobby.Nodes.Values.Where(n => n.ObjectIndex == 351))
                                m351.HpLockActive = false;
                            if (lobby.Mode == MichaelaMode.Hard && !lobby.ConvergeActive &&
                                (lobby.ArkAngelKillStack >= 3 || viaC2305))
                            {
                                await StartHardP3ConvergeAsync(group, lobby, clearNow, ct);
                            }
                        }
                    }
                }
                else if (lobby.Phase == 4)
                {
                    if (lobby.PickedDemiGodActorId > 0)
                        await BroadcastMichaelaDemiGodPickR2Async(group, 0, ct);
                    lobby.Phase = 5;
                    lobby.ArkAngelKillStack = 0;
                    lobby.Nodes.Clear();
                    lobby.LocationLocks.Clear();
                    lobby.ReservedLocationLocks.Clear();
                    lobby.MemberDungeonRetries.Clear();
                    lobby.MemberRecoveryUntil.Clear();
                    EnsureMichaelaPhaseNodesInitializedR2(lobby);
                    InitializeMichaelaPhaseRuntime(lobby, Clock.GetUtcNow());
                    phaseAdvanced = true;
                    // Hard Phase 5 (5P_LAST_SHOW, obj=551) sits on hidden loc=100 (X=-1,Y=-1) which is unreachable from Home,
                    // so always auto-enter Phase 5 Last Show regardless of whether 4P_MICHAELA (451) died via C2305 or C39.
                    autoEnterHardLastShow = lobby.Mode == MichaelaMode.Hard;
                }
                else
                {
                    lobby.LastShowStartedAt = null;
                    shouldFinish = true;
                }
            }

            SaveMichaelaRuntimeCheckpoint(lobby);
            if (phaseAdvanced)
            {
                lobby.SanctuaryStopped = false;
                lobby.SanctuaryCycleStartedAt = Clock.GetUtcNow();
                lobby.LastSanctuaryTickAt = null;
                lobby.ClearedFieldLocations.Clear();
                if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard)
                {
                    // Pulse Symbol 995=1 so DNF.exe sub_145e6ad50 stops its running local timer a0+0x24b8
                    // before PublishMichaelaWorldSnapshotR2Async restarts it cleanly from 981=0, 995=0.
                    await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(995, 1)], ct);
                }
            }

            if (!shouldFinish)
            {
                if (autoEnterHardLastShow &&
                    (lobby.Nodes.GetValueOrDefault(100) ?? lobby.Nodes.Values.FirstOrDefault()) is { } lastShowNode &&
                    Cn110MichaelaFieldR32.GetWorldData().TryGetStageProfile(lastShowNode.DungeonId) is { } lastShowProfile)
                {
                    lobby.CombatClearedAt = null;
                    lobby.ActiveLocationId = lastShowNode.LocId;
                    lobby.ActiveDungeonId = lastShowProfile.Id;
                    lobby.AstrolabeCombat = true;
                    lobby.LastShowStartedAt = Clock.GetUtcNow();
                    lastShowNode.PartySessionOffset.Clear();
                    // Publish Phase 5 snapshot + S2781(prev->100) + S571(prev, op=0) BEFORE EnterMichaelaLobby
                    // so DNF(1).exe sub_145e1d990 resolves loc=100 & 5P_LAST_SHOW instanceId on S16 enter.
                    var activeMembers = group.Members.Where(Current).ToArray();
                    var movedToLastShow = new List<(long CharId, int PrevLoc)>(activeMembers.Length);
                    var leftByDungeonP5 = new Dictionary<int, List<ushort>>();
                    foreach (var member in activeMembers)
                    {
                        var mc = member.Connection!;
                        if (mc.QuestAdventure?.Life is { Dead: true } deadLife)
                        {
                            await TrySend(mc, 0, 32, CharacterLifeCn115.State(checked((ushort)member.Character), alive: true, deadLife.X, deadLife.Y), ct);
                            mc.QuestAdventure.Life = deadLife with { Dead = false };
                        }
                        if (mc.QuestAdventure is { } prevSc && prevSc.MichaelaLobbyId == lobby.Id && prevSc.Profile.Id != lastShowProfile.Id)
                        {
                            int prevDgn = checked((int)prevSc.Profile.Id);
                            if (!leftByDungeonP5.TryGetValue(prevDgn, out var list))
                                leftByDungeonP5[prevDgn] = list = [];
                            list.Add(checked((ushort)member.Character));
                        }
                        int prev = lobby.MemberLocations.GetValueOrDefault(member.Character, 1);
                        lobby.MemberLocations[member.Character] = lastShowNode.LocId;
                        movedToLastShow.Add((member.Character, prev));
                    }
                    await PublishMichaelaWorldSnapshotR2Async(group, lobby, resetSymbols: false, ct);
                    await BroadcastMichaelaMemberLocationsR2Async(group, movedToLastShow, lastShowNode.LocId, ct);
                    foreach (var kv in leftByDungeonP5)
                        await BroadcastMichaelaParticipantOpR2Async(group, kv.Key, 0, kv.Value.ToArray(), ct);
                    foreach (var member in activeMembers)
                    {
                        var mc = member.Connection!;
                        lobby.FieldEntryGenerations[member.Character] = lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1;
                        if (await adventure!.EnterMichaelaLobby(mc, member.Account, member.Character, lobby.Id, lastShowProfile, ct))
                            lobby.FieldMembers.Add(member.Character);
                    }
                    await BroadcastMichaelaParticipantsR2Async(group, lobby, ct);
                    await BroadcastMichaelaRosterUpdateR2Async(group, lobby, ct);
                    Schedule(michaelaOnly: true);
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        $"Michaela Hard Phase 5 Last Show entered group={group.Key} dgn={lastShowProfile.Id}",
                        c.ConnectionId);
                    return;
                }

                int homeLoc = lobby.Mode == MichaelaMode.Single ? 0 : 1;
                var returned = new List<(long CharId, int PrevLoc)>();
                bool returnAllParties = phaseAdvanced || clearedNode?.ObjectIndex == 350 || lobby.Mode == MichaelaMode.Match;
                var leftByDungeon = new Dictionary<int, List<ushort>>();
                var enteredHomeChars = new List<ushort>();
                foreach (var member in group.Members.Where(Current))
                {
                    var mc = member.Connection!;
                    bool inClearedSquad = returnAllParties ||
                        mc == c ||
                        (clearedDungeonId.HasValue && mc.QuestAdventure?.Profile.Id == clearedDungeonId.Value) ||
                        (EffectiveMichaelaParty(group, member.Character) == clearingParty &&
                         mc.QuestAdventure != null && mc.QuestAdventure.Profile.Id != lobby.Home.Id);
                    if (!inClearedSquad) continue;

                    if (mc.QuestAdventure?.Life is { Dead: true } deadLife)
                    {
                        await TrySend(mc, 0, 32, CharacterLifeCn115.State(checked((ushort)member.Character), alive: true, deadLife.X, deadLife.Y), ct);
                        mc.QuestAdventure.Life = deadLife with { Dead = false };
                    }
                    if (mc.QuestAdventure is { } prevSc && prevSc.Profile.Id != lobby.Home.Id)
                    {
                        int prevDgn = checked((int)prevSc.Profile.Id);
                        if (!leftByDungeon.TryGetValue(prevDgn, out var list))
                            leftByDungeon[prevDgn] = list = [];
                        list.Add(checked((ushort)member.Character));
                    }
                    int prev = lobby.MemberLocations.GetValueOrDefault(member.Character, homeLoc);
                    lobby.MemberLocations[member.Character] = homeLoc;
                    returned.Add((member.Character, prev));
                    lobby.FieldEntryGenerations[member.Character] = lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1;
                    await adventure!.EnterMichaelaLobby(mc, member.Account, member.Character, lobby.Id, lobby.Home, ct);
                    if (mc.QuestAdventure?.Profile.Id == lobby.Home.Id)
                    {
                        lobby.FieldMembers.Remove(member.Character);
                        enteredHomeChars.Add(checked((ushort)member.Character));
                    }
                }
                foreach (var kv in leftByDungeon)
                    await BroadcastMichaelaParticipantOpR2Async(group, kv.Key, 0, kv.Value.ToArray(), ct);
                if (enteredHomeChars.Count > 0)
                    await BroadcastMichaelaParticipantOpR2Async(group, checked((int)lobby.Home.Id), 1, enteredHomeChars.ToArray(), ct);

                var nextActiveMember = group.Members.FirstOrDefault(m =>
                    Current(m) && m.Connection!.QuestAdventure is { } sc &&
                    sc.MichaelaLobbyId == lobby.Id && sc.Profile.Id != lobby.Home.Id);
                if (nextActiveMember != null)
                {
                    lobby.ActiveDungeonId = nextActiveMember.Connection!.QuestAdventure!.Profile.Id;
                    lobby.ActiveLocationId = lobby.MemberLocations.GetValueOrDefault(nextActiveMember.Character, homeLoc);
                    lobby.AstrolabeCombat = true;
                }
                else
                {
                    lobby.ActiveLocationId = null;
                    lobby.ActiveDungeonId = null;
                    lobby.AstrolabeCombat = false;
                }
                bool anyOtherClearedScenePending = group.Members.Any(m =>
                    Current(m) && m.Connection!.QuestAdventure is { Clear: true } sc &&
                    sc.MichaelaLobbyId == lobby.Id && sc.Profile.Id != lobby.Home.Id);
                if (!anyOtherClearedScenePending)
                    lobby.CombatClearedAt = null;
                if (anyOtherClearedScenePending || phaseAdvanced || lobby.IntrudePendingAt.HasValue)
                    Schedule(michaelaOnly: true);

                await BroadcastMichaelaMemberLocationsR2Async(group, returned, homeLoc, ct);
                await BroadcastMichaelaParticipantsR2Async(group, lobby, ct);
                await PublishMichaelaWorldSnapshotR2Async(group, lobby, resetSymbols: false, ct);
                log.Write(ProtocolLogLevel.Info, "RAID",
                    $"Michaela node cleared group={group.Key} mode={lobby.Mode} phase={lobby.Phase} phaseAdvanced={phaseAdvanced} totalClears={lobby.TotalClears}",
                    c.ConnectionId);
                return;
            }

            // Final clear: mark durable clear and run settlement (S2950/2951 + S588 + S574(4,0) + S587 + S574(6,0) + S2952(0) + S574(0xFF00))
            lobby.CombatClearedAt = null;
            lobby.ActiveLocationId = null;
            lobby.ActiveDungeonId = null;
            lobby.LastShowStartedAt = null;
            lobby.AstrolabeCombat = false;
            foreach (var member in group.Members.Where(Current))
            {
                var owner = new SpecialDungeonOwner(member.Account, member.Character);
                PartyRunStoreR1729?.AcknowledgePartyMemberR1725(
                    owner, lobby.Id, "cleared", BitConverter.GetBytes(lobby.TotalClears), [1]);
            }
            foreach (var member in group.Members.Where(Current))
            {
                await RetryMichaelaSingleResultR1732(member.Connection!, lobby.Id, ct);
            }
        }
        finally
        {
            lobby.PhaseTransitioning = false;
        }
    }
}
