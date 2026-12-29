#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Michaela Hard / Normal authoritative server-side mechanics engine.
/// Grounded in official CN 115 PVF (michaelaraid.hard.ctp / michaelaraid.hard.object.ctp /
/// michaelaraid.timer.ctp / michaelaraid.symbol.ctp) and unpacked DNF(1).exe handlers.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    public RaidSquadFriendlyOptions SquadFriendly { get; set; } = RaidSquadFriendlyOptions.Official;

    private static readonly int[] HardP3LockGroupA = [4, 21, 5, 22, 10];
    private static readonly int[] HardP3LockGroupB = [13, 23, 14, 24, 19];

    private int EffectiveMichaelaWipeSeconds(int officialSeconds) =>
        Math.Max(1, SquadFriendly.EffectiveWipeTimerSeconds(Math.Max(1, officialSeconds)));

    private int EffectiveMichaelaFailDrain(int officialAmount, bool isUnoccupiedPenalty, bool singleSquadBusyElsewhere)
    {
        int scaled = MichaelaHardRules.ScaleFailDrain(officialAmount, isUnoccupiedPenalty, singleSquadBusyElsewhere);
        return SquadFriendly.ScaleGaugePenaltyInt(scaled);
    }

    private void ApplyMichaelaFailDrain(Lobby31 lobby, int drainAmount, Dictionary<int, int>? dirtySymbols = null)
    {
        if (drainAmount <= 0)
            return;
        int floor = SquadFriendly.BlocksWipeFailure ? 1 : 0;
        lobby.FailGauge = Math.Max(floor, lobby.FailGauge - drainAmount);
        if (dirtySymbols != null)
            dirtySymbols[103] = lobby.FailGauge;
    }

    private void InitializeMichaelaPhaseRuntime(Lobby31 lobby, DateTimeOffset now, bool resetCoins = false)
    {
        if (lobby.Mode is not (MichaelaMode.Normal or MichaelaMode.Hard))
            return;

        var rules = MichaelaHardRules;
        lobby.LastRuntimeTickAt = now;
        lobby.NextNaturalFailDrainAt = now.AddSeconds(3);
        lobby.NextChainRefillAt = lobby.ChainsStock < 5
            ? now.AddSeconds(Math.Max(1, rules.ChainRefillSeconds))
            : null;
        lobby.AngryTimerOn = false;
        lobby.AngryUnoccupiedDueAt = null;
        lobby.UiMichaelaTimerAbort = 0;
        lobby.FailGuardFlag = false;
        lobby.DungeonRetryResetFlag = false;
        lobby.ConvergeActive = false;
        lobby.ConvergeStage = 0;
        lobby.ConvergeStageDueAt = null;
        lobby.ConvergeProgress = 0;
        lobby.PickedDemiGodActorId = 0;
        lobby.BattleValues = [0, 0, 0];
        lobby.ReservedLocationLocks.Clear();
        lobby.PartyPendingChainDestLoc.Clear();

        if (resetCoins || lobby.PhaseCoinsRemaining <= 0)
            lobby.PhaseCoinsRemaining = Math.Max(1, rules.PhaseCoinLimit);

        if (lobby.Mode == MichaelaMode.Hard)
        {
            if (lobby.Phase == 2)
            {
                // [SUMMON EFFECT] 2P_MICHAELA: red manual penalty 60s, unoccupied 30s, Apocalypse 0/10000
                if (lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 251 && !n.Removed) is { } m2)
                {
                    m2.ManualTimerIsRed = true;
                    m2.ManualTimerDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(rules.MichaelaRedSeconds));
                    m2.UnoccupiedPenaltyDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(30));
                }
                lobby.ApocalypseGauge = 0;
                lobby.ApocalypseActive = false;
                lobby.ApocalypsePenaltyEndAt = null;
                lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [261, 262]);
                lobby.AngryStartDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(rules.AngryStartSeconds));
                lobby.IntrudePendingAt = null;
                lobby.IntrudeLoadFallbackAt = null;
                lobby.IntrudeStarted = false;
                lobby.IntrudeCompleted = false;
                lobby.BlockTeleportFlag = false;
            }
            else if (lobby.Phase == 3)
            {
                // [MIN COIN REFILL] 12; [RESET MICHAELA BUFF] + 2 chains; Uriel/Raphael/Michael spawn LOCKED
                lobby.PhaseCoinsRemaining = Math.Max(lobby.PhaseCoinsRemaining, Math.Max(1, rules.PhaseCoinLimit));
                lobby.ChainsStock = 2;
                lobby.NextChainRefillAt = now.AddSeconds(Math.Max(1, rules.ChainRefillSeconds));
                lobby.AngryObjectIndex = 0;
                lobby.AngryStartDueAt = null;
                lobby.UiExecutionTarget = 0;
                lobby.IntrudeStarted = false;
                lobby.IntrudeCompleted = false;
                lobby.IntrudeFadeCleared = false;
                lobby.IntrudeStage = 0;
                lobby.IntrudeStageDueAt = null;
                lobby.IntrudeProgress = 0;
                lobby.IntrudeRemainSec = 38;
                lobby.IntrudeBoundMembers.Clear();
                lobby.BlockTeleportFlag = false;
                if (rules.EnforceGatekeeperLock)
                {
                    foreach (var gk in lobby.Nodes.Values.Where(n => n.ObjectIndex is 361 or 362 or 363 && !n.Removed))
                        gk.Blocked = true;
                }
                // [TIMER : INTER PHASE] [3 UI DELAY] before [START MICHAELA INTRUDE]
                // Official PVF is 1.0s; relaxed mode uses configurable delay + gentle C37 load grace to prevent 3P black-screen.
                if (rules.AutoIntrudeEnabled)
                {
                    double intrudeDelay = rules.EffectiveIntrudeDelaySeconds();
                    double intrudeGrace = rules.EffectiveIntrudeLoadGraceSeconds();
                    lobby.IntrudePendingAt = now.AddSeconds(intrudeDelay);
                    lobby.IntrudeLoadFallbackAt = now.AddSeconds(intrudeDelay + intrudeGrace);
                }
                else
                {
                    lobby.IntrudePendingAt = null;
                    lobby.IntrudeLoadFallbackAt = null;
                }
                if (!rules.AutoIntrudeEnabled)
                {
                    lobby.IntrudeCompleted = true;
                    lobby.IntrudeStage = 6;
                    lobby.IntrudeProgress = 6;
                    lobby.IntrudeRemainSec = 0;
                    StartMichaelaPhase3PostIntrudeRuntime(lobby, now);
                }
            }
            else if (lobby.Phase == 4)
            {
                // [4P_MICHAELA]: chains=1, TruthGauge=-7/250, DemiGod system + armed Converge
                // Verified against DNF.exe FUN_145e4e0b0: Symbol 960 in 1..6 blocks manual 「进入 Space」 on 4P_MICHAELA (0x28).
                // Keep ConvergeProgress=0 while at Home so squads can enter freely, then start stages 1..7 on entry.
                lobby.ChainsStock = 1;
                lobby.NextChainRefillAt = now.AddSeconds(Math.Max(1, rules.ChainRefillSeconds));
                lobby.AngryObjectIndex = 0;
                lobby.AngryStartDueAt = null;
                lobby.TruthGauge = -7;
                lobby.DemiGodSystemActive = true;
                lobby.BlockTeleportFlag = false;
                lobby.ConvergeActive = true;
                lobby.ConvergeStage = 0;
                lobby.ConvergeStageDueAt = null;
                lobby.ConvergeProgress = 0;
            }
            else if (lobby.Phase == 5)
            {
                lobby.FailGuardFlag = true;
                lobby.AngryObjectIndex = 0;
                lobby.AngryStartDueAt = null;
                lobby.BlockTeleportFlag = false;
            }
        }
        else if (lobby.Mode == MichaelaMode.Normal && lobby.Phase == 1)
        {
            // 1.1.0 Ch.1 #10/#13: 1P_REILLUMINED_NARTHEX 120s -> 300s penalty -> -3000 fail gauge.
            lobby.NarthexPenaltyActive = false;
            lobby.NarthexPenaltyEndAt = null;
            lobby.NarthexSwitchDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(120));
        }
        else if (lobby.Mode == MichaelaMode.Normal && lobby.Phase == 3)
        {
            // Official PVF (michaelaraid.normal.ctp):
            // [PHASE SHIFT FADE OUT] "[UI PHASE]" 3 500 triggers DNF(1).exe sub_145e17110 black-screen lock (a0+0x698=1),
            // which is ONLY cleared by sub_145e101b0 when Symbol 969 ([MICHAELA INTRUDE PROGRESS]) reaches 2 ([INCOMING]).
            // Normal Phase 3 runs the official [START MICHAELA INTRUDE] "3P_MICHAELA_INTRUDE" (100005149) sequence
            // (without Hard-only gatekeeper locks or [MICHAEL EXECUTION] _RESERVE conversion).
            lobby.PhaseCoinsRemaining = Math.Max(lobby.PhaseCoinsRemaining, Math.Max(16, rules.PhaseCoinLimit));
            lobby.NextChainRefillAt = lobby.ChainsStock < 5
                ? now.AddSeconds(Math.Max(1, rules.ChainRefillSeconds))
                : null;
            lobby.AngryObjectIndex = 0;
            lobby.AngryStartDueAt = null;
            lobby.UiExecutionTarget = 0;
            lobby.IntrudeStarted = false;
            lobby.IntrudeCompleted = false;
            lobby.IntrudeFadeCleared = false;
            lobby.IntrudeStage = 0;
            lobby.IntrudeStageDueAt = null;
            lobby.IntrudeProgress = 0;
            lobby.IntrudeRemainSec = 38;
            lobby.IntrudeBoundMembers.Clear();
            lobby.BlockTeleportFlag = false;
            if (rules.AutoIntrudeEnabled)
            {
                double intrudeDelay = rules.EffectiveIntrudeDelaySeconds();
                double intrudeGrace = rules.EffectiveIntrudeLoadGraceSeconds();
                lobby.IntrudePendingAt = now.AddSeconds(intrudeDelay);
                lobby.IntrudeLoadFallbackAt = now.AddSeconds(intrudeDelay + intrudeGrace);
            }
            else
            {
                lobby.IntrudePendingAt = null;
                lobby.IntrudeLoadFallbackAt = null;
                lobby.IntrudeCompleted = true;
                lobby.IntrudeStage = 6;
                lobby.IntrudeProgress = 6;
                lobby.IntrudeRemainSec = 0;
                lobby.SanctuaryCycleStartedAt = now;
                lobby.LastSanctuaryTickAt = null;
                lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);
            }
        }
        else if (lobby.Mode == MichaelaMode.Normal && lobby.Phase > 3)
        {
            lobby.IntrudeCompleted = true;
            lobby.IntrudeFadeCleared = true;
            lobby.IntrudeStage = 6;
            lobby.IntrudeProgress = 6;
            lobby.IntrudeRemainSec = 0;
            lobby.BlockTeleportFlag = false;
        }

        lobby.PhaseRuntimeInitialized = true;
    }

    private void StartMichaelaPhase3PostIntrudeRuntime(Lobby31 lobby, DateTimeOffset now)
    {
        var rules = MichaelaHardRules;
        if (lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 351 && !n.Removed) is { } m3)
        {
            m3.ManualTimerIsRed = true;
            m3.ManualTimerDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(rules.MichaelaRedSeconds));
            m3.UnoccupiedPenaltyDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(30));
        }
        lobby.SanctuaryCycleStartedAt = now;
        lobby.LastSanctuaryTickAt = null;
        lobby.BlockTeleportFlag = false;
        lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);
        lobby.AngryStartDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(rules.AngryStartSeconds));
        lobby.AngryTimerOn = false;
        lobby.AngryUnoccupiedDueAt = null;
    }

    private static int PickRandomAliveAngryTarget(Lobby31 lobby, int[] candidates)
    {
        var alive = candidates
            .Where(idx => lobby.Nodes.Values.Any(n => n.ObjectIndex == idx && !n.Removed && !n.IsReserveDummy))
            .ToArray();
        if (alive.Length == 0) return 0;
        return alive[Random.Shared.Next(alive.Length)];
    }

    private static bool IsMichaelaLocationLocked(Lobby31 lobby, int locId, DateTimeOffset now)
    {
        if (!lobby.LocationLocks.TryGetValue(locId, out var lk)) return false;
        if (lk.ExpiresAt.HasValue && now >= lk.ExpiresAt.Value)
        {
            lobby.LocationLocks.Remove(locId);
            return false;
        }
        return lk.Cell8State is 5 or 6;
    }

    private static bool IsNodeOccupiedByAnyMember(Cn115RaidDirectory.Snapshot group, Lobby31 lobby, MichaelaNodeState node)
    {
        if (node.Removed || node.IsReserveDummy) return false;
        foreach (var m in group.Members.Where(Current))
        {
            var sc = m.Connection!.QuestAdventure;
            if (sc != null && sc.MichaelaLobbyId == lobby.Id &&
                sc.Profile.Id == (uint)node.DungeonId &&
                lobby.MemberLocations.GetValueOrDefault(m.Character, 1) == node.LocId)
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsSingleSquadBusyElsewhere(Cn115RaidDirectory.Snapshot group, Lobby31 lobby, int nodeLocId)
    {
        var activeParties = group.Members
            .Where(Current)
            .Select(m => EffectiveMichaelaParty(group, m.Character))
            .Distinct()
            .ToArray();
        if (activeParties.Length > 1) return false;
        return group.Members.Any(m =>
            Current(m) &&
            m.Connection!.QuestAdventure is { } sc &&
            sc.MichaelaLobbyId == lobby.Id &&
            sc.Profile.Id != lobby.Home.Id &&
            lobby.MemberLocations.GetValueOrDefault(m.Character, 1) != nodeLocId);
    }

    private async Task BroadcastMichaelaTimerR2Async(
        Cn115RaidDirectory.Snapshot group,
        int mainType,
        int subType,
        DateTimeOffset now,
        int remainingSec,
        CancellationToken ct)
    {
        if (mainType == 3) return; // Never emit Kind=3 (OBJECT PENDING REMOVE), preserved per B01 parity contract.
        int clampedRemain = Math.Max(0, remainingSec);
        int deadline = clampedRemain > 0 ? checked((int)now.AddSeconds(clampedRemain).ToUnixTimeSeconds()) : 0;
        byte[] pkt = RaidWorldCn115.EncodeTimer(new RaidWorldCn115.TimerValue(mainType, subType, deadline, clampedRemain));
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, RaidWorldCn115.Timer, pkt, ct);
    }

    private async Task BroadcastMichaelaSymbolsR2Async(
        Cn115RaidDirectory.Snapshot group,
        IReadOnlyList<RaidWorldCn115.Symbol> symbols,
        CancellationToken ct)
    {
        if (symbols.Count == 0) return;
        byte[] pkt = RaidWorldCn115.EncodeSymbols(symbols, reset: false);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, RaidWorldCn115.Symbols, pkt, ct);
    }

    private async Task BroadcastMichaelaLocationsUpdateR2Async(
        Cn115RaidDirectory.Snapshot group,
        IReadOnlyList<MichaelaWorldCn115.Record2944> records,
        CancellationToken ct)
    {
        if (records.Count == 0) return;
        byte[] pkt = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Locations, records.Select(r => r.Encode()).ToArray());
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, MichaelaWorldCn115.Locations, pkt, ct);
    }

    private async Task BroadcastMichaelaChainStockR2Async(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        byte[] avail2948 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.BuffAvailability,
            [new MichaelaWorldCn115.BuffAvailability2948(4, 0, (byte)Math.Clamp(lobby.ChainsStock, 0, 255)).Encode()]);
        byte[] sym = RaidWorldCn115.EncodeSymbols([new RaidWorldCn115.Symbol(963, lobby.ChainsStock)], reset: false);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
        {
            await TrySend(mc, 0, MichaelaWorldCn115.BuffAvailability, avail2948, ct);
            await TrySend(mc, 0, RaidWorldCn115.Symbols, sym, ct);
        }
    }

    private async Task<bool> HandleMichaelaObjectNeutralizeAsync(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        byte[] plain,
        CancellationToken ct)
    {
        // Verified against DNF(1).exe sub_145e1ec30 / sub_145e1d890 (17B payload):
        // [+0] u8 (0), [+1..+4] u32 (0), [+5..+8] int32 groggyVal (0..100),
        // [+9..+12] uint32 groggyType, [+13..+16] uint32 objectIndex
        if (plain.Length < 17)
        {
            await TrySend(c, 1, InaeCn115.ObjectRigidity, [1], ct);
            return true;
        }
        int groggyVal = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(plain.AsSpan(5, 4)), 0, 100);
        uint groggyType = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(9, 4));
        uint objIndex = BinaryPrimitives.ReadUInt32LittleEndian(plain.AsSpan(13, 4));

        long actorId = c.Session.SelectedCharacterId ?? 0;
        // C2307 reports ResourceObjectIndex (sub_145e1ec30); do not fall back to InstanceId matching so
        // residual packets from a previous phase cannot collide with freshly spawned next-phase nodes.
        MichaelaNodeState? target = objIndex > 0
            ? lobby.Nodes.Values.FirstOrDefault(n => !n.Removed && !n.IsReserveDummy && !n.Blocked && n.ObjectIndex == (int)objIndex)
            : ResolveMichaelaCombatNodeR2(lobby, actorId, c.QuestAdventure, includeRemoved: false);
        if (target is { Blocked: true })
            target = null;

        if (target != null)
        {
            target.GroggyVal = groggyVal;
            target.GroggyType = groggyType;
            byte[] updated2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges,
                [EncodeMichaelaObjectHp2946(target, lobby.Mode == MichaelaMode.Single)]);
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, updated2946, ct);
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela C2307 neutralize synced group={group.Key} obj={target.ObjectType}({target.ObjectIndex}) groggy={groggyVal} type={groggyType}",
                c.ConnectionId);
        }
        await TrySend(c, 1, InaeCn115.ObjectRigidity, [1], ct);
        return true;
    }

    private async Task<bool> HandleMichaelaChainPullAsync(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        byte[] buffPlain,
        CancellationToken ct)
    {
        if (buffPlain.Length < 8)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela chain pull rejected (short payload len={buffPlain.Length}) group={group.Key}",
                c.ConnectionId);
            await TrySend(c, 1, 2468, [0], ct);
            return true;
        }
        int buffIndex = BinaryPrimitives.ReadInt32LittleEndian(buffPlain.AsSpan(0, 4));
        int targetArg = BinaryPrimitives.ReadInt32LittleEndian(buffPlain.AsSpan(4, 4));
        long actorId = c.Session.SelectedCharacterId!.Value;
        byte partyNo = EffectiveMichaelaParty(group, actorId);
        DateTimeOffset now = Clock.GetUtcNow();

        if (buffIndex != 0)
        {
            // Normal support buffs (1..4) preserve ack behavior
            await TrySend(c, 1, 2468, [1], ct);
            return true;
        }

        if (lobby.ChainsStock <= 0)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela chain pull rejected (no chains stock={lobby.ChainsStock}) group={group.Key} party={partyNo} targetArg={targetArg}",
                c.ConnectionId);
            await TrySend(c, 1, 2468, [0], ct);
            return true;
        }

        EnsureMichaelaPhaseNodesInitializedR2(lobby);
        // Official DNF(1).exe sub_145e44760 -> sub_145e12120 -> sub_147f1d8e0 + sub_145e72540:
        // Real CN115 client sends C2468 [i32 buffIndex=0, i32 objectTypeEnum] (0..51, e.g. 11=2P_MICHAELA,
        // 12=2P_URIEL, 19=3P_MICHAELA). Match ObjectTypeEnum first and NEVER fall back to LocId/InstanceId
        // for a known enum value (otherwise e.g. 11=2P_MICHAELA could collide with LocId=11 2P_RAGUEL).
        // Still allow ObjectIndex (>= 100, e.g. 251/261/351) for synthetic tools/tests.
        MichaelaNodeState? target = lobby.Nodes.Values.FirstOrDefault(n =>
            !n.Removed && !n.IsReserveDummy && n.ObjectTypeEnum >= 0 && n.ObjectTypeEnum == targetArg);
        if (target == null && !Cn110MichaelaFieldR32.IsKnownClientObjectTypeEnum(targetArg))
        {
            target = lobby.Nodes.Values.FirstOrDefault(n =>
                !n.Removed && !n.IsReserveDummy && n.ObjectIndex == targetArg)
                ?? lobby.Nodes.Values.FirstOrDefault(n =>
                    !n.Removed && !n.IsReserveDummy && (n.InstanceId == targetArg || n.LocId == targetArg));
        }

        // Legacy fallback: when no targetArg was supplied (targetArg <= 0), only consume stock and emit notice (backward compat)
        if (target == null && targetArg <= 0)
        {
            lobby.ChainsStock--;
            lobby.NextChainRefillAt ??= now.AddSeconds(Math.Max(1, MichaelaHardRules.ChainRefillSeconds));
            await BroadcastMichaelaChainStockR2Async(group, lobby, ct);
            byte[] noticeOnly = MichaelaWorldCn115.EncodeChainColorNotice1778(partyNo);
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, MichaelaWorldCn115.RaidNotice, noticeOnly, ct);
            await TrySend(c, 1, 2468, [1], ct);
            return true;
        }

        if (target == null || !target.ChainTargetable || target.Removed || target.IsReserveDummy)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela chain pull rejected (target invalid) group={group.Key} party={partyNo} targetArg={targetArg} resolved={target?.ObjectType ?? "null"}({target?.ObjectIndex ?? -1}) chainable={target?.ChainTargetable ?? false} removed={target?.Removed ?? true} reserve={target?.IsReserveDummy ?? false}",
                c.ConnectionId);
            await TrySend(c, 1, 2468, [0], ct);
            return true;
        }

        int oldLoc = target.LocId;
        int destLoc = ResolveChainDestinationLoc(lobby, actorId, partyNo, oldLoc, now);
        if (destLoc < 2 || destLoc == oldLoc ||
            IsMichaelaLocationLocked(lobby, destLoc, now) ||
            (lobby.Nodes.TryGetValue(destLoc, out var occupant) && !occupant.Removed))
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela chain pull rejected (invalid dest) group={group.Key} party={partyNo} obj={target.ObjectType}({target.ObjectIndex}) oldLoc={oldLoc} actorLoc={lobby.MemberLocations.GetValueOrDefault(actorId, -1)} destLoc={destLoc} locked={IsMichaelaLocationLocked(lobby, destLoc, now)}",
                c.ConnectionId);
            await TrySend(c, 1, 2468, [0], ct);
            return true;
        }

        // 1. If another squad is currently fighting target at oldLoc, emit S2945(NativeState=2) so their client
        //    interrupts boss AI and reports neutralize gauge via C2307, then cleanly return them to Home preserving damage!
        var displacedMembers = group.Members.Where(m =>
            Current(m) &&
            m.Connection!.QuestAdventure is { } sc &&
            sc.MichaelaLobbyId == lobby.Id &&
            sc.Profile.Id == (uint)target.DungeonId &&
            lobby.MemberLocations.GetValueOrDefault(m.Character, 1) == oldLoc).ToArray();

        if (displacedMembers.Length > 0)
        {
            byte[] interrupt2945 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
                [new MichaelaWorldCn115.RuntimeObject2945(target.InstanceId, 0, target.ObjectIndex, oldLoc, target.FaceImageIndex, 2).Encode()]);
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, interrupt2945, ct);

            var displacedMoves = new List<(long CharId, int PrevLoc)>();
            var displacedChars = new List<ushort>();
            var enteredHome = new List<ushort>();
            foreach (var member in displacedMembers)
            {
                var mc = member.Connection!;
                byte displacedParty = EffectiveMichaelaParty(group, member.Character);
                target.PartySessionOffset.Remove(displacedParty);
                displacedChars.Add(checked((ushort)member.Character));
                displacedMoves.Add((member.Character, oldLoc));
                lobby.MemberLocations[member.Character] = 1;
                lobby.FieldEntryGenerations[member.Character] = lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1;
                if (await adventure!.EnterMichaelaLobby(mc, member.Account, member.Character, lobby.Id, lobby.Home, ct))
                {
                    lobby.FieldMembers.Remove(member.Character);
                    enteredHome.Add(checked((ushort)member.Character));
                }
            }
            await BroadcastMichaelaParticipantOpR2Async(group, target.DungeonId, 0, displacedChars.ToArray(), ct);
            if (enteredHome.Count > 0)
                await BroadcastMichaelaParticipantOpR2Async(group, checked((int)lobby.Home.Id), 1, enteredHome.ToArray(), ct);
            await BroadcastMichaelaMemberLocationsR2Async(group, displacedMoves, 1, ct);
        }

        // 2. Relocate node to destLoc, allocate new InstanceId, and lock oldLoc for 240s (SET LOCATION LOCK CHAIN OUT)
        int oldInstanceId = target.InstanceId;
        lobby.Nodes.Remove(oldLoc);
        target.LocId = destLoc;
        target.InstanceId = lobby.NextObjectInstanceId++;
        lobby.Nodes[destLoc] = target;
        lobby.ClearedFieldLocations.Remove(destLoc);
        lobby.PartyPendingChainDestLoc.Remove(partyNo);

        int lockSec = Math.Max(1, MichaelaHardRules.ChainOutLocationLockSeconds);
        DateTimeOffset lockUntil = now.AddSeconds(lockSec);
        lobby.LocationLocks[oldLoc] = new MichaelaLocationLock(Cell8State: 5, ExpiresAt: lockUntil, TotalDurationSeconds: lockSec);

        // 3. Consume 1 chain stock and ensure 150s auto-refill timer is running
        lobby.ChainsStock--;
        int refillSec = Math.Max(1, MichaelaHardRules.ChainRefillSeconds);
        if (lobby.ChainsStock < 5 && !lobby.NextChainRefillAt.HasValue)
        {
            lobby.NextChainRefillAt = now.AddSeconds(refillSec);
            await BroadcastMichaelaTimerR2Async(group, 2, 1, now, refillSec, ct);
        }

        // 4. Pulling 2P_MICHAELA(251) or 3P_MICHAELA(351) resets its Red/Blue timer back to Blue (210s)!
        if (target.ObjectIndex is 251 or 351)
        {
            int subType = target.ObjectIndex == 251 ? 11 : 12;
            int blueSec = Math.Max(1, MichaelaHardRules.MichaelaBlueSeconds);
            target.ManualTimerIsRed = false;
            target.ManualTimerDueAt = now.AddSeconds(blueSec);
            await BroadcastMichaelaTimerR2Async(group, 10, subType, now, 0, ct);
            await BroadcastMichaelaTimerR2Async(group, 9, subType, now, blueSec, ct);
        }

        // 5. Broadcast authoritative S2945(Op=1 old) -> S2945(Op=0 new) -> S2944(old lock + new active) -> S2946 -> S2947 -> S2948/S570/S1778
        byte[] removeOld2945 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
            [new MichaelaWorldCn115.RuntimeObject2945(oldInstanceId, 1, -1, oldLoc, -1, 0).Encode()]);
        byte[] placeNew2945 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
            [EncodeMichaelaObject2945(target, 0, lobby.Mode)]);
        byte[] hp2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges,
            [EncodeMichaelaObjectHp2946(target, lobby.Mode == MichaelaMode.Single)]);
        byte[] buffs2947 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectBuffs,
            [EncodeMichaelaObjectBuffs2947(target, lobby.Mode)]);
        byte[] chain1778 = MichaelaWorldCn115.EncodeChainColorNotice1778(partyNo);

        var locUpdates = new[]
        {
            new MichaelaWorldCn115.Record2944(oldLoc, -1, 5, lockUntil.ToUnixTimeSeconds(), lockSec, 0),
            new MichaelaWorldCn115.Record2944(destLoc, target.InstanceId, 4, 0, 0, 0),
        };
        byte[] locs2944 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Locations, locUpdates.Select(r => r.Encode()).ToArray());

        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
        {
            await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, removeOld2945, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, placeNew2945, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.Locations, locs2944, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, hp2946, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectBuffs, buffs2947, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.RaidNotice, chain1778, ct);
        }
        await BroadcastMichaelaChainStockR2Async(group, lobby, ct);
        // Ack C2468 BEFORE transitioning the pulling squad out of 100005125 into bossProfile
        // (mirrors C2367 order so client closes the RPC cleanly prior to N3 scene switch).
        await TrySend(c, 1, 2468, [1], ct);

        // 6. If the pulling squad is already standing on the empty field tile destLoc (100005125),
        //    seamlessly transition them into target.DungeonId to begin combat immediately!
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        var pullingSquadAtDest = group.Members.Where(m =>
            Current(m) &&
            EffectiveMichaelaParty(group, m.Character) == partyNo &&
            lobby.MemberLocations.GetValueOrDefault(m.Character, 1) == destLoc &&
            m.Connection!.QuestAdventure is { } sc &&
            sc.MichaelaLobbyId == lobby.Id &&
            sc.Profile.Id == (uint)worldData.FieldDungeonId).ToArray();

        if (pullingSquadAtDest.Length > 0 && worldData.TryGetStageProfile(target.DungeonId) is { } bossProfile)
        {
            target.PartySessionOffset.Remove(partyNo);
            lobby.ActiveLocationId = destLoc;
            lobby.ActiveDungeonId = bossProfile.Id;
            lobby.AstrolabeCombat = true;
            lobby.CombatClearedAt = null;
            var leftFieldChars = pullingSquadAtDest.Select(m => checked((ushort)m.Character)).ToArray();
            await BroadcastMichaelaParticipantOpR2Async(group, worldData.FieldDungeonId, 0, leftFieldChars, ct);
            var enteredBossChars = new List<ushort>();
            foreach (var member in pullingSquadAtDest)
            {
                var mc = member.Connection!;
                lobby.FieldEntryGenerations[member.Character] = lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1;
                if (await adventure!.EnterMichaelaLobby(mc, member.Account, member.Character, lobby.Id, bossProfile, ct))
                {
                    lobby.VisitedField = true;
                    lobby.MenuOwners.Remove(mc.ConnectionId);
                    lobby.FieldMembers.Add(member.Character);
                    enteredBossChars.Add(checked((ushort)member.Character));
                }
            }
            if (enteredBossChars.Count > 0)
            {
                await BroadcastMichaelaParticipantOpR2Async(group, target.DungeonId, 1, enteredBossChars.ToArray(), ct);
                await BroadcastMichaelaEngagedEventR2Async(group, lobby, target, partyNo, ct);
                await TryActivateArmedConvergeOnBossEntryAsync(group, lobby, target, now, ct);
            }
        }

        await BroadcastMichaelaRosterUpdateR2Async(group, lobby, ct);
        Schedule(michaelaOnly: true);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela chain pull group={group.Key} party={partyNo} arg={targetArg} obj={target.ObjectType}({target.ObjectIndex},enum={target.ObjectTypeEnum}) {oldLoc}->{destLoc} chainsLeft={lobby.ChainsStock} oldLocLocked={lockSec}s",
            c.ConnectionId);
        return true;
    }

    private int ResolveChainDestinationLoc(Lobby31 lobby, long actorId, byte partyNo, int oldLoc, DateTimeOffset now)
    {
        bool ValidDest(int candidate) =>
            candidate >= 2 && candidate <= 28 && candidate != oldLoc &&
            !IsMichaelaLocationLocked(lobby, candidate, now) &&
            (!lobby.Nodes.TryGetValue(candidate, out var n) || n.Removed);

        if (lobby.MemberLocations.TryGetValue(actorId, out int curLoc) && ValidDest(curLoc))
            return curLoc;
        if (lobby.PartyPendingChainDestLoc.TryGetValue(partyNo, out int cmdLoc) && ValidDest(cmdLoc))
            return cmdLoc;
        foreach (int cleared in lobby.ClearedFieldLocations)
            if (ValidDest(cleared)) return cleared;
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        foreach (var loc in worldData.LocationsFor(lobby.Mode))
        {
            if (loc.DungeonIndex > 0 && (loc.ApplyPhases.Length == 0 || loc.ApplyPhases.Contains(lobby.Phase)) && ValidDest(loc.LocId))
                return loc.LocId;
        }
        return -1;
    }

    private async Task TickMichaelaHardRuntimeAsync(
        uint key,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.Mode is not (MichaelaMode.Normal or MichaelaMode.Hard) ||
            !lobby.WorldStartedAt.HasValue || lobby.PhaseTransitioning || lobby.Failed)
            return;

        if (!lobby.PhaseRuntimeInitialized)
            InitializeMichaelaPhaseRuntime(lobby, lobby.WorldStartedAt.Value, resetCoins: true);

        var rules = MichaelaHardRules;
        var dirtySymbols = new Dictionary<int, int>();

        // 1. Prune expired location locks and broadcast unlocked S2944 tiles
        if (lobby.LocationLocks.Count > 0)
        {
            var expiredLocs = lobby.LocationLocks
                .Where(kv => kv.Value.ExpiresAt.HasValue && now >= kv.Value.ExpiresAt.Value)
                .Select(kv => kv.Key)
                .ToArray();
            if (expiredLocs.Length > 0)
            {
                var unlockedRows = new List<MichaelaWorldCn115.Record2944>(expiredLocs.Length);
                foreach (int locId in expiredLocs)
                {
                    lobby.LocationLocks.Remove(locId);
                    bool hasNode = lobby.Nodes.TryGetValue(locId, out var node) && !node.Removed;
                    unlockedRows.Add(new MichaelaWorldCn115.Record2944(
                        locId,
                        hasNode ? node!.InstanceId : -1,
                        hasNode ? 4 : 0,
                        0,
                        0,
                        lobby.ClearedFieldLocations.Contains(locId) ? (byte)1 : (byte)0));
                }
                await BroadcastMichaelaLocationsUpdateR2Async(group, unlockedRows, ct);
            }
        }

        // 2. Auto-refill chains_of_precepts (+1 every 150s, cap 5)
        if (lobby.ChainsStock < 5)
        {
            int refillSec = Math.Max(1, rules.ChainRefillSeconds);
            lobby.NextChainRefillAt ??= now.AddSeconds(refillSec);
            if (now >= lobby.NextChainRefillAt.Value)
            {
                int gained = 0;
                while (lobby.ChainsStock < 5 && lobby.NextChainRefillAt is { } refillAt && now >= refillAt)
                {
                    lobby.ChainsStock++;
                    gained++;
                    lobby.NextChainRefillAt = lobby.ChainsStock < 5
                        ? refillAt.AddSeconds(refillSec)
                        : null;
                }
                if (gained > 0)
                {
                    await BroadcastMichaelaChainStockR2Async(group, lobby, ct);
                    if (lobby.NextChainRefillAt.HasValue)
                        await BroadcastMichaelaTimerR2Async(group, 2, 1, now, (int)Math.Ceiling((lobby.NextChainRefillAt.Value - now).TotalSeconds), ct);
                }
            }
        }
        else
        {
            lobby.NextChainRefillAt = null;
        }

        // 3. Normal & Hard Phase 3 Intrude pending trigger ([TIMER : INTER PHASE] [3 UI DELAY] 1s) & stage progression
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard && lobby.Phase == 3)
        {
            if (lobby.IntrudePendingAt.HasValue && !lobby.IntrudeStarted && !lobby.IntrudeCompleted &&
                now >= lobby.IntrudePendingAt.Value)
            {
                // Only auto-start Intrude if members are still at Home (preserves B03 fast-clear where player jumped directly into loc 2)
                bool anyInNonIntrudeCombat = group.Members.Any(m =>
                    Current(m) && m.Connection!.QuestAdventure is { } sc &&
                    sc.MichaelaLobbyId == lobby.Id && sc.Profile.Id != lobby.Home.Id && sc.Profile.Id != 100005149u);
                if (anyInNonIntrudeCombat)
                {
                    lobby.IntrudePendingAt = null;
                    lobby.IntrudeLoadFallbackAt = null;
                    lobby.IntrudeCompleted = true;
                    lobby.IntrudeStage = 6;
                    lobby.IntrudeProgress = 6;
                    lobby.IntrudeRemainSec = 0;
                    lobby.IntrudeStageDueAt = null;
                    lobby.BlockTeleportFlag = false;
                    if (!lobby.IntrudeFadeCleared)
                    {
                        lobby.IntrudeFadeCleared = true;
                        await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, 2)], ct);
                    }
                    dirtySymbols[969] = 6;
                    dirtySymbols[968] = 0;
                    dirtySymbols[976] = 0;
                    if (lobby.Mode == MichaelaMode.Hard)
                    {
                        StartMichaelaPhase3PostIntrudeRuntime(lobby, now);
                    }
                    else
                    {
                        lobby.SanctuaryCycleStartedAt = now;
                        lobby.LastSanctuaryTickAt = null;
                        lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);
                        if (lobby.AngryObjectIndex > 0)
                            dirtySymbols[390] = lobby.AngryObjectIndex;
                    }
                }
                else
                {
                    bool allHomeClientsLoaded = group.Members
                        .Where(Current)
                        .All(m => m.Connection!.QuestAdventure is not { } sc
                            || sc.MichaelaLobbyId != lobby.Id
                            || sc.Profile.Id != lobby.Home.Id
                            || sc.Loaded);
                    bool graceTimedOut = !lobby.IntrudeLoadFallbackAt.HasValue || now >= lobby.IntrudeLoadFallbackAt.Value;
                    if (allHomeClientsLoaded || graceTimedOut)
                    {
                        await StartMichaelaIntrudeAsync(group, lobby, now, ct);
                        return;
                    }
                }
            }
            else if (lobby.IntrudeStarted && !lobby.IntrudeCompleted)
            {
                // If 3P_MICHAELA_INTRUDE was already cleared via C2305/C39 and a member is still inside
                // waiting for the 2s exit delay, wait for AdvanceMichaelaClearedCombatR2Async to run.
                // Otherwise (e.g. everyone retreated to Home/Town before the 2s delay), finish Intrude cleanly
                // so BlockTeleportFlag and Symbol 969 never deadlock the raid.
                MichaelaNodeState? intrudeNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 350);
                bool intrudeNodeStillAlive = intrudeNode != null && !intrudeNode.Removed;
                if (intrudeNodeStillAlive && lobby.IntrudeStageDueAt.HasValue)
                {
                    await TickMichaelaIntrudeStageAsync(group, lobby, now, ct);
                }
                else if (!intrudeNodeStillAlive)
                {
                    uint intrudeDungeonId = (uint)(intrudeNode?.DungeonId ?? 100005149);
                    bool awaitingClearExit = lobby.AstrolabeCombat &&
                        lobby.CombatClearedAt is { } clearedAt &&
                        now - clearedAt < TimeSpan.FromSeconds(2) &&
                        group.Members.Any(m =>
                            Current(m) &&
                            m.Connection!.QuestAdventure is { } sc &&
                            sc.MichaelaLobbyId == lobby.Id &&
                            sc.Profile.Id == intrudeDungeonId);
                    if (!awaitingClearExit)
                    {
                        await CompleteMichaelaIntrudeSafelyAsync(group, lobby, intrudeNode, now, ct);
                    }
                }
                return;
            }
        }

        // Compute elapsed whole seconds since last runtime tick (for +5/s Apocalypse & +1/s Truth)
        int elapsedSeconds = lobby.LastRuntimeTickAt.HasValue
            ? Math.Max(0, (int)(now - lobby.LastRuntimeTickAt.Value).TotalSeconds)
            : 0;
        if (elapsedSeconds > 0)
            lobby.LastRuntimeTickAt = lobby.LastRuntimeTickAt!.Value.AddSeconds(elapsedSeconds);

        // 4. Natural fail gauge drain (-10 every 3s in Hard P2/P3/P4)
        // 4a. Normal P1 Reillumined Narthex (171): 120s without switching -> 300s penalty -> -3000 fail gauge (1.1.0 Ch.1 #10/#13)
        if (lobby.Mode == MichaelaMode.Normal && lobby.Phase == 1 &&
            lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 171 && !n.Removed) is { } narthex171)
        {
            if (!lobby.NarthexPenaltyActive)
            {
                lobby.NarthexSwitchDueAt ??= now.AddSeconds(EffectiveMichaelaWipeSeconds(120));
                if (now >= lobby.NarthexSwitchDueAt.Value)
                {
                    int penaltySec = EffectiveMichaelaWipeSeconds(300);
                    lobby.NarthexPenaltyActive = true;
                    lobby.NarthexPenaltyEndAt = now.AddSeconds(penaltySec);
                    await BroadcastMichaelaTimerR2Async(group, 10, 171, now, penaltySec, ct);
                }
            }
            else if (lobby.NarthexPenaltyEndAt.HasValue && now >= lobby.NarthexPenaltyEndAt.Value)
            {
                int drain = EffectiveMichaelaFailDrain(3000, isUnoccupiedPenalty: false, singleSquadBusyElsewhere: false);
                ApplyMichaelaFailDrain(lobby, drain, dirtySymbols);
                lobby.NarthexPenaltyActive = false;
                lobby.NarthexPenaltyEndAt = null;
                lobby.NarthexSwitchDueAt = now.AddSeconds(EffectiveMichaelaWipeSeconds(120));
                SaveMichaelaRuntimeCheckpoint(lobby);
            }
        }
        if (lobby.Mode == MichaelaMode.Hard && lobby.Phase is 2 or 3 or 4)
        {
            lobby.NextNaturalFailDrainAt ??= now.AddSeconds(3);
            if (now >= lobby.NextNaturalFailDrainAt.Value)
            {
                int ticks = 0;
                while (now >= lobby.NextNaturalFailDrainAt.Value && ticks < 200)
                {
                    lobby.NextNaturalFailDrainAt = lobby.NextNaturalFailDrainAt.Value.AddSeconds(3);
                    ticks++;
                }
                int drainPerTick = EffectiveMichaelaFailDrain(10, isUnoccupiedPenalty: false, singleSquadBusyElsewhere: false);
                if (drainPerTick > 0 && ticks > 0)
                {
                    ApplyMichaelaFailDrain(lobby, drainPerTick * ticks, dirtySymbols);
                }
            }
        }

        // 5. Hard P2/P3 boss timers (Blue 210s -> Red 60s -> -1500 & Unoccupied 30s -> -450 + HP recovery)
        if (lobby.Mode == MichaelaMode.Hard && lobby.Phase is 2 or 3)
        {
            int bossObjIdx = lobby.Phase == 2 ? 251 : 351;
            int manualSub = lobby.Phase == 2 ? 11 : 12;
            int unoccSub = lobby.Phase == 2 ? 21 : 31;
            long recoverHp = lobby.Phase == 2 ? 500 : 100;
            var bossNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == bossObjIdx && !n.Removed);
            if (bossNode != null)
            {
                // 5a. Blue <-> Red manual timer
                if (bossNode.ManualTimerDueAt.HasValue && now >= bossNode.ManualTimerDueAt.Value)
                {
                    if (!bossNode.ManualTimerIsRed)
                    {
                        // Blue (210s) -> Red (60s)
                        int redSec = EffectiveMichaelaWipeSeconds(rules.MichaelaRedSeconds);
                        bossNode.ManualTimerIsRed = true;
                        bossNode.ManualTimerDueAt = now.AddSeconds(redSec);
                        await BroadcastMichaelaTimerR2Async(group, 10, manualSub, now, redSec, ct);

                        // Hard P3: APPLY RESERVED LOCATION LOCK (210s) + RESERVE LOCATION LOCK RANDOM (Group A + Group B)
                        if (lobby.Phase == 3 && !lobby.ConvergeActive)
                        {
                            await ApplyAndReserveHardP3LocationLocksAsync(group, lobby, now, ct);
                        }
                    }
                    else
                    {
                        // Red (60s) expired -> -1500 Fail Gauge (scaled in squad-friendly mode), UI abort pulse 2->0, restart Blue (210s)
                        int blueSec = EffectiveMichaelaWipeSeconds(rules.MichaelaBlueSeconds);
                        int redPenalty = SquadFriendly.ScaleGaugePenaltyInt(1500);
                        ApplyMichaelaFailDrain(lobby, redPenalty, dirtySymbols);
                        await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(959, 2)], ct);
                        await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(959, 0)], ct);
                        bossNode.ManualTimerIsRed = false;
                        bossNode.ManualTimerDueAt = now.AddSeconds(blueSec);
                        await BroadcastMichaelaTimerR2Async(group, 9, manualSub, now, blueSec, ct);
                    }
                }

                // 5b. Unoccupied boss penalty (every 30s when nobody is inside boss room)
                int unoccInterval = EffectiveMichaelaWipeSeconds(30);
                bool bossOccupied = IsNodeOccupiedByAnyMember(group, lobby, bossNode);
                if (bossOccupied)
                {
                    bossNode.UnoccupiedPenaltyDueAt = now.AddSeconds(unoccInterval);
                }
                else if (bossNode.UnoccupiedPenaltyDueAt.HasValue && now >= bossNode.UnoccupiedPenaltyDueAt.Value)
                {
                    int hits = 0;
                    while (now >= bossNode.UnoccupiedPenaltyDueAt.Value && hits < 40)
                    {
                        bossNode.UnoccupiedPenaltyDueAt = bossNode.UnoccupiedPenaltyDueAt.Value.AddSeconds(unoccInterval);
                        hits++;
                    }
                    bool busyElsewhere = IsSingleSquadBusyElsewhere(group, lobby, bossNode.LocId);
                    int drain = EffectiveMichaelaFailDrain(450, isUnoccupiedPenalty: true, singleSquadBusyElsewhere: busyElsewhere);
                    ApplyMichaelaFailDrain(lobby, drain * hits, dirtySymbols);
                    bossNode.RecoverHp(recoverHp * hits);
                    byte[] hp2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges, [EncodeMichaelaObjectHp2946(bossNode)]);
                    foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                        await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, hp2946, ct);
                    await BroadcastMichaelaTimerR2Async(group, 13, unoccSub, now, unoccInterval, ct);
                }
            }

            // 5c. Angry gatekeeper startup (90s) & unoccupied penalty (every 30s -> -450 + Burst/Loss +1)
            if (lobby.AngryObjectIndex > 0)
            {
                var angryNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == lobby.AngryObjectIndex && !n.Removed && !n.IsReserveDummy);
                if (angryNode == null)
                {
                    int[] pair = lobby.Phase == 2 ? [261, 262] : [361, 362];
                    lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, pair);
                    dirtySymbols[lobby.Phase == 2 ? 290 : 390] = lobby.AngryObjectIndex;
                    angryNode = lobby.AngryObjectIndex > 0
                        ? lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == lobby.AngryObjectIndex && !n.Removed)
                        : null;
                }
                if (angryNode != null)
                {
                    int angryInterval = EffectiveMichaelaWipeSeconds(30);
                    if (!lobby.AngryTimerOn && lobby.AngryStartDueAt.HasValue && now >= lobby.AngryStartDueAt.Value)
                    {
                        lobby.AngryTimerOn = true;
                        lobby.AngryUnoccupiedDueAt = now.AddSeconds(angryInterval);
                        dirtySymbols[191] = 1;
                        await BroadcastMichaelaTimerR2Async(group, 16, lobby.Phase, now, angryInterval, ct);
                    }
                    else if (lobby.AngryTimerOn)
                    {
                        bool angryOccupied = IsNodeOccupiedByAnyMember(group, lobby, angryNode);
                        if (angryOccupied)
                        {
                            lobby.AngryUnoccupiedDueAt = now.AddSeconds(angryInterval);
                        }
                        else if (lobby.AngryUnoccupiedDueAt.HasValue && now >= lobby.AngryUnoccupiedDueAt.Value)
                        {
                            int hits = 0;
                            while (now >= lobby.AngryUnoccupiedDueAt.Value && hits < 40)
                            {
                                lobby.AngryUnoccupiedDueAt = lobby.AngryUnoccupiedDueAt.Value.AddSeconds(angryInterval);
                                hits++;
                            }
                            bool busyElsewhere = IsSingleSquadBusyElsewhere(group, lobby, angryNode.LocId);
                            int drain = EffectiveMichaelaFailDrain(450, isUnoccupiedPenalty: true, singleSquadBusyElsewhere: busyElsewhere);
                            ApplyMichaelaFailDrain(lobby, drain * hits, dirtySymbols);
                            // Uriel (261/361) adds Burst Count (943..945); Raphael (262/362) adds Loss Count (940..942)
                            bool isUriel = angryNode.ObjectIndex is 261 or 361;
                            for (int p = 0; p < 3; p++)
                            {
                                if (isUriel)
                                {
                                    lobby.BurstCounts[p] += hits;
                                    dirtySymbols[943 + p] = lobby.BurstCounts[p];
                                }
                                else
                                {
                                    lobby.LossCounts[p] += hits;
                                    dirtySymbols[940 + p] = lobby.LossCounts[p];
                                }
                            }
                            await BroadcastMichaelaTimerR2Async(group, 16, lobby.Phase, now, angryInterval, ct);
                        }
                    }
                }
            }
        }

        // 6. Hard P2 Apocalypse / Sun Gauge (+5/s -> 10000 -> 60s penalty -> reset)
        if (lobby.Mode == MichaelaMode.Hard && lobby.Phase == 2 && elapsedSeconds > 0)
        {
            if (lobby.ApocalypseActive)
            {
                if (lobby.ApocalypsePenaltyEndAt.HasValue && now >= lobby.ApocalypsePenaltyEndAt.Value)
                {
                    lobby.ApocalypseActive = false;
                    lobby.ApocalypseGauge = 0;
                    lobby.ApocalypsePenaltyEndAt = null;
                    dirtySymbols[920] = 0;
                    dirtySymbols[922] = 0;
                }
            }
            else if (lobby.Nodes.Values.Any(n => n.ObjectIndex == 251 && !n.Removed))
            {
                lobby.ApocalypseGauge = Math.Min(10000, lobby.ApocalypseGauge + elapsedSeconds * 5);
                dirtySymbols[920] = lobby.ApocalypseGauge;
                if (lobby.ApocalypseGauge >= 10000)
                {
                    lobby.ApocalypseActive = true;
                    lobby.ApocalypsePenaltyEndAt = now.AddSeconds(60);
                    dirtySymbols[922] = 1;
                    await BroadcastMichaelaTimerR2Async(group, 25, 1, now, 60, ct);
                }
            }
        }

        // 7. Hard P3 _RESERVE -> Black Moon sweep -> 240s Revive -> 50% HP _REVIVE & _REVIVE unoccupied penalty
        if (lobby.Mode == MichaelaMode.Hard && lobby.Phase == 3 && !lobby.ConvergeActive)
        {
            await TickHardP3ReserveAndReviveAsync(group, lobby, now, dirtySymbols, ct);
        }

        // 8. Hard P3/P4 Converge stages & P4 Truth Gauge (+1/s -> 250)
        if (lobby.Mode == MichaelaMode.Hard && lobby.Phase == 4 && elapsedSeconds > 0)
        {
            if (lobby.TruthGauge < 250)
            {
                lobby.TruthGauge = Math.Min(250, lobby.TruthGauge + elapsedSeconds);
                dirtySymbols[925] = lobby.TruthGauge;
            }
        }
        if (lobby.Mode == MichaelaMode.Hard && lobby.ConvergeActive && lobby.ConvergeStageDueAt.HasValue && now >= lobby.ConvergeStageDueAt.Value)
        {
            await AdvanceMichaelaConvergeStageAsync(group, lobby, now, dirtySymbols, ct);
        }

        // Flush dirty symbol updates
        if (dirtySymbols.Count > 0)
        {
            await BroadcastMichaelaSymbolsR2Async(group,
                dirtySymbols.Select(kv => new RaidWorldCn115.Symbol(kv.Key, kv.Value)).ToArray(), ct);
        }

        // 9. Raid Failure check: [IF] FAIL_GUARD_FLAG==0 && RAID_FAIL_GAUGE<=0 && PHASE>0 -> [FAIL PHASE]
        if (!SquadFriendly.BlocksWipeFailure && !lobby.FailGuardFlag && lobby.FailGauge <= 0 && lobby.Phase > 0 && !lobby.Failed)
        {
            await FailMichaelaRaidAsync(key, group, lobby, ct);
        }
    }

    private async Task ApplyAndReserveHardP3LocationLocksAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var locUpdates = new List<MichaelaWorldCn115.Record2944>();
        DateTimeOffset lockUntil = now.AddSeconds(210);
        foreach (int locId in lobby.ReservedLocationLocks)
        {
            if (!lobby.Nodes.TryGetValue(locId, out var existing) || existing.Removed)
            {
                lobby.LocationLocks[locId] = new MichaelaLocationLock(Cell8State: 5, ExpiresAt: lockUntil, TotalDurationSeconds: 210);
                locUpdates.Add(new MichaelaWorldCn115.Record2944(locId, -1, 5, lockUntil.ToUnixTimeSeconds(), 210, 0));
            }
        }
        lobby.ReservedLocationLocks.Clear();

        void PickReserve(int[] pool)
        {
            var avail = pool.Where(id => !IsMichaelaLocationLocked(lobby, id, now)).ToArray();
            if (avail.Length > 0)
                lobby.ReservedLocationLocks.Add(avail[Random.Shared.Next(avail.Length)]);
        }
        PickReserve(HardP3LockGroupA);
        PickReserve(HardP3LockGroupB);

        if (locUpdates.Count > 0)
            await BroadcastMichaelaLocationsUpdateR2Async(group, locUpdates, ct);
    }

    private async Task StartMichaelaIntrudeAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var intrudeNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 350 && !n.Removed);
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        var intrudeProfile = intrudeNode != null ? worldData.TryGetStageProfile(intrudeNode.DungeonId) : null;
        lobby.IntrudePendingAt = null;
        lobby.IntrudeLoadFallbackAt = null;
        if (intrudeNode == null || intrudeProfile == null)
        {
            lobby.IntrudeCompleted = true;
            lobby.IntrudeStage = 6;
            lobby.IntrudeProgress = 6;
            lobby.IntrudeRemainSec = 0;
            lobby.IntrudeStageDueAt = null;
            lobby.BlockTeleportFlag = false;
            if (lobby.Mode == MichaelaMode.Hard)
                StartMichaelaPhase3PostIntrudeRuntime(lobby, now);
            else
            {
                lobby.SanctuaryCycleStartedAt = now;
                lobby.LastSanctuaryTickAt = null;
                lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);
            }
            if (!lobby.IntrudeFadeCleared)
            {
                lobby.IntrudeFadeCleared = true;
                await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, 2)], ct);
            }
            await BroadcastMichaelaSymbolsR2Async(group,
                [
                    new RaidWorldCn115.Symbol(969, 6),
                    new RaidWorldCn115.Symbol(968, 0),
                    new RaidWorldCn115.Symbol(976, 0),
                ], ct);
            return;
        }

        lobby.IntrudeStarted = true;
        lobby.IntrudeStage = 1; // Loading 5s
        lobby.IntrudeStageDueAt = now.AddSeconds(5);
        lobby.IntrudeProgress = 1;
        lobby.IntrudeRemainSec = 38;
        lobby.BlockTeleportFlag = true;
        lobby.SanctuaryStopped = true;
        lobby.SanctuaryCycleStartedAt = now;
        lobby.LastSanctuaryTickAt = null;
        lobby.ActiveLocationId = intrudeNode.LocId;
        lobby.ActiveDungeonId = intrudeProfile.Id;
        lobby.AstrolabeCombat = true;
        lobby.CombatClearedAt = null;

        await BroadcastMichaelaSymbolsR2Async(group,
            [
                new RaidWorldCn115.Symbol(976, 1),
                new RaidWorldCn115.Symbol(969, lobby.IntrudeProgress),
                new RaidWorldCn115.Symbol(968, lobby.IntrudeRemainSec),
                new RaidWorldCn115.Symbol(981, 0),
                new RaidWorldCn115.Symbol(995, 1),
            ], ct);
        await BroadcastMichaelaTimerR2Async(group, 19, 1, now, 5, ct);

        // Verified against DNF(1).exe sub_145e1d990 & sub_145e1dda0:
        // On dungeon enter (S16), the client reads current MemberLocation (S2781) to bind field_0x394 (runtime instanceId).
        // If S2781 arrives AFTER EnterMichaelaLobby, field_0x394 stays -1 and the client sends ZERO C2305 damage packets!
        // Match C2367 order: S2781(prevLoc->100) -> S571(prevDgn, op=0) -> EnterMichaelaLobby -> S571(target, op=1) -> S2785 -> S578.
        intrudeNode.PartySessionOffset.Clear();
        var activeMembers = group.Members.Where(Current).ToArray();
        var moved = new List<(long CharId, int PrevLoc)>(activeMembers.Length);
        var leftByDungeon = new Dictionary<int, List<ushort>>();
        foreach (var member in activeMembers)
        {
            var mc = member.Connection!;
            int prevLoc = lobby.MemberLocations.GetValueOrDefault(member.Character, 1);
            moved.Add((member.Character, prevLoc));
            if (mc.QuestAdventure is { } prevSc && prevSc.MichaelaLobbyId == lobby.Id && prevSc.Profile.Id != intrudeProfile.Id)
            {
                int prevDgn = checked((int)prevSc.Profile.Id);
                if (!leftByDungeon.TryGetValue(prevDgn, out var list))
                    leftByDungeon[prevDgn] = list = [];
                list.Add(checked((ushort)member.Character));
            }
        }
        await BroadcastMichaelaMemberLocationsR2Async(group, moved, intrudeNode.LocId, ct);
        foreach (var kv in leftByDungeon)
            await BroadcastMichaelaParticipantOpR2Async(group, kv.Key, 0, kv.Value.ToArray(), ct);

        var enteredChars = new List<ushort>(activeMembers.Length);
        var enteredParties = new HashSet<byte>();
        foreach (var member in activeMembers)
        {
            var mc = member.Connection!;
            lobby.FieldEntryGenerations[member.Character] = lobby.FieldEntryGenerations.GetValueOrDefault(member.Character) + 1;
            if (await adventure!.EnterMichaelaLobby(mc, member.Account, member.Character, lobby.Id, intrudeProfile, ct))
            {
                lobby.MemberLocations[member.Character] = intrudeNode.LocId;
                lobby.FieldMembers.Add(member.Character);
                enteredChars.Add(checked((ushort)member.Character));
                enteredParties.Add(EffectiveMichaelaParty(group, member.Character));
            }
        }
        if (enteredChars.Count > 0)
        {
            await BroadcastMichaelaParticipantOpR2Async(group, intrudeNode.DungeonId, 1, enteredChars.ToArray(), ct);
            foreach (byte p in enteredParties.OrderBy(p => p))
                await BroadcastMichaelaEngagedEventR2Async(group, lobby, intrudeNode, p, ct);
        }
        await BroadcastMichaelaRosterUpdateR2Async(group, lobby, ct);
        Schedule(michaelaOnly: true);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela {lobby.Mode} P3 Intrude auto-started group={group.Key} dgn={intrudeProfile.Id} members={enteredChars.Count}");
    }

    private async Task TickMichaelaIntrudeStageAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.IntrudeStage == 3 && lobby.IntrudeStageDueAt.HasValue)
        {
            int remain = Math.Max(0, (int)Math.Ceiling((lobby.IntrudeStageDueAt.Value - now).TotalSeconds));
            if (remain != lobby.IntrudeRemainSec)
            {
                lobby.IntrudeRemainSec = remain;
                await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(968, remain)], ct);
            }
        }
        if (!lobby.IntrudeStageDueAt.HasValue || now < lobby.IntrudeStageDueAt.Value)
            return;

        if (lobby.IntrudeStage == 1)
        {
            // Loading(5s) -> Incoming(10s); Symbol 969=2 invokes DNF(1).exe sub_145e101b0 to lift the P2->P3 black-screen fade.
            lobby.IntrudeStage = 2;
            lobby.IntrudeProgress = 2;
            lobby.IntrudeFadeCleared = true;
            lobby.IntrudeStageDueAt = now.AddSeconds(10);
            await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, 2)], ct);
            await BroadcastMichaelaTimerR2Async(group, 19, 2, now, 10, ct);
        }
        else if (lobby.IntrudeStage == 2)
        {
            // Incoming(10s) -> Battle(38s)
            lobby.IntrudeStage = 3;
            lobby.IntrudeProgress = 3;
            lobby.IntrudeRemainSec = 38;
            lobby.IntrudeStageDueAt = now.AddSeconds(38);
            await BroadcastMichaelaSymbolsR2Async(group,
                [new RaidWorldCn115.Symbol(969, 3), new RaidWorldCn115.Symbol(968, 38)], ct);
            await BroadcastMichaelaTimerR2Async(group, 19, 3, now, 38, ct);
        }
        else if (lobby.IntrudeStage == 3)
        {
            // Battle(38s) -> CurtainCall(9s) or CurtainCallFail(8s)
            var intrudeNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 350);
            bool succeeded = (intrudeNode != null && (intrudeNode.IsDefeatedByObjectDamage() || intrudeNode.ClearedByObjectDamage)) || lobby.IntrudeBoundMembers.Count > 0;
            lobby.IntrudeStage = succeeded ? 4 : 5;
            int dur = succeeded ? 9 : 8;
            lobby.IntrudeProgress = succeeded ? 4 : 5;
            lobby.IntrudeStageDueAt = now.AddSeconds(dur);
            await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, lobby.IntrudeProgress)], ct);
            await BroadcastMichaelaTimerR2Async(group, 19, lobby.IntrudeStage, now, dur, ct);
        }
        else
        {
            // CurtainCall / CurtainCallFail -> End Intrude
            var intrudeNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 350);
            await CompleteMichaelaIntrudeSafelyAsync(group, lobby, intrudeNode, now, ct);
        }
    }

    private async Task CompleteMichaelaIntrudeSafelyAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        MichaelaNodeState? intrudeNode,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.IntrudeCompleted)
            return;

        uint intrudeDungeonId = (uint)(intrudeNode?.DungeonId ?? 100005149);
        var activeMembers = group.Members.Where(Current).ToArray();
        var driverMember = activeMembers.FirstOrDefault(m =>
                m.Connection!.QuestAdventure is { } sc &&
                sc.MichaelaLobbyId == lobby.Id &&
                sc.Profile.Id == intrudeDungeonId)
            ?? activeMembers.FirstOrDefault();
        var driver = driverMember?.Connection;

        if (driver != null && driverMember != null)
        {
            if (intrudeNode != null && !intrudeNode.Removed)
            {
                intrudeNode.ClearedByObjectDamage = true;
                await PublishMichaelaClearedNodeNoticeR2Async(driver, group, lobby, driver.QuestAdventure, ct, intrudeNode);
            }
            if (intrudeNode != null)
            {
                // Ensure ResolveMichaelaCombatNodeR2 resolves 350 even when members retreated to Home/Town
                // (where C72/C42 cleared ActiveLocationId to null and set MemberLocations=1).
                lobby.ActiveLocationId = intrudeNode.LocId;
                lobby.ActiveDungeonId = intrudeDungeonId;
            }
            if (adventure != null &&
                ResolveMichaelaCombatNodeR2(lobby, driverMember.Character, driver.QuestAdventure, includeRemoved: true)?.ObjectIndex == 350)
            {
                await AdvanceMichaelaClearedCombatR2Async(driver, group, lobby, ct);
            }
        }

        if (!lobby.IntrudeCompleted)
        {
            if (intrudeNode != null)
                intrudeNode.Removed = true;
            byte clearingParty = driverMember != null
                ? EffectiveMichaelaParty(group, driverMember.Character)
                : (byte)1;
            await ApplyMichaelaP3IntrudeCompletionEffectsAsync(group, lobby, intrudeNode, clearingParty, now, ct);
            lobby.CombatClearedAt = null;
            if (!group.Members.Any(m =>
                Current(m) && m.Connection!.QuestAdventure is { } sc &&
                sc.MichaelaLobbyId == lobby.Id && sc.Profile.Id != lobby.Home.Id))
            {
                lobby.ActiveLocationId = null;
                lobby.ActiveDungeonId = null;
                lobby.AstrolabeCombat = false;
            }
            SaveMichaelaRuntimeCheckpoint(lobby);
            await PublishMichaelaWorldSnapshotR2Async(group, lobby, resetSymbols: false, ct);
        }
    }

    private async Task HandleMichaelaIntrudeBindingC2469Async(
        GameConnectionState c,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        long actorId = c.Session.SelectedCharacterId ?? 0;
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard && lobby.Phase == 3 && !lobby.IntrudeCompleted)
        {
            lobby.IntrudeBoundMembers.Add(actorId);
            lobby.IntrudeProgress = Math.Max(lobby.IntrudeProgress, 3);
            if (!lobby.IntrudeFadeCleared)
            {
                lobby.IntrudeFadeCleared = true;
                await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, 2)], ct);
            }
            await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, lobby.IntrudeProgress)], ct);
            byte[] notice = MichaelaWorldCn115.EncodeIntrusionNotice1778(8, checked((int)actorId));
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, MichaelaWorldCn115.RaidNotice, notice, ct);
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela {lobby.Mode} C2469 intrude binding group={group.Key} actor={actorId} boundCount={lobby.IntrudeBoundMembers.Count}",
                c.ConnectionId);
        }
        await TrySend(c, 1, 2469, [1], ct);
    }

    private async Task ApplyMichaelaP3IntrudeCompletionEffectsAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        MichaelaNodeState? intrudeNode,
        byte clearingParty,
        DateTimeOffset now,
        CancellationToken ct)
    {
        bool failedByTimeout = lobby.IntrudeStage == 5;
        lobby.IntrudePendingAt = null;
        lobby.IntrudeLoadFallbackAt = null;
        lobby.IntrudeStarted = true;
        lobby.IntrudeCompleted = true;
        lobby.IntrudeStage = 6;
        lobby.IntrudeProgress = 6;
        lobby.IntrudeRemainSec = 0;
        lobby.IntrudeStageDueAt = null;
        lobby.BlockTeleportFlag = false;

        lobby.SanctuaryStopped = false;
        lobby.SanctuaryCycleStartedAt = now;
        lobby.LastSanctuaryTickAt = null;
        // Verified against DNF.exe FUN_145e5f380 / FUN_145e553f0: UI Phase 3 keeps 「进入 Space」 grayed out
        // until Symbol 969 ([MICHAELA INTRUDE PROGRESS]) reaches 6 ([END]).
        // If Intrude finished before Stage 2 (969=2) fired, emit 969=2 immediately before 969=6 so
        // DNF(1).exe sub_145e17110 -> sub_145e101b0 clears the [PHASE SHIFT FADE OUT] black-screen lock!
        // Also emit 981=0 & 995=0 so DNF.exe sub_145e6ad50 restarts its local black-moon timer cleanly from 0ms.
        await BroadcastMichaelaTimerR2Async(group, 19, 6, now, 0, ct);
        if (!lobby.IntrudeFadeCleared)
        {
            lobby.IntrudeFadeCleared = true;
            await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(969, 2)], ct);
        }
        var endSyms = new List<RaidWorldCn115.Symbol>(6)
        {
            new RaidWorldCn115.Symbol(969, 6),
            new RaidWorldCn115.Symbol(968, 0),
            new RaidWorldCn115.Symbol(976, 0),
            new RaidWorldCn115.Symbol(981, 0),
            new RaidWorldCn115.Symbol(995, 0),
        };

        // Sync Intrude damage (up to 20% of StaticHp, scaling with ExtraHpPercent) onto 3P_MICHAELA (351).
        // Snap >= (cap - 1) to cap to compensate for client double-to-int64 truncation at 80.00% HP.
        long intrudeCap = intrudeNode?.IntrudeDamageCap
            ?? Math.Max(1L, checked(10000L * Cn110MichelRaidR39.ScaleHp(lobby.ExtraHpPercent) / 100L * 20L / 100L));
        long intrudeSnapThreshold = intrudeNode?.IntrudeDefeatThreshold
            ?? Math.Max(1L, intrudeCap - 1L);
        long syncedDmg = intrudeNode != null
            ? Math.Clamp(intrudeNode.TotalContribution, 0L, intrudeCap)
            : intrudeCap;
        if (syncedDmg >= intrudeSnapThreshold || (syncedDmg == 0 && !failedByTimeout && intrudeNode?.ClearedByObjectDamage == true))
            syncedDmg = intrudeCap;
        var syncedBossRows = new List<byte[]>();
        foreach (var m351 in lobby.Nodes.Values.Where(n => n.ObjectIndex == 351 && !n.Removed && syncedDmg > 0))
        {
            m351.ApplySystemDamage(syncedDmg);
            syncedBossRows.Add(EncodeMichaelaObjectHp2946(m351, lobby.Mode == MichaelaMode.Single));
        }
        if (syncedBossRows.Count > 0)
        {
            byte[] bossHp2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges, syncedBossRows);
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, bossHp2946, ct);
        }

        if (lobby.Mode == MichaelaMode.Hard)
        {
            await BroadcastMichaelaSymbolsR2Async(group, endSyms, ct);
            StartMichaelaPhase3PostIntrudeRuntime(lobby, now);

            // [MICHAEL EXECUTION] "3P_URIEL", "3P_RAPHAEL": execute one gatekeeper into initial _RESERVE state!
            var execCandidates = lobby.Nodes.Values
                .Where(n => n.ObjectIndex is 361 or 362 && !n.Removed && !n.IsReserveDummy)
                .OrderBy(n => n.ObjectIndex)
                .ToArray();
            if (execCandidates.Length > 0)
            {
                var victim = execCandidates[Random.Shared.Next(execCandidates.Length)];
                await ConvertHardP3ArchangelToReserveAsync(group, lobby, victim, countAsKillStack: true, setExecutionUi: true, ct);
            }
        }
        else
        {
            // Normal Phase 3 official PVF (michaelaraid.normal.ctp):
            // [PICK RANDOM ANGRY OBJECT] "3P_URIEL" "3P_RAPHAEL" — no Hard-only [MICHAEL EXECUTION] _RESERVE!
            lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);
            if (lobby.AngryObjectIndex > 0)
                endSyms.Add(new RaidWorldCn115.Symbol(390, lobby.AngryObjectIndex));
            await BroadcastMichaelaSymbolsR2Async(group, endSyms, ct);
        }
    }

    private async Task ConvertHardP3ArchangelToReserveAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        MichaelaNodeState killedArchangel,
        bool countAsKillStack,
        bool setExecutionUi,
        CancellationToken ct)
    {
        string? reserveType = killedArchangel.ObjectIndex switch
        {
            361 or 358 => "3P_URIEL_RESERVE",
            362 or 359 => "3P_RAPHAEL_RESERVE",
            363 or 360 => "3P_MICHAEL_RESERVE",
            _ => null,
        };
        if (reserveType == null) return;

        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        if (!worldData.HardNamedObjects.TryGetValue(reserveType, out var reserveDef))
            return;

        int locId = killedArchangel.LocId;
        int oldInstanceId = killedArchangel.InstanceId;
        bool wasAliveBeforeConvert = !killedArchangel.Removed;
        killedArchangel.Removed = true;
        if (countAsKillStack)
            lobby.ArkAngelKillStack = Math.Min(3, lobby.ArkAngelKillStack + 1);

        var placedDef = reserveDef with { LocId = locId };
        var reserveNode = new MichaelaNodeState(lobby.NextObjectInstanceId++, placedDef, lobby.ExtraHpPercent);
        lobby.Nodes[locId] = reserveNode;

        if (setExecutionUi && lobby.UiExecutionTarget == 0)
            lobby.UiExecutionTarget = reserveNode.ObjectIndex;

        // Transfer angry if the executed target was the angry gatekeeper
        if (lobby.AngryObjectIndex == killedArchangel.ObjectIndex)
            lobby.AngryObjectIndex = PickRandomAliveAngryTarget(lobby, [361, 362]);

        var syms = new List<RaidWorldCn115.Symbol>
        {
            new(killedArchangel.StateSymbolId, 2),
            new(reserveNode.StateSymbolId, 0),
            new(360, lobby.ArkAngelKillStack),
            new(390, lobby.AngryObjectIndex),
        };
        if (lobby.UiExecutionTarget > 0)
            syms.Add(new(930, lobby.UiExecutionTarget));

        byte[]? removeOld2945 = wasAliveBeforeConvert
            ? MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
                [new MichaelaWorldCn115.RuntimeObject2945(oldInstanceId, 1, -1, locId, -1, 0).Encode()])
            : null;
        byte[] place2945 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects, [EncodeMichaelaObject2945(reserveNode, 0, lobby.Mode)]);
        byte[] loc2944 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Locations,
            [new MichaelaWorldCn115.Record2944(locId, reserveNode.InstanceId, 4, 0, 0, 0).Encode()]);
        byte[] hp2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges, [EncodeMichaelaObjectHp2946(reserveNode)]);
        byte[] buffs2947 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectBuffs, [EncodeMichaelaObjectBuffs2947(reserveNode, lobby.Mode)]);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
        {
            if (removeOld2945 != null)
                await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, removeOld2945, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, place2945, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.Locations, loc2944, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, hp2946, ct);
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectBuffs, buffs2947, ct);
        }
        await BroadcastMichaelaSymbolsR2Async(group, syms, ct);
    }

    /// <summary>
    /// Exact client parity for DNF(1).exe sub_1477c4d70 + sub_1477ac130 + sub_1477bbe40:
    /// The rotating circle has radius 0.5 orbiting at distance 0.5 (outer radius 1.0) counter-clockwise
    /// from startDeg (120° Hard / 112° Normal) over rpmMaxMs (330000ms Hard / 690000ms Normal).
    /// Locations sit at polar radius (polarRadius * 0.28) and angle (90° - (polarAngleSlot % 60) * 6°).
    /// Note: center loc 2 (polarRadius == 0) satisfies !(0.5 + 0.5 &lt; 0.0 + 1.0) and is ALWAYS inside the circle!
    /// </summary>
    internal static bool IsPointInsideSanctuaryCircle(
        int polarRadius,
        int polarAngleSlot,
        int rpmMaxMs,
        int elapsedMs,
        double startDeg,
        double circleRadius = 0.5,
        double outerRadius = 1.0)
    {
        if (polarRadius < 0 || polarAngleSlot < 0 || rpmMaxMs <= 0) return false;
        double r = polarRadius * 0.28;
        if (!(circleRadius + circleRadius < r + outerRadius))
            return true;
        double orbit = outerRadius - circleRadius;
        if (circleRadius <= 0.0 || r <= 0.0 || outerRadius <= circleRadius || orbit <= 1e-6)
            return false;
        int slot = ((polarAngleSlot % 60) + 60) % 60;
        double locDeg = ((90.0 - slot * 6.0) % 360.0 + 360.0) % 360.0;
        int modElapsed = ((elapsedMs % rpmMaxMs) + rpmMaxMs) % rpmMaxMs;
        double moonDeg = (((modElapsed / (double)rpmMaxMs) * 360.0 + startDeg) % 360.0 + 360.0) % 360.0;
        double locRad = locDeg * (Math.PI / 180.0);
        double moonRad = moonDeg * (Math.PI / 180.0);
        double dx = Math.Cos(locRad) * r - Math.Cos(moonRad) * orbit;
        double dy = Math.Sin(locRad) * r - Math.Sin(moonRad) * orbit;
        return dx * dx + dy * dy <= circleRadius * circleRadius;
    }

    private static bool IsBlackMoonTouchingLocation(MichaelaPvfWorldData worldData, Lobby31 lobby, int locId, DateTimeOffset now)
    {
        var loc = worldData.LocationsFor(lobby.Mode).FirstOrDefault(l => l.LocId == locId);
        if (loc == null || loc.PolarRadius < 0 || loc.PolarAngleSlot < 0) return false;
        int rpmMaxMs = lobby.Mode == MichaelaMode.Hard ? 330000 : 690000;
        double startDeg = lobby.Mode == MichaelaMode.Hard ? 120.0 : 112.0;
        int elapsedMs = CurrentMichaelaSanctuaryElapsedMs(lobby, now);
        return IsPointInsideSanctuaryCircle(loc.PolarRadius, loc.PolarAngleSlot, rpmMaxMs, elapsedMs, startDeg);
    }

    private async Task TickHardP3ReserveAndReviveAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        Dictionary<int, int> dirtySymbols,
        CancellationToken ct)
    {
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        var rules = MichaelaHardRules;
        var nodesSnapshot = lobby.Nodes.Values.Where(n => !n.Removed).ToArray();

        foreach (var node in nodesSnapshot)
        {
            if (node.IsReserveDummy)
            {
                int reviveSub = node.ObjectIndex switch { 931 => 101, 932 => 102, 933 => 103, _ => 0 };
                if (reviveSub == 0) continue;

                // Phase A: Black moon sweeps over _RESERVE -> starts 240s [TIMER : OBJECT REVIVE]
                if (!node.EnteredSanctuaryForRevive && IsBlackMoonTouchingLocation(worldData, lobby, node.LocId, now))
                {
                    int reviveSec = EffectiveMichaelaWipeSeconds(rules.ReviveCountdownSeconds);
                    node.EnteredSanctuaryForRevive = true;
                    node.ReviveDueAt = now.AddSeconds(reviveSec);
                    await BroadcastMichaelaTimerR2Async(group, 23, reviveSub, now, reviveSec, ct);
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        $"Michaela Hard P3 black moon touched {node.ObjectType} at loc={node.LocId}; {reviveSec}s revive timer started");
                }
                // Phase B: 240s timer expires -> replace _RESERVE with 50%-HP _REVIVE & decrement ArkAngelKillStack!
                else if (node.ReviveDueAt.HasValue && now >= node.ReviveDueAt.Value)
                {
                    string reviveType = node.ObjectIndex switch
                    {
                        931 => "3P_URIEL_REVIVE",
                        932 => "3P_RAPHAEL_REVIVE",
                        _ => "3P_MICHAEL_REVIVE",
                    };
                    if (!worldData.HardNamedObjects.TryGetValue(reviveType, out var reviveDef))
                        continue;

                    int locId = node.LocId;
                    int oldInst = node.InstanceId;
                    node.Removed = true;
                    var revived = new MichaelaNodeState(lobby.NextObjectInstanceId++, reviveDef with { LocId = locId }, lobby.ExtraHpPercent);
                    // [SUMMON EFFECT]: DEC HP 50% (5000 at base 10000), [ARK ANGEL KILL STACK] - 1, 30s unoccupied timer
                    revived.ApplySystemDamage(revived.StaticHp / 2L);
                    revived.UnoccupiedPenaltyDueAt = now.AddSeconds(30);
                    lobby.Nodes[locId] = revived;
                    lobby.ArkAngelKillStack = Math.Max(0, lobby.ArkAngelKillStack - 1);
                    dirtySymbols[node.StateSymbolId] = 2;
                    dirtySymbols[revived.StateSymbolId] = 0;
                    dirtySymbols[360] = lobby.ArkAngelKillStack;

                    // Re-lock 3P_MICHAELA 25% HP lock if kill stack drops below 3
                    if (lobby.ArkAngelKillStack < 3)
                    {
                        foreach (var m351 in lobby.Nodes.Values.Where(n => n.ObjectIndex == 351 && !n.Removed))
                        {
                            m351.HpLockActive = true;
                            byte[] m351Hp = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges, [EncodeMichaelaObjectHp2946(m351)]);
                            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                                await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, m351Hp, ct);
                        }
                    }

                    byte[] removeOld = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
                        [new MichaelaWorldCn115.RuntimeObject2945(oldInst, 1, -1, locId, -1, 0).Encode()]);
                    byte[] spawnNew = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects,
                        [EncodeMichaelaObject2945(revived, 0, lobby.Mode)]);
                    byte[] locUpdate = MichaelaWorldCn115.Encode(MichaelaWorldCn115.Locations,
                        [new MichaelaWorldCn115.Record2944(locId, revived.InstanceId, 4, 0, 0, 0).Encode()]);
                    byte[] revHp = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges,
                        [EncodeMichaelaObjectHp2946(revived)]);
                    byte[] revBuffs = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectBuffs,
                        [EncodeMichaelaObjectBuffs2947(revived, lobby.Mode)]);
                    foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                    {
                        await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, removeOld, ct);
                        await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, spawnNew, ct);
                        await TrySend(mc, 0, MichaelaWorldCn115.Locations, locUpdate, ct);
                        await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, revHp, ct);
                        await TrySend(mc, 0, MichaelaWorldCn115.ObjectBuffs, revBuffs, ct);
                    }
                    await BroadcastMichaelaTimerR2Async(group, 13, reviveSub, now, 30, ct);
                    log.Write(ProtocolLogLevel.Info, "RAID",
                        $"Michaela Hard P3 revived {revived.ObjectType} at loc={locId} hp={revived.CurrentHp}/{revived.StaticHp} stack={lobby.ArkAngelKillStack}");
                }
            }
            else if (node.ObjectIndex is 358 or 359) // 3P_URIEL_REVIVE / 3P_RAPHAEL_REVIVE unoccupied penalty (-450 / 30s)
            {
                int unoccSub = node.ObjectIndex == 358 ? 101 : 102;
                int unoccInterval = EffectiveMichaelaWipeSeconds(30);
                if (IsNodeOccupiedByAnyMember(group, lobby, node))
                {
                    node.UnoccupiedPenaltyDueAt = now.AddSeconds(unoccInterval);
                }
                else if (node.UnoccupiedPenaltyDueAt.HasValue && now >= node.UnoccupiedPenaltyDueAt.Value)
                {
                    int hits = 0;
                    while (now >= node.UnoccupiedPenaltyDueAt.Value && hits < 40)
                    {
                        node.UnoccupiedPenaltyDueAt = node.UnoccupiedPenaltyDueAt.Value.AddSeconds(unoccInterval);
                        hits++;
                    }
                    bool busyElsewhere = IsSingleSquadBusyElsewhere(group, lobby, node.LocId);
                    int drain = EffectiveMichaelaFailDrain(450, isUnoccupiedPenalty: true, singleSquadBusyElsewhere: busyElsewhere);
                    ApplyMichaelaFailDrain(lobby, drain * hits, dirtySymbols);
                    await BroadcastMichaelaTimerR2Async(group, 13, unoccSub, now, unoccInterval, ct);
                }
            }
        }
    }

    private async Task StartHardP3ConvergeAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.ConvergeActive) return;
        lobby.ConvergeActive = true;
        lobby.ConvergeStage = 0;
        lobby.ConvergeStageDueAt = null;
        lobby.ConvergeProgress = 0;
        lobby.PickedDemiGodActorId = 0;
        lobby.DungeonRetryResetFlag = true;
        lobby.MemberDungeonRetries.Clear();
        lobby.MemberRecoveryUntil.Clear();
        lobby.AngryObjectIndex = 0;
        lobby.AngryTimerOn = false;
        lobby.AngryStartDueAt = null;
        lobby.AngryUnoccupiedDueAt = null;

        var bossNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 351 && !n.Removed);
        int bossLocId = bossNode?.LocId ?? 2;
        lobby.LocationLocks.Remove(bossLocId);

        // Remove all non-boss nodes (_RESERVE / _REVIVE / Lutariel) sitting on outer tiles so they
        // cannot linger as ghosts or revive after outer locations are destroyed.
        var removedNodeRows = new List<byte[]>();
        var syms = new List<RaidWorldCn115.Symbol>
        {
            new(965, 1),
            new(390, 0),
            new(191, 0),
            new(950, lobby.BattleValues[0]),
            new(951, lobby.BattleValues[1]),
            new(952, lobby.BattleValues[2]),
        };
        foreach (var other in lobby.Nodes.Values.Where(n => !n.Removed && n.ObjectIndex != 351).ToArray())
        {
            other.Removed = true;
            other.ReviveDueAt = null;
            other.UnoccupiedPenaltyDueAt = null;
            removedNodeRows.Add(EncodeMichaelaObject2945(other, 1, lobby.Mode));
            syms.Add(new(other.StateSymbolId, 2));
        }
        if (removedNodeRows.Count > 0)
        {
            byte[] remove2945 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.RuntimeObjects, removedNodeRows);
            foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                await TrySend(mc, 0, MichaelaWorldCn115.RuntimeObjects, remove2945, ct);
        }

        // [DESTROY ALL LOCATIONS]: Verified against DNF(1).exe sub_145e4cc40, sub_145e4deb0, sub_145e46c50, sub_145e6ad50:
        // Cell8=6 is RESERVED LOCATION LOCK (glowing pink diamond, still clickable when deadline==0), whereas
        // Cell8=5 with DeadlineUnixSeconds=-1 permanently locks/dims the tile and blocks client clicking & targeting!
        // Preserve 3P_MICHAELA's own tile even if it was chain-pulled onto an outer tile 3..28!
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        var destroyedRows = new List<MichaelaWorldCn115.Record2944>();
        foreach (var loc in worldData.LocationsFor(lobby.Mode))
        {
            if (loc.LocId >= 3 && loc.LocId <= 28 && loc.LocId != bossLocId)
            {
                lobby.LocationLocks[loc.LocId] = new MichaelaLocationLock(Cell8State: 5, ExpiresAt: null, TotalDurationSeconds: 0);
                destroyedRows.Add(new MichaelaWorldCn115.Record2944(loc.LocId, -1, 5, -1L, 0, 0));
            }
        }
        if (destroyedRows.Count > 0)
            await BroadcastMichaelaLocationsUpdateR2Async(group, destroyedRows, ct);

        // Verified against DNF.exe FUN_145e4e0b0: Symbol 960 in 1..6 blocks manual 「进入 Space」 on 3P_MICHAELA (0x13).
        // Start stage 1..7 immediately only if all active squads are already inside 3P_MICHAELA; otherwise keep 960=0
        // so squads at Home can click 「进入 Space」 and trigger Converge stage 1 on entry.
        bool startedImmediately = bossNode != null && AreAllActiveSquadsInNode(group, lobby, bossNode);
        if (startedImmediately)
        {
            lobby.ConvergeStage = 1;
            lobby.ConvergeProgress = 1;
            lobby.ConvergeStageDueAt = now.AddSeconds(5);
        }
        syms.Add(new(960, lobby.ConvergeProgress));
        await BroadcastMichaelaSymbolsR2Async(group, syms, ct);
        if (startedImmediately)
            await BroadcastMichaelaTimerR2Async(group, 22, 1, now, 5, ct);
        await BroadcastMichaelaRosterUpdateR2Async(group, lobby, ct);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela Hard P3 Converge {(startedImmediately ? "started" : "armed")} group={group.Key}: 3P_MICHAELA unlocked at loc={bossLocId}, retry CDs reset, outer locations destroyed");
    }

    private static bool AreAllActiveSquadsInNode(Cn115RaidDirectory.Snapshot group, Lobby31 lobby, MichaelaNodeState node)
    {
        if (node.Removed || node.IsReserveDummy) return false;
        var activeMembers = group.Members.Where(Current).ToArray();
        if (activeMembers.Length == 0) return false;
        var activeParties = activeMembers.Select(m => EffectiveMichaelaParty(group, m.Character)).Distinct().ToArray();
        foreach (byte partyNo in activeParties)
        {
            bool partyInside = activeMembers.Any(m =>
                EffectiveMichaelaParty(group, m.Character) == partyNo &&
                m.Connection!.QuestAdventure is { } sc &&
                sc.MichaelaLobbyId == lobby.Id &&
                sc.Profile.Id == (uint)node.DungeonId &&
                lobby.MemberLocations.GetValueOrDefault(m.Character, 1) == node.LocId);
            if (!partyInside) return false;
        }
        return true;
    }

    private async Task TryActivateArmedConvergeOnBossEntryAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        MichaelaNodeState node,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.Mode != MichaelaMode.Hard || !lobby.ConvergeActive || lobby.ConvergeStage != 0)
            return;
        int expectedBossIdx = lobby.Phase == 4 ? 451 : 351;
        if (node.ObjectIndex != expectedBossIdx || node.Removed)
            return;
        if (!AreAllActiveSquadsInNode(group, lobby, node))
            return;

        lobby.ConvergeStage = 1; // Loading 5s
        lobby.ConvergeProgress = 1;
        lobby.ConvergeStageDueAt = now.AddSeconds(5);
        await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(960, 1)], ct);
        await BroadcastMichaelaTimerR2Async(group, 22, 1, now, 5, ct);
        Schedule(michaelaOnly: true);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela Hard P{lobby.Phase} Converge stage 1 activated on boss entry group={group.Key} obj={node.ObjectType}({node.ObjectIndex})");
    }

    private async Task ResetConvergeProgressIfBossEmptyAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.Mode != MichaelaMode.Hard || !lobby.ConvergeActive || lobby.ConvergeStage is < 1 or > 6)
            return;
        int expectedBossIdx = lobby.Phase == 4 ? 451 : 351;
        var bossNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == expectedBossIdx && !n.Removed);
        if (bossNode != null && IsNodeOccupiedByAnyMember(group, lobby, bossNode))
            return;

        // Verified against DNF.exe FUN_145e4e0b0: Symbol 960 in 1..6 blocks re-entry from Home into 3P/4P Michaela.
        // Once the boss room is empty, re-arm Converge (960=0) so squads can re-enter without waiting out the timer.
        lobby.ConvergeStage = 0;
        lobby.ConvergeProgress = 0;
        lobby.ConvergeStageDueAt = null;
        if (lobby.PickedDemiGodActorId > 0)
        {
            lobby.PickedDemiGodActorId = 0;
            await BroadcastMichaelaDemiGodPickR2Async(group, 0, ct);
        }
        await BroadcastMichaelaTimerR2Async(group, 22, 7, now, 0, ct);
        await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(960, 0)], ct);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela Hard P{lobby.Phase} Converge re-armed (960=0) after all squads left boss room group={group.Key}");
    }

    private static int PickMichaelaDemiGodActorId(Cn115RaidDirectory.Snapshot group, Lobby31 lobby)
    {
        int expectedBossIdx = lobby.Phase == 4 ? 451 : 351;
        var bossNode = lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == expectedBossIdx && !n.Removed);

        Cn115RaidDirectory.Member? SelectTop(IEnumerable<Cn115RaidDirectory.Member> pool) =>
            pool.OrderByDescending(m => lobby.MemberScores.GetValueOrDefault(m.Character))
                .ThenBy(m => m.Character == group.Leader ? 0 : 1)
                .ThenBy(m => m.Seat)
                .FirstOrDefault();

        Cn115RaidDirectory.Member? picked = null;
        if (bossNode != null)
        {
            picked = SelectTop(group.Members.Where(m =>
                Current(m) &&
                m.Connection!.QuestAdventure is { } sc &&
                sc.MichaelaLobbyId == lobby.Id &&
                sc.Profile.Id == (uint)bossNode.DungeonId &&
                lobby.MemberLocations.GetValueOrDefault(m.Character, 1) == bossNode.LocId));
        }
        picked ??= SelectTop(group.Members.Where(Current));
        picked ??= SelectTop(group.Members);
        return picked != null ? checked((int)picked.Character) : 0;
    }

    private async Task<bool> BroadcastMichaelaDemiGodPickR2Async(
        Cn115RaidDirectory.Snapshot group,
        int actorId,
        CancellationToken ct,
        GameConnectionState? targetOnly = null)
    {
        byte[] pick2952 = MichaelaWorldCn115.EncodeActor2952(actorId);
        var recipients = targetOnly != null
            ? [targetOnly]
            : group.Members.Where(Current).Select(m => m.Connection!).ToArray();
        if (recipients.Length == 0) return false;
        bool allOk = true;
        foreach (var mc in recipients)
        {
            if (!await TrySend(mc, 0, MichaelaWorldCn115.Actor, pick2952, ct))
                allOk = false;
        }
        return allOk;
    }

    private async Task AdvanceMichaelaConvergeStageAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        DateTimeOffset now,
        Dictionary<int, int> dirtySymbols,
        CancellationToken ct)
    {
        bool isP4 = lobby.Phase == 4;
        (int nextStage, int dur) = lobby.ConvergeStage switch
        {
            1 => (2, isP4 ? 125 : 50), // Loading -> Battle
            2 => (3, isP4 ? 5 : 6),    // Battle -> Compile
            3 => (4, 5),               // Compile -> Show
            4 => (5, 10),              // Show -> Groggy
            5 => isP4 ? (7, 0) : (6, 50), // Groggy -> SecondBattle (P3) or End (P4)
            _ => (7, 0),
        };

        // Verified against DNF(1).exe sub_145e15f30 -> sub_145e570c0 & sub_145e108d0 -> sub_140c0c260:
        // S2952 (ENUM_NOTIPACKET_MICHAELA_PICK_DEMI_GOD) MUST arrive after S2950/S2951 and BEFORE Symbol 960=4 (Show),
        // otherwise MichaelaRaidManager retains (-1, -1) and BreakinNoticeWindow skips loading the portrait (falling back to Muse).
        if (nextStage == 3 || (nextStage == 4 && lobby.PickedDemiGodActorId <= 0))
        {
            int demiGodActor = PickMichaelaDemiGodActorId(group, lobby);
            if (demiGodActor > 0)
            {
                lobby.PickedDemiGodActorId = demiGodActor;
                await BroadcastMichaelaScoresR2Async(group, lobby, ct);
                await BroadcastMichaelaDemiGodPickR2Async(group, demiGodActor, ct);
                log.Write(ProtocolLogLevel.Info, "RAID",
                    $"Michaela Hard P{lobby.Phase} Converge DemiGod picked group={group.Key} stage={nextStage} actor={demiGodActor} score={lobby.MemberScores.GetValueOrDefault(demiGodActor)}");
            }
        }
        else if (nextStage == 7 && lobby.PickedDemiGodActorId > 0)
        {
            lobby.PickedDemiGodActorId = 0;
            await BroadcastMichaelaDemiGodPickR2Async(group, 0, ct);
        }

        lobby.ConvergeStage = nextStage;
        lobby.ConvergeProgress = nextStage;
        dirtySymbols[960] = nextStage;
        if (dur > 0)
        {
            lobby.ConvergeStageDueAt = now.AddSeconds(dur);
            await BroadcastMichaelaTimerR2Async(group, 22, nextStage, now, dur, ct);
        }
        else
        {
            lobby.ConvergeStageDueAt = null;
            await BroadcastMichaelaTimerR2Async(group, 22, 7, now, 0, ct);
        }
    }

    private async Task FailMichaelaRaidAsync(
        uint key,
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        CancellationToken ct)
    {
        if (lobby.Failed) return;
        lobby.Failed = true;
        lobby.PhaseTransitioning = true;
        try
        {
            DateTimeOffset origin = lobby.WorldStartedAt ?? lobby.Clock.ReadyAt;
            uint elapsedSeconds = (uint)Math.Max(1L, (long)(Clock.GetUtcNow() - origin).TotalSeconds);
            byte[] failResult588 = RaidResultCn115.Encode(success: false, 0, elapsedSeconds, 0, 4, 1);
            byte[] doneState574 = RaidCommandCn115.EncodeState8(6, 0);
            byte[] idleState574 = RaidCommandCn115.EncodeState8(0, -1);
            byte[] remove578 = RaidCommandCn115.Remove(group.Key);

            foreach (var member in group.Members.Where(Current))
            {
                var mc = member.Connection!;
                if (lobby.MenuOwners.Remove(mc.ConnectionId) && mc.QuestDungeonMenu)
                {
                    mc.QuestDungeonMenu = false;
                    await TrySend(mc, 0, 132, new byte[1], ct);
                }
                await TrySend(mc, 0, 588, failResult588, ct);
                await TrySend(mc, 0, 574, doneState574, ct);
                await adventure!.ExitMichaelaLobby(mc, member.Account, member.Character, lobby.Id, ct);
                await TrySend(mc, 0, 9, PartyCn115.EncodeDisband(unchecked((ushort)group.Key), mc.Cn115ServerNo, mc.Cn115ChannelNo), ct);
                await TrySend(mc, 0, 578, remove578, ct);
                await TrySend(mc, 0, 574, idleState574, ct);
            }
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela raid failed (FailGauge depleted) group={group.Key} mode={lobby.Mode} phase={lobby.Phase} elapsed={elapsedSeconds}s");
            EndMichaela(key, lobby);
        }
        finally
        {
            lobby.PhaseTransitioning = false;
        }
    }

    private async Task RecordMichaelaRetreatEffectsAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        uint retreatedDungeonId,
        Cn115RaidDirectory.Member[] retreatingMembers,
        DateTimeOffset now,
        CancellationToken ct)
    {
        if (lobby.Mode is not (MichaelaMode.Normal or MichaelaMode.Hard))
            return;

        // 1. Per-dungeon [MEMBER RETRY TIME] 180s (configurable via MichaelaHardRules)
        var worldData = Cn110MichaelaFieldR32.GetWorldData();
        int dgnInt = checked((int)retreatedDungeonId);
        int retrySec = worldData.HardMemberRetryTimes.ContainsKey(dgnInt)
            ? SquadFriendly.EffectiveRetreatRetrySeconds(MichaelaHardRules.EffectiveRetreatRetrySeconds())
            : 0;
        if (retrySec > 0)
        {
            DateTimeOffset until = now.AddSeconds(retrySec);
            uint untilUnix = checked((uint)until.ToUnixTimeSeconds());
            foreach (var member in retreatingMembers)
            {
                if (!lobby.MemberDungeonRetries.TryGetValue(member.Character, out var map))
                    lobby.MemberDungeonRetries[member.Character] = map = new Dictionary<int, DateTimeOffset>();
                map[dgnInt] = until;
                lobby.MemberRecoveryUntil[member.Character] = until;
                byte[] pkt2782 = MichaelaWorldCn115.EncodeTeleportUsableTime2782(checked((int)member.Character), untilUnix);
                foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
                    await TrySend(mc, 0, MichaelaWorldCn115.TeleportUsableTime, pkt2782, ct);
            }
        }

        // 2. [GIVE UP PARTY EFFECT]: 3P_MICHAELA (100005156) = -150 fail gauge; 4P_MICHAELA (100005157) = -225 fail gauge
        if (lobby.Mode == MichaelaMode.Hard)
        {
            int giveUpPenalty = retreatedDungeonId switch
            {
                100005156u => 150,
                100005157u => 225,
                _ => 0,
            };
            if (giveUpPenalty > 0)
            {
                ApplyMichaelaFailDrain(lobby, SquadFriendly.ScaleGaugePenaltyInt(giveUpPenalty));
                await BroadcastMichaelaSymbolsR2Async(group, [new RaidWorldCn115.Symbol(103, lobby.FailGauge)], ct);
                if (!SquadFriendly.BlocksWipeFailure && !lobby.FailGuardFlag && lobby.FailGauge <= 0 && !lobby.Failed)
                    await FailMichaelaRaidAsync(group.Key, group, lobby, ct);
            }
        }
    }

    private static bool HasActiveMichaelaRetryCooldown(Lobby31 lobby, IEnumerable<long> memberChars, int targetDungeonId, DateTimeOffset now)
    {
        foreach (long charId in memberChars)
        {
            if (lobby.MemberDungeonRetries.TryGetValue(charId, out var map) &&
                map.TryGetValue(targetDungeonId, out var until))
            {
                if (now < until) return true;
                map.Remove(targetDungeonId);
            }
        }
        return false;
    }

    private static Dictionary<long, ModernRaidRun.RetryTimer[]> BuildMichaelaProjectionRetries(Lobby31 lobby, DateTimeOffset now)
    {
        var result = new Dictionary<long, ModernRaidRun.RetryTimer[]>();
        foreach (var (charId, map) in lobby.MemberDungeonRetries)
        {
            var active = map
                .Where(kv => kv.Value > now)
                .OrderBy(kv => kv.Key)
                .Select(kv => new ModernRaidRun.RetryTimer(kv.Key, kv.Value))
                .ToArray();
            if (active.Length > 0)
                result[charId] = active;
        }
        return result;
    }

    private static Dictionary<long, DateTimeOffset> BuildMichaelaProjectionRecovery(Lobby31 lobby, DateTimeOffset now)
    {
        var result = new Dictionary<long, DateTimeOffset>();
        foreach (var (charId, until) in lobby.MemberRecoveryUntil)
        {
            if (until > now)
                result[charId] = until;
        }
        return result;
    }

    internal int CountOtherHumansInMichaelaCombat(GameConnectionState c, QuestAdventureState run)
    {
        (long AccountId, long CharacterId)[] members = GetMichaelaCombatPartyMembers(c, run);
        return Math.Max(0, members.Length - 1);
    }

    internal (long AccountId, long CharacterId)[] GetMichaelaCombatPartyMembers(GameConnectionState c, QuestAdventureState run)
    {
        if (string.IsNullOrWhiteSpace(run.MichaelaLobbyId))
            return Array.Empty<(long, long)>();
        var group = raids.Find(c);
        if (group == null || group.RunId != run.MichaelaLobbyId)
            return Array.Empty<(long, long)>();
        long actorId = c.Session.SelectedCharacterId ?? 0;
        if (actorId <= 0)
            return Array.Empty<(long, long)>();
        byte partyNo = EffectiveMichaelaParty(group, actorId);
        return group.Members
            .Where(m => Current(m) && EffectiveMichaelaParty(group, m.Character) == partyNo)
            .OrderBy(m => m.Seat)
            .Select(m => (m.Account, m.Character))
            .ToArray();
    }

    public bool CanMichaelaRevive(GameConnectionState c, QuestAdventureState run, out bool allowMapRebirthOverride)
    {
        allowMapRebirthOverride = false;
        if (run.MichaelaLobbyId == null) return true;
        var roster = raids.Find(c);
        if (roster == null || !michaelaLobbies.TryGetValue(roster.Key, out var lobby) || lobby.Id != run.MichaelaLobbyId)
            return true;
        if (run.Profile.Id == lobby.Home.Id)
            return true;
        if (c.Session.SelectedCharacterId is long actorId &&
            lobby.MemberReviveReadyAt.TryGetValue(actorId, out DateTimeOffset readyAt) &&
            Clock.GetUtcNow() < readyAt)
        {
            log.Write(ProtocolLogLevel.Info, "REVIVE",
                $"Michaela revive wait active group={roster.Key} actor={actorId} remain={(readyAt - Clock.GetUtcNow()).TotalSeconds:F1}s",
                c.ConnectionId);
            return false;
        }
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard)
        {
            if (lobby.PhaseCoinsRemaining <= 0)
                return false;
            allowMapRebirthOverride = true;
        }
        return true;
    }

    public void RecordMichaelaDeath(GameConnectionState c, QuestAdventureState run)
    {
        if (run.MichaelaLobbyId == null || c.Session.SelectedCharacterId is not long actorId) return;
        var roster = raids.Find(c);
        if (roster == null || !michaelaLobbies.TryGetValue(roster.Key, out var lobby) || lobby.Id != run.MichaelaLobbyId)
            return;
        if (run.Profile.Id == lobby.Home.Id) return;
        int deaths = lobby.MemberDeaths.GetValueOrDefault(actorId) + 1;
        lobby.MemberDeaths[actorId] = deaths;
        int waitSec = Math.Clamp(deaths * 5, 5, 30);
        lobby.MemberReviveReadyAt[actorId] = Clock.GetUtcNow().AddSeconds(waitSec);
        SaveMichaelaRuntimeCheckpoint(lobby);
    }

    public void ConsumeMichaelaPhaseCoin(GameConnectionState c, QuestAdventureState run)
    {
        if (run.MichaelaLobbyId == null) return;
        var roster = raids.Find(c);
        if (roster == null || !michaelaLobbies.TryGetValue(roster.Key, out var lobby) || lobby.Id != run.MichaelaLobbyId)
            return;
        if (run.Profile.Id == lobby.Home.Id) return;
        if (c.Session.SelectedCharacterId is long actorId)
            lobby.MemberReviveReadyAt.Remove(actorId);
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard && lobby.PhaseCoinsRemaining > 0)
        {
            lobby.PhaseCoinsRemaining--;
            SaveMichaelaRuntimeCheckpoint(lobby);
            log.Write(ProtocolLogLevel.Info, "REVIVE",
                $"Michaela phase coin consumed group={roster.Key} phase={lobby.Phase} remaining={lobby.PhaseCoinsRemaining}",
                c.ConnectionId);
        }
    }

    private sealed record MichaelaRuntimeCheckpointR1800(
        byte Phase,
        int PhaseCoinsRemaining,
        int ChainsStock,
        int VesperaGauge,
        int SanctuaryLevel,
        int FailGauge,
        int ExtraHpPercent,
        Dictionary<int, int> SelectedPresets,
        Dictionary<long, int> MemberDeaths,
        Dictionary<long, int> MemberClearedSites,
        Dictionary<long, int> MemberPotionUses);

    private void SaveMichaelaRuntimeCheckpoint(Lobby31 lobby)
    {
        if (PartyRunStoreR1729 == null) return;
        try
        {
            var snap = new MichaelaRuntimeCheckpointR1800(
                lobby.Phase,
                lobby.PhaseCoinsRemaining,
                lobby.ChainsStock,
                lobby.VesperaGauge,
                lobby.SanctuaryLevel,
                lobby.FailGauge,
                lobby.ExtraHpPercent,
                new Dictionary<int, int>(lobby.SelectedPresets),
                new Dictionary<long, int>(lobby.MemberDeaths),
                new Dictionary<long, int>(lobby.MemberClearedSites),
                new Dictionary<long, int>(lobby.MemberPotionUses));
            PartyRunStoreR1729.SaveMichaelaRuntimeR1800(lobby.Id, System.Text.Json.JsonSerializer.Serialize(snap));
        }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID", "Michaela runtime checkpoint save skipped: " + ex.Message);
        }
    }

    private void RestoreMichaelaRuntimeCheckpoint(Lobby31 lobby)
    {
        if (PartyRunStoreR1729 == null) return;
        try
        {
            string? json = PartyRunStoreR1729.LoadMichaelaRuntimeR1800(lobby.Id);
            if (string.IsNullOrEmpty(json)) return;
            var snap = System.Text.Json.JsonSerializer.Deserialize<MichaelaRuntimeCheckpointR1800>(json);
            if (snap == null) return;
            lobby.Phase = snap.Phase;
            lobby.PhaseCoinsRemaining = snap.PhaseCoinsRemaining;
            lobby.ChainsStock = Math.Clamp(snap.ChainsStock, 0, 5);
            lobby.VesperaGauge = Math.Clamp(snap.VesperaGauge, 0, 10);
            lobby.SanctuaryLevel = snap.SanctuaryLevel;
            lobby.FailGauge = snap.FailGauge;
            lobby.ExtraHpPercent = snap.ExtraHpPercent;
            foreach (var kv in snap.SelectedPresets) lobby.SelectedPresets[kv.Key] = kv.Value;
            foreach (var kv in snap.MemberDeaths) lobby.MemberDeaths[kv.Key] = kv.Value;
            foreach (var kv in snap.MemberClearedSites) lobby.MemberClearedSites[kv.Key] = kv.Value;
            foreach (var kv in snap.MemberPotionUses) lobby.MemberPotionUses[kv.Key] = kv.Value;
        }
        catch (Exception ex) when (ex is System.IO.IOException or System.Text.Json.JsonException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID", "Michaela runtime checkpoint load skipped: " + ex.Message);
        }
    }

    private static List<RaidWorldCn115.TimerValue> BuildActiveMichaelaRuntimeTimers(Lobby31 lobby, DateTimeOffset now)
    {
        var list = new List<RaidWorldCn115.TimerValue>();
        if (lobby.Mode is not (MichaelaMode.Normal or MichaelaMode.Hard) || lobby.Failed)
            return list;

        void AddIfFuture(int mainType, int subType, DateTimeOffset? dueAt)
        {
            if (mainType == 3 || !dueAt.HasValue) return;
            int remain = (int)Math.Ceiling((dueAt.Value - now).TotalSeconds);
            if (remain <= 0) return;
            list.Add(new RaidWorldCn115.TimerValue(mainType, subType, checked((int)dueAt.Value.ToUnixTimeSeconds()), remain));
        }

        if (lobby.ChainsStock < 5)
            AddIfFuture(2, 1, lobby.NextChainRefillAt);

        if (lobby.Phase == 3 && lobby.IntrudeStarted && !lobby.IntrudeCompleted && lobby.IntrudeStage is >= 1 and <= 5)
            AddIfFuture(19, lobby.IntrudeStage, lobby.IntrudeStageDueAt);

        if (lobby.Mode == MichaelaMode.Hard)
        {
            if (lobby.Phase is 2 or 3)
            {
                int bossIdx = lobby.Phase == 2 ? 251 : 351;
                int manualSub = lobby.Phase == 2 ? 11 : 12;
                int unoccSub = lobby.Phase == 2 ? 21 : 31;
                if (lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == bossIdx && !n.Removed) is { } boss)
                {
                    AddIfFuture(boss.ManualTimerIsRed ? 10 : 9, manualSub, boss.ManualTimerDueAt);
                    AddIfFuture(13, unoccSub, boss.UnoccupiedPenaltyDueAt);
                }
                if (!lobby.AngryTimerOn)
                    AddIfFuture(14, lobby.Phase, lobby.AngryStartDueAt);
                else
                    AddIfFuture(16, lobby.Phase, lobby.AngryUnoccupiedDueAt);
            }
            if (lobby.Phase == 2 && lobby.ApocalypseActive)
                AddIfFuture(25, 1, lobby.ApocalypsePenaltyEndAt);
            if (lobby.Phase == 3)
            {
                foreach (var res in lobby.Nodes.Values.Where(n => !n.Removed && n.IsReserveDummy && n.ReviveDueAt.HasValue))
                {
                    int sub = res.ObjectIndex switch { 931 => 101, 932 => 102, 933 => 103, _ => 0 };
                    if (sub > 0) AddIfFuture(23, sub, res.ReviveDueAt);
                }
            }
            if (lobby.ConvergeActive && lobby.ConvergeStage is >= 1 and <= 6)
                AddIfFuture(22, lobby.ConvergeStage, lobby.ConvergeStageDueAt);
            if (lobby.Phase == 5 && lobby.LastShowStartedAt.HasValue)
                AddIfFuture(26, 1, lobby.LastShowStartedAt.Value.AddSeconds(14));
        }
        return list;
    }

    private async Task UnlockHardP3GatekeepersAsync(
        Cn115RaidDirectory.Snapshot group,
        Lobby31 lobby,
        int unlockCount,
        CancellationToken ct)
    {
        var locked = lobby.Nodes.Values
            .Where(n => n.ObjectIndex is 361 or 362 or 363 && !n.Removed && n.Blocked)
            .OrderBy(_ => Random.Shared.Next())
            .Take(unlockCount)
            .ToArray();
        if (locked.Length == 0) return;

        var rows = new List<byte[]>(locked.Length);
        foreach (var gk in locked)
        {
            gk.Blocked = false;
            rows.Add(EncodeMichaelaObjectHp2946(gk));
        }
        byte[] pkt2946 = MichaelaWorldCn115.Encode(MichaelaWorldCn115.ObjectGauges, rows);
        foreach (var mc in group.Members.Where(Current).Select(m => m.Connection!))
            await TrySend(mc, 0, MichaelaWorldCn115.ObjectGauges, pkt2946, ct);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela Hard P3 Lutariel unlocked {locked.Length} gatekeeper(s): {string.Join(",", locked.Select(n => n.ObjectType))}");
    }
}
