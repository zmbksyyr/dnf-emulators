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
	public sealed record Npc(uint Id, string Facing, int X, int Y);

	public sealed record Room(int Index, byte X, byte Y, uint Map, bool Boss, IReadOnlyList<uint> Monsters, IReadOnlySet<int> NonBlockingMonsterSlots, IReadOnlyList<uint> Characters, IReadOnlyList<uint> MonsterTeams, IReadOnlyList<byte> MonsterRanks)
	{
		public IReadOnlySet<int> RetireAfterCombatSlots { get; init; } = new HashSet<int>();

		public byte? EntryDirection { get; init; }

		/// <summary>
		/// 地图 <c>[NPC]</c> 段落里的场景 NPC（旧版外传序章用它放导师：61007/61010 = 135 <c>Npc/the_last_mehmet_tutorial.npc</c>、
		/// 61012 = 63 <c>Npc/Seria_tutorial.npc</c>）。客户端按地图数据自行摆放这些 NPC，服务端不产生实体行，
		/// 这里只登记「这一房本该有谁」，用于日志与断言（见 work\evidence	utorial_npc_dialogue.md）。
		/// </summary>
		public IReadOnlyList<Npc> Npcs { get; init; } = Array.Empty<Npc>();

		/// <summary>地图 <c>[basic action]</c> 的 .act 路径（相对地图目录）。只有它有值的房间才会播剧情。</summary>
		public string BasicAction { get; init; } = "";

		/// <summary>该 .act 里 <c>[CINEMATIC]</c> 引用的过场动画 id —— 序章真正的对话载体。</summary>
		public IReadOnlyList<uint> Cinematics { get; init; } = Array.Empty<uint>();

		/// <summary>
		/// 地图 <c>[map dialog]</c> 段（<c>{8=`&lt;4::tutorial_say_55&gt;`}</c>）：房间旁白/对白行，
		/// 只出现在少数几房（10001 的 61012、10002 的 61018/61019/61021/61020、10003 的 61020）。
		/// 原文是未展开的字符串宏，展开要 <c>PvfStringTable</c>；这里保留原文用于审计。
		/// </summary>
		public string MapDialog { get; init; } = "";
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
			Room[] array = (from room3 in item.GetProperty("rooms").EnumerateArray().Select(delegate(JsonElement jsonElement)
				{
					int @int = jsonElement.GetProperty("index").GetInt32();
					byte x = jsonElement.GetProperty("x").GetByte();
					byte y = jsonElement.GetProperty("y").GetByte();
					uint uInt2 = jsonElement.GetProperty("map").GetUInt32();
					bool boolean = jsonElement.GetProperty("boss").GetBoolean();
					List<uint> list = new List<uint>();
					list.AddRange(from m in jsonElement.GetProperty("monsters").EnumerateArray()
						select m.GetProperty("code").GetUInt32());
					global::_003C_003Ez__ReadOnlyList<uint> monsters = new global::_003C_003Ez__ReadOnlyList<uint>(list);
					HashSet<int> nonBlockingMonsterSlots = (from row in jsonElement.GetProperty("monsters").EnumerateArray().Select((JsonElement monster, int slot) => (monster: monster, slot: slot))
						where (row.monster.TryGetProperty("team", out var value) && value.GetInt32() == 0) || ((!row.monster.TryGetProperty("blocksRoom", out var value2)) ? row.monster.GetProperty("tags").EnumerateArray().Any((JsonElement tag) => tag.GetString() == "[cinematic]") : (!value2.GetBoolean()))
						select row.slot).ToHashSet();
					List<uint> list2 = new List<uint>();
					list2.AddRange(from m in jsonElement.GetProperty("aiCharacters").EnumerateArray()
						select m.GetProperty("code").GetUInt32());
					global::_003C_003Ez__ReadOnlyList<uint> characters = new global::_003C_003Ez__ReadOnlyList<uint>(list2);
					List<uint> list3 = new List<uint>();
					list3.AddRange(from m in jsonElement.GetProperty("monsters").EnumerateArray()
						select (!m.TryGetProperty("team", out var value)) ? 100u : value.GetUInt32());
					global::_003C_003Ez__ReadOnlyList<uint> monsterTeams = new global::_003C_003Ez__ReadOnlyList<uint>(list3);
					List<byte> list4 = new List<byte>();
					list4.AddRange(from m in jsonElement.GetProperty("monsters").EnumerateArray()
						select (byte)(m.GetProperty("tags").EnumerateArray().Any((JsonElement tag) => tag.GetString() == "[boss]") ? 3 : 0));
					return new Room(@int, x, y, uInt2, boolean, monsters, nonBlockingMonsterSlots, characters, monsterTeams, new global::_003C_003Ez__ReadOnlyList<byte>(list4))
					{
						RetireAfterCombatSlots = (from row in jsonElement.GetProperty("monsters").EnumerateArray().Select((JsonElement m, int slot) => (m: m, slot: slot))
							where row.m.TryGetProperty("retireAfterCombat", out var value) && value.GetBoolean()
							select row.slot).ToHashSet(),
						// 旧版外传序章才会写这三个字段；newtutorial 那套与旧缓存（tutorial-v8 及更早）没有它们，按空值兜底。
						Npcs = (jsonElement.TryGetProperty("npcs", out var npcRows)
							? npcRows.EnumerateArray().Where((JsonElement n) => n.ValueKind == JsonValueKind.Object && n.TryGetProperty("id", out var npcId) && npcId.ValueKind == JsonValueKind.Number)
								.Select((JsonElement n) => new Npc(n.GetProperty("id").GetUInt32(), (n.TryGetProperty("facing", out var facing) && facing.ValueKind == JsonValueKind.String) ? facing.GetString() : "", (n.TryGetProperty("x", out var npcX) ? npcX.GetInt32() : 0), (n.TryGetProperty("y", out var npcY) ? npcY.GetInt32() : 0)))
								.ToArray()
							: Array.Empty<Npc>()),
						BasicAction = ((jsonElement.TryGetProperty("basicAction", out var actionText) && actionText.ValueKind == JsonValueKind.String) ? actionText.GetString() : ""),
						Cinematics = (jsonElement.TryGetProperty("cinematics", out var cineRows) ? (from c in cineRows.EnumerateArray()
							where c.ValueKind == JsonValueKind.Number
							select c.GetUInt32()).ToArray() : Array.Empty<uint>()),
						MapDialog = ((jsonElement.TryGetProperty("mapDialog", out var dialogText) && dialogText.ValueKind == JsonValueKind.String) ? (dialogText.GetString() ?? "") : "")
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
			for (int num = 1; num < array.Length; num++)
			{
				room2 = array[num];
				int num3 = array[num].X - array[num - 1].X;
				int num4 = array[num].Y - array[num - 1].Y;
				byte? direction = null;
				switch (num3)
				{
				case -1:
					if (num4 != 0)
					{
						break;
					}
					direction = 0;
					break;
				case 1:
					if (num4 != 0)
					{
						break;
					}
					direction = (byte)1;
					break;
				case 0:
					switch (num4)
					{
					case -1:
						direction = (byte)2;
						break;
					case 1:
						direction = (byte)3;
						break;
					}
					break;
				}
				if (!direction.HasValue)
				{
					// 有几份外传序章的作者顺序不是逐格行走（tutorial_knight 的 (4,1) 只与 (3,1) 相连，
					// 是死角，整张图不存在“从 start 逐格走到 boss”的路径）。EntryDirection 只是房间载荷里
					// 的进场方向字节，Build() 已能容忍 null，所以这里留空而不是拖垮整份目录（进而拖垮启动）。
					continue;
				}
				array[num] = room2 with
				{
					EntryDirection = direction
				};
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

	internal static PvfAdventureBuilder.Cell[] Route(PvfToken[] tokens)
	{
		return Walk(PvfAdventureBuilder.MazeOf(tokens));
	}

	private static PvfAdventureBuilder.Cell[] Walk(PvfAdventureBuilder.Maze maze)
	{
		IDictionary<(int, int), PvfAdventureBuilder.Cell> dictionary = maze.Cells.ToDictionary((PvfAdventureBuilder.Cell c) => c.Key);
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
			PvfAdventureBuilder.Cell[] array = dictionary.Values.Where(delegate(PvfAdventureBuilder.Cell target)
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
			list.Add(TutorialSpawnCn115.Character(b++, entity++, character));
		}
		return new StartMapCn115.Body(array, room.Map, list.ToArray(), template.PartySlot, template.Trailer);
	}
}
