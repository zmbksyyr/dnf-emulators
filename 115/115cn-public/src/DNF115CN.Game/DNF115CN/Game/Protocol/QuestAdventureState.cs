using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
	private sealed record DeadRoom(int Room, int Layer, ushort[] Actors);

	private sealed record SavedDrop(int Room, DungeonDropCn115.Drop Drop);

	private sealed record Scene(int Room, int Layer);

	private sealed record Snapshot(int Version, string RunId, QuestAdventureProfile Profile, WeiyangRunInfo Weiyang, int Room, bool Loaded, bool Clear, bool Settled, byte[]? PendingObjectiveRequest, Dictionary<int, int> Layers, DeadRoom[] Dead, Scene[] Visited, int[] ReturnedScenes, bool DeferredLayerMove, byte? EntryDirection, SavedDrop[] Drops, uint[] Picked, uint MonsterExperience, uint BossExperience, uint? ClearGold, bool ClearGoldClaimed, Dictionary<ushort, uint[]> DeathDrops, DungeonCharacterLife? Life = null, uint MonsterKills = 0, uint BossKills = 0);

	private readonly Dictionary<(int, int), HashSet<ushort>> _dead;

	internal string? MichaelaLobbyId { get; set; }

    internal Cn110MineBattleR33.Run? MineRun { get; set; }

    internal Cn115BorderlineRuntime.ActiveBattle? BorderlineBattle { get; set; }

    internal Cn110ParadoxBattlesR26.Battle? ParadoxBattle { get; set; }

    internal Cn110TunerBattle? TunerBattle { get; set; }

	public ArbitratorBattle? Arbitrator { get; set; }

	public byte[] ArbitratorPlacement { get; set; }

	public AsrahanLibraryBattle? AsrahanLibrary { get; set; }

	public byte[] AsrahanLibraryPlacement { get; set; }

	public AsrahanPreBattle? AsrahanPre { get; set; }

	public byte[] AsrahanPrePlacement { get; set; }

	public Conquest115Battle? Conquest115 { get; set; }

	public byte[]? Conquest115Placement { get; set; }

	public AsrahanScriptoriumBattle? AsrahanScriptorium { get; set; }

	public AssaultBattle? Assault { get; set; }

	public byte[] AssaultPlacement { get; set; }

	public BlackPurgatoryBattle? BlackPurgatory { get; set; }

	public byte[] BlackPurgatoryPlacement { get; set; }

	public CastleBattle? Castle { get; set; }

	public byte[] CastlePlacement { get; set; }

	public SubjugationProgress? Subjugation { get; set; }

	internal Cn110SubjugationPartyCombatR120? SubjugationParty { get; set; }

	public string RunId { get; set; }

	public QuestAdventureProfile Profile { get; }

	public int Room { get; set; }

	public bool Loaded { get; set; }

	internal Cn110OrdinaryClock? OrdinaryClock { get; set; }
    private bool clear;
    public bool Clear
    {
        get => clear;
        set
        {
            if (value && !clear) OrdinaryClock?.Finish(Profile.Difficulty);
            clear = value;
        }
    }

	public bool Settled { get; set; }

	public bool AiCompanionsSynced { get; set; }

	internal bool RestoreAiRoster { get; private set; }

	internal byte[]? LastN28Body { get; set; }

	internal long? FirstN28Timestamp { get; set; }

	internal byte LastInstallLayered { get; set; }

	internal byte[]? LastInstallNativePlacement { get; set; }

	internal bool LastInstallSendStatus { get; set; } = true;

	public void PrepareAiReconnect()
	{
		// A restored party can reuse an existing state but the new client has no tag objects.
		AiCompanionsSynced = false;
		RestoreAiRoster = true;
	}

	public bool TerminalSceneReached { get; set; }

	public LegionBattle? Legion { get; set; }

	public RaidBattle? Raid { get; set; }

	public byte PartySeat { get; set; }

	public DungeonCharacterLife? Life { get; set; }

	public HashSet<string> LifeRequests { get; }

	// A projection receipt, not a charge receipt. Never persist it or copy it to a resumed room.
	internal sealed record SoloReviveAck(LogicalSession.IdentityStamp Owner, long Connection, string Request,
		DungeonCharacterLife Alive, int Room, int Layer, int Visit);
	internal SoloReviveAck? LastSoloRevive { get; set; }

	public QuestTournamentRun? Tournament { get; set; }

	public LegacyHellRun? LegacyHell { get; set; }

	public WisdomRun? Wisdom { get; set; }

	public byte[]? PendingObjectiveRequest { get; set; }

	public byte[]? PendingOdysseyExitRequest { get; set; }

	private Dictionary<(int, int), HashSet<ushort>> Deaths => BorderlineBattle?.Deaths ?? Conquest115?.Deaths ?? SubjugationParty?.Deaths ?? AsrahanLibrary?.Deaths ?? AsrahanPre?.Deaths ?? Arbitrator?.Deaths ?? Storm?.Deaths ?? Assault?.Deaths ?? Tayberrs?.Deaths ?? BlackPurgatory?.Deaths ?? Oculus?.Deaths ?? Seon?.Deaths ?? Castle?.Deaths ?? Meister?.Deaths ?? TotalWar?.Deaths ?? Raid?.Deaths ?? Legion?.Deaths ?? _dead;

	public Dictionary<int, int> LayerCursors { get; }

	public int Layer
	{
		get
		{
			return LayerCursors.GetValueOrDefault(Room, -1);
		}
		set
		{
			LayerCursors[Room] = value;
		}
	}

	public Cn110OrdinaryFatigue.Rule? OrdinaryFatigue { get; set; }

	public QuestAdventureRoom CurrentRoom
	{
		get
		{
			if (Layer >= 0)
			{
				return Profile.Rooms[Room].Layers[Layer];
			}
			return Profile.Rooms[Room];
		}
	}

	public HashSet<(int Room, int Layer)> Visited { get; }

	public HashSet<int> ReturnedScenes { get; }

	public bool DeferredLayerMove { get; set; }

	public byte[]? DeferredLayerPlacement { get; set; }

	public HashSet<ushort> Dead
	{
		get
		{
			if (!Deaths.TryGetValue((Room, Layer), out HashSet<ushort> value))
			{
				value = (Deaths[(Room, Layer)] = new HashSet<ushort>());
			}
			return value;
		}
	}

	public byte? EntryDirection { get; set; }

	public Dictionary<uint, (int Room, DungeonDropCn115.Drop Drop)> Drops { get; }

	public Dictionary<uint, int> DropLayers { get; }

	public Dictionary<(int Room, int Layer), StartMapCn115.SpecialPassiveObjectItem[]> SpecialPassiveRoomItems { get; }

	public Dictionary<ushort, DungeonDropCn115.Drop[]> PendingDeathDrops { get; }

	public Dictionary<ushort, QuestMaterialRoll[]> PendingMaterialRolls { get; }

	public HashSet<int> ClearedPhysicalRooms { get; }

	internal Cn110AdvancedResult? AdvancedResult { get; set; }

	public HashSet<uint> PickedDrops { get; }

    internal Dictionary<uint, byte[]> PickupReplies { get; } = new();

	public uint MonsterExperience { get; set; }

	public uint MonsterKills { get; set; }

	public uint BossExperience { get; set; }

	public uint BossKills { get; set; }

	public uint? ClearGold { get; set; }

	public bool ClearGoldClaimed { get; set; }

	public Cn115OrdinaryCards.Plan? Cards { get; set; }

	public PvfAbyssRewards.Prepared? Abyss { get; set; }

	public bool BoundaryHiddenSelected { get; set; }

	public int BoundaryHiddenPart { get; set; } = -1;

	public int BoundaryHiddenSet { get; set; } = -1;

	public Cn115EndkeeperOmen.OmenDecision? EndkeeperOmen { get; set; }

	public bool EndkeeperOmenCommitted { get; set; }

	public Dictionary<ushort, uint[]> DeathDrops { get; }

	public DazzlementBattle? Dazzlement { get; set; }

	public Dictionary<(int Room, ushort Actor), byte[]> DeferredBaseDeaths { get; }

	public Dictionary<(int Room, int Layer), QuestElevatorState> Elevators { get; }

    // C39 normally stops after the client applies N38. A single late packet is common.
    // Track retries only in the affected story room, scoped to this run and room visit.
    private int stalledVisit = -1;
    private Dictionary<ushort, DateTimeOffset>? stalledActors;
    private bool storyRoomRecovered;

    internal bool TryRecoverStoryRoom(ushort actor, DateTimeOffset now)
    {
        if (storyRoomRecovered || !Loaded || Clear || Settled || Life?.Dead == true ||
            Profile.Id != 7 || Profile.Quest != 3149 || !Profile.Graph ||
            Room != 2 || Layer != -1 || !Dead.Contains(actor)) return false;

        if (stalledVisit != RoomGeneration)
        {
            stalledVisit = RoomGeneration;
            stalledActors = new();
        }
        if (stalledActors!.TryAdd(actor, now) ||
            now - stalledActors[actor] < TimeSpan.FromSeconds(10)) return false;

        storyRoomRecovered = true;
        return true;
    }

	public int RoomGeneration { get; set; }

	public Task? ElevatorTask { get; set; }

	public QuestElevatorState? CurrentElevator
	{
		get
		{
			QuestElevator elevator = CurrentRoom.Elevator;
			if ((object)elevator == null)
			{
				return null;
			}
			if (!Elevators.TryGetValue((Room, Layer), out QuestElevatorState value))
			{
				value = (Elevators[(Room, Layer)] = new QuestElevatorState(elevator.Stages));
			}
			return value;
		}
	}

	public GraveBattle? Grave { get; set; }

	public GriefBattle? Grief { get; set; }

	public InflorescenceBattle? Inflorescence { get; set; }

	public byte[] LegionPlacement { get; set; }

	public MeisterBattle? Meister { get; set; }

	public byte[] MeisterPlacement { get; set; }

	public OculusBattle? Oculus { get; set; }

	public byte[] OculusPlacement { get; set; }

	public OriginBattle? Origin { get; set; }

	public byte[] RaidPlacement { get; set; }

	public RubyCurseBattle? RubyCurse { get; set; }

	public SeonBattle? Seon { get; set; }

	public byte[] SeonPlacement { get; set; }

	public SpiritHeavenBattle? SpiritHeaven { get; set; }

	public StormBattle? Storm { get; set; }

	public byte[] StormPlacement { get; set; }

	public TayberrsBattle? Tayberrs { get; set; }

	public byte[] TayberrsPlacement { get; set; }

	public TotalWarBattle? TotalWar { get; set; }

	public byte[] TotalWarPlacement { get; set; }

	public int? VisitingWarpRoom { get; set; }

	public HashSet<int> ReturnedWarps { get; }

	internal DeferredQuestWarp? PendingWarpMove { get; set; }

	public WatcherBattle? Watcher { get; set; }

	public long Revision { get; set; }

	public WeiyangRunInfo? Weiyang { get; set; }

	public QuestAdventureState(QuestAdventureProfile profile)
	{
		ArbitratorPlacement = Array.Empty<byte>();
		AsrahanLibraryPlacement = Array.Empty<byte>();
		AsrahanPrePlacement = Array.Empty<byte>();
		AssaultPlacement = Array.Empty<byte>();
		BlackPurgatoryPlacement = Array.Empty<byte>();
		CastlePlacement = Array.Empty<byte>();
		RunId = Guid.NewGuid().ToString("N");
		Profile = profile;
		LifeRequests = new HashSet<string>();
		_dead = new Dictionary<(int, int), HashSet<ushort>>();
		LayerCursors = new Dictionary<int, int>();
		Visited = new HashSet<(int, int)>();
		ReturnedScenes = new HashSet<int>();
		Drops = new Dictionary<uint, (int, DungeonDropCn115.Drop)>();
		DropLayers = new Dictionary<uint, int>();
		SpecialPassiveRoomItems = new Dictionary<(int, int), StartMapCn115.SpecialPassiveObjectItem[]>();
		PendingDeathDrops = new Dictionary<ushort, DungeonDropCn115.Drop[]>();
		PendingMaterialRolls = new Dictionary<ushort, QuestMaterialRoll[]>();
		ClearedPhysicalRooms = new HashSet<int>();
		PickedDrops = new HashSet<uint>();
		DeathDrops = new Dictionary<ushort, uint[]>();
		DeferredBaseDeaths = new Dictionary<(int, ushort), byte[]>();
		Elevators = new Dictionary<(int, int), QuestElevatorState>();
		LegionPlacement = Array.Empty<byte>();
		MeisterPlacement = Array.Empty<byte>();
		OculusPlacement = Array.Empty<byte>();
		RaidPlacement = Array.Empty<byte>();
		SeonPlacement = Array.Empty<byte>();
		StormPlacement = Array.Empty<byte>();
		TayberrsPlacement = Array.Empty<byte>();
		TotalWarPlacement = Array.Empty<byte>();
		ReturnedWarps = new HashSet<int>();
		Revision = -1L;
	}

	public bool SceneDead(int room, int layer, ushort entity)
	{
		if (Deaths.TryGetValue((room, layer), out HashSet<ushort> value))
		{
			return value.Contains(entity);
		}
		return false;
	}

	public bool IsDead(int room, int layer, ushort actor)
	{
		if (Deaths.TryGetValue((room, layer), out HashSet<ushort> value))
		{
			return value.Contains(actor);
		}
		return false;
	}

	private byte[] SerializeCheckpoint()
	{
		if (!Profile.IsWeiyang || (object)Weiyang == null || (object)Abyss != null)
		{
			throw new InvalidOperationException("Only dedicated Weiyang runs currently use durable snapshots");
		}
		return JsonSerializer.SerializeToUtf8Bytes(new Snapshot(1, RunId, Profile, Weiyang, Room, Loaded, Clear, Settled, PendingObjectiveRequest, new Dictionary<int, int>(LayerCursors), (from p in _dead
			orderby p.Key.Item1, p.Key.Item2
			select new DeadRoom(p.Key.Item1, p.Key.Item2, p.Value.Order().ToArray())).ToArray(), (from p in Visited
			orderby p.Room, p.Layer
			select new Scene(p.Room, p.Layer)).ToArray(), ReturnedScenes.Order().ToArray(), DeferredLayerMove, EntryDirection, (from p in Drops
			orderby p.Key
			select new SavedDrop(p.Value.Room, p.Value.Drop)).ToArray(), PickedDrops.Order().ToArray(), MonsterExperience, BossExperience, ClearGold, ClearGoldClaimed, new Dictionary<ushort, uint[]>(DeathDrops), Life, MonsterKills, BossKills));
	}

	public AdventureCheckpoint Checkpoint(bool closed = false, Action<QuestAdventureState>? project = null)
	{
		if (project == null)
		{
			return new AdventureCheckpoint(RunId, Revision, SerializeCheckpoint(), closed);
		}
		QuestAdventureState questAdventureState = Restore(new SavedAdventure(RunId, Revision, SerializeCheckpoint(), Closed: false));
		project(questAdventureState);
		return new AdventureCheckpoint(RunId, Revision, questAdventureState.SerializeCheckpoint(), closed);
	}

	public static QuestAdventureState Restore(SavedAdventure saved)
	{
		Snapshot data = JsonSerializer.Deserialize<Snapshot>(saved.Payload) ?? throw new InvalidDataException("Missing saved adventure");
		if (data.Version != 1 || data.RunId != saved.RunId || !data.Profile.IsWeiyang || data.Room < 0 || data.Room >= data.Profile.Rooms.Length || data.Weiyang.Compass.State.Length != 212 || data.Weiyang.Floor <= 0 || data.Drops.Any((SavedDrop d) => d.Room < 0 || d.Room >= data.Profile.Rooms.Length || d.Drop.Core.Length != 212) || data.Layers.Any((KeyValuePair<int, int> p) => p.Key < 0 || p.Key >= data.Profile.Rooms.Length || p.Value < -1 || p.Value >= data.Profile.Rooms[p.Key].Layers.Length) || data.Dead.Any((DeadRoom d) => d.Room < 0 || d.Room >= data.Profile.Rooms.Length || d.Layer < -1 || d.Layer >= data.Profile.Rooms[d.Room].Layers.Length))
		{
			throw new InvalidDataException("Invalid saved Weiyang adventure");
		}
		DeadRoom[] dead = data.Dead;
		foreach (DeadRoom deadRoom in dead)
		{
			QuestAdventureRoom questAdventureRoom = ((deadRoom.Layer < 0) ? data.Profile.Rooms[deadRoom.Room] : data.Profile.Rooms[deadRoom.Room].Layers[deadRoom.Layer]);
			HashSet<ushort> actors = questAdventureRoom.Map.Records.Select((byte[] row) => BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6))).ToHashSet();
			if (deadRoom.Actors.Any((ushort id) => !actors.Contains(id)))
			{
				throw new InvalidDataException("Saved death is outside its room");
			}
		}
		QuestAdventureState run = new QuestAdventureState(data.Profile)
		{
			RunId = data.RunId,
			Revision = saved.Revision,
			Weiyang = data.Weiyang,
			Room = data.Room,
			Loaded = data.Loaded,
			Clear = data.Clear,
			Settled = data.Settled,
			PendingObjectiveRequest = data.PendingObjectiveRequest,
			DeferredLayerMove = data.DeferredLayerMove,
			EntryDirection = data.EntryDirection,
			MonsterExperience = data.MonsterExperience,
			MonsterKills = data.MonsterKills,
			BossExperience = data.BossExperience,
			BossKills = data.BossKills,
			ClearGold = data.ClearGold,
			ClearGoldClaimed = data.ClearGoldClaimed,
			Life = data.Life
		};
		foreach (KeyValuePair<int, int> layer in data.Layers)
		{
			run.LayerCursors.Add(layer.Key, layer.Value);
		}
		dead = data.Dead;
		foreach (DeadRoom deadRoom2 in dead)
		{
			run._dead.Add((deadRoom2.Room, deadRoom2.Layer), deadRoom2.Actors.ToHashSet());
		}
		Scene[] visited = data.Visited;
		foreach (Scene scene in visited)
		{
			run.Visited.Add((scene.Room, scene.Layer));
		}
		run.ReturnedScenes.UnionWith(data.ReturnedScenes);
		SavedDrop[] drops = data.Drops;
		foreach (SavedDrop savedDrop in drops)
		{
			run.Drops.Add(savedDrop.Drop.Key, (savedDrop.Room, savedDrop.Drop));
		}
		run.PickedDrops.UnionWith(data.Picked);
		foreach (KeyValuePair<ushort, uint[]> deathDrop in data.DeathDrops)
		{
			run.DeathDrops.Add(deathDrop.Key, deathDrop.Value);
		}
		if (run.PickedDrops.Any((uint k) => !run.Drops.ContainsKey(k)) || run.DeathDrops.Values.SelectMany((uint[] k) => k).Any((uint k) => !run.Drops.ContainsKey(k)))
		{
			throw new InvalidDataException("Saved Weiyang drop reference is missing");
		}
		return run;
	}
}
