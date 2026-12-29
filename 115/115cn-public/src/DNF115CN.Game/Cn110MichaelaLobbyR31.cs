#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.SpecialDungeons;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Resolve the normal mode's actual home dungeon before freezing a recruitment.
// An incompatible map fails admission without acquiring a group lock.
public sealed class Cn110MichaelaLobbyR31
{
    public static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(4);
    public static readonly TimeSpan OfflineGrace = TimeSpan.FromSeconds(300);
    public static bool NormalSolo(Cn115RaidDirectory.Snapshot roster, long actor) =>
        roster.Options.Raid == PvfMichaelaCatalog.RaidId &&
        (Cn110SoloRaidRecruitmentR1726.IsDedicatedSoloOptions(roster.Options.NativeOptions) ||
         (roster.Options.NativeOptions.Length == 6 && roster.Options.NativeOptions[0] == 0 && roster.Options.NativeOptions[1] == 0)) &&
        roster.Leader == actor && roster.Members is [var seat] && seat.Character == actor && seat.Current;

    public static bool CanStart(Cn115RaidDirectory.Snapshot roster, long actor) =>
        roster.Options.Raid == PvfMichaelaCatalog.RaidId &&
        roster.Leader == actor &&
        roster.Members.Length >= 1 &&
        roster.Members.Any(m => m.Character == actor && m.Current);

    public static QuestAdventureProfile ReadHome(PvfGameContent live, PvfAdventureTemplates templates)
    {
        var normal = live.Source.ReadCompiledTable(PvfMichaelaCatalog.NormalPath);
        var home = normal.Records.Single(r => r.Parent == -1 && r.Name == "[HOME DUNGEON INDEX]");
        if (home.Cells is not [var cell] || cell.Tag is not (4 or 5) || cell.Number is not double value
            || value < 1 || value > int.MaxValue || value != Math.Truncate(value))
            throw new InvalidDataException("Invalid Michaela home dungeon index");
        var profile = new PvfAdventureBuilder(live, templates).BuildMichaelaLobby(checked((int)value), templates.Ordinary);
        if (profile.Id != (uint)value || profile.Rooms.Length == 0)
            throw new InvalidDataException("Michaela home scene unavailable");
        return profile with { NoFatigue = true, DisableExperience = true, DisableDrop = true,
            DisableCardReward = true, NoClearGold = true, FreeSkillMaterials = true, Experience = 0 };
    }

    public DateTimeOffset ReadyAt { get; }
    public DateTimeOffset? DisconnectedAt { get; private set; }
    public Cn110MichaelaLobbyR31(DateTimeOffset start) { ReadyAt = start + StartDelay; }
    public bool Ready(DateTimeOffset now) => now >= ReadyAt;
    public bool Expired(DateTimeOffset now) => DisconnectedAt is { } at && now >= at + OfflineGrace;
    public void Disconnect(DateTimeOffset now) => DisconnectedAt ??= now;
    public void Reconnect() => DisconnectedAt = null;
}

internal sealed partial class PvfAdventureBuilder
{
    // The lobby renders only its authored entrance. No boss, scripted encounter or clear cell is synthesized.
    internal QuestAdventureProfile BuildMichaelaLobby(int dungeon,PvfAdventureEnvelope envelope,bool field = false)
    {
        var data = Read(PathFor("dungeon", dungeon));
        var mazes = data.Select((token,index)=>(token,index)).Where(x=>x.token.Kind == 3 && x.token.Label == "maze info").ToArray();
        if (mazes.Length != 1) throw new InvalidDataException("Ambiguous Michaela home maze");
        var header = data[..mazes[0].index];
        var maze = data[mazes[0].index..];
        var origin = PvfSpecialFields.Integers(maze, "start map");
        if (origin.Length < 2 || origin.Length % 2 != 0 || origin.Any(n => n is < 0 or > 255))
            throw new InvalidDataException("Invalid Michaela home entrance");
        var rows = PvfSpecialFields.Field(maze, "map specification");
        int? scene = null;
        var bossCells = new HashSet<(int,int)>();
        if (field && PvfSpecialFields.Integers(maze,"boss map") is [int bx,int by]) bossCells.Add((bx,by));
        for (int i=0; i<rows.Count;)
        {
            string? kind = rows[i++].Text;
            int start = i;
            while (i<rows.Count && rows[i].IsInteger) i++;
            if (i-start < 2) throw new InvalidDataException("Invalid Michaela home cell");
            if (field && kind == "boss") bossCells.Add((rows[start].Bits,rows[start+1].Bits));
            if (rows[start].Bits != origin[0] || rows[start+1].Bits != origin[1]) continue;
            if (scene.HasValue || kind is not ("map" or "boss") || i-start != 3 || rows[start+2].Bits <= 0)
                throw new InvalidDataException("Unverified Michaela home start map");
            scene = rows[start+2].Bits;
        }
        if (!scene.HasValue) throw new InvalidDataException("Michaela home start map missing");
        int basis=PvfSpecialFields.OptionalInteger(maze,"basis level") ?? PvfSpecialFields.Integer(header,"basis level");
        int minimum=Math.Max(PvfSpecialFields.OptionalInteger(header,"minimum required level") ?? 1,
            PvfSpecialFields.OptionalInteger(maze,"minimum required level") ?? 1);
        bool moveMapEvenEnemy = (PvfSpecialFields.OptionalInteger(maze, "move map even enemy") ??
            PvfSpecialFields.OptionalInteger(header, "move map even enemy") ?? 0) != 0;
        bool individualMapMovement = (PvfSpecialFields.OptionalInteger(maze, "individual map movement") ??
            PvfSpecialFields.OptionalInteger(header, "individual map movement") ?? 0) != 0;
        if (field)
        {
            Maze? layout;
            try { layout = ObjectRaidMazeOf(maze); }
            catch (InvalidDataException) { layout = null; } // Only the independently decoded entrance is usable.
            if (layout != null)
            {
                // Boss cells are authored combat rooms, not menu-only destinations.  Keeping
                // them out made the raid impossible to finish.  Put them last so the local
                // linear fallback has an unambiguous terminal room while preserving the PVF graph.
                var cells = layout.Cells
                    .OrderBy(c => c.Key != layout.Start)
                    .ThenBy(c => bossCells.Contains(c.Key) ? 1 : 0)
                    .ThenBy(c => c.Y).ThenBy(c => c.X)
                    .ToArray();
                var rooms = new List<QuestAdventureRoom>();
                int nextActor = 1;
                foreach (var authored in cells)
                    rooms.Add(Room(authored,authored.Map,basis,ref nextActor,story:false,envelope));
                uint[] bossMaps = cells
                    .Where(c => bossCells.Contains(c.Key))
                    .Select(c => checked((uint)c.Map))
                    .Distinct()
                    .ToArray();
                var profile = Profile(dungeon,0,new Maze(layout.Start,(255,255),cells),basis,minimum,0,rooms.ToArray(),envelope) with
                {
                    MoveMapEvenEnemy = moveMapEvenEnemy,
                    IndividualMapMovement = individualMapMovement,
                };
                return bossMaps.Length > 0 ? profile with { AlternativeClearMaps = bossMaps } : profile;
            }
        }
        var cell = new Cell(origin[0],origin[1],scene.Value,0);
        int sequence=1;
        var room=Room(cell,scene.Value,basis,ref sequence,story:false,envelope);
        return Profile(dungeon,0,new Maze(cell.Key,(255,255),[cell]),basis,minimum,0,[room],envelope) with
        {
            MoveMapEvenEnemy = moveMapEvenEnemy,
            IndividualMapMovement = individualMapMovement,
        };
    }
}

public sealed partial class Cn115RaidPreparation
{
    private const string MichaelaContentR1729 = "michaela-raid:15:single:local-v1";
    private const string MichaelaRulesR1729 = "077e92d74f24636930a315b7b0c4f6f8526085f61846cef732d833b9a60be3a5";

    internal sealed record MichaelaLocationLock(int Cell8State, DateTimeOffset? ExpiresAt, int TotalDurationSeconds);

    internal sealed class MichaelaNodeState(int instanceId, MichaelaPvfPresetNode def, int extraHpPercent = 0)
    {
        public int InstanceId { get; set; } = instanceId;
        public int ObjectIndex { get; } = def.ObjectIndex;
        public string ObjectType { get; } = def.ObjectType;
        public int ObjectTypeEnum { get; } = Cn110MichaelaFieldR32.ResolveClientObjectTypeEnum(def.ObjectType);
        public int LocId { get; set; } = def.LocId;
        public int DungeonId { get; } = def.DungeonId;
        public int StaticHp { get; } = checked((int)((long)def.StaticHp * Cn110MichelRaidR39.ScaleHp(extraHpPercent) / 100L));
        public int FaceImageIndex { get; } = def.FaceImageIndex;
        public int StateSymbolId { get; } = def.StateSymbolId;
        public int HpLock { get; } = def.HpLock > 0 ? checked((int)((long)def.HpLock * Cn110MichelRaidR39.ScaleHp(extraHpPercent) / 100L)) : 0;
        public bool ChainTargetable { get; } = def.ChainTargetable;
        public bool IsReserveDummy { get; } = def.IsReserveDummy;
        public bool HpLockActive = def.HpLock > 0;
        public long CurrentHp = checked((long)def.StaticHp * Cn110MichelRaidR39.ScaleHp(extraHpPercent) / 100L);
        public long TotalContribution;
        public long Party1Contribution;
        public long Party2Contribution;
        public long Party3Contribution;
        public int GroggyVal;
        public uint GroggyType;
        public bool Blocked;
        public bool Removed;
        public bool ClearedByObjectDamage;
        public DateTimeOffset? UnoccupiedPenaltyDueAt;
        public DateTimeOffset? ManualTimerDueAt;
        public bool ManualTimerIsRed;
        public DateTimeOffset? ReviveDueAt;
        public bool EnteredSanctuaryForRevive;
        public readonly Dictionary<byte, long> PartySessionOffset = new();
        private readonly Dictionary<byte, long> _partyLastReported = new();

        public long IntrudeDamageCap =>
            HpLock > 0 && HpLock < StaticHp
                ? (long)StaticHp - HpLock
                : Math.Max(1L, (long)StaticHp * 20L / 100L);

        public long IntrudeDefeatThreshold => Math.Max(1L, IntrudeDamageCap - 1L);

        private long EffectiveFloorHp() =>
            ObjectIndex == 350
                ? Math.Max(0L, (long)StaticHp - IntrudeDamageCap)
                : (HpLockActive ? Math.Max(0L, (long)HpLock) : 0L);

        public void RecoverHp(long amount)
        {
            if (amount <= 0 || Removed || IsReserveDummy) return;
            long recover = Math.Min(amount, TotalContribution);
            if (recover <= 0) return;
            long prevOther = Math.Max(0L, TotalContribution - (Party1Contribution + Party2Contribution + Party3Contribution));
            TotalContribution = Math.Max(0L, TotalContribution - recover);
            long partySum = Party1Contribution + Party2Contribution + Party3Contribution;
            long reduce1 = 0, reduce2 = 0, reduce3 = 0;
            if (partySum > TotalContribution && partySum > 0)
            {
                long excess = partySum - TotalContribution;
                reduce1 = Math.Min(Party1Contribution, excess);
                Party1Contribution -= reduce1;
                excess -= reduce1;
                reduce2 = Math.Min(Party2Contribution, excess);
                Party2Contribution -= reduce2;
                excess -= reduce2;
                reduce3 = Math.Min(Party3Contribution, excess);
                Party3Contribution -= reduce3;
            }
            long newOther = Math.Max(0L, TotalContribution - (Party1Contribution + Party2Contribution + Party3Contribution));
            long reduceOther = Math.Max(0L, prevOther - newOther);
            CurrentHp = Math.Min(StaticHp, StaticHp - TotalContribution);
            // Re-anchor active in-combat C2305 session baselines to the post-heal contribution so the next
            // cumulative report applies only new incremental damage (neither erasing the heal nor doubling prior damage).
            foreach (byte partyNo in PartySessionOffset.Keys.ToArray())
            {
                if (_partyLastReported.TryGetValue(partyNo, out long lastReported))
                {
                    PartySessionOffset[partyNo] = GetPartyContribution(partyNo) - lastReported;
                }
                else
                {
                    long reduced = partyNo switch
                    {
                        1 => reduce1,
                        2 => reduce2,
                        3 => reduce3,
                        _ => reduceOther,
                    };
                    PartySessionOffset[partyNo] -= reduced;
                }
            }
        }

        public void ApplySystemDamage(long amount)
        {
            if (amount <= 0 || Removed || IsReserveDummy) return;
            long floorHp = EffectiveFloorHp();
            long maxTotal = Math.Max(TotalContribution, StaticHp - floorHp);
            TotalContribution = Math.Min(maxTotal, TotalContribution + amount);
            CurrentHp = Math.Max(floorHp, StaticHp - TotalContribution);
        }

        public long GetPartyContribution(byte partyNo) => partyNo switch
        {
            1 => Party1Contribution,
            2 => Party2Contribution,
            3 => Party3Contribution,
            _ => Math.Max(0L, TotalContribution - Party1Contribution - Party2Contribution - Party3Contribution),
        };

        public void ApplyCumulativePartyDamage(byte partyNo, long reportedTotal)
        {
            // CN 115 client C2305 reports cumulative damage as either negative or positive int64 depending on client build.
            long reported = reportedTotal == long.MinValue ? long.MaxValue : Math.Abs(reportedTotal);
            if (reported <= 0) return;
            long floorHp = EffectiveFloorHp();
            long prevParty = GetPartyContribution(partyNo);
            long otherParties = Math.Max(0L, TotalContribution - prevParty);
            if (!PartySessionOffset.TryGetValue(partyNo, out long offset))
            {
                offset = (prevParty > 0 && reported < prevParty) ? prevParty : 0L;
                PartySessionOffset[partyNo] = offset;
                _partyLastReported[partyNo] = reported;
            }
            else
            {
                _partyLastReported[partyNo] = Math.Max(_partyLastReported.GetValueOrDefault(partyNo), reported);
            }
            long effectiveTotal = offset > 0 && reported > long.MaxValue - offset
                ? long.MaxValue
                : offset + reported;
            long maxForParty = Math.Max(0L, StaticHp - floorHp - otherParties);
            long nextParty = Math.Clamp(effectiveTotal, prevParty, Math.Max(prevParty, maxForParty));
            // DNF(1).exe sub_145e1dda0 truncates (long long)((10000.0 / maxHp) * delta), which can stop 1 unit short
            // of the lethal floor (9999/10000 on normal bosses, or IntrudeDamageCap - 1 on 350). Snap that 1-unit
            // truncation cleanly so S2946 shows 0 remaining HP (or exact Intrude floor) without soft-locking.
            long nextTotal = otherParties + nextParty;
            if ((ObjectIndex == 350 || !HpLockActive) && StaticHp > 0 && nextTotal > 0 &&
                (StaticHp - floorHp) - nextTotal == 1L)
            {
                nextParty = Math.Max(nextParty, maxForParty);
                nextTotal = otherParties + nextParty;
            }
            long appliedDelta = nextParty - prevParty;
            if (appliedDelta <= 0) return;
            switch (partyNo)
            {
                case 1: Party1Contribution = nextParty; break;
                case 2: Party2Contribution = nextParty; break;
                case 3: Party3Contribution = nextParty; break;
            }
            TotalContribution = nextTotal;
            CurrentHp = Math.Max(floorHp, StaticHp - TotalContribution);
        }

        public bool IsDefeatedByObjectDamage()
        {
            if (ObjectIndex == 350)
            {
                // DNF(1).exe sub_145e1dda0 truncates (long long)((10000.0 / maxHp) * delta), which can report (cap - 1) at 80.00% HP.
                long floorHp = EffectiveFloorHp();
                return StaticHp > 0 && TotalContribution > 0 &&
                       (CurrentHp <= floorHp + 1L || TotalContribution >= IntrudeDefeatThreshold);
            }
            return !HpLockActive && StaticHp > 0 && TotalContribution > 0 && CurrentHp <= 1L;
        }
    }

    private sealed class Lobby31(string id, SpecialDungeonOwner owner, SpecialDungeonOwner[] owners, bool dedicatedSolo, MichaelaMode mode, QuestAdventureProfile home, DateTimeOffset start)
    {
        public string Id { get; } = id;
        public SpecialDungeonOwner Owner { get; } = owner;
        public SpecialDungeonOwner[] Owners { get; } = owners;
        public bool DedicatedSolo { get; } = dedicatedSolo;
        public MichaelaMode Mode { get; } = mode;
        public QuestAdventureProfile Home { get; } = home;
        public Cn110MichaelaLobbyR31 Clock { get; } = new(start);
        public bool CountdownSent;
        public bool Presented;
        public bool Announced;
        public bool VisitedField;
        public byte Phase = mode == MichaelaMode.Hard ? (byte)2 : (byte)1;
        public int FailGauge = mode == MichaelaMode.Hard ? 7500 : 10000;
        public int MaxFailGauge = mode == MichaelaMode.Hard ? 7500 : 10000;
        public int ChainsStock = mode == MichaelaMode.Hard ? 3 : 1;
        public int VesperaGauge = 0;
        public int SanctuaryLevel = 0;
        public int ArkAngelKillStack = 0;
        public DateTimeOffset? LastShowStartedAt;
        public int[] MatchSanctuaryRadius = [1, 1, 1];
        public int MatchBossUnlockCount;
        public int SingleWeekDungeonId;
        public int SingleSavePoint;
        public int TotalClears;
        public DateTimeOffset? WorldStartedAt;
        public DateTimeOffset? SanctuaryCycleStartedAt;
        public DateTimeOffset? LastSanctuaryTickAt;
        public bool SanctuaryStopped;
        public int? ActiveLocationId;
        public uint? ActiveDungeonId;
        public bool AstrolabeCombat;
        public DateTimeOffset? CombatClearedAt;
        public bool PhaseTransitioning;
        public readonly HashSet<int> ClearedFieldLocations = new();
        public readonly Dictionary<int, MichaelaNodeState> Nodes = new();
        public readonly Dictionary<long, int> MemberLocations = new();
        public readonly Dictionary<long, long> MemberScores = new();
        public int NextObjectInstanceId = 1;
        public readonly HashSet<long> OpeningShownMembers = new();
        public readonly Dictionary<long, int> FieldEntryGenerations = new();
        public readonly HashSet<long> PresentedMembers = new();
        public readonly HashSet<long> AnnouncedMembers = new();
        // CN 1.1.0 does not enter the Michaela scene directly from C2089.
        // It first projects a same-channel party, waits for the client's C12
        // acknowledgement, then publishes the raid world about four seconds
        // later.  Keep both phases explicit so TickMichaela cannot race ahead.
        public bool NativePartyPendingR1784;
        public bool NativePartyProjectedR1784;
        public bool NativeWorldProjectedR1784;
        public bool NativeWorldTransitioningR1794;
        public Cn110MichaelaOpeningR33? Opening;
        public readonly HashSet<long> MenuOwners = new();
        public readonly HashSet<long> FieldMembers = new();
        public readonly Cn110MichaelaFieldR32.Requests FieldRequests = new();
        public int CurrentLocation = 2;
        public readonly HashSet<int> ClearedLocations = new();
        public bool TeleportRouteActive;
        public readonly int[] MichaelaRoute = new int[11] { 2, 18, 19, 13, 14, 9, 10, 4, 5, 7, 16 };
        // Hard/Normal runtime state (official michaelaraid.hard.ctp / michaelaraid.hard.object.ctp)
        public readonly Dictionary<int, MichaelaLocationLock> LocationLocks = new();
        public readonly HashSet<int> ReservedLocationLocks = new();
        public readonly Dictionary<byte, int> PartyPendingChainDestLoc = new();
        public DateTimeOffset? NextChainRefillAt;
        public DateTimeOffset? LastRuntimeTickAt;
        public DateTimeOffset? NextNaturalFailDrainAt;
        public int AngryObjectIndex;
        public DateTimeOffset? AngryStartDueAt;
        public bool AngryTimerOn;
        public DateTimeOffset? AngryUnoccupiedDueAt;
        public int[] LossCounts = [0, 0, 0];
        public int[] BurstCounts = [0, 0, 0];
        public int ApocalypseGauge;
        public bool ApocalypseActive;
        public DateTimeOffset? ApocalypsePenaltyEndAt;
        public int TruthGauge = -7;
        public bool DemiGodSystemActive;
        public int UiMichaelaTimerAbort;
        public int UiExecutionTarget;
        public bool BlockTeleportFlag;
        public bool FailGuardFlag;
        public bool DungeonRetryResetFlag;
        public bool PhaseRuntimeInitialized;
        // Hard/Normal P3 Intrude (3P_MICHAELA_INTRUDE)
        public DateTimeOffset? IntrudePendingAt;
        public DateTimeOffset? IntrudeLoadFallbackAt;
        public bool IntrudeStarted;
        public bool IntrudeCompleted;
        public bool IntrudeFadeCleared;
        public int IntrudeStage;
        public DateTimeOffset? IntrudeStageDueAt;
        public int IntrudeProgress;
        public int IntrudeRemainSec;
        public readonly HashSet<long> IntrudeBoundMembers = new();
        // Hard P3/P4 Converge
        public bool ConvergeActive;
        public int ConvergeStage;
        public DateTimeOffset? ConvergeStageDueAt;
        public int ConvergeProgress;
        public int PickedDemiGodActorId;
        public int[] BattleValues = [0, 0, 0];
        // Per-member 180s dungeon retry cooldown & shared 12 phase coins
        public readonly Dictionary<long, Dictionary<int, DateTimeOffset>> MemberDungeonRetries = new();
        public readonly Dictionary<long, DateTimeOffset> MemberRecoveryUntil = new();
        public int PhaseCoinsRemaining = 12;
        public bool Failed;
        // Wave 4 parity fields: ExtraHP (+50%..+500%), selected opening presets, Normal P1 Narthex 120s->300s penalty,
        // per-member revive wait (5..30s), cleared sites (Match >=2 gate), potion uses (cap 8), Hard 35% auction.
        public int ExtraHpPercent;
        public readonly Dictionary<int, int> SelectedPresets = new();
        public DateTimeOffset? NarthexSwitchDueAt;
        public bool NarthexPenaltyActive;
        public DateTimeOffset? NarthexPenaltyEndAt;
        public readonly Dictionary<long, int> MemberDeaths = new();
        public readonly Dictionary<long, DateTimeOffset> MemberReviveReadyAt = new();
        public readonly Dictionary<long, int> MemberClearedSites = new();
        public readonly Dictionary<long, int> MemberPotionUses = new();
        public RaidAuction? HardAuction;
        public SpecialDungeonOwner[] HardAuctionOwners = [];
        public readonly HashSet<long> DepartedAfterSettlement = new();
        public bool HardAuctionOpened;
        public bool HardAuctionModelSent;
        public int HardAuctionStartedIndex = -1;
        public long HardAuctionRevisionSent = -1;
        public RaidAuction.Stage HardAuctionStageSent;
        public bool HardAuctionCompleteSent;
    }

    internal static int ParseMichaelaExtraHpPercent(ReadOnlySpan<byte> options)
    {
        if (options.Length < 6 || options[5] == 0) return 0;
        byte raw = options[5];
        return raw <= 10 ? raw * 50 : Math.Min(500, (int)raw);
    }

    public MichaelaHardRulesOptions MichaelaHardRules { get; set; } = new();

    private bool michaelaOnlyLoop;
    private readonly Dictionary<uint, Lobby31> michaelaLobbies = new();
    private Func<QuestAdventureProfile>? michaelaHome;
    public SqliteSpecialDungeonStore? PartyRunStoreR1729 { private get; set; }
    public Cn110MichaelaSingleAwardsR1730? MichaelaSingleAwardsR1730 { get; private set; }

    private void AttachMichaelaSingleAwardsR1730(
        PvfRaidRewardsCatalog rewardCatalog,
        SqliteInventoryStore storage,
        Cn115ContentRewards rewards)
    {
        if (PartyRunStoreR1729 == null)
            throw new InvalidOperationException("Michaela durable run store must be attached before rewards");
        MichaelaSingleAwardsR1730 = new(
            rewardCatalog, PartyRunStoreR1729, storage, rewards, () => runs.Access);
        DiregieSingleAwardsR1740 = new(
            rewardCatalog, PartyRunStoreR1729, storage, rewards, () => runs.Access);
    }

    private Lazy<Cn110MichaelaOpeningR33.Rules?>? openingRules;
    public void AttachMichaelaLobby(Func<QuestAdventureProfile> readHome, Func<GameConnectionState, bool> _,
        Func<Cn110MichaelaOpeningR33.Rules?>? readOpening = null)
    {
        var home = new Lazy<QuestAdventureProfile>(readHome);
        michaelaHome = () => home.Value;
        if (readOpening != null) openingRules = new(readOpening);
    }

    public void WarmupMichaelaRoutes()
    {
        _ = michaelaHome?.Invoke();
        _ = michaelaField?.Value;
        Cn110MichaelaFieldR32.WarmupWorldDungeons();
        _ = openingRules?.Value;
        var world = Cn110MichaelaFieldR32.GetWorldData();
        int normalP1 = world.PhaseNodes.TryGetValue(1, out var np1) ? np1.Count : 0;
        int hardP2 = world.HardPhaseNodes.TryGetValue(2, out var hp2) ? hp2.Count : 0;
        int matchTotal = world.MatchPhaseNodes.Values.Sum(v => v.Count);
        int scoreBytes = MichaelaWorldCn115.LayoutFor(MichaelaWorldCn115.Score).RecordBytes;
        int rankBytes = MichaelaWorldCn115.LayoutFor(MichaelaWorldCn115.Ranking).RecordBytes *
            (MichaelaWorldCn115.LayoutFor(MichaelaWorldCn115.Ranking).FixedCount ?? 0);
        log.Write(ProtocolLogLevel.Info, "RAID",
            $"Michaela parity engine ready [tag={MichaelaParityLogTag}] modes=Single,Match,Normal,Hard normalP1Nodes={normalP1} hardP2Nodes={hardP2} matchNodes={matchTotal} singleRoutes={world.SingleRoutes.Count} score2950Bytes={scoreBytes} ranking2951Bytes={rankBytes}");
    }

    private async Task StartMichaelaLobby(GameConnectionState c, Cn115RaidDirectory.Snapshot roster,
        byte[] body, ushort sequence, CancellationToken ct)
    {
        long actor = c.Session.SelectedCharacterId!.Value;
        var key = (c.ConnectionId, actor, sequence);
        if (receipts.TryGetValue(key, out var receipt))
        {
            if (receipt.Raid == roster.Key && body.AsSpan().SequenceEqual(receipt.Identity))
                await TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct);
            return;
        }
        // CN110's native single-player button already supplies an unambiguous
        // raid id/options/one-member roster. Full-directory deployments do not
        // necessarily label its town channel as type 121, so that label must
        // not veto an otherwise owned single-player run.
        if (adventure == null || michaelaHome == null ||
            !Cn110MichaelaLobbyR31.CanStart(roster, actor))
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                $"Michaela start rejected [tag={MichaelaParityLogTag}] group={roster.Key} actor={actor}: ineligible roster or missing home",
                c.ConnectionId);
            return;
        }
        bool changed = false;
        if (!michaelaLobbies.TryGetValue(roster.Key, out var lobby))
        {
            if (roster.RunId != null || !Cn110CharacterBulk.InTown(c) || !c.QuestTownId.HasValue ||
                c.PendingReturnTownCharacterId.HasValue || c.PendingTownTeleport.HasValue) return;
            QuestAdventureProfile home;
            try
            {
                home = michaelaHome();
                foreach (var seatMember in roster.Members.Where(Current))
                    adventure.ValidateLegacyRaidMember(seatMember.Connection!, home);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                or PvfFormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
            {
                log.Write(ProtocolLogLevel.Warn, "RAID", $"Michaela home rejected [tag={MichaelaParityLogTag}]: " + ex.Message, c.ConnectionId);
                return;
            }
            var leaderSeat = roster.Members.First(m => m.Character == actor);
            var ownerR1729 = new SpecialDungeonOwner(leaderSeat.Account, actor);
            var ownersR1729 = roster.Members.Select(m => new SpecialDungeonOwner(m.Account, m.Character)).ToArray();
            MichaelaMode mode = PvfMichaelaCatalog.ResolveMode(roster.Options.NativeOptions);
            bool dedicatedSolo = mode == MichaelaMode.Single;
            bool wasBlocked = false;
            Lobby31? restoredR1749 = PartyRunStoreR1729 != null && ownersR1729.Length == 1
                ? RestoreMichaelaRunR1749(c,roster,ownerR1729,home,out wasBlocked)
                : null;
            if (wasBlocked)
            {
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Michaela restore blocked [tag={MichaelaParityLogTag}] group={roster.Key} actor={actor}; previous durable run preserved",
                    c.ConnectionId);
                return;
            }
            if (restoredR1749 != null)
            {
                lobby = restoredR1749;
                changed = true;
            }
            else
            {
            if (!ReleaseDetachedCrossRaidRunsR1789(c, ownersR1729, MichaelaContentR1729, out string? blockedCrossNoticeR1796))
            {
                await TrySend(c, 0, 488, Cn110RaidWave3.Notice(
                    blockedCrossNoticeR1796 ?? "检测到其他攻坚战未完成的阶段进度，原进度已保留。请先完成原进度或输入 #raid abandon 明确放弃。"), ct);
                return;
            }
            string runIdR1729 = Guid.NewGuid().ToString("N");
            byte[] startResponseR1729 = RaidVoteCn115.StartResponse();
            byte[] payloadR1729 = Encoding.UTF8.GetBytes(
                $"raid=15;mode={PvfMichaelaCatalog.RewardDifficulty(mode)};server={roster.Server};channel={roster.Channel};group={roster.Key};home={home.Id};members={ownersR1729.Length}");
            if (PartyRunStoreR1729 != null && !PartyRunStoreR1729.BeginPartyRunR1729(ownerR1729, runIdR1729, MichaelaContentR1729,
                MichaelaRulesR1729, payloadR1729, body, startResponseR1729, ownersR1729))
            {
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    $"Michaela durable run conflict [tag={MichaelaParityLogTag}] group={roster.Key} run={runIdR1729}",
                    c.ConnectionId);
                return;
            }
            lobby = new(runIdR1729, ownerR1729, ownersR1729, dedicatedSolo, mode, home, Clock.GetUtcNow())
            {
                ExtraHpPercent = ParseMichaelaExtraHpPercent(roster.Options.NativeOptions),
            };
            if (openingRules != null && mode == MichaelaMode.Normal)
            {
                try { lobby.Opening = openingRules.Value?.Start(lobby.Clock.ReadyAt,Random.Shared); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or PvfFormatException or InvalidOperationException
                    or ArgumentException or OverflowException or KeyNotFoundException)
                { log.Write(ProtocolLogLevel.Warn, "RAID", "Michaela opening unavailable: " + ex.Message, c.ConnectionId); }
            }
            try
            {
                roster = raids.BindRun(c, lobby.Id);
                michaelaLobbies.Add(roster.Key, lobby);
            }
            catch
            {
                if (PartyRunStoreR1729 != null)
                {
                    foreach (var memberOwner in ownersR1729)
                        PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberOwner, lobby.Id, "cancelled",
                            Encoding.UTF8.GetBytes($"michaela-bind-failed:{lobby.Id}:{memberOwner.Character}"), [0x01]);
                }
                throw;
            }
            changed = true;
            }
        }
        else if (roster.RunId != lobby.Id) return;
        else if (lobby.Presented && c.QuestAdventure == null && Cn110CharacterBulk.InTown(c))
        {
            lobby.Presented = false;
            lobby.Announced = false;
            lobby.PresentedMembers.Remove(actor);
            lobby.AnnouncedMembers.Remove(actor);
            changed = true;
        }
        if (changed) receipts.Add(key, new Receipt(body, roster.Key));
        if (!lobby.NativePartyProjectedR1784)
        {
            lobby.NativePartyPendingR1784 = true;
            if (!await PublishMichaelaNativePartyR1784(c, roster, lobby, ct))
            {
                lobby.NativePartyPendingR1784 = false;
                return;
            }
            lobby.NativePartyProjectedR1784 = true;
        }
        else
        {
            await TrySend(c, 1, 2089, RaidVoteCn115.StartResponse(), ct);
        }
        PartyRunSnapshotR1725? resumedR1749 = PartyRunStoreR1729?.PartySnapshotR1725(lobby.Owner,lobby.Id);
        PartyRunMemberR1725? resumedMemberR1749 = resumedR1749?.Members.SingleOrDefault(row => row.Owner == lobby.Owner);
        if (resumedR1749 is { Closed: false } && resumedMemberR1749 is { Active: true, Cleared: true })
        {
            await RetryMichaelaSingleResultR1732(c,lobby.Id,ct);
            return;
        }
        Schedule(michaelaOnly: true);
        await TickMichaela(roster.Key, lobby, Clock.GetUtcNow(), ct);
    }

    private async Task TickMichaela(uint key, Lobby31 lobby, DateTimeOffset now, CancellationToken ct)
    {
        var group = raids.Find(key);
        if (group?.RunId != lobby.Id || group.Members.Length == 0)
        {
            EndMichaela(key,lobby);
            return;
        }
        var connectedMembers = group.Members
            .Where(m => m.Connection != null && Current(m) && raids.SameEntry(group.Server, group.Channel, m.Connection.Cn115ServerNo, m.Connection.Cn115ChannelNo))
            .ToArray();
        if (lobby.Mode == MichaelaMode.Normal && lobby.TotalClears == 0 && lobby.Opening?.At(now, SquadFriendly).Failed == true)
        {
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Michaela opening timeout [tag={MichaelaParityLogTag}] group={key} run={lobby.Id}; closing run");
            foreach (var seat in connectedMembers)
            {
                var mc = seat.Connection!;
                if (lobby.MenuOwners.Remove(mc.ConnectionId) && mc.QuestDungeonMenu)
                {
                    mc.QuestDungeonMenu = false;
                    await TrySend(mc,0,132,new byte[1],ct);
                }
                await adventure!.ExitMichaelaLobby(mc,seat.Account,seat.Character,lobby.Id,ct);
                await TrySend(mc,0,9,PartyCn115.EncodeDisband((ushort)key,mc.Cn115ServerNo,mc.Cn115ChannelNo),ct);
                await TrySend(mc,0,578,RaidCommandCn115.Remove(key),ct);
            }
            EndMichaela(key,lobby);
            return;
        }
        if (connectedMembers.Length == 0)
        {
            lobby.Clock.Disconnect(now);
            if (lobby.HardAuction != null)
            {
                await TickMichaelaHardAuctionAsync(key, group, lobby, now, ct);
                if (!michaelaLobbies.ContainsKey(key)) return;
            }
            if (lobby.Clock.Expired(now)) EndMichaela(key,lobby);
            return;
        }
        if (lobby.Clock.DisconnectedAt.HasValue) lobby.Clock.Reconnect();
        if (adventure == null) return;
        if (!lobby.CountdownSent)
        {
            if (!lobby.Clock.Ready(now))
            {
                foreach (var seat in connectedMembers)
                    await TrySend(seat.Connection!,0,581,Array.Empty<byte>(),ct);
            }
            lobby.CountdownSent = true;
        }
        if (!lobby.Clock.Ready(now)) return;
        if (!lobby.NativeWorldProjectedR1784) return;
        foreach (var seat in connectedMembers)
        {
            var c = seat.Connection!;
            var ownerR620 = c.Session.ReadIdentity();
            bool CurrentR620() => ownerR620.Account == seat.Account && ownerR620.Character == seat.Character &&
                c.Session.Owns(ownerR620) && Current(seat) && !c.Disconnected.IsCancellationRequested;
            if (!CurrentR620()) continue;
            if (lobby.DepartedAfterSettlement.Contains(seat.Character)) continue;
            if (!lobby.PresentedMembers.Contains(seat.Character))
            {
                if (c.QuestAdventure is { } scene && scene.MichaelaLobbyId != lobby.Id) continue;
                if (c.QuestDungeonMenu || c.PendingReturnTownCharacterId.HasValue || c.PendingTownTeleport.HasValue) continue;
                QuestAdventureProfile destination = lobby.Home;
                if (lobby.FieldMembers.Contains(seat.Character))
                {
                    QuestAdventureProfile? activeStage = lobby.AstrolabeCombat && lobby.ActiveDungeonId is uint activeDgn
                        ? Cn110MichaelaFieldR32.GetWorldData().TryGetStageProfile(checked((int)activeDgn))
                        : null;
                    if (activeStage != null || michaelaField != null)
                    {
                        try
                        {
                            destination = activeStage ?? michaelaField!.Value;
                            adventure.ValidateLegacyRaidMember(c,destination);
                        }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                            or PvfFormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
                        {
                            log.Write(ProtocolLogLevel.Warn,"RAID",$"Michaela direct field rejected [tag={MichaelaParityLogTag}]: " + ex.Message,c.ConnectionId);
                            continue;
                        }
                    }
                }
                if (!await adventure.EnterMichaelaLobby(c,seat.Account,seat.Character,lobby.Id,destination,ct)) continue;
                if (!CurrentR620()) continue;
                await BroadcastMichaelaParticipantOpR2Async(group, checked((int)destination.Id), 1, [checked((ushort)seat.Character)], ct);
                lobby.PresentedMembers.Add(seat.Character);
                lobby.Presented = true;
                lobby.VisitedField = destination.Id != lobby.Home.Id;
                lobby.AnnouncedMembers.Add(seat.Character);
                lobby.Announced = true;
            }
        }
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard &&
            lobby.WorldStartedAt.HasValue &&
            !lobby.PhaseTransitioning &&
            !lobby.SanctuaryStopped &&
            (lobby.LastSanctuaryTickAt == null || now - lobby.LastSanctuaryTickAt.Value >= TimeSpan.FromSeconds(1)))
        {
            DateTimeOffset cycleOrigin = lobby.SanctuaryCycleStartedAt ?? lobby.WorldStartedAt.Value;
            if (now > cycleOrigin)
            {
                lobby.LastSanctuaryTickAt = now;
                await BroadcastMichaelaSanctuaryTickR2Async(group, lobby, now, ct);
            }
        }
        if (lobby.Mode is MichaelaMode.Normal or MichaelaMode.Hard &&
            lobby.WorldStartedAt.HasValue &&
            !lobby.PhaseTransitioning &&
            !lobby.Failed)
        {
            await TickMichaelaHardRuntimeAsync(key, group, lobby, now, ct);
            if (lobby.Failed || !michaelaLobbies.ContainsKey(key))
                return;
        }
        if (lobby.AstrolabeCombat && lobby.CombatClearedAt is { } combatClearedAt && !lobby.PhaseTransitioning &&
            now - combatClearedAt >= TimeSpan.FromSeconds(2))
        {
            var driver = connectedMembers.FirstOrDefault(m =>
                m.Connection?.QuestAdventure is { Clear: true } sc && sc.MichaelaLobbyId == lobby.Id && sc.Profile.Id != lobby.Home.Id)
                ?? connectedMembers.FirstOrDefault(m =>
                    m.Connection?.QuestAdventure is { } sc && sc.MichaelaLobbyId == lobby.Id && sc.Profile.Id != lobby.Home.Id);
            if (driver?.Connection != null)
                await AdvanceMichaelaClearedCombatR2Async(driver.Connection, group, lobby, ct);
        }
        if (lobby.HardAuction != null)
        {
            await TickMichaelaHardAuctionAsync(key, group, lobby, now, ct);
            if (!michaelaLobbies.ContainsKey(key)) return;
        }
        if (lobby.Mode == MichaelaMode.Hard && lobby.Phase == 5 && lobby.LastShowStartedAt is { } lastShowAt &&
            !lobby.PhaseTransitioning && now - lastShowAt >= TimeSpan.FromSeconds(14))
        {
            var driver = connectedMembers.FirstOrDefault(m => m.Connection != null);
            if (driver?.Connection != null)
            {
                if (lobby.Nodes.Values.FirstOrDefault(n => n.ObjectIndex == 551 && !n.Removed) is { } lastShowNode)
                {
                    lastShowNode.ClearedByObjectDamage = true;
                    await PublishMichaelaClearedNodeNoticeR2Async(driver.Connection, group, lobby, driver.Connection.QuestAdventure, ct, lastShowNode);
                }
                await AdvanceMichaelaClearedCombatR2Async(driver.Connection, group, lobby, ct);
            }
        }
    }

    private void EndMichaela(uint key, Lobby31 lobby)
    {
        if (PartyRunStoreR1729 != null)
        {
            PartyRunSnapshotR1725? snapshotR1729 = PartyRunStoreR1729.PartySnapshotR1725(lobby.Owner,lobby.Id);
            if (snapshotR1729 is { Closed: false })
            {
                foreach (var memberR1729 in snapshotR1729.Members.Where(m => m.Active))
                {
                    if (memberR1729.Cleared || memberR1729.RewardCommitted || memberR1729.RewardDelivered)
                    {
                        log.Write(ProtocolLogLevel.Info,"RAID",
                            $"Michaela durable settlement retained for reconnect: {lobby.Id} actor={memberR1729.Owner.Character} " +
                            $"cleared={memberR1729.Cleared} committed={memberR1729.RewardCommitted} delivered={memberR1729.RewardDelivered}");
                    }
                    else
                    {
                        string phaseR1729 = memberR1729.Loaded ? "abandoned" : "cancelled";
                        if (!PartyRunStoreR1729.AcknowledgePartyMemberR1725(memberR1729.Owner,lobby.Id,phaseR1729,
                            Encoding.UTF8.GetBytes($"michaela-close:{lobby.Id}:{memberR1729.Owner.Character}:{phaseR1729}"),[0x01]))
                            log.Write(ProtocolLogLevel.Warn,"RAID","Michaela durable run did not close: " + lobby.Id);
                    }
                }
            }
        }
        Auction?.DetachMichaelaBid(lobby.Id, lobby.HardAuction, lobby.HardAuctionOwners);
        raids.ReleaseRun(lobby.Id);
        michaelaLobbies.Remove(key);
        PartyRunStoreR1729?.DeleteMichaelaRuntimeR1800(lobby.Id);
    }

    private async Task ReconcileMichaela(GameConnectionState c, CancellationToken ct)
    {
        if (c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long actor) return;
        var roster = raids.FindOwned(account, actor);
        if (roster == null || !michaelaLobbies.TryGetValue(roster.Key,out var lobby) || roster.RunId != lobby.Id) return;
        var member = roster.Members.FirstOrDefault(m => m.Account == account && m.Character == actor);
        if (member == null) return;
        var now = Clock.GetUtcNow();
        if (!roster.Members.Any(Current)) lobby.Clock.Disconnect(now);
        if (lobby.Clock.Expired(now)) { EndMichaela(roster.Key,lobby); return; }
        if (c.Disconnected.IsCancellationRequested || c.StreamBroken || c.QuestTownId == null ||
            !raids.SameEntry(roster.Server,roster.Channel,c.Cn115ServerNo,c.Cn115ChannelNo)) return;
        if ((member.Connection != c && !Current(member)) || (member.Connection == c && lobby.Clock.DisconnectedAt.HasValue && Current(member)))
        {
            if (member.Connection != c)
            {
                raids.AttachRun(c, lobby.Id);
                roster = raids.FindOwned(account, actor) ?? roster;
            }
            lobby.Clock.Reconnect();
            if (lobby.DepartedAfterSettlement.Contains(actor))
            {
                if (lobby.HardAuction != null)
                    await SyncMichaelaHardAuctionToMemberAsync(c, roster, lobby, ct);
                return;
            }
            lobby.OpeningShownMembers.Remove(actor);
            lobby.PresentedMembers.Remove(actor);
            lobby.AnnouncedMembers.Remove(actor);
            if (roster.Members.Length == 1) { lobby.Presented = false; lobby.Announced = false; }
            if (lobby.NativeWorldProjectedR1784)
                await PublishMichaelaWorldSnapshotR2Async(roster, lobby, resetSymbols: true, ct, targetOnly: c);
            if (lobby.HardAuction != null)
                await SyncMichaelaHardAuctionToMemberAsync(c, roster, lobby, ct);
        }
        var owner = new SpecialDungeonOwner(account, actor);
        PartyRunSnapshotR1725? durableR1732 = PartyRunStoreR1729?.PartySnapshotR1725(owner,lobby.Id);
        PartyRunMemberR1725? durableMemberR1732 = durableR1732?.Members.SingleOrDefault(row => row.Owner == owner);
        if (durableR1732 is { Closed: false } && durableMemberR1732 is { Active: true, Cleared: true })
        {
            await RetryMichaelaSingleResultR1732(c,lobby.Id,ct);
            return;
        }
        await TickMichaela(roster.Key,lobby,now,ct);
    }

    private async Task<bool> LeaveMichaela(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var roster = raids.Find(c);
        if (roster == null || !michaelaLobbies.TryGetValue(roster.Key,out var lobby) || roster.RunId != lobby.Id)
            return false;
        if (frame.Length != 21 || c.Cn115KeyMaterial is not {Length:334} keys || c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long actor)
            return true;
        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(11));
        var key = (c.ConnectionId, actor, seq);
        if (modernLeaves.ContainsKey(key)) return true; // Late replays must not release a new group.
        byte[] body = Cn115PacketCipher.Transform(keys,657,frame.Span.Slice(13),false);
        if (BinaryPrimitives.ReadUInt16LittleEndian(body) != actor || body.AsSpan(2).IndexOfAnyExcept((byte)0) >= 0 || c.QuestAdventure is { } scene && scene.MichaelaLobbyId != lobby.Id)
            return true;
        if (adventure == null) return true;
        await adventure.ExitMichaelaLobby(c,account,actor,lobby.Id,ct);
        var ack = new Cn110ModernRaidLeaveDeliveryR80(c,account,actor,body,roster.Key,roster.Options.Raid,lobby.Id);
        modernLeaves.Add(key,ack);
        lobby.PresentedMembers.Remove(actor);
        lobby.AnnouncedMembers.Remove(actor);
        lobby.OpeningShownMembers.Remove(actor);
        lobby.MenuOwners.Remove(c.ConnectionId);
        lobby.FieldMembers.Remove(actor);
        bool remainingActive = roster.Members.Any(m => m.Character != actor && Current(m));
        if (!remainingActive)
        {
            EndMichaela(roster.Key,lobby);
        }
        else if (PartyRunStoreR1729 != null)
        {
            var leavingOwner = new SpecialDungeonOwner(account, actor);
            PartyRunSnapshotR1725? snap = PartyRunStoreR1729.PartySnapshotR1725(leavingOwner, lobby.Id);
            PartyRunMemberR1725? memberSnap = snap?.Members.SingleOrDefault(m => m.Owner == leavingOwner);
            if (memberSnap is { Active: true })
            {
                string phase = memberSnap.Loaded ? "abandoned" : "cancelled";
                PartyRunStoreR1729.AcknowledgePartyMemberR1725(leavingOwner, lobby.Id, phase,
                    Encoding.UTF8.GetBytes($"michaela-leave:{lobby.Id}:{actor}:{phase}"), [1]);
            }
        }
        await RetryModernDepartures(ct);
        return true;
    }
}

public sealed partial class Cn115QuestAdventure
{
    public SqliteSpecialDungeonStore? PartyRunStoreR1729 { private get; set; }

    private async Task<bool> HandleMichaelaLobby(GameConnectionState c, QuestAdventureState state, ushort op,
        ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (op == 37)
        {
            byte[] loadingIdentityR1729 = frame.Length == 29
                ? Cn115PacketCipher.Transform(c.Cn115KeyMaterial!,37,frame.Span[13..],false)
                : Array.Empty<byte>();
            if (loadingIdentityR1729.Length == 16 && loadingIdentityR1729.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                var ownerR600 = c.Session.ReadIdentity();
                bool CurrentR600() => c.Session.Owns(ownerR600) &&
                    ReferenceEquals(c.QuestAdventure,state) && !c.Disconnected.IsCancellationRequested;
                if (!CurrentR600()) return true;
                if (PartyRunStoreR1729 == null || state.MichaelaLobbyId == null ||
                    ownerR600.Account is not long accountR1729 || ownerR600.Character is not long characterR1729 ||
                    !PartyRunStoreR1729.AcknowledgePartyMemberR1725(
                        new SpecialDungeonOwner(accountR1729,characterR1729),state.MichaelaLobbyId,"loaded",
                        loadingIdentityR1729,Convert.FromHexString(state.Profile.LoadingResultHex))) return true;
                await Send(c,1,37,Convert.FromHexString(state.Profile.LoadingAckHex),ct);
                if (!CurrentR600()) return true;
                await Send(c,0,30,Convert.FromHexString(state.Profile.LoadingResultHex),ct);
                if (!CurrentR600()) return true;
                state.Loaded = true;
            }
            return true;
        }
        // C42 follows the normal return-town path. Never settle a lobby as an ordinary dungeon.
        return op is 15 or 16 or 33 or 39 or 43 or 45 or 46 or 69 or 70 or 71 or 72;
    }

    internal Task<bool> EnterMichaelaLobby(GameConnectionState c, long account, long actor, string id,
        QuestAdventureProfile source, CancellationToken ct, int initialRoom = 0) =>
        EnterMichaelaLobbyCore(c, account, actor, id, source, ct, initialRoom, preClearedRoom: false);

    internal Task<bool> EnterMichaelaLobbyPreCleared(GameConnectionState c, long account, long actor, string id,
        QuestAdventureProfile source, CancellationToken ct, int initialRoom = 0) =>
        EnterMichaelaLobbyCore(c, account, actor, id, source, ct, initialRoom, preClearedRoom: true);

    private async Task<bool> EnterMichaelaLobbyCore(GameConnectionState c, long account, long actor, string id,
        QuestAdventureProfile source, CancellationToken ct, int initialRoom, bool preClearedRoom)
    {
        var owner = c.Session.ReadIdentity();
        var player = _characters.Find(account, actor);
        if (player == null || player.Level < source.MinimumLevel || owner.Account != account ||
            owner.Character != actor || !c.Session.Owns(owner)) return false;
        var state = c.QuestAdventure;
        int clampedRoom = source.Rooms.Length > 0 ? Math.Clamp(initialRoom, 0, source.Rooms.Length - 1) : 0;
        bool recreate = state == null || state.Profile.Id != source.Id || state.Clear ||
            state.Room != clampedRoom || (preClearedRoom && !RoomClear(state));
        if (recreate)
        {
            if (state != null ? state.MichaelaLobbyId != id : !Cn110CharacterBulk.InTown(c) && !c.QuestDungeonMenu) return false;
            var profile = RemapActors(c,source.SelectDifficulty(0),actor);
            if (profile == null) throw new InvalidDataException("Michaela lobby actor IDs exhausted");
            c.QuestAdventure = state = new QuestAdventureState(profile) { MichaelaLobbyId = id, Room = clampedRoom };
            c.QuestDungeonMenu = false;
            c.PendingQuestContinuation = null;
            c.PreviousQuestSettlement = null;
            c.QuestContinuationRetryRequested = false;
            c.ReturnedQuestCinematic = null;
            c.PendingNpcRangeCallbacks.Clear();
        }
        if (state!.MichaelaLobbyId != id) return false;
        if (preClearedRoom)
        {
            var preRoom = state.CurrentRoom;
            foreach (var record in preRoom.Map.Records)
            {
                ushort entityId = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6));
                if (!preRoom.NonBlockingEntities.Contains(entityId))
                    state.Dead.Add(entityId);
            }
            state.ClearedPhysicalRooms.Add(state.Room);
        }
        await EnterDungeonGateAsync(c,player,ct);
        await Send(c,0,27,Convert.FromHexString(state.Profile.SelectionHex),ct);
        await SendDungeonUserStateAsync(c,actor,ct);
        if (!c.Session.Owns(owner) || !ReferenceEquals(c.QuestAdventure, state)) return false;
        await Send(c,0,28,Convert.FromHexString(state.Profile.InfoHex),ct);
        await InstallRoom(c,state,ct);
        await SendDungeonUserStateAsync(c,actor,ct);
        return c.Session.Owns(owner);
    }

    internal async Task ExitMichaelaLobby(GameConnectionState c,long account,long actor,string id,CancellationToken ct)
    {
        if (c.QuestAdventure?.MichaelaLobbyId != id) return;
        QuestAdventureState exitStateR1600 = c.QuestAdventure;
        var exitOwnerR1600 = c.Session.ReadIdentity();
        var player = _characters.Find(account,actor) ?? throw new InvalidDataException("Missing Michaela lobby owner");
        RestoreTownPlacement(c,player);
        await MoveRaidCampAsync(c,account,actor,ct);
        if (!c.Session.Owns(exitOwnerR1600) || c.Session.AccountId != account ||
            c.Session.SelectedCharacterId != actor || !ReferenceEquals(c.QuestAdventure, exitStateR1600) ||
            exitStateR1600.MichaelaLobbyId != id) return;
        c.QuestAdventure = null;
        c.QuestDungeonMenu = false;
    }
}
