using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMistRaidTravel(Func<string, IReadOnlyList<PvfToken>> read, Func<string, int, string> resolve)
{
	public sealed record Destination(int Dungeon, int Difficulty, int X, int Y, int SpawnX, int SpawnY, int Width, int Height)
	{
		public int SourceObject { get; set; }

		public int TargetMap { get; set; }

		public byte ContinuationMask { get; set; }
	}

	private readonly Dictionary<string, IReadOnlyList<PvfToken>> scripts = new Dictionary<string, IReadOnlyList<PvfToken>>(StringComparer.Ordinal);

	private IReadOnlyList<PvfToken> Read(string path)
	{
		path = path.Replace('\\', '/').Trim('/').ToLowerInvariant();
		if (!scripts.TryGetValue(path, out IReadOnlyList<PvfToken> value))
		{
			scripts.Add(path, value = read(path));
		}
		return value;
	}

	public Destination Cross(PvfModernRaidCatalog.Entry rule, int sourceDungeon, int sourceMap, BakalBattleCn115.Crossing request, IReadOnlyDictionary<string, int> symbols)
	{
		HashSet<int> hashSet = (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
			select d.Index).ToHashSet();
		if (rule.Id != 11 || sourceDungeon == request.Dungeon || !hashSet.Contains(sourceDungeon) || !hashSet.Contains(request.Dungeon))
		{
			throw new InvalidDataException("Mist crossing is outside current raid routes");
		}
		IReadOnlyList<PvfToken> readOnlyList = Read(resolve("dungeon", sourceDungeon));
		if (PvfSpecialFields.Text(readOnlyList, "dungeon type") != "asrahan" || PvfSpecialFields.Integer(readOnlyList, "raid dungeon") != 1)
		{
			throw new InvalidDataException("Mist warp source is not the current raid DGN");
		}
		if (!Maps(readOnlyList).Any(((int X, int Y, int Map) m) => m.Map == sourceMap))
		{
			throw new InvalidDataException("Mist crossing map is outside its owned DGN");
		}
		int num = PvfSpecialFields.Integer(readOnlyList, "designate dungeon difficulty");
		int[] array = PvfSpecialFields.Integers(Read(resolve("map", sourceMap)), "passive object");
		if (array.Length % 4 != 0)
		{
			throw new InvalidDataException("Invalid Mist passive object placements");
		}
		foreach (int[] item2 in array.Chunk(4))
		{
			string text = resolve("passiveobject", item2[0]);
			IReadOnlyList<PvfToken> readOnlyList2 = Read(text);
			string? text2 = PvfSpecialFields.Field(readOnlyList2, "passive object type").FirstOrDefault()?.Label;
			bool flag = text2 == "warp object" && PvfSpecialFields.Field(readOnlyList2, "passive object sub type").FirstOrDefault()?.Label == "warp object by formula";
			bool flag2 = text2 == "contents hard code gate" && PvfSpecialFields.Field(readOnlyList2, "string data").Any((PvfToken t) => t.Text == "ASRAHAN_RAID_1PHASE");
			if (!flag && !flag2)
			{
				continue;
			}
			Dictionary<string, PvfToken> vars = Variables(readOnlyList2);
			int target = Value(vars, flag ? "move_to_dungeon" : "dungeon_index");
			if (target != request.Dungeon)
			{
				continue;
			}
			if (Value(vars, "dungeon_difficult") != -1 || (flag && (Value(vars, "wrap_dungeon_direct_move") != 1 || Value(vars, "warp_even_if_monsters_exist") != 1)) || (flag2 && Value(vars, "is_use_direct_move") != 0))
			{
				throw new InvalidDataException("Unsupported Mist direct warp mode");
			}
			string text3 = (flag ? "wrap_dungeon_" : "dungeon_");
			Destination destination = new Destination(target, num, Value(vars, text3 + "pos_x"), Value(vars, text3 + "pos_y"), Value(vars, text3 + "spawn_x"), Value(vars, text3 + "spawn_y"), Value(vars, text3 + "spawn_width_x"), Value(vars, text3 + "spawn_width_y"))
			{
				SourceObject = item2[0]
			};
			if (destination.Difficulty != request.Difficulty || destination.X != request.X || destination.Y != request.Y || destination.SpawnX != request.SpawnX || destination.SpawnY != request.SpawnY || destination.Width != request.Width || destination.Height != request.Height)
			{
				throw new InvalidDataException("Mist crossing differs from authored warp coordinates");
			}
			IReadOnlyList<PvfToken> readOnlyList3 = Read(resolve("dungeon", target));
			if (PvfSpecialFields.Text(readOnlyList3, "dungeon type") != "asrahan" || PvfSpecialFields.Integer(readOnlyList3, "raid dungeon") != 1 || PvfSpecialFields.Integer(readOnlyList3, "designate dungeon difficulty") != num)
			{
				throw new InvalidDataException("Mist destination difficulty changed");
			}
			(int, int, int)[] array2 = Maps(readOnlyList3);
			(int, int, int)[] array3 = array2.Where(((int X, int Y, int Map) m) => m.X == destination.X && m.Y == destination.Y).ToArray();
			int item;
			if (array3 != null && array3.Length == 1)
			{
				(int, int, int) tuple = array3[0];
				item = tuple.Item3;
				goto IL_0564;
			}
			if (array3.Length == 0 && array2 != null && array2.Length == 1)
			{
				(int, int, int) tuple2 = array2[0];
				if (PvfSpecialFields.OptionalInteger(readOnlyList3, "individual map movement") == 1 && (from d in rule.Phases.Concat(rule.HardPhases).SelectMany((PvfModernRaidCatalog.Phase p) => p.Dungeons)
					where d.Index == target
					select d).All((PvfModernRaidCatalog.Dungeon d) => d.Type == null))
				{
					item = tuple2.Item3;
					goto IL_0564;
				}
			}
			throw new InvalidDataException("Mist destination has no unambiguous authored map");
			IL_0564:
			if (flag && !GateOpen(rule, sourceDungeon, text, readOnlyList2, symbols))
			{
				throw new InvalidDataException("Mist authored warp gate is closed");
			}
			return destination with
			{
				TargetMap = item,
				ContinuationMask = PvfAdventureBuilder.AuthoredContinuationMask(readOnlyList3)
			};
		}
		throw new InvalidDataException("Current Mist room has no requested warp object");
	}

	private static Dictionary<string, PvfToken> Variables(IReadOnlyList<PvfToken> script)
	{
		IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Field(script, "create var");
		if (readOnlyList.Count % 2 != 0 || readOnlyList.Where((PvfToken t, int i) => i % 2 == 0).Any((PvfToken t) => t.Text == null))
		{
			throw new InvalidDataException("Invalid Mist warp variables");
		}
		return readOnlyList.Chunk(2).ToDictionary((PvfToken[] p) => p[0].Text, (PvfToken[] p) => p[1]);
	}

	private static int Value(IReadOnlyDictionary<string, PvfToken> vars, string name)
	{
		if (!vars.TryGetValue("o:" + name, out PvfToken value) || (!value.IsInteger && value.Kind != 10) || !int.TryParse(value.IsInteger ? value.Bits.ToString(CultureInfo.InvariantCulture) : value.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			throw new InvalidDataException("Unresolved Mist warp variable: " + name);
		}
		return result;
	}

	private static (int X, int Y, int Map)[] Maps(IReadOnlyList<PvfToken> dungeon)
	{
		List<(int, int, int)> list = new List<(int, int, int)>();
		foreach (PvfSection item in from s in PvfTokens.Sections(dungeon, quotedLabels: false)
			where s.Name == "map specification"
			select s)
		{
			IReadOnlyList<PvfToken> values = item.Values;
			int num = 0;
			while (num < values.Count)
			{
				string text = values[num++].Text;
				List<int> list2 = new List<int>();
				while (num < values.Count && values[num].IsInteger)
				{
					list2.Add(values[num++].Bits);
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
					throw new InvalidDataException("Invalid Mist map specification");
				}
				if (!(text == "layered"))
				{
					if (list2.Count != 3)
					{
						throw new InvalidDataException("Random Mist warp destination is not implemented");
					}
					list.Add((list2[0], list2[1], list2[2]));
				}
			}
		}
		return list.Distinct().ToArray();
	}

	private bool GateOpen(PvfModernRaidCatalog.Entry rule, int source, string objectPath, IReadOnlyList<PvfToken> script, IReadOnlyDictionary<string, int> symbols)
	{
		string directory = objectPath.Replace('\\', '/').Substring(0, objectPath.Replace('\\', '/').LastIndexOf('/') + 1);
		IReadOnlyList<PvfToken>[] array = (from t in PvfSpecialFields.Field(script, "etc action")
			select Read(directory + t.Text)).ToArray();
		int[] array2 = (from p in array.Select((IReadOnlyList<PvfToken> a, int i) => (a: a, i: i))
			where Assignment(p.a, "o:warpobject_enable_state", "2")
			select p.i).ToArray();
		if (array2 != null && array2.Length == 1)
		{
			int num = array2[0];
			int[] array3 = (from b in PvfSpecialFields.Blocks(Read(directory + PvfSpecialFields.Text(script, "basic action")), "behavior")
				select PvfSpecialFields.OptionalInteger(b, "set custom action")).OfType<int>().Distinct().ToArray();
			if (array3 != null && array3.Length == 1)
			{
				int num2 = array3[0];
				if (num2 >= 0 && num2 < array.Length && num2 != num && Assignment(array[num2], "o:warpobject_enable_state", "1"))
				{
					HashSet<(int, int)> hashSet = new HashSet<(int, int)>();
					HashSet<(int, int)> hashSet2 = new HashSet<(int, int)>();
					for (int num3 = 0; num3 < array.Length; num3++)
					{
						IReadOnlyList<PvfToken> tokens = array[num3];
						IReadOnlyList<PvfToken>[] array4 = PvfSpecialFields.Blocks(tokens, "behavior").ToArray();
						foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "trigger"))
						{
							if (item.Any((PvfToken t) => t.Text == "dungeonIndex()"))
							{
								continue;
							}
							for (int num4 = 0; num4 + 2 < item.Count; num4++)
							{
								if (item[num4].Label != "do behavior" || item[num4 + 1].Text != "ME" || !item[num4 + 2].IsInteger)
								{
									continue;
								}
								int bits = item[num4 + 2].Bits;
								if (bits < 0 || bits >= array4.Length)
								{
									throw new InvalidDataException("Invalid Mist gate behavior");
								}
								if (PvfSpecialFields.OptionalInteger(array4[bits], "set custom action") == num)
								{
									if (item.Count != 7 || item[0].Label != "compare var" || item[1].Text != "o:open" || item[2].Label != "==" || item[3].Text != "1" || item[4].Label != "do behavior")
									{
										throw new InvalidDataException("Unsupported Mist gate opening trigger");
									}
									if (!Assignment(tokens, "o:open", "1"))
									{
										throw new InvalidDataException("Unresolved Mist gate OPEN latch");
									}
								}
							}
						}
						foreach (var item2 in Conditions(tokens, source))
						{
							if (item2.Behavior < 0 || item2.Behavior >= array4.Length)
							{
								throw new InvalidDataException("Invalid Mist gate behavior");
							}
							int? num5 = PvfSpecialFields.OptionalInteger(array4[item2.Behavior], "set custom action");
							Test((Symbol: item2.Symbol, Value: item2.Value));
							if (num3 == num2 && num5 == num)
							{
								hashSet.Add((item2.Symbol, item2.Value));
							}
							else if (num3 == num && num5.HasValue)
							{
								hashSet2.Add((item2.Symbol, item2.Value));
							}
						}
					}
					if (hashSet.Count == 0)
					{
						throw new InvalidDataException("Mist warp has no supported authored opening condition");
					}
					foreach (var item3 in hashSet.Concat(hashSet2))
					{
						Test(item3);
					}
					if (hashSet.Any(Test))
					{
						return !hashSet2.Any(Test);
					}
					return false;
				}
			}
			throw new InvalidDataException("Unresolved Mist initial closed gate action");
		}
		throw new InvalidDataException("Unresolved Mist gate opening action");
		bool Test((int Symbol, int Value) signal)
		{
			if (!rule.Symbols.Names.TryGetValue(signal.Symbol, out string value) || !symbols.TryGetValue(value, out var value2))
			{
				throw new InvalidDataException("Missing Mist gate symbol ownership");
			}
			return value2 == signal.Value;
		}
	}

	private static bool Assignment(IReadOnlyList<PvfToken> tokens, string variable, string value)
	{
		return tokens.Select((PvfToken t, int i) => (t: t, i: i)).Any(((PvfToken t, int i) p) => p.t.Text == variable && p.i + 1 < tokens.Count && tokens[p.i + 1].Text == value);
	}

	private static IEnumerable<(int Symbol, int Value, int Behavior)> Conditions(IReadOnlyList<PvfToken> tokens, int source)
	{
		foreach (IReadOnlyList<PvfToken> trigger in PvfSpecialFields.Blocks(tokens, "trigger"))
		{
			int num = Enumerable.Range(0, trigger.Count).FirstOrDefault((int index) => trigger[index].Text == "dungeonIndex()", -1);
			if (num < 0)
			{
				continue;
			}
			PvfToken[] prefix = trigger.Take(num - 1).ToArray();
			bool flag = prefix.Length == 1 && prefix[0].Label == "begin if";
			bool changed = prefix.Length == 2 && prefix[0].Label == "on change raid symbol" && prefix[1].IsInteger;
			bool flag2 = prefix.Length == 5 && prefix[0].Label == "compare var" && prefix[1].Text == "o:monster_die" && prefix[2].Label == "==";
			if (flag2)
			{
				string text = prefix[3].Text;
				bool flag3 = ((text == "0" || text == "1") ? true : false);
				flag2 = flag3;
			}
			bool flag4 = flag2 && prefix[4].Label == "begin if";
			if (!flag && !changed && !flag4)
			{
				throw new InvalidDataException("Unsupported Mist gate trigger conjunction");
			}
			for (int i = num; i < trigger.Count; i++)
			{
				if (trigger[i].Text != "dungeonIndex()")
				{
					continue;
				}
				if (i + 7 >= trigger.Count || trigger[i - 1].Label != "compare var" || trigger[i + 1].Label != "==" || !int.TryParse(trigger[i + 2].Text, out var result) || trigger[i + 3].Label != "compare var")
				{
					throw new InvalidDataException("Unsupported Mist gate source condition");
				}
				Match match = Regex.Match(trigger[i + 4].Text ?? "", "^getRaidSymbol\\(([0-9]+)\\)$", RegexOptions.CultureInvariant);
				flag2 = !match.Success;
				if (!flag2)
				{
					string text = trigger[i + 5].Label;
					bool flag3 = ((text == "==" || text == ">") ? true : false);
					flag2 = !flag3;
				}
				if (flag2 || !int.TryParse(trigger[i + 6].Text, out var result2))
				{
					throw new InvalidDataException("Unsupported Mist gate symbol condition");
				}
				int num2 = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
				int num3 = i + 7;
				if (changed && prefix[1].Bits != num2)
				{
					throw new InvalidDataException("Mist gate change event differs from its symbol condition");
				}
				for (; num3 + 1 < trigger.Count && trigger[num3].Label == "update var"; num3 += 2)
				{
					switch (trigger[num3 + 1].Text)
					{
					case "OPEN":
					case "MONSTER_DIE":
					case "MONSTER_RIVIVE":
					case "CLOSE":
						flag2 = true;
						break;
					default:
						flag2 = false;
						break;
					}
					if (!flag2)
					{
						throw new InvalidDataException("Unsupported Mist gate local update");
					}
				}
				if (num3 + 2 >= trigger.Count || trigger[num3].Label != "do behavior" || trigger[num3 + 1].Text != "ME" || !trigger[num3 + 2].IsInteger)
				{
					throw new InvalidDataException("Unsupported additional Mist gate condition");
				}
				if (result == source && trigger[i + 5].Label == "==")
				{
					yield return (Symbol: num2, Value: result2, Behavior: trigger[num3 + 2].Bits);
				}
			}
		}
	}
}
