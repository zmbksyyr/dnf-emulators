using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDanjinCatalog
{
	public sealed record Grade(byte Value, int Weight, PvfBoosterTable.Group Items);

	public sealed record Box(PvfBoosterTable.Group Goods, Grade[] Grades)
	{
		public DanjinJarCn115.Outcome Draw(Func<int, int> random)
		{
			int ticket = random(Grades.Sum((Grade g) => g.Weight));
			Grade grade = Grades.First((Grade g) => (ticket -= g.Weight) < 0);
			PvfBoosterTable.Candidate candidate = PvfBoosterTable.Pick(grade.Items, random(grade.Items.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
			PvfBoosterTable.Candidate candidate2 = PvfBoosterTable.Pick(Goods, random(Goods.Candidates.Sum((PvfBoosterTable.Candidate c) => c.Weight)));
			return new DanjinJarCn115.Outcome(grade.Value, candidate2.Item, candidate.Item, candidate2.Quantity, candidate.Quantity);
		}
	}

	private readonly Dictionary<string, Box> boxes = new Dictionary<string, Box>(StringComparer.Ordinal);

	public Box Require(string type)
	{
		if (!boxes.TryGetValue(type.Trim(new char[2] { '[', ']' }), out Box value))
		{
			throw new InvalidDataException("No PVF danjin rules for the source type");
		}
		return value;
	}

	public PvfDanjinCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfDanjinCatalog(JsonElement source)
	{
		JsonElement[] array = source.GetProperty("tokens").EnumerateArray().ToArray();
		Dictionary<string, List<(byte, int)>> dictionary = new Dictionary<string, List<(byte, int)>>();
		Dictionary<string, PvfBoosterTable.Group> dictionary2 = new Dictionary<string, PvfBoosterTable.Group>();
		Dictionary<(string Type, byte Grade), PvfBoosterTable.Group> rewards = new Dictionary<(string, byte), PvfBoosterTable.Group>();
		string key;
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i][0].GetInt32() != 3)
			{
				continue;
			}
			string label = array[i][1].GetString();
			key = label;
			JsonElement[] group;
			if ((key == "[lucky box result grade random]" || key == "[goods item pool]") ? true : false)
			{
				int num = Array.FindIndex(array, i + 1, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/" + label.Substring(1));
				if (num < 0)
				{
					throw new InvalidDataException("Unclosed danjin reward group");
				}
				string key2 = array[++i][1].GetString();
				if (label == "[goods item pool]")
				{
					dictionary2.Add(key2, Candidates(array[(i + 1)..num], 3));
				}
				else
				{
					List<(byte, int)> list = new List<(byte, int)>();
					for (i++; i < num; i += 2)
					{
						if (i + 1 >= num)
						{
							throw new InvalidDataException("Unpaired danjin grade weight");
						}
						int @int = array[i + 1][1].GetInt32();
						if (@int < 0)
						{
							throw new InvalidDataException("Negative danjin grade weight");
						}
						if (@int > 0)
						{
							list.Add((GradeValue(array[i][1].GetString()), @int));
						}
					}
					dictionary.Add(key2, list);
				}
				i = num;
			}
			else if (label == "[result item group]")
			{
				int num2 = Array.FindIndex(array, i + 1, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/result item group]");
				if (num2 < 0)
				{
					throw new InvalidDataException("Unclosed danjin result group");
				}
				group = array[(i + 1)..num2];
				int num3 = Array.FindIndex(group, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[item list]");
				int num4 = Array.FindIndex(group, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == "[/item list]");
				if (num3 < 0 || num4 <= num3)
				{
					throw new InvalidDataException("Missing danjin item list");
				}
				rewards.Add((Value("[box type]"), GradeValue(Value("[result grade]"))), Candidates(group[(num3 + 1)..num4], 4));
				i = num2;
			}
			else
			{
				key = label;
				bool flag;
				switch (key)
				{
				case "[max bonus gauge]":
				case "[bonus gauge reward]":
				case "[lower grade modify]":
					flag = true;
					break;
				default:
					flag = false;
					break;
				}
				if (flag)
				{
					throw new InvalidDataException("Danjin catalog has additional rules requiring a persisted bonus gauge");
				}
			}
			string Value(string tag)
			{
				int num5 = Array.FindIndex(group, (JsonElement t) => t[0].GetInt32() == 3 && t[1].GetString() == tag);
				if (num5 < 0 || num5 + 1 >= group.Length)
				{
					throw new InvalidDataException("Missing danjin field " + tag);
				}
				return group[num5 + 1][1].GetString();
			}
		}
		foreach (KeyValuePair<string, List<(byte, int)>> item in dictionary)
		{
			item.Deconstruct(out key, out var value);
			string type = key;
			List<(byte, int)> list2 = value;
			if (list2.Count == 0 || list2.Select<(byte, int), byte>(((byte Grade, int Weight) w) => w.Grade).Distinct().Count() != list2.Count || !dictionary2.ContainsKey(type))
			{
				throw new InvalidDataException("Incomplete danjin grade table");
			}
			Grade[] array2 = list2.Select<(byte, int), Grade>(delegate((byte Grade, int Weight) w)
			{
				var (value2, weight) = w;
				if (!rewards.TryGetValue((type, w.Grade), out PvfBoosterTable.Group value3))
				{
					throw new InvalidDataException("Missing danjin grade pool");
				}
				return new Grade(value2, weight, value3);
			}).ToArray();
			array2.Sum((Grade g) => g.Weight);
			boxes.Add(type, new Box(dictionary2[type], array2));
		}
		if (boxes.Count == 0)
		{
			throw new InvalidDataException("Empty danjin catalog");
		}
	}

	public static byte GradeValue(string grade)
	{
		return grade switch
		{
			"grade b" => 1, 
			"grade a" => 2, 
			"grade s" => 3, 
			_ => throw new InvalidDataException("Unknown danjin grade " + grade), 
		};
	}

	private static PvfBoosterTable.Group Candidates(JsonElement[] tokens, int stride)
	{
		if (tokens.Length == 0 || tokens.Length % stride != 0 || tokens.Any((JsonElement t) => t[0].GetInt32() != 0))
		{
			throw new InvalidDataException("Malformed danjin item tuples");
		}
		List<PvfBoosterTable.Candidate> list = new List<PvfBoosterTable.Candidate>();
		for (int num = 0; num < tokens.Length; num += stride)
		{
			uint uInt = tokens[num][1].GetUInt32();
			uint uInt2 = tokens[num + 1][1].GetUInt32();
			int @int = tokens[num + 2][1].GetInt32();
			bool flag = ((uInt == 0 || uInt == uint.MaxValue) ? true : false);
			if (flag || uInt2 == 0 || @int < 0)
			{
				throw new InvalidDataException("Invalid danjin item tuple");
			}
			if (@int > 0)
			{
				list.Add(new PvfBoosterTable.Candidate(uInt, @int, uInt2));
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Empty danjin item pool");
		}
		list.Sum((PvfBoosterTable.Candidate r) => r.Weight);
		return new PvfBoosterTable.Group(1, list.ToArray());
	}
}
