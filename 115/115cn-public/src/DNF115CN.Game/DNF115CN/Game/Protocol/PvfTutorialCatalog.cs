using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfTutorialCatalog
{
	public sealed record Room(int Index, byte X, byte Y, uint Map, bool Boss, IReadOnlyList<uint> Monsters, IReadOnlySet<int> NonBlockingMonsterSlots, IReadOnlyList<uint> Characters, IReadOnlyList<uint> MonsterTeams, IReadOnlyList<byte> MonsterRanks)
	{
		public IReadOnlySet<int> RetireAfterCombatSlots { get; set; } = new HashSet<int>();

		public byte? EntryDirection { get; set; }

		public byte[] CharacterKinds { get; init; } = Array.Empty<byte>();
	}

	private readonly Dictionary<uint, Room[]> _dungeons = new Dictionary<uint, Room[]>();

	public IReadOnlyCollection<uint> Dungeons => _dungeons.Keys;

	public int Total => _dungeons.Count;

	public PvfTutorialCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfTutorialCatalog(JsonElement source)
	{
		foreach (JsonElement item in source.GetProperty("dungeons").EnumerateArray())
		{
			uint uInt = item.GetProperty("dungeon").GetUInt32();
			Room[] array = (from room3 in item.GetProperty("rooms").EnumerateArray().Select((JsonElement jsonElement) =>
				{
					int @int = jsonElement.GetProperty("index").GetInt32();
					byte x = jsonElement.GetProperty("x").GetByte();
					byte y = jsonElement.GetProperty("y").GetByte();
					uint uInt2 = jsonElement.GetProperty("map").GetUInt32();
					bool boolean = jsonElement.GetProperty("boss").GetBoolean();
					List<uint> list = new List<uint>();
					list.AddRange(from m in jsonElement.GetProperty("monsters").EnumerateArray()
						select m.GetProperty("code").GetUInt32());
					_003C_003Ez__ReadOnlyList<uint> monsters = new _003C_003Ez__ReadOnlyList<uint>(list);
					HashSet<int> nonBlockingMonsterSlots = (from row in jsonElement.GetProperty("monsters").EnumerateArray().Select((JsonElement monster, int slot) => (monster: monster, slot: slot))
						where (row.monster.TryGetProperty("team", out var value) && value.GetInt32() == 0) || ((!row.monster.TryGetProperty("blocksRoom", out var value2)) ? row.monster.GetProperty("tags").EnumerateArray().Any((JsonElement tag) => tag.GetString() == "[cinematic]") : (!value2.GetBoolean()))
						select row.slot).ToHashSet();
					List<uint> list2 = new List<uint>();
					list2.AddRange(from m in jsonElement.GetProperty("aiCharacters").EnumerateArray()
						select m.GetProperty("code").GetUInt32());
					_003C_003Ez__ReadOnlyList<uint> characters = new _003C_003Ez__ReadOnlyList<uint>(list2);
					List<uint> list3 = new List<uint>();
					list3.AddRange(from m in jsonElement.GetProperty("monsters").EnumerateArray()
						select (!m.TryGetProperty("team", out var value)) ? 100u : value.GetUInt32());
					_003C_003Ez__ReadOnlyList<uint> monsterTeams = new _003C_003Ez__ReadOnlyList<uint>(list3);
					List<byte> list4 = new List<byte>();
					list4.AddRange(from m in jsonElement.GetProperty("monsters").EnumerateArray()
						select (byte)(m.GetProperty("tags").EnumerateArray().Any((JsonElement tag) => tag.GetString() == "[boss]") ? 3 : 0));
					return new Room(@int, x, y, uInt2, boolean, monsters, nonBlockingMonsterSlots, characters, monsterTeams, new _003C_003Ez__ReadOnlyList<byte>(list4))
					{
						CharacterKinds = jsonElement.GetProperty("aiCharacters").EnumerateArray().Select(Cn110TutorialActors.Kind).ToArray(),
						RetireAfterCombatSlots = (from row in jsonElement.GetProperty("monsters").EnumerateArray().Select((JsonElement m, int slot) => (m: m, slot: slot))
							where row.m.TryGetProperty("retireAfterCombat", out var value) && value.GetBoolean()
							select row.slot).ToHashSet()
					};
				})
				orderby room3.Index
				select room3).ToArray();
			if (array.Length == 0 || array.Where((Room room3, int index) => room3.Index != index).Any() || array.Any((Room room3) => room3.Map == 0))
			{
				throw new InvalidDataException($"Prologue dungeon {uInt} has no usable room order.");
			}
			Room room2;
			byte? entryDirection;
			Room[] array2;
			int num2;
			Room room;
			for (int num = 1; num < array.Length; room2.EntryDirection = entryDirection, array2[num2] = room, num++)
			{
				array2 = array;
				num2 = num;
				room = array[num] with { };
				room2 = room;
				int num3 = array[num].X - array[num - 1].X;
				int num4 = array[num].Y - array[num - 1].Y;
				switch (num3)
				{
				case -1:
					if (num4 != 0)
					{
						break;
					}
					entryDirection = 0;
					continue;
				case 1:
					if (num4 != 0)
					{
						break;
					}
					entryDirection = (byte)1;
					continue;
				case 0:
					switch (num4)
					{
					case -1:
						entryDirection = (byte)2;
						continue;
					case 1:
						entryDirection = (byte)3;
						continue;
					}
					break;
				}
				throw new InvalidDataException($"Prologue dungeon {uInt} has nonadjacent rooms.");
			}
			if (!_dungeons.TryAdd(uInt, array))
			{
				throw new InvalidDataException($"Duplicate prologue dungeon {uInt}.");
			}
		}
		if (_dungeons.Count == 0)
		{
			throw new InvalidDataException("Empty prologue catalog.");
		}
	}

	public IReadOnlyList<Room>? Rooms(uint dungeon)
	{
		return _dungeons.GetValueOrDefault(dungeon);
	}

	public Room? RoomAt(uint? dungeon, int index)
	{
		if (dungeon.HasValue)
		{
			uint valueOrDefault = dungeon.GetValueOrDefault();
			if (_dungeons.TryGetValue(valueOrDefault, out Room[] value) && index >= 0 && index < value.Length)
			{
				return value[index];
			}
		}
		return null;
	}

	public int RoomCount(uint dungeon)
	{
		if (!_dungeons.TryGetValue(dungeon, out Room[] value))
		{
			return 0;
		}
		return value.Length;
	}

	internal static PvfAdventureBuilder.Cell[] Route(PvfToken[] tokens, int? externalStartMap = null)
	{
		PvfAdventureBuilder.Maze maze = PvfAdventureBuilder.MazeOf(tokens, externalStartMap: externalStartMap);
		Dictionary<(int, int), PvfAdventureBuilder.Cell> dictionary = maze.Cells.ToDictionary((PvfAdventureBuilder.Cell c) => c.Key);
		List<PvfAdventureBuilder.Cell> list = new List<PvfAdventureBuilder.Cell>();
		PvfAdventureBuilder.Cell current = dictionary[maze.Start];
		(int, int) boss;
		(int, int) key;
		while (true)
		{
			list.Add(current);
			dictionary.Remove(current.Key);
			if (dictionary.Count == 0)
			{
				break;
			}
			PvfAdventureBuilder.Cell[] array = dictionary.Values.Where((PvfAdventureBuilder.Cell target) =>
			{
				int num = target.X - current.X;
				int num2 = target.Y - current.Y;
				switch (num)
				{
				case 1:
					if (num2 == 0)
					{
						return (current.Doors & 1) != 0 && (target.Doors & 4) != 0;
					}
					break;
				case -1:
					if (num2 == 0)
					{
						return (current.Doors & 4) != 0 && (target.Doors & 1) != 0;
					}
					break;
				case 0:
					switch (num2)
					{
					case -1:
						return (current.Doors & 2) != 0 && (target.Doors & 8) != 0;
					case 1:
						return (current.Doors & 8) != 0 && (target.Doors & 2) != 0;
					}
					break;
				}
				return false;
			}).ToArray();
			key = current.Key;
			boss = maze.Boss;
			if ((key.Item1 == boss.Item1 && key.Item2 == boss.Item2) || array.Length != 1)
			{
				throw new InvalidDataException("Tutorial requires one complete authored route from start to boss.");
			}
			current = array[0];
		}
		boss = current.Key;
		key = maze.Boss;
		if (boss.Item1 != key.Item1 || boss.Item2 != key.Item2)
		{
			throw new InvalidDataException("Tutorial route does not end at its authored boss.");
		}
		return list.ToArray();
	}

	public static bool IsNonBlocking(Room room, int recordIndex)
	{
		int characterSlot = recordIndex - room.Monsters.Count;
        if ((uint)characterSlot < (uint)room.CharacterKinds.Length)
            return room.CharacterKinds[characterSlot] == 5;
        if (recordIndex < room.Monsters.Count && !room.NonBlockingMonsterSlots.Contains(recordIndex))
		{
			return room.RetireAfterCombatSlots.Contains(recordIndex);
		}
		return true;
	}

	public static IReadOnlySet<uint> TutorialKeyRetirements(IReadOnlyList<PvfToken> action)
	{
		IReadOnlyList<PvfToken>[] array = PvfSpecialFields.Blocks(action, "behavior").ToArray();
		HashSet<uint> hashSet = new HashSet<uint>();
		foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(action, "trigger"))
		{
			if (!item.Any((PvfToken t) => t.Kind == 3 && t.Label == "on success tutorial key") || !item.Any((PvfToken t) => t.Kind == 3 && t.Label == "which monster"))
			{
				continue;
			}
			bool flag = false;
			for (int num = 0; num + 2 < item.Count; num++)
			{
				if (item[num].Kind == 3 && item[num].Label == "do behavior" && item[num + 1].Text == "CHECKUP OBJECT" && item[num + 2].IsInteger)
				{
					int bits = item[num + 2].Bits;
					if (bits >= 0 && bits < array.Length && array[bits].Any((PvfToken t) => t.Kind == 3 && t.Label == "destroy"))
					{
						flag = true;
					}
				}
			}
			if (!flag)
			{
				continue;
			}
			foreach (IReadOnlyList<PvfToken> item2 in PvfSpecialFields.Blocks(item, "is index"))
			{
				foreach (PvfToken item3 in item2.Where((PvfToken t) => t.IsInteger && t.Bits > 0))
				{
					hashSet.Add((uint)item3.Bits);
				}
			}
		}
		return hashSet;
	}

	public static byte LastRoom(uint? dungeon, PvfTutorialCatalog? catalog, byte captured)
	{
		if (dungeon.HasValue)
		{
			uint valueOrDefault = dungeon.GetValueOrDefault();
			int? num = catalog?.RoomCount(valueOrDefault);
			if (num.HasValue)
			{
				int valueOrDefault2 = num.GetValueOrDefault();
				if (valueOrDefault2 > 0)
				{
					return checked((byte)(valueOrDefault2 - 1));
				}
			}
		}
		return captured;
	}

	public StartMapCn115.Body Build(Room room, StartMapCn115.Body template, ref ushort entity)
	{
		byte[] array = template.Prefix.ToArray();
		array[0] = room.X;
		array[1] = room.Y;
		byte? entryDirection = room.EntryDirection;
		if (entryDirection.HasValue)
		{
			byte valueOrDefault = entryDirection.GetValueOrDefault();
			array[17] = valueOrDefault;
			array[18] = 5;
		}
		List<byte[]> list = new List<byte[]>(room.Monsters.Count + room.Characters.Count);
		byte b = 0;
		foreach (uint monster in room.Monsters)
		{
			list.Add(TutorialSpawnCn115.Monster(b, entity++, monster, room.MonsterRanks[b], room.MonsterTeams[b]));
			b++;
		}
		b = 0;
		foreach (uint character in room.Characters)
		{
			var actor = TutorialSpawnCn115.Character(b, entity++, character);
            if (b < room.CharacterKinds.Length) actor[13] = room.CharacterKinds[b];
            list.Add(actor);
            b++;
		}
		return new StartMapCn115.Body(array, room.Map, list.ToArray(), template.PartySlot, template.Trailer);
	}
}
