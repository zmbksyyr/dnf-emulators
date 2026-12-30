using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class SemiraidEncounter
{
	// A saved individual cursor belongs to one run and one character, never to a shared party.
	public sealed record IndividualSeat(Guid Run, long Account, long Character, int Mode, int Dungeon);

	private readonly IndividualSeat seat;

	public sealed record Death(int Room, int Layer, int Slot);

	public sealed record Checkpoint(PvfLegacyRaidScene Scene, int Room, Dictionary<int, int> Layers, Death[] Deaths)
	{
		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public bool RequireClear { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
		public ushort Quest { get; init; }

		[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
		public IndividualSeat Seat { get; init; }
	}

	private readonly PvfLegacyRaidScene scene;

	private readonly bool requireClear;

	private readonly ushort quest;

	private readonly Dictionary<int, int> layers = new Dictionary<int, int>();

	private readonly HashSet<Death> deaths = new HashSet<Death>();

	public int Dungeon => checked((int)scene.Profile.Id);

	public int Room { get; private set; }

	public int Layer => layers.GetValueOrDefault(Room, -1);

	public PvfLegacyRaidScene Scene => Copy(scene);

	public IReadOnlySet<Death> Deaths => deaths.ToHashSet();

	public QuestAdventureRoom Current
	{
		get
		{
			if (Layer >= 0)
			{
				return scene.Profile.Rooms[Room].Layers[Layer];
			}
			return scene.Profile.Rooms[Room];
		}
	}

	public bool Cleared => RoomClear(Room, Layer);

	public bool Defeated
	{
		get
		{
			if (Current.Map.MapId != scene.Profile.ClearMap || (requireClear && !Cleared))
			{
				return false;
			}
			(byte[], int)[] array = (from p in Current.Map.Records.Select((byte[] r, int slot) => (r: r, slot: slot))
				where (!Current.NonBlockingEntities.Contains(Actor(p.r)) || Current.ClearSignalEntities.Contains(Actor(p.r))) && ((scene.Profile.HuntMonster == 0) ? (p.r[13] == 3) : (Monster(p.r) == scene.Profile.HuntMonster))
				select p).ToArray();
			if (array.Length != 0)
			{
				return array.All(((byte[] r, int slot) p) => deaths.Contains(new Death(Room, Layer, p.slot)));
			}
			return false;
		}
	}

	public SemiraidEncounter(PvfLegacyRaidScene source, bool requireClear = false, ushort quest = 0)
		: this(Shared(source), requireClear, quest, null)
	{
	}

	private static PvfLegacyRaidScene Shared(PvfLegacyRaidScene source)
	{
		if (source.IndividualMovement)
			throw Bad("scene graph");
		return source;
	}

	internal static SemiraidEncounter ForRun(PvfLegacyRaidScene source, IndividualSeat seat) =>
		seat == null ? new SemiraidEncounter(source) : new SemiraidEncounter(source, false, 0, seat);

	private SemiraidEncounter(PvfLegacyRaidScene source, bool requireClear, ushort quest, IndividualSeat owner)
	{
		seat = owner;
		this.requireClear = requireClear;
		this.quest = quest;
		scene = Copy(source);
		QuestAdventureProfile p = scene.Profile;
		if (p.Id == 0 || p.Quest != quest || (quest != 0 && !p.QuestOnlyEntry) || p.Rooms.Length == 0 || p.Rooms.Select((QuestAdventureRoom r) => (r.Map.Prefix[0], r.Map.Prefix[1])).Distinct().Count() != p.Rooms.Length || !p.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes).Any((QuestAdventureRoom r) => r.Map.MapId == p.ClearMap) || scene.IndividualMovement != (seat != null))
		{
			throw Bad("scene graph");
		}
		if (seat != null && (seat.Run == Guid.Empty || seat.Account < 0 || seat.Character <= 0 || seat.Dungeon != p.Id || quest != 0 || requireClear))
			throw Bad("individual identity");
		foreach (QuestAdventureRoom item in p.Rooms.SelectMany((QuestAdventureRoom r) => r.Scenes))
		{
			bool flag = item.Map.Records.Select(Actor).Distinct().Count() != item.Map.Records.Length;
			if (!flag)
			{
				int doors = item.Doors;
				bool flag2 = ((doors < 0 || doors > 15) ? true : false);
				flag = flag2;
			}
			if (flag || item.WarpTargets.Any((int[] w) => w.Length != 2 || !p.Rooms.Any((QuestAdventureRoom t) => t.Map.Prefix[0] == w[0] && t.Map.Prefix[1] == w[1])))
			{
				throw Bad("scene actors/doors");
			}
		}
	}

	private QuestAdventureRoom At(int room, int layer)
	{
		if (layer >= 0)
		{
			return scene.Profile.Rooms[room].Layers[layer];
		}
		return scene.Profile.Rooms[room];
	}

	public bool ActorAlive(int room, int layer, int slot)
	{
		if (room >= 0 && room < scene.Profile.Rooms.Length && layer >= -1 && layer < scene.Profile.Rooms[room].Layers.Length && slot >= 0 && slot < At(room, layer).Map.Records.Length)
		{
			return !deaths.Contains(new Death(room, layer, slot));
		}
		return false;
	}

	public bool Kill(int room, int layer, int slot, uint monster)
	{
		if (room != Room || layer != Layer || !ActorAlive(room, layer, slot) || Monster(Current.Map.Records[slot]) != monster || Defeated)
		{
			return false;
		}
		return deaths.Add(new Death(room, layer, slot));
	}

	private bool RoomClear(int room, int layer)
	{
		QuestAdventureRoom r = At(room, layer);
		return r.Map.Records.Select((byte[] a, int slot) => (a: a, slot: slot)).All(((byte[] a, int slot) p) => r.NonBlockingEntities.Contains(Actor(p.a)) || deaths.Contains(new Death(room, layer, p.slot)));
	}

	public bool Move(int x, int y, bool nextLayer, bool allowUncleared = false)
	{
		if (Defeated)
		{
			return false;
		}
		QuestAdventureRoom questAdventureRoom = scene.Profile.Rooms[Room];
		QuestAdventureRoom current = Current;
		if (nextLayer)
		{
			if (x != questAdventureRoom.Map.Prefix[0] || y != questAdventureRoom.Map.Prefix[1] || Layer + 1 >= questAdventureRoom.Layers.Length || (!Cleared && !current.AllowsLiveTransition) || !current.TransitionDeaths.All((uint code) => (from p in current.Map.Records.Select((byte[] a, int slot) => (a: a, slot: slot))
				where Monster(p.a) == code
				select p).All(((byte[] a, int slot) p) => deaths.Contains(new Death(Room, Layer, p.slot)))))
			{
				return false;
			}
			layers[Room] = Layer + 1;
			return true;
		}
		int num = Array.FindIndex(scene.Profile.Rooms, (QuestAdventureRoom r) => r.Map.Prefix[0] == x && r.Map.Prefix[1] == y);
		if (num < 0 || num == Room || (!Cleared && !scene.MoveWithEnemies && !allowUncleared))
		{
			return false;
		}
		if (allowUncleared && questAdventureRoom.Layers.Length != 0 && Layer < questAdventureRoom.Layers.Length - 1)
		{
			return false;
		}
		int num2 = x - questAdventureRoom.Map.Prefix[0];
		int num3 = y - questAdventureRoom.Map.Prefix[1];
		(int, int) tuple;
		switch (num2)
		{
		case -1:
			if (num3 != 0)
			{
				goto default;
			}
			tuple = (4, 1);
			break;
		case 1:
			if (num3 != 0)
			{
				goto default;
			}
			tuple = (1, 4);
			break;
		case 0:
			if (num3 != -1)
			{
				if (num3 != 1)
				{
					goto default;
				}
				tuple = (8, 2);
				break;
			}
			tuple = (2, 8);
			break;
		default:
			tuple = (0, 0);
			break;
		}
		var (num4, num5) = tuple;
		if (!questAdventureRoom.WarpTargets.Any((int[] w) => w[0] == x && w[1] == y) && (num4 == 0 || (questAdventureRoom.Doors & num4) == 0 || (scene.Profile.Rooms[num].Doors & num5) == 0))
		{
			return false;
		}
		Room = num;
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(Copy(scene), Room, new Dictionary<int, int>(layers), (from d in deaths
			orderby d.Room, d.Layer, d.Slot
			select d).ToArray())
		{
			RequireClear = requireClear,
			Seat = seat,
			Quest = quest
		};
	}

	public static SemiraidEncounter Restore(Checkpoint saved)
	{
		return RestoreForRun(saved, null);
	}

	public bool CanMove(int x, int y, bool nextLayer) => RestoreForRun(Capture(), seat).Move(x, y, nextLayer);

	internal static SemiraidEncounter RestoreForRun(Checkpoint saved, IndividualSeat expected)
	{
		if (saved.Seat != expected)
			throw Bad("checkpoint owner");
		SemiraidEncounter encounter = expected == null
			? new SemiraidEncounter(saved.Scene, saved.RequireClear, saved.Quest)
			: new SemiraidEncounter(saved.Scene, saved.RequireClear, saved.Quest, expected);
		if (saved.Room < 0 || saved.Room >= saved.Scene.Profile.Rooms.Length || saved.Layers.Any((KeyValuePair<int, int> p) => p.Key < 0 || p.Key >= saved.Scene.Profile.Rooms.Length || p.Value < -1 || p.Value >= saved.Scene.Profile.Rooms[p.Key].Layers.Length) || saved.Deaths.Distinct().Count() != saved.Deaths.Length || saved.Deaths.Any((Death d) => !encounter.ActorAlive(d.Room, d.Layer, d.Slot)))
		{
			throw Bad("checkpoint");
		}
		encounter.Room = saved.Room;
		foreach (KeyValuePair<int, int> layer in saved.Layers)
		{
			encounter.layers.Add(layer.Key, layer.Value);
		}
		encounter.deaths.UnionWith(saved.Deaths);
		return encounter;
	}

	private static PvfLegacyRaidScene Copy(PvfLegacyRaidScene s)
	{
		return JsonSerializer.Deserialize<PvfLegacyRaidScene>(JsonSerializer.SerializeToUtf8Bytes(s));
	}

	private static ushort Actor(byte[] row)
	{
		return BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6));
	}

	private static uint Monster(byte[] row)
	{
		return BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8));
	}

	private static InvalidDataException Bad(string why)
	{
		return new InvalidDataException("Invalid semi-raid encounter " + why);
	}
}
