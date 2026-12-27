using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWeiyangCatalog
{
	public sealed record Route(int Item, int Dungeon, int[] UnverifiedFields);

	public sealed record Floor(int Number, int OptionCount, int AltarCount, int RequiredOddPower, JsonElement[] UnverifiedUpgradeHeader, Route[] Routes);

	public sealed record Maze(int Index, int Weight, JsonElement Tokens);

	public sealed record Dungeon(int Id, string Path, string Type, int MinimumLevel, int BasisLevel, int? PartyLimit, int? EntryFatigue, int? MinimumFatigue, bool DisableClearReward, Maze[] Mazes);

	public const string Root = "etc/gcontents/200618_miangdevilpalace/";

	public IReadOnlyDictionary<int, Floor> Floors { get; }

	public IReadOnlyDictionary<int, Dungeon> Dungeons { get; }

	public IReadOnlyDictionary<int, (Floor Floor, Route Route)> Routes { get; }

	public JsonElement Scripts { get; }

	public static bool IsWeiyang(string? type)
	{
		switch (type)
		{
		case "miang devil palace":
		case "miang devil palace damaged":
		case "miang devil palace special":
			return true;
		default:
			return false;
		}
	}

	public PvfWeiyangCatalog(JsonElement document)
	{
		Scripts = document.GetProperty("scripts").Clone();
		Dictionary<int, Floor> dictionary = new Dictionary<int, Floor>();
		Dictionary<int, (Floor, Route)> dictionary2 = new Dictionary<int, (Floor, Route)>();
		foreach (JsonElement[] item in Nested(Tokens("etc/gcontents/200618_miangdevilpalace/compassdata.etc"), "[floor]"))
		{
			if (item.Length == 0 || item[0][0].GetInt32() != 0)
			{
				throw Bad("Missing floor number");
			}
			int @int = item[0][1].GetInt32();
			JsonElement fields = PvfDocuments.Sections(JsonSerializer.SerializeToElement(item));
			JsonElement[] array = Row(fields, "[upgrade info]");
			if (@int <= 0 || array.Length < 11 || (array.Length - 4) % 7 != 0)
			{
				throw Bad("Incomplete compass route table");
			}
			Route[] array2 = (from row in array.Skip(4).Chunk(7)
				select new Route(Positive(row[0], "compass item"), Positive(row[1], "compass dungeon"), (from v in row.Skip(2)
					select v.GetInt32()).ToArray())).ToArray();
			Floor floor = new Floor(@int, Scalar(fields, "[option count]"), Scalar(fields, "[alter count]"), Scalar(fields, "[odd power require]"), array.Take(4).ToArray(), array2);
			if (floor.OptionCount < 0 || floor.AltarCount < 0 || floor.RequiredOddPower < 0 || !dictionary.TryAdd(@int, floor))
			{
				throw Bad("Invalid or repeated floor");
			}
			Route[] array3 = array2;
			foreach (Route route in array3)
			{
				if (!dictionary2.TryAdd(route.Item, (floor, route)))
				{
					throw Bad("Ambiguous compass item route");
				}
			}
		}
		if (dictionary.Count == 0)
		{
			throw Bad("Missing floors");
		}
		Dictionary<int, Dungeon> dictionary3 = new Dictionary<int, Dungeon>();
		foreach (JsonElement item2 in document.GetProperty("dungeons").EnumerateArray())
		{
			int num2 = Positive(item2.GetProperty("id"), "dungeon id");
			JsonElement value = item2.GetProperty("path");
			string path = value.GetString();
			JsonElement[] array4 = Tokens(path);
			int[] array5 = (from v in array4.Select((JsonElement t, int i) => (t: t, i: i))
				where Tag(v.t) == "[maze info]"
				select v.i).ToArray();
			JsonElement fields2 = PvfDocuments.Sections(JsonSerializer.SerializeToElement(array4[..((array5.Length == 0) ? array4.Length : array5[0])]));
			JsonElement fields3 = PvfDocuments.Sections(JsonSerializer.SerializeToElement(array4));
			JsonElement[] array6 = Row(fields2, "[dungeon type]");
			string type = ((array6.Length == 1) ? array6[0].GetString() : "");
			if (!IsWeiyang(type))
			{
				continue;
			}
			if (array5.Length == 0)
			{
				throw Bad("Weiyang dungeon has no maze");
			}
			List<Maze> list = new List<Maze>();
			for (int num3 = 0; num3 < array5.Length; num3++)
			{
				JsonElement tokens = JsonSerializer.SerializeToElement(array4[array5[num3]..((num3 + 1 < array5.Length) ? array5[num3 + 1] : array4.Length)]);
				int? num4 = OptionalScalar(PvfDocuments.Sections(tokens), "[maze chance rate]");
				if (!num4.HasValue && array5.Length != 1)
				{
					throw Bad("Multiple mazes without authored weights");
				}
				if (num4 < 0)
				{
					throw Bad("Negative maze weight");
				}
				list.Add(new Maze(num3, num4 ?? 1, tokens));
			}
			long num5 = ((IEnumerable<Maze>)list).Sum((Func<Maze, long>)((Maze m) => m.Weight));
			if ((num5 <= 0 || num5 > int.MaxValue) ? true : false)
			{
				throw Bad("Invalid maze weight total");
			}
			Dungeon dungeon = new Dungeon(num2, path, type, Scalar(fields2, "[minimum required level]"), Scalar(fields2, "[basis level]"), OptionalScalar(fields3, "[limit party count]"), OptionalScalar(fields3, "[use fatigue only start dungeon]"), OptionalScalar(fields3, "[minimum enter fatigue]"), fields3.TryGetProperty("[disable clear reward]", out value), list.ToArray());
			if (dungeon.MinimumLevel <= 0 || dungeon.BasisLevel <= 0 || !dictionary3.TryAdd(num2, dungeon))
			{
				throw Bad("Invalid dungeon");
			}
		}
		foreach (var value2 in dictionary2.Values)
		{
			if (!dictionary3.ContainsKey(value2.Item2.Dungeon))
			{
				throw Bad($"Missing routed Weiyang dungeon {value2.Item2.Dungeon}");
			}
		}
		Floors = dictionary;
		Routes = dictionary2;
		Dungeons = dictionary3;
	}

	public void ValidateCompassCompoundInputs(IReadOnlyList<uint> items)
	{
		if (items.Count != 4)
		{
			throw Bad("Compass compound requires four sources");
		}
		(Floor, Route)[] array = items.Select((uint item) =>
		{
			if (!Routes.TryGetValue(checked((int)item), out (Floor, Route) value))
			{
				throw Bad("Compass compound source has no current route");
			}
			return ((Floor Floor, Route Route))value;
		}).ToArray();
		int floor = array[0].Item1.Number;
		int? limit = Dungeons[array[0].Item2.Dungeon].PartyLimit;
		if (array.Any(((Floor Floor, Route Route) input) => input.Floor.Number != floor || Dungeons[input.Route.Dungeon].PartyLimit != limit || Dungeons[input.Route.Dungeon].Type != "miang devil palace"))
		{
			throw Bad("Compass compound requires normal non-damaged, non-trial compasses of the same floor and party limit");
		}
	}

	public void ValidateCompassCompoundOutput(IReadOnlyList<uint> inputs, uint outputItem)
	{
		ValidateCompassCompoundInputs(inputs);
		(Floor, Route) value;
		int number;
		checked
		{
			if (!Routes.TryGetValue((int)outputItem, out value))
			{
				throw Bad("Compass compound output has no current route");
			}
			number = Routes[(int)inputs[0]].Floor.Number;
		}
		if (value.Item1.Number < number || value.Item1.Number > Math.Min(18L, (long)number + 2L))
		{
			throw Bad("Compass compound output must be the same floor, +1 or +2, at most floor 18");
		}
	}

	public Maze PickMaze(int dungeon, Random random)
	{
		Maze[] mazes = Dungeons[dungeon].Mazes;
		int num = random.Next(mazes.Sum((Maze m) => m.Weight));
		Maze[] array = mazes;
		foreach (Maze maze in array)
		{
			if ((num -= maze.Weight) < 0)
			{
				return maze;
			}
		}
		throw Bad("Invalid maze weights");
	}

	public JsonElement Rule(string relativePath)
	{
		return Scripts.GetProperty("etc/gcontents/200618_miangdevilpalace/" + relativePath).Clone();
	}

	private JsonElement[] Tokens(string path)
	{
		return Scripts.GetProperty(path).GetProperty("tokens").EnumerateArray()
			.ToArray();
	}

	private static string? Tag(JsonElement token)
	{
		if (token[0].GetInt32() != 3)
		{
			return null;
		}
		return token[1].GetString();
	}

	private static IEnumerable<JsonElement[]> Nested(JsonElement[] tokens, string tag)
	{
		string end = "[/" + tag.Substring(1);
		int num = -1;
		for (int i = 0; i < tokens.Length; i++)
		{
			if (Tag(tokens[i]) == tag)
			{
				if (num >= 0)
				{
					throw Bad("Nested floor");
				}
				num = i + 1;
			}
			else if (Tag(tokens[i]) == end)
			{
				if (num < 0)
				{
					throw Bad("Unmatched floor end");
				}
				yield return tokens[num..i];
				num = -1;
			}
		}
		if (num >= 0)
		{
			throw Bad("Unclosed floor");
		}
	}

	private static JsonElement[] Row(JsonElement fields, string name)
	{
		if (!fields.TryGetProperty(name, out var value))
		{
			return Array.Empty<JsonElement>();
		}
		if (value.GetArrayLength() != 1)
		{
			throw Bad("Repeated " + name);
		}
		return value[0].EnumerateArray().ToArray();
	}

	private static int? OptionalScalar(JsonElement fields, string name)
	{
		if (!fields.TryGetProperty(name, out var value))
		{
			return null;
		}
		int? num = null;
		foreach (JsonElement item in value.EnumerateArray())
		{
			if (item.GetArrayLength() != 1)
			{
				throw Bad("Invalid " + name);
			}
			int @int = item[0].GetInt32();
			if (num.HasValue && num != @int)
			{
				throw Bad("Conflicting " + name);
			}
			num = @int;
		}
		return num;
	}

	private static int Scalar(JsonElement fields, string name)
	{
		return OptionalScalar(fields, name) ?? throw Bad("Missing " + name);
	}

	private static int Positive(JsonElement value, string name)
	{
		int @int = value.GetInt32();
		if (@int <= 0)
		{
			throw Bad("Invalid " + name);
		}
		return @int;
	}

	private static InvalidDataException Bad(string reason)
	{
		return new InvalidDataException("Weiyang PVF: " + reason);
	}
}
