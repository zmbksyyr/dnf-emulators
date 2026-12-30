using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class QuestAdventureState
{
	private sealed record DeadRoom(int Room, int Layer, ushort[] Actors);

	private sealed record SavedDrop(int Room, DungeonDropCn115.Drop Drop, int? Layer = null);

	private sealed record Scene(int Room, int Layer);

	private sealed record SavedElevator(int Room, int Layer, byte Counter, bool Completed);

	private sealed record SavedDeferredDeath(int Room, ushort Actor, byte[] Body);

	private sealed record SavedCard(string Kind, uint Item, uint Quantity, byte[] State, byte[] Sockets, byte[] Auxiliary, byte[]? Fusion, uint AvatarSuffix);

	private sealed record SavedCards(SavedCard[] Free, SavedCard[] Paid, uint Cost, bool FreeClaimed, bool PaidClaimed, bool ContractGoldCard, long Owner);

	private sealed record Snapshot(int Version, string RunId, QuestAdventureProfile Profile, WeiyangRunInfo? Weiyang, int Room, bool Loaded, bool Clear, bool Settled, byte[]? PendingObjectiveRequest, Dictionary<int, int> Layers, DeadRoom[] Dead, Scene[] Visited, int[] ReturnedScenes, bool DeferredLayerMove, byte? EntryDirection, SavedDrop[] Drops, uint[] Picked, uint MonsterExperience, uint BossExperience, uint? ClearGold, bool ClearGoldClaimed, Dictionary<ushort, uint[]> DeathDrops, DungeonCharacterLife? Life = null, SavedCards? Cards = null, bool TerminalSceneReached = false, int[]? ClearedPhysicalRooms = null, int[]? ReturnedWarps = null, int? VisitingWarpRoom = null, SavedElevator[]? Elevators = null, SavedDeferredDeath[]? DeferredDeaths = null, string[]? LifeRequests = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        PvfAbyssRewards.Prepared? Abyss = null);

	private readonly Dictionary<(int, int), HashSet<ushort>> _dead;

	public ArbitratorBattle? Arbitrator { get; init; }

	public byte[] ArbitratorPlacement { get; set; }

	public AsrahanLibraryBattle? AsrahanLibrary { get; init; }

	public byte[] AsrahanLibraryPlacement { get; set; }

	public AsrahanPreBattle? AsrahanPre { get; init; }
	public bool AzureMain { get; init; }

	public byte[] AsrahanPrePlacement { get; set; }

	public AsrahanScriptoriumBattle? AsrahanScriptorium { get; set; }

	public AssaultBattle? Assault { get; init; }

	public byte[] AssaultPlacement { get; set; }

	public BlackPurgatoryBattle? BlackPurgatory { get; init; }

	public byte[] BlackPurgatoryPlacement { get; set; }

	public CastleBattle? Castle { get; init; }

	public byte[] CastlePlacement { get; set; }

	public string RunId { get; init; }

	public QuestAdventureProfile Profile { get; }

	public int Room { get; set; }

	public bool Loaded { get; set; }

	public bool Clear { get; set; }

	public bool Settled { get; set; }

	public bool CanPersistActiveOrdinary
	{
		get
		{
			return !Settled && Cards == null && SupportsActiveOrdinaryProfile(Profile)
				&& Tournament == null && LegacyHell == null && Wisdom == null
                && (Profile.Id == PvfEndkeeperEntryCatalog.NormalId
                    ? Abyss != null && PvfAbyssRewards.ValidSavedShape(Abyss)
                    : Abyss == null)
				&& !AzureMain && Arbitrator == null && AsrahanLibrary == null && AsrahanPre == null && AsrahanScriptorium == null
				&& Assault == null && BlackPurgatory == null && Castle == null && Legion == null && Raid == null
				&& Meister == null && Oculus == null && Seon == null && Storm == null && Tayberrs == null
				&& TotalWar == null && Dazzlement == null && Grave == null && Grief == null
				&& Inflorescence == null && Origin == null && RubyCurse == null && SpiritHeaven == null
				&& Watcher == null && PendingWarpMove == null && DeferredBaseDeaths.Count == 0;
		}
	}

	public bool TerminalSceneReached { get; set; }

	public LegionBattle? Legion { get; init; }

	public RaidBattle? Raid { get; init; }

	public byte PartySeat { get; init; }

	public DungeonCharacterLife? Life { get; set; }

	public HashSet<string> LifeRequests { get; }

	public QuestTournamentRun? Tournament { get; init; }

	public LegacyHellRun? LegacyHell { get; init; }

	public WisdomRun? Wisdom { get; init; }

	public byte[]? PendingObjectiveRequest { get; set; }

	public byte[]? PendingOdysseyExitRequest { get; set; }

	private Dictionary<(int, int), HashSet<ushort>> Deaths => AsrahanLibrary?.Deaths ?? AsrahanPre?.Deaths ?? Arbitrator?.Deaths ?? Storm?.Deaths ?? Assault?.Deaths ?? Tayberrs?.Deaths ?? BlackPurgatory?.Deaths ?? Oculus?.Deaths ?? Seon?.Deaths ?? Castle?.Deaths ?? Meister?.Deaths ?? TotalWar?.Deaths ?? Raid?.Deaths ?? Legion?.Deaths ?? _dead;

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

	public Dictionary<ushort, DungeonDropCn115.Drop[]> PendingDeathDrops { get; }

	public Dictionary<ushort, QuestMaterialRoll[]> PendingMaterialRolls { get; }

	public HashSet<int> ClearedPhysicalRooms { get; }

	public HashSet<uint> PickedDrops { get; }

	public uint MonsterExperience { get; set; }

	public uint BossExperience { get; set; }

	public uint? ClearGold { get; set; }

	public bool ClearGoldClaimed { get; set; }

	public Cn115OrdinaryCards.Plan? Cards { get; set; }

	public PvfAbyssRewards.Prepared? Abyss { get; init; }

	public Dictionary<ushort, uint[]> DeathDrops { get; }

	public DazzlementBattle? Dazzlement { get; set; }

	public Dictionary<(int Room, ushort Actor), byte[]> DeferredBaseDeaths { get; }

	public Dictionary<(int Room, int Layer), QuestElevatorState> Elevators { get; }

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

	public MeisterBattle? Meister { get; init; }

	public byte[] MeisterPlacement { get; set; }

	public OculusBattle? Oculus { get; init; }

	public byte[] OculusPlacement { get; set; }

	public OriginBattle? Origin { get; set; }

	public byte[] RaidPlacement { get; set; }

	public RubyCurseBattle? RubyCurse { get; set; }

	public SeonBattle? Seon { get; init; }

	public byte[] SeonPlacement { get; set; }

	public SpiritHeavenBattle? SpiritHeaven { get; set; }

	public StormBattle? Storm { get; init; }

	public byte[] StormPlacement { get; set; }

	public TayberrsBattle? Tayberrs { get; init; }

	public byte[] TayberrsPlacement { get; set; }

	public TotalWarBattle? TotalWar { get; init; }

	public byte[] TotalWarPlacement { get; set; }

	public int? VisitingWarpRoom { get; set; }

	public HashSet<int> ReturnedWarps { get; }

	internal DeferredQuestWarp? PendingWarpMove { get; set; }

	public WatcherBattle? Watcher { get; set; }

	public long Revision { get; set; }

	public WeiyangRunInfo? Weiyang { get; init; }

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

	/// <summary>
	/// Marks an actor dead in an arbitrary scene of this run. Used by the dungeon death fallback:
	/// the run state stays the single source of truth, and HashSet.Add keeps the booking
	/// idempotent when the client re-sends the same report.
	/// </summary>
	public bool OriginMarkDead(int room, int layer, ushort actor)
	{
		if (!Deaths.TryGetValue((room, layer), out HashSet<ushort> value))
		{
			value = (Deaths[(room, layer)] = new HashSet<ushort>());
		}
		return value.Add(actor);
	}

	/// <summary>Only the base actor gate; elevator and scripted boss gates take precedence.</summary>
	public bool AllBlockingActorsDefeated()
	{
		QuestAdventureRoom room = CurrentRoom;
		foreach (byte[] record in room.Map.Records)
		{
			ushort actor = BinaryPrimitives.ReadUInt16LittleEndian(record.AsSpan(6));
			if (!Dead.Contains(actor) && !room.NonBlockingEntities.Contains(actor)) return false;
		}
		return true;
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

	private static SavedCard SaveCard(Cn115ContentRewards.Draw draw)
	{
		return new SavedCard(draw.Kind, draw.Item.Item, draw.Item.Quantity, draw.Item.State, draw.Item.Sockets, draw.Item.Auxiliary, draw.Item.Fusion, draw.Item.AvatarSuffix);
	}

	private static Cn115ContentRewards.Draw RestoreCard(SavedCard card)
	{
		return new Cn115ContentRewards.Draw(card.Kind, new MailAttachment(card.Item, card.Quantity, card.State, card.Sockets, card.Auxiliary)
		{
			Fusion = card.Fusion,
			AvatarSuffix = card.AvatarSuffix
		});
	}

	private static SavedCards? SaveCards(Cn115OrdinaryCards.Plan? cards)
	{
		if (cards == null)
		{
			return null;
		}
		return new SavedCards(cards.Free.Select(SaveCard).ToArray(), cards.Paid.Select(SaveCard).ToArray(), cards.Cost, cards.FreeClaimed, cards.PaidClaimed, cards.ContractGoldCard, cards.Owner);
	}

	private static Cn115OrdinaryCards.Plan? RestoreCards(SavedCards? cards)
	{
		if (cards == null)
		{
			return null;
		}
		Cn115ContentRewards.Draw[] free = cards.Free.Select(RestoreCard).ToArray();
		Cn115ContentRewards.Draw[] paid = cards.Paid.Select(RestoreCard).ToArray();
		Cn115ContentRewards.Validate(free);
		Cn115ContentRewards.Validate(paid);
		if (cards.PaidClaimed && !cards.FreeClaimed)
		{
			throw new InvalidDataException("Saved ordinary cards have paid claim without free claim");
		}
		return new Cn115OrdinaryCards.Plan(free, paid, cards.Cost)
		{
			FreeClaimed = cards.FreeClaimed,
			PaidClaimed = cards.PaidClaimed,
			ContractGoldCard = cards.ContractGoldCard,
			Owner = cards.Owner
		};
	}

	private byte[] SerializeCheckpoint()
	{
		if ((!Profile.IsWeiyang || (object)Weiyang == null || (object)Abyss != null)
			&& (!Settled || Cards == null)
			&& !CanPersistActiveOrdinary)
		{
			throw new InvalidOperationException("Run state is not eligible for a durable checkpoint");
		}
		return JsonSerializer.SerializeToUtf8Bytes(new Snapshot(Profile.Id == PvfTuningBoundary.Epic && !Settled ? 4 : Abyss == null ? 2 : 3, RunId, Profile, Weiyang, Room, Loaded, Clear, Settled, PendingObjectiveRequest, new Dictionary<int, int>(LayerCursors), (from p in _dead
			orderby p.Key.Item1, p.Key.Item2
			select new DeadRoom(p.Key.Item1, p.Key.Item2, p.Value.Order().ToArray())).ToArray(), (from p in Visited
			orderby p.Room, p.Layer
			select new Scene(p.Room, p.Layer)).ToArray(), ReturnedScenes.Order().ToArray(), DeferredLayerMove, EntryDirection, (from p in Drops
			orderby p.Key
			select new SavedDrop(p.Value.Room, p.Value.Drop, DropLayers.GetValueOrDefault(p.Key, -1))).ToArray(), PickedDrops.Order().ToArray(), MonsterExperience, BossExperience, ClearGold, ClearGoldClaimed, new Dictionary<ushort, uint[]>(DeathDrops), Life, SaveCards(Cards), TerminalSceneReached, ClearedPhysicalRooms.Order().ToArray(), ReturnedWarps.Order().ToArray(), VisitingWarpRoom, (from p in Elevators
			orderby p.Key.Room, p.Key.Layer
			select new SavedElevator(p.Key.Room, p.Key.Layer, p.Value.Counter, p.Value.Completed)).ToArray(), (from p in DeferredBaseDeaths
			orderby p.Key.Room, p.Key.Actor
			select new SavedDeferredDeath(p.Key.Room, p.Key.Actor, p.Value)).ToArray(), LifeRequests.Order(StringComparer.Ordinal).ToArray(), Abyss));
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
		bool normalPlan = data.Profile.Id == PvfEndkeeperEntryCatalog.NormalId && data.Abyss != null &&
            PvfAbyssRewards.ValidSavedShape(data.Abyss) && !data.Profile.IsWeiyang && data.Weiyang == null && !data.Settled && data.Cards == null;
        // The v4 snapshot is first committed with the attunement ticket and fatigue charge.
        // Do not restore legacy unpaid active runs into the new paid drop path.
        bool validVersion = data.Profile.Id == PvfTuningBoundary.Epic && !data.Settled
            ? data.Version == 4 && data.Abyss == null && data.Weiyang == null && PvfTuningBoundary.Matches(data.Profile)
            : data.Version == 3 ? normalPlan : data.Version is 1 or 2 && data.Abyss == null &&
            (data.Profile.Id != PvfEndkeeperEntryCatalog.NormalId || data.Settled);
		bool validMode = data.Profile.IsWeiyang
			? data.Weiyang != null && data.Weiyang.Compass.State.Length == 212 && data.Weiyang.Floor > 0
			: data.Settled && data.Cards != null || data.Version is 2 or 3 or 4 && !data.Settled && data.Cards == null && SupportsActiveOrdinaryProfile(data.Profile);
		if (!validVersion || data.RunId != saved.RunId || data.Room < 0 || data.Room >= data.Profile.Rooms.Length || !validMode || data.Drops.Any((SavedDrop d) => d.Room < 0 || d.Room >= data.Profile.Rooms.Length || d.Layer.GetValueOrDefault(-1) < -1 || d.Layer.GetValueOrDefault(-1) >= data.Profile.Rooms[d.Room].Layers.Length || d.Drop.Core.Length != 212) || data.Layers.Any((KeyValuePair<int, int> p) => p.Key < 0 || p.Key >= data.Profile.Rooms.Length || p.Value < -1 || p.Value >= data.Profile.Rooms[p.Key].Layers.Length) || data.Dead.Any((DeadRoom d) => d.Room < 0 || d.Room >= data.Profile.Rooms.Length || d.Layer < -1 || d.Layer >= data.Profile.Rooms[d.Room].Layers.Length) || (data.ClearedPhysicalRooms ?? Array.Empty<int>()).Any(room => room < 0 || room >= data.Profile.Rooms.Length) || (data.ReturnedWarps ?? Array.Empty<int>()).Any(room => room < 0 || room >= data.Profile.Rooms.Length) || (data.Elevators ?? Array.Empty<SavedElevator>()).Any(elevator => elevator.Room < 0 || elevator.Room >= data.Profile.Rooms.Length || elevator.Layer < -1 || elevator.Layer >= data.Profile.Rooms[elevator.Room].Layers.Length || elevator.Counter > 4) || (data.DeferredDeaths ?? Array.Empty<SavedDeferredDeath>()).Any(death => death.Room < 0 || death.Room >= data.Profile.Rooms.Length || death.Body is null || death.Body.Length != 88))
		{
			throw new InvalidDataException("Invalid saved adventure");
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
			Abyss = data.Abyss,
			Room = data.Room,
			Loaded = data.Loaded,
			Clear = data.Clear,
			Settled = data.Settled,
			PendingObjectiveRequest = data.PendingObjectiveRequest,
			DeferredLayerMove = data.DeferredLayerMove,
			EntryDirection = data.EntryDirection,
			MonsterExperience = data.MonsterExperience,
			BossExperience = data.BossExperience,
			ClearGold = data.ClearGold,
			ClearGoldClaimed = data.ClearGoldClaimed,
			Life = data.Life,
			Cards = RestoreCards(data.Cards),
			TerminalSceneReached = data.TerminalSceneReached,
			VisitingWarpRoom = data.VisitingWarpRoom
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
		run.ClearedPhysicalRooms.UnionWith(data.ClearedPhysicalRooms ?? Array.Empty<int>());
		run.ReturnedWarps.UnionWith(data.ReturnedWarps ?? Array.Empty<int>());
		run.LifeRequests.UnionWith(data.LifeRequests ?? Array.Empty<string>());
		SavedDrop[] drops = data.Drops;
		foreach (SavedDrop savedDrop in drops)
		{
			run.Drops.Add(savedDrop.Drop.Key, (savedDrop.Room, savedDrop.Drop));
			if (savedDrop.Layer.GetValueOrDefault(-1) >= 0)
			{
				run.DropLayers.Add(savedDrop.Drop.Key, savedDrop.Layer!.Value);
			}
		}
		foreach (SavedElevator elevator in data.Elevators ?? Array.Empty<SavedElevator>())
		{
			QuestAdventureRoom room = elevator.Layer < 0 ? data.Profile.Rooms[elevator.Room] : data.Profile.Rooms[elevator.Room].Layers[elevator.Layer];
			if (room.Elevator == null)
			{
				throw new InvalidDataException("Saved elevator state is outside an elevator room");
			}
			run.Elevators.Add((elevator.Room, elevator.Layer), QuestElevatorState.Restore(room.Elevator.Stages, elevator.Counter, elevator.Completed));
		}
		foreach (SavedDeferredDeath death in data.DeferredDeaths ?? Array.Empty<SavedDeferredDeath>())
		{
			if (!run.DeferredBaseDeaths.TryAdd((death.Room, death.Actor), death.Body))
			{
				throw new InvalidDataException("Duplicate saved deferred death");
			}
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

	private static bool SupportsActiveOrdinaryProfile(QuestAdventureProfile profile)
	{
		return profile.Ordinary && !profile.IsWeiyang && !profile.IsOdyssey
			&& !profile.IsBoostUpTraining && !profile.IsTrainingRoom;
	}
}
