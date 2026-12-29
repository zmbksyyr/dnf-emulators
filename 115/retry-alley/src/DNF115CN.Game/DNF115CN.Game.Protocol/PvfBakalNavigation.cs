using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfBakalNavigation
{
	public sealed record Slot(int Index, string Type, int Dungeon, int[] Maps, int? TownArea);

	public sealed record Destination(int Dungeon, int Difficulty, int X, int Y, int SpawnX, int SpawnY, int Width, int Height)
	{
		public int Maze => 0;
	}

	public sealed record Camp(int Area, int Location, string Path, int Map, Destination Exit);

	public sealed record Route(int Dungeon, int Map, int Object, Destination Target)
	{
		public int TargetMap { get; init; }
	}

	public IReadOnlyDictionary<int, Slot> Slots { get; }

	public IReadOnlyDictionary<(int Dungeon, int Map), int> MapSlots { get; }

	public IReadOnlyDictionary<int, Camp> Camps { get; }

	public IReadOnlyList<Route> Routes { get; }

	public string Fingerprint { get; }

	public PvfBakalNavigation(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
	{
		SortedDictionary<string, IReadOnlyList<PvfToken>> scripts = new SortedDictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);
		HashSet<int> phaseMaps = new HashSet<int>();
		Dictionary<int, Slot> dictionary = new Dictionary<int, Slot>();
		Dictionary<(int, int), int> dictionary2 = new Dictionary<(int, int), int>();
		foreach (IReadOnlyList<PvfToken> item3 in PvfSpecialFields.Blocks(Read("contents/2022/bakalraid/etc/clientbakalslotscript.cos"), "location"))
		{
			Slot slot = new Slot(PvfSpecialFields.Integer(item3, "slot"), PvfSpecialFields.Text(item3, "type"), PvfSpecialFields.OptionalInteger(item3, "dungeon").GetValueOrDefault(), PvfSpecialFields.Integers(item3, "map"), PvfSpecialFields.OptionalInteger(item3, "town"));
			bool num;
			if (slot.Index > 0 && dictionary.TryAdd(slot.Index, slot))
			{
				if (!(slot.Type == "camp"))
				{
					if (slot.Dungeon > 0)
					{
						num = slot.Maps.Length == 0;
						goto IL_0129;
					}
				}
				else if (slot.TownArea.HasValue && slot.Dungeon == 0)
				{
					num = slot.Maps.Length != 0;
					goto IL_0129;
				}
			}
			goto IL_012b;
			IL_012b:
			throw new InvalidDataException("Invalid Bakal map slot");
			IL_0129:
			if (!num)
			{
				int[] maps = slot.Maps;
				foreach (int num2 in maps)
				{
					if (num2 <= 0 || !dictionary2.TryAdd((slot.Dungeon, num2), slot.Index))
					{
						throw new InvalidDataException("Ambiguous Bakal map slot");
					}
				}
				continue;
			}
			goto IL_012b;
		}
		Dictionary<int, Camp> dictionary3 = new Dictionary<int, Camp>();
		foreach (IReadOnlyList<PvfToken> item4 in PvfSpecialFields.Blocks(Read("town/bakal_raid.twn"), "area"))
		{
			if (item4.Count == 0 || !item4[0].IsInteger)
			{
				throw new InvalidDataException("Missing Bakal town area");
			}
			int number = item4[0].Bits;
			Slot slot2 = dictionary.Values.SingleOrDefault((Slot slot3) => slot3.TownArea == number);
			if ((object)slot2 != null)
			{
				string text = item4.FirstOrDefault((PvfToken t) => t.Text?.EndsWith(".map", StringComparison.OrdinalIgnoreCase) ?? false)?.Text ?? throw new InvalidDataException("Missing Bakal camp map");
				PvfSection[] array = (from pvfSection in PvfTokens.Sections(Read(text), quotedLabels: false)
					where pvfSection.Name == "move dungeon info"
					select pvfSection).ToArray();
				if (array.Length != 1 || array[0].Values.Any((PvfToken t) => !t.IsInteger))
				{
					throw new InvalidDataException("Ambiguous Bakal camp exit");
				}
				Destination destination = DestinationOf(array[0].Integers);
				int num3 = ResolveMap(Read(Resolve("dungeon", destination.Dungeon)), destination);
				if (!dictionary2.ContainsKey((destination.Dungeon, num3)))
				{
					throw new InvalidDataException("Bakal camp exits outside world slots");
				}
				dictionary3.Add(number, new Camp(number, slot2.Index, text.Replace('\\', '/').ToLowerInvariant(), num3, destination));
			}
		}
		if (dictionary3.Count != dictionary.Values.Count((Slot slot3) => slot3.Type == "camp"))
		{
			throw new InvalidDataException("Unresolved Bakal camp");
		}
		List<Route> list = new List<Route>();
		HashSet<int> hashSet = dictionary2.Keys.Select(((int, int) k) => k.Item1).ToHashSet();
		foreach (var item5 in dictionary2.Keys.Order())
		{
			int item = item5.Item1;
			int item2 = item5.Item2;
			int[] array2 = PvfSpecialFields.Integers(ReadMap(item2), "passive object");
			if (array2.Length % 4 != 0)
			{
				throw new InvalidDataException("Invalid Bakal passive object placement");
			}
			foreach (int[] item6 in array2.Chunk(4))
			{
				IReadOnlyList<PvfToken> tokens = Read(Resolve("passiveobject", item6[0]));
				if (PvfSpecialFields.Field(tokens, "passive object type").FirstOrDefault()?.Label != "warp object" || PvfSpecialFields.Field(tokens, "passive object sub type").FirstOrDefault()?.Label != "warp object by formula")
				{
					continue;
				}
				IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(tokens, "create var");
				if (readOnlyList.Count % 2 != 0 || readOnlyList.Where((PvfToken t, int num6) => num6 % 2 == 0).Any((PvfToken t) => t.Text == null))
				{
					throw new InvalidDataException("Invalid Bakal warp formula variables");
				}
				Dictionary<string, PvfToken> values = readOnlyList.Chunk(2).ToDictionary((PvfToken[] r) => r[0].Text, (PvfToken[] r) => r[1]);
				int num4 = Value("move_to_dungeon");
				if (hashSet.Contains(num4))
				{
					if (Value("wrap_dungeon_direct_move") != 1 || Value("dungeon_difficult") != -1)
					{
						throw new InvalidDataException("Unsupported authored Bakal warp mode");
					}
					Destination destination2 = DestinationOf(new int[8]
					{
						num4,
						0,
						Value("wrap_dungeon_pos_x"),
						Value("wrap_dungeon_pos_y"),
						Value("wrap_dungeon_spawn_x"),
						Value("wrap_dungeon_spawn_y"),
						Value("wrap_dungeon_spawn_width_x"),
						Value("wrap_dungeon_spawn_width_y")
					});
					int num5 = ResolveMap(Read(Resolve("dungeon", num4)), destination2);
					if (!dictionary2.ContainsKey((num4, num5)))
					{
						throw new InvalidDataException("Bakal warp exits outside world slots");
					}
					list.Add(new Route(item, item2, item6[0], destination2)
					{
						TargetMap = num5
					});
				}
				int Value(string key)
				{
					if (values.TryGetValue("o:" + key, out var value))
					{
						if (value.IsInteger)
						{
							return value.Bits;
						}
						if (value.Kind == 10 && int.TryParse(value.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
						{
							return result;
						}
					}
					throw new InvalidDataException("Unresolved Bakal warp formula: " + key);
				}
			}
		}
		Slots = dictionary;
		MapSlots = dictionary2;
		Camps = dictionary3;
		Routes = list;
		string s = string.Join("\n", scripts.SelectMany<KeyValuePair<string, IReadOnlyList<PvfToken>>, string>((KeyValuePair<string, IReadOnlyList<PvfToken>> keyValuePair) => new string[1] { keyValuePair.Key }.Concat(keyValuePair.Value.Select((PvfToken t) => $"{t.Kind}|{t.Bits}|{t.Text}"))));
		Fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
		IReadOnlyList<PvfToken> Read(string path)
		{
			path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
			if (!scripts.TryGetValue(path, out IReadOnlyList<PvfToken> value))
			{
				scripts.Add(path, value = read(path));
			}
			return value;
		}
		IReadOnlyList<PvfToken> ReadMap(int id)
		{
			IReadOnlyList<PvfToken> readOnlyList2 = Read(Resolve("map", id));
			if (phaseMaps.Add(id))
			{
				foreach (IReadOnlyList<PvfToken> item7 in PvfSpecialFields.Blocks(readOnlyList2, "phase shift map"))
				{
					foreach (IReadOnlyList<PvfToken> item8 in PvfSpecialFields.Blocks(item7, "phase"))
					{
						int num6 = PvfSpecialFields.Integer(item8, "map index");
						if (num6 > 0)
						{
							ReadMap(num6);
						}
					}
				}
			}
			return readOnlyList2;
		}
		string Resolve(string kind, int id)
		{
			return resolve(kind, id);
		}
	}

	private static Destination DestinationOf(int[] row)
	{
		if (row.Length != 8 || row[0] <= 0 || row.Skip(1).Any((int n) => n < 0))
		{
			throw new InvalidDataException("Invalid Bakal destination");
		}
		return new Destination(row[0], row[1], row[2], row[3], row[4], row[5], row[6], row[7]);
	}

	internal static int ResolveMap(IReadOnlyList<PvfToken> source, Destination exit)
	{
		PvfToken[] array = source.ToArray();
		int[] array2 = (from p in array.Select((PvfToken t, int i) => (t: t, i: i))
			where p.t.Kind == 3 && p.t.Label == "maze info"
			select p.i).ToArray();
		if (array2.Length != 1)
		{
			throw new InvalidDataException("Bakal destination requires an authored maze selector");
		}
		int num = ((exit.Maze + 1 < array2.Length) ? array2[exit.Maze + 1] : array.Length);
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(array[array2[exit.Maze]..num], "map specification");
		List<int> list = new List<int>();
		int num2 = 0;
		while (num2 < readOnlyList.Count)
		{
			string text = readOnlyList[num2++].Text ?? throw new InvalidDataException("Invalid Bakal map specification");
			List<int> list2 = new List<int>();
			while (num2 < readOnlyList.Count && readOnlyList[num2].IsInteger)
			{
				list2.Add(readOnlyList[num2++].Bits);
			}
			bool flag;
			switch (text)
			{
			case "map":
			case "boss":
			case "layered":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag || list2.Count < 3)
			{
				throw new InvalidDataException("Unsupported Bakal map specification");
			}
			if (text != "layered" && list2[0] == exit.X && list2[1] == exit.Y)
			{
				if (list2.Count != 3)
				{
					throw new InvalidDataException("Random Bakal destination map");
				}
				list.Add(list2[2]);
			}
		}
		if (list.Count != 1)
		{
			throw new InvalidDataException("Bakal destination does not select one static map");
		}
		return list[0];
	}
}
