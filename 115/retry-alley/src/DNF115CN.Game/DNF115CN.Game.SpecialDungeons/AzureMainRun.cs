using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Game.Protocol;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class AzureMainRun
{
	public enum Phase
	{
		Preparing,
		Fighting,
		Succeeded,
		Failed,
		Abandoned
	}

	public sealed record Death(int Room, int Slot, uint Monster);

	public sealed record ReturnTown(uint Town, uint Area, ushort X, ushort Y);

	public sealed record EntryContext(byte Server, byte Channel, PartyCn115.CreateRequest Party, ReturnTown Return)
	{
		public EntryContext Copy()
		{
			return this with
			{
				Party = Party with
				{
					Title = Party.Title.ToArray(),
					SlotFilters = Party.SlotFilters.ToArray()
				}
			};
		}
	}

	public sealed record Checkpoint(Guid Id, string RulesHash, SpecialDungeonOwner Owner, long Connection, int Maze, int ActorStart, DateTimeOffset ReadyAt, DateTimeOffset Deadline, Phase State, int Room, long Generation, bool Loaded, Death[] Deaths, int[] ClearedRooms, int CoinsUsed, ulong KrakenValue, bool Dead, bool Claimed, bool Exited, DateTimeOffset? DisconnectedAt, Cn115ContentRewards.Draw[]? Rewards, EntryContext Entry, int LifeGeneration, ushort X, ushort Y)
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DateTimeOffset? BossDeadline { get; init; }
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public DateTimeOffset? FloorDeadline { get; init; }
    }

	private readonly ITimedSoloCatalog catalog;

	private readonly QuestAdventureProfile profile;

	private readonly List<Death> deaths = new List<Death>();

	private readonly List<int> cleared = new List<int>();

	private readonly EntryContext entry;

	private Cn115ContentRewards.Draw[]? rewards;

	public Guid Id { get; }

	public string RulesHash { get; }

	public SpecialDungeonOwner Owner { get; }

	public long Connection { get; private set; }

	public int Maze { get; }

	public int ActorStart { get; }

	public DateTimeOffset ReadyAt { get; }

	public DateTimeOffset Deadline { get; }

	public Phase State { get; private set; }

	public int Room { get; private set; }

	public long Generation { get; private set; } = 1L;

	public bool Loaded { get; private set; }

	public bool Dead { get; private set; }

	public int LifeGeneration { get; private set; }

	public ushort X { get; private set; }

	public ushort Y { get; private set; }

	public EntryContext Entry => entry.Copy();

	public bool Claimed { get; private set; }

	public bool Exited { get; private set; }

	public DateTimeOffset? DisconnectedAt { get; private set; }

	public bool RewardsFrozen => rewards != null;

	public Cn115ContentRewards.Draw[] Rewards => CloneRewards(rewards ?? Array.Empty<Cn115ContentRewards.Draw>());

	public int CoinsUsed { get; private set; }

	public ulong KrakenValue { get; private set; }

	public int CoinsRemaining => catalog.SoloCoins - CoinsUsed;

	public IReadOnlyList<Death> Deaths => deaths.AsReadOnly();

	public IReadOnlyList<int> ClearedRooms => cleared.AsReadOnly();

	public QuestAdventureProfile Profile => profile;
    public uint StartContent => catalog.StartContent;
    public DateTimeOffset? BossDeadline { get; private set; }
    public DateTimeOffset? FloorDeadline { get; private set; }

	public QuestAdventureRoom CurrentRoom => profile.Rooms[Room];

	public AzureMainRun(ITimedSoloCatalog catalog, QuestAdventureProfile profile, SpecialDungeonOwner owner, long connection, int actorStart, DateTimeOffset now, EntryContext entry, Guid? id = null)
	{
		bool flag = (object)entry?.Party == null || (object)entry.Return == null || entry.Party.Mode != catalog.PartyMode;
		if (!flag)
		{
			byte capacity = entry.Party.Capacity;
			flag = ((capacity < 1 || capacity > 4) ? true : false);
		}
		if (!flag && entry.Party.Title != null)
		{
			byte[] slotFilters = entry.Party.SlotFilters;
			if (slotFilters != null && slotFilters.Length == 8)
			{
				this.entry = entry.Copy();
				if (owner.Account <= 0 || owner.Character <= 0 || connection <= 0 || actorStart <= owner.Character || actorStart > 65535 || profile.Id != catalog.Dungeon || profile.Quest != 0 || profile.Rooms.Length == 0 || profile.Rooms.Any((QuestAdventureRoom r) => r.Layers.Length != 0) || profile.Rooms.Sum((QuestAdventureRoom r) => r.Map.Records.Length) > 65535 - actorStart + 1)
				{
					throw Bad("owner or profile");
				}
				int maze = Convert.FromHexString(profile.InfoHex)[7];
				if (!catalog.Mazes.Any((PvfAzureMainCatalog.Maze m) => m.Index == maze && m.Weight > 0))
				{
					throw Bad("inactive maze");
				}
				this.catalog = catalog;
				this.profile = profile;
				RulesHash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { catalog.RulesHash, profile })));
				Id = id ?? Guid.NewGuid();
				if (Id == Guid.Empty)
				{
					throw Bad("empty identity");
				}
				Owner = owner;
				Connection = connection;
				ActorStart = actorStart;
				Maze = maze;
				ReadyAt = now.AddSeconds(catalog.StartSeconds);
				Deadline = ReadyAt.AddSeconds(catalog.TimeLimitSeconds);
                if (catalog is PvfFeatExpedition feat) FloorDeadline = ReadyAt.AddSeconds(feat.Seconds(0));
				PvfAzureMainCatalog.Position start = catalog.Mazes.Single((PvfAzureMainCatalog.Maze m) => m.Index == maze).Start;
				if (CurrentRoom.Map.Prefix[0] != start.X || CurrentRoom.Map.Prefix[1] != start.Y)
				{
					throw Bad("entrance");
				}
				return;
			}
		}
		throw Bad("entry context");
	}

	public bool Owns(SpecialDungeonOwner owner, long connection)
	{
		if (Owner == owner && Connection == connection && connection > 0 && !DisconnectedAt.HasValue)
		{
			return !Exited;
		}
		return false;
	}

	public bool Advance(DateTimeOffset now)
	{
		Phase state = State;
		if ((uint)state <= 1u)
		{
			if (now < Deadline && (FloorDeadline is not { } floorEnd || now < floorEnd) && (BossDeadline is not { } until || now < until) &&
                (catalog is not PvfTempleExpedition temple || temple.PhaseOf(Maze, Room) != 0 || now < ReadyAt.AddSeconds(temple.FirstSeconds)))
			{
				DateTimeOffset? disconnectedAt = DisconnectedAt;
				if (!disconnectedAt.HasValue || !(now >= disconnectedAt.GetValueOrDefault().AddSeconds(catalog.DisconnectSeconds)))
				{
					goto IL_0065;
				}
			}
			State = Phase.Failed;
			Loaded = false;
			return true;
		}
		goto IL_0065;
		IL_0065:
		if (State == Phase.Preparing && now >= ReadyAt)
		{
			State = Phase.Fighting;
			return true;
		}
		return false;
	}

	public bool Load(SpecialDungeonOwner owner, long connection, long generation, DateTimeOffset now)
	{
		Advance(now);
		bool flag = !Owns(owner, connection) || generation != Generation;
		if (!flag)
		{
			Phase state = State;
			bool flag2 = (uint)(state - 1) <= 1u;
			flag = !flag2;
		}
		if (flag || Loaded)
		{
			return false;
		}
        if(catalog is PvfFinalTrialExpedition trial && Room==0)
        {
            // The lobby load is a persisted stage boundary. Only the next scene can take kills.
            if(State!=Phase.Fighting || Dead || deaths.Count!=0 || CurrentRoom.Map.Records.Length!=0)return false;
            Room=trial.FirstRoom(Maze,1);Generation=checked(Generation+1);
            FloorDeadline=TrialDeadline(trial,now);return true;
        }
		Loaded = true;
		return true;
	}

    private DateTimeOffset TrialDeadline(PvfFinalTrialExpedition trial,DateTimeOffset now)
    {
        var end=now.AddSeconds(trial.NormalSeconds);return end<Deadline?end:Deadline;
    }

	private bool Fighting(SpecialDungeonOwner owner, long connection, long generation, DateTimeOffset now)
	{
		Advance(now);
		if (Owns(owner, connection) && generation == Generation && State == Phase.Fighting && Loaded)
		{
			return !Dead;
		}
		return false;
	}

	public bool ActorAlive(int room, int slot)
	{
		if (room < 0 || room >= profile.Rooms.Length || slot < 0 || slot >= profile.Rooms[room].Map.Records.Length)
		{
			return false;
		}
        if(catalog is PvfCastleExpedition castle && room==castle.HiddenRoom(Maze) && PvfCastleExpedition.Vanished(deaths))return false;
		return !deaths.Any((Death d) => d.Room == room && d.Slot == slot);
	}

	public bool RoomCleared(int room)
	{
		if (room < 0 || room >= profile.Rooms.Length)
		{
			return false;
		}
		QuestAdventureRoom source = profile.Rooms[room];
		StartMapCn115.Body map = source.Map;
		return Enumerable.Range(0, map.Records.Length).All((int slot) => !ActorAlive(room, slot) || source.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(map.Records[slot].AsSpan(6))));
	}

	public bool Kill(SpecialDungeonOwner owner, long connection, long generation, int room, int slot, uint monster, DateTimeOffset now)
	{
		if (!Fighting(owner, connection, generation, now) || room != Room || !ActorAlive(room, slot))
		{
			return false;
		}
		byte[] array = CurrentRoom.Map.Records[slot];
		if (BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(8)) != monster)
		{
			return false;
		}
		deaths.Add(new Death(room, slot, monster));
		if (RoomCleared(room) && !cleared.Contains(room) && (CurrentRoom.Map.Prefix[0] != 0 || CurrentRoom.Map.Prefix[1] != 0))
		{
			cleared.Add(room);
		}
        // Fold the transition into the same persisted kill. No synthetic victory or second admission.
        if (catalog is IRoutedSoloCatalog staged && RoomCleared(room))
        {
            int wing=staged.PhaseOf(Maze,room);
            if (wing+1<staged.PhaseCount(Maze) && (catalog is not PvfCastleExpedition castle || room==castle.GateRoom(Maze)) && staged.PhaseCleared(Maze,wing,deaths.Where(d=>staged.PhaseOf(Maze,d.Room)==wing).Select(d=>d.Monster)))
            {
                if(staged is PvfFinalTrialExpedition trial)FloorDeadline=TrialDeadline(trial,now);
                if (staged is PvfFeatExpedition feat) FloorDeadline = now.AddSeconds(feat.Seconds(wing+1));
                Room=staged.FirstRoom(Maze,wing+1);Generation=checked(Generation+1);Loaded=false;
                return true;
            }
        }
		if (catalog is PvfFinalTrialExpedition
            ? room==4 && deaths.Count==4 && monster==catalog.Boss && CurrentRoom.Map.MapId==profile.ClearMap
            : catalog is PvfAfterglowExpedition afterglow
            ? room==afterglow.PhaseCount(Maze)-1 && deaths.Count==room+1 && monster==profile.HuntMonster && CurrentRoom.Map.MapId==profile.ClearMap
            : catalog is PvfFeatExpedition expedition
            ? CurrentRoom.Map.MapId == profile.ClearMap && expedition.PhaseOf(Maze,room)==expedition.StageCount-1 && deaths.Count==expedition.ActorCount
            : monster == catalog.Boss && (array[13] == 3 || catalog is PvfContagionRotation) && CurrentRoom.Map.MapId == profile.ClearMap)
		{
			State = Phase.Succeeded;
		}
		return true;
	}

	public bool Move(SpecialDungeonOwner owner, long connection, long generation, int x, int y, DateTimeOffset now)
	{
		if (!Fighting(owner, connection, generation, now) || !RoomCleared(Room))
		{
			return false;
		}
		int num = catalog is IRoutedSoloCatalog staged ? staged.Destination(Maze,Room,x,y) :
            Array.FindIndex(profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (num < 0 || num == Room)
		{
			return false;
		}
		QuestAdventureRoom currentRoom = CurrentRoom;
		QuestAdventureRoom questAdventureRoom = profile.Rooms[num];
		byte[] prefix = currentRoom.Map.Prefix;
		int num2 = x - prefix[0];
		int num3 = y - prefix[1];
		bool flag;
		switch (num2)
		{
		case 1:
			if (num3 != 0)
			{
				goto default;
			}
			flag = (currentRoom.Doors & 1) != 0 && (questAdventureRoom.Doors & 4) != 0;
			break;
		case -1:
			if (num3 != 0)
			{
				goto default;
			}
			flag = (currentRoom.Doors & 4) != 0 && (questAdventureRoom.Doors & 1) != 0;
			break;
		case 0:
			if (num3 != -1)
			{
				if (num3 != 1)
				{
					goto default;
				}
				flag = (currentRoom.Doors & 8) != 0 && (questAdventureRoom.Doors & 2) != 0;
				break;
			}
			flag = (currentRoom.Doors & 2) != 0 && (questAdventureRoom.Doors & 8) != 0;
			break;
		default:
			flag = false;
			break;
		}
		if (!flag && !currentRoom.WarpTargets.Any((int[] w) => w.Length == 2 && w[0] == x && w[1] == y))
		{
			return false;
		}
        // [SERVER_POLICY] A boss timeout starts on the first entry to its room. Leaving or reselecting cannot restart it.
        if (catalog is PvfLibraryExpedition library && questAdventureRoom.Map.MapId == profile.ClearMap)
            BossDeadline ??= now.AddSeconds(library.BossSeconds);
		Room = num;
		checked
		{
			Generation++;
			Loaded = false;
			return true;
		}
	}

	public bool ReportKraken(SpecialDungeonOwner owner, long connection, long generation, AzureMainCn115.KrakenRequest request, DateTimeOffset now)
	{
		if (!Fighting(owner, connection, generation, now) || request.Delta <= 0 || request.X != CurrentRoom.Map.Prefix[0] || request.Y != CurrentRoom.Map.Prefix[1] || !catalog.Krakens.Any((PvfAzureMainCatalog.Kraken k) => k.Monster == request.Monster && k.Position.X == request.X && k.Position.Y == request.Y && CurrentRoom.Map.Records.Select((byte[] record, int slot) => (record: record, slot: slot)).Any(((byte[] record, int slot) a) => ActorAlive(Room, a.slot) && BinaryPrimitives.ReadUInt32LittleEndian(a.record.AsSpan(8)) == k.DeathMonster)) || (ulong)request.Delta > long.MaxValue - KrakenValue)
		{
			return false;
		}
		KrakenValue += (ulong)request.Delta;
		return true;
	}

	public bool Die(SpecialDungeonOwner owner, long connection, long generation, int lifeGeneration, ushort x, ushort y, DateTimeOffset now)
	{
		if (!Fighting(owner, connection, generation, now) || lifeGeneration != LifeGeneration + 1)
		{
			return false;
		}
		Dead = true;
		LifeGeneration = lifeGeneration;
		X = x;
		Y = y;
		return true;
	}

	public bool Revive(SpecialDungeonOwner owner, long connection, long generation, int lifeGeneration, DateTimeOffset now)
	{
		Advance(now);
		if (!Owns(owner, connection) || generation != Generation || lifeGeneration != LifeGeneration || State != Phase.Fighting || !Loaded || !Dead || CoinsRemaining <= 0 || CurrentRoom.CanRebirth == false)
		{
			return false;
		}
		CoinsUsed++;
		Dead = false;
		return true;
	}

	public bool Reconnect(SpecialDungeonOwner owner, long newConnection, DateTimeOffset now)
	{
		Advance(now);
		bool flag = Owner != owner || Exited || newConnection <= 0 || Connection == newConnection || !DisconnectedAt.HasValue;
		if (!flag)
		{
			Phase state = State;
			bool flag2 = (uint)state <= 2u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		Connection = newConnection;
		checked
		{
			Generation++;
			Loaded = false;
			DisconnectedAt = null;
			return true;
		}
	}

	public bool Disconnect(SpecialDungeonOwner owner, long connection, DateTimeOffset now)
	{
		if (!Owns(owner, connection))
		{
			return false;
		}
		DisconnectedAt = now;
		Loaded = false;
		Advance(now);
		return true;
	}

	public bool Claim(SpecialDungeonOwner owner)
	{
		if (Owner != owner || State != Phase.Succeeded || Claimed || !RewardsFrozen)
		{
			return false;
		}
		Claimed = true;
		return true;
	}

	public bool FreezeRewards(SpecialDungeonOwner owner, IReadOnlyList<Cn115ContentRewards.Draw> items)
	{
		if (Owner != owner || State != Phase.Succeeded || RewardsFrozen || Claimed)
		{
			return false;
		}
		Cn115ContentRewards.Validate(items);
		rewards = CloneRewards(items);
		return true;
	}

	private static Cn115ContentRewards.Draw[] CloneRewards(IReadOnlyList<Cn115ContentRewards.Draw> items)
	{
		return items.Select((Cn115ContentRewards.Draw d) => d with
		{
			Item = d.Item with
			{
				State = d.Item.State.ToArray(),
				Sockets = d.Item.Sockets.ToArray(),
				Auxiliary = d.Item.Auxiliary.ToArray(),
				Fusion = d.Item.Fusion?.ToArray()
			}
		}).ToArray();
	}

	public bool Abandon(SpecialDungeonOwner owner)
	{
		bool flag = Owner != owner;
		if (!flag)
		{
			Phase state = State;
			bool flag2 = (uint)state <= 1u;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		State = Phase.Abandoned;
		Loaded = false;
		return true;
	}

	public bool Exit(SpecialDungeonOwner owner)
	{
		bool flag = Owner != owner;
		if (!flag)
		{
			Phase state = State;
			bool flag2 = (uint)(state - 3) <= 1u;
			flag = !flag2 && (State != Phase.Succeeded || !Claimed);
		}
		if (flag)
		{
			return false;
		}
		if (Exited)
		{
			return false;
		}
		Exited = true;
		Loaded = false;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Id, RulesHash, Owner, Connection, Maze, ActorStart, ReadyAt, Deadline, State, Room, Generation, Loaded, deaths.ToArray(), cleared.ToArray(), CoinsUsed, KrakenValue, Dead, Claimed, Exited, DisconnectedAt, (rewards == null) ? null : Rewards, Entry, LifeGeneration, X, Y) { BossDeadline = this.BossDeadline, FloorDeadline = this.FloorDeadline };
	}

	public static AzureMainRun Restore(ITimedSoloCatalog catalog, QuestAdventureProfile profile, Checkpoint saved)
	{
		AzureMainRun result = new AzureMainRun(catalog, profile, saved.Owner, saved.Connection, saved.ActorStart, saved.ReadyAt.AddSeconds(-catalog.StartSeconds), saved.Entry, saved.Id);
		if (result.RulesHash != saved.RulesHash || result.Maze != saved.Maze || result.Deadline != saved.Deadline || !Enum.IsDefined(saved.State) || saved.Room < 0 || saved.Room >= profile.Rooms.Length || saved.Generation < 1 || saved.CoinsUsed < 0 || saved.CoinsUsed > catalog.SoloCoins || saved.KrakenValue > long.MaxValue || saved.LifeGeneration < 0 || saved.LifeGeneration != saved.CoinsUsed + (saved.Dead ? 1 : 0) || (saved.LifeGeneration == 0 && (saved.X != 0 || saved.Y != 0)) || saved.Deaths.Select((Death d) => (Room: d.Room, Slot: d.Slot)).Distinct().Count() != saved.Deaths.Length || saved.ClearedRooms.Distinct().Count() != saved.ClearedRooms.Length)
		{
			throw Bad("checkpoint shape");
		}
        if (saved.BossDeadline is { } until && (catalog is not PvfLibraryExpedition library ||
            until < saved.ReadyAt.AddSeconds(library.BossSeconds) || until > saved.Deadline.AddSeconds(library.BossSeconds)))
            throw Bad("boss deadline");
        if (catalog is PvfLibraryExpedition && (saved.KrakenValue != 0 ||
            (saved.State == Phase.Succeeded || profile.Rooms[saved.Room].Map.MapId == profile.ClearMap) && saved.BossDeadline == null))
            throw Bad("library state");
        result.BossDeadline = saved.BossDeadline;
        if (catalog is PvfFeatExpedition feat)
        {
            int floor=feat.PhaseOf(result.Maze,saved.Room);
            // An absolute clock must survive disconnects; never grant a fresh floor on restore.
            if (saved.FloorDeadline is not { } end || end < saved.ReadyAt.AddSeconds(feat.Seconds(floor)) ||
                end > saved.ReadyAt.AddSeconds(Enumerable.Range(0,floor+1).Sum(feat.Seconds))) throw Bad("feat floor state");
            result.FloorDeadline=end;
        }
        else if(catalog is PvfFinalTrialExpedition trial)
        {
            trial.CheckProgress(saved);result.FloorDeadline=saved.FloorDeadline;
        }
        else if (saved.FloorDeadline != null) throw Bad("unexpected floor deadline");
		Death[] array = saved.Deaths;
		foreach (Death death in array)
		{
			if (!result.ActorAlive(death.Room, death.Slot) || BinaryPrimitives.ReadUInt32LittleEndian(profile.Rooms[death.Room].Map.Records[death.Slot].AsSpan(8)) != death.Monster)
			{
				throw Bad("checkpoint actor");
			}
			result.deaths.Add(death);
		}
        if (catalog is PvfFeatExpedition && Enumerable.Range(0,Math.Max(saved.Room,saved.Deaths.Select(d=>d.Room).DefaultIfEmpty(0).Max())).Any(n=>!result.RoomCleared(n)))
            throw Bad("missing feat room");
        if (catalog is IRoutedSoloCatalog staged)
        {
            int wing=staged.PhaseOf(result.Maze,saved.Room);
            if(saved.KrakenValue!=0 || saved.BossDeadline!=null || saved.Deaths.Any(d=>staged.PhaseOf(result.Maze,d.Room)>wing) ||
               saved.State==Phase.Preparing && (saved.Room!=0 || saved.Deaths.Length!=0))throw Bad("staged checkpoint");
            for(int n=0;n<wing;n++)
            {
                var previous=saved.Deaths.Where(d=>staged.PhaseOf(result.Maze,d.Room)==n).ToArray();
                if(!staged.PhaseCleared(result.Maze,n,previous.Select(d=>d.Monster)) || previous.Any(d=>!result.RoomCleared(d.Room)))
                    throw Bad("incomplete stage");
            }
        }
		// Crossing a one-room phase is atomic with its kill. A checkpoint cannot stay on an already cleared non-terminal phase.
        if(catalog is PvfAfterglowExpedition afterglow &&
            (saved.Deaths.Length!=saved.Room+(saved.State==Phase.Succeeded ? 1 : 0) ||
             saved.Deaths.Where((d,n)=>d.Room!=n || d.Slot!=0 || !afterglow.PhaseCleared(result.Maze,n,new[]{d.Monster})).Any()))
            throw Bad("afterglow phase proof");
        if(catalog is PvfCastleExpedition castle)castle.CheckProgress(result.Maze,saved.Room,saved.Deaths);
        bool flag = catalog is PvfFinalTrialExpedition ? saved.Deaths.Length==4 :
            catalog is PvfAfterglowExpedition ? saved.Deaths.Length==profile.Rooms.Length :
            catalog is PvfFeatExpedition expedition ? saved.Deaths.Length==expedition.ActorCount : saved.Deaths.Any((Death d) => d.Monster == catalog.Boss && profile.Rooms[d.Room].Map.MapId == profile.ClearMap && (catalog is PvfContagionRotation || profile.Rooms[d.Room].Map.Records[d.Slot][13] == 3));
		bool flag2 = !(from room in saved.Deaths.Select((Death d) => d.Room).Distinct()
			where result.RoomCleared(room) && (profile.Rooms[room].Map.Prefix[0] != 0 || profile.Rooms[room].Map.Prefix[1] != 0)
			select room).ToHashSet().SetEquals(saved.ClearedRooms) || saved.ClearedRooms.Any(delegate(int room)
		{
			if (room >= 0 && room < profile.Rooms.Length && result.RoomCleared(room) && saved.Deaths.Any((Death d) => d.Room == room))
			{
				byte[] prefix = profile.Rooms[room].Map.Prefix;
				if (prefix[0] == 0)
				{
					return prefix[1] == 0;
				}
				return false;
			}
			return true;
		}) || (saved.Claimed && (saved.State != Phase.Succeeded || saved.Rewards == null)) || (saved.Rewards != null && saved.State != Phase.Succeeded) || saved.State == Phase.Succeeded != flag || (saved.State == Phase.Succeeded && saved.Dead);
		if (!flag2)
		{
			bool flag3 = saved.Exited;
			if (flag3)
			{
				Phase state = saved.State;
				bool flag4 = (uint)(state - 3) <= 1u;
				flag3 = !flag4 && (saved.State != Phase.Succeeded || !saved.Claimed);
			}
			flag2 = flag3;
		}
		bool flag5 = flag2;
		if (!flag5)
		{
			bool flag3 = saved.Loaded;
			if (flag3)
			{
				bool flag4 = saved.DisconnectedAt.HasValue || saved.Exited;
				if (!flag4)
				{
					Phase state = saved.State;
					bool flag6 = (uint)(state - 1) <= 1u;
					flag4 = !flag6;
				}
				flag3 = flag4;
			}
			flag5 = flag3;
		}
		if (!flag5)
		{
			DateTimeOffset? disconnectedAt = saved.DisconnectedAt;
			if (disconnectedAt.HasValue)
			{
				DateTimeOffset valueOrDefault = disconnectedAt.GetValueOrDefault();
				if (valueOrDefault < saved.ReadyAt.AddSeconds(-catalog.StartSeconds))
				{
					goto IL_0582;
				}
			}
			if (saved.State != Phase.Preparing || (!saved.Loaded && saved.Deaths.Length == 0 && saved.Room == 0 && saved.CoinsUsed == 0 && saved.KrakenValue == 0L && !saved.Dead))
			{
				result.cleared.AddRange(saved.ClearedRooms);
				result.State = saved.State;
				result.Room = saved.Room;
				result.Generation = saved.Generation;
				result.Loaded = saved.Loaded;
				result.CoinsUsed = saved.CoinsUsed;
				result.KrakenValue = saved.KrakenValue;
				result.Dead = saved.Dead;
				result.Claimed = saved.Claimed;
				result.LifeGeneration = saved.LifeGeneration;
				result.X = saved.X;
				result.Y = saved.Y;
				result.Exited = saved.Exited;
				result.DisconnectedAt = saved.DisconnectedAt;
				if (saved.Rewards != null)
				{
					Cn115ContentRewards.Validate(saved.Rewards);
					result.rewards = CloneRewards(saved.Rewards);
				}
				return result;
			}
		}
		goto IL_0582;
		IL_0582:
		throw Bad("checkpoint progression");
	}

	private static InvalidDataException Bad(string detail)
	{
		return new InvalidDataException("Azure Main run: " + detail);
	}
}
