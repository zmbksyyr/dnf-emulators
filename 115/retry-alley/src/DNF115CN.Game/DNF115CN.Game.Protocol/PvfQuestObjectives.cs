using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public static class PvfQuestObjectives
{
	public abstract record Objective;

	public sealed record Accepted : Objective;

	public sealed record CubeContract : Objective;

	public sealed record DazzlementEvent(ushort Quest) : Objective;

	public sealed record GraveEntrance(int Dungeon, int Passive, int Count) : Objective;

	public sealed record MeetNpc(int Npc) : Objective;

	public sealed record Question(int Npc, int Choices, int? Town, int? Area) : Objective;

	public sealed record UseItem(uint Item, int Count) : Objective;

	public sealed record TownRange(int Town, int Area, int X, int Y, int Width, int Height) : Objective;

	public sealed record DungeonEntrance(int Dungeon, int Town, int Area);

	public sealed record NpcRange(int Npc, int RangeX, int RangeY) : Objective
	{
		public DungeonEntrance? Scenario { get; init; }
	}

	public sealed record ClearMap(int Dungeon, int Difficulty, int Map) : Objective;

	public sealed record ClearRooms(int Dungeon, int Difficulty, int Count) : Objective;

	public sealed record DungeonTarget(int Dungeon, int Difficulty);

	public sealed record ClearDungeon(DungeonTarget[] Alternatives, int Count) : Objective;

	public sealed record Hunt(int Dungeon, int Difficulty, int Monster, int Count) : Objective;

	public sealed record CheckpointTarget(int Monster, int X, int Y);

	public sealed record Checkpoints(int Dungeon, int Difficulty, CheckpointTarget[] Targets) : Objective;

	public sealed record ItemNeed(uint Item, int Count);

	public sealed record Collect(ItemNeed[] Items, int? Npc) : Objective
	{
		public int? Dungeon { get; init; }

		public int Difficulty { get; init; } = -1;

		public DungeonTarget[] DungeonAlternatives { get; init; } = Array.Empty<DungeonTarget>();

		public bool AllowsDungeon(int dungeon, int difficulty)
		{
			if (DungeonAlternatives.Length <= 1)
			{
				return !Dungeon.HasValue || Dungeon.GetValueOrDefault() == dungeon;
			}
			return DungeonAlternatives.Any((DungeonTarget target) => target.Dungeon == dungeon
				&& (target.Difficulty == -1 || target.Difficulty == difficulty));
		}

		public bool IncludesDungeon(int dungeon)
		{
			if (DungeonAlternatives.Length > 1)
			{
				return DungeonAlternatives.Any((DungeonTarget target) => target.Dungeon == dungeon);
			}
			return !Dungeon.HasValue || Dungeon.GetValueOrDefault() == dungeon;
		}
	}

	public sealed record Cinematic(int Scene, int? Dungeon, int Difficulty) : Objective
	{
		public (int Town, int Area)? Entrance { get; init; }
	}

	public sealed record ParseResult(string Type, Objective? Rule, string? UnsupportedReason);

	public readonly record struct Placement(int Town, int Area, int X, int Y);

	public readonly record struct Run(int Dungeon, int Difficulty, int Map);

	public readonly record struct CarriedItem(long Instance, uint Item, int Count);

	public readonly record struct Consumption(long Instance, int Count);

	public static ParseResult Read(JsonElement sections, bool allowMultiDungeonSeeking = false)
	{
		string type = "unknown";
		if (sections.ValueKind != JsonValueKind.Object || !sections.TryGetProperty("[type]", out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0 || value[0].ValueKind != JsonValueKind.Array || value[0].GetArrayLength() != 1 || value[0][0].ValueKind != JsonValueKind.String)
		{
			return new ParseResult(type, null, "Missing or ambiguous type");
		}
		JsonElement value2 = value[0][0];
		type = value2.GetString();
		if (value.EnumerateArray().Skip(1).Any(delegate(JsonElement group)
		{
			bool flag3 = group.ValueKind != JsonValueKind.Array || group.GetArrayLength() != 1 || group[0].ValueKind != JsonValueKind.String;
			if (!flag3)
			{
				string text = group[0].GetString();
				bool flag4 = ((text == "arrive in town" || text == "accept") ? true : false);
				flag3 = !flag4;
			}
			return flag3;
		}))
		{
			return new ParseResult(type, null, "Unknown nested trigger type");
		}
		int[] array = Integers(sections, "[int data]");
		if (type == "[quest accept]" && !sections.TryGetProperty("[int data]", out value2))
		{
			array = Array.Empty<int>();
		}
		bool flag = sections.TryGetProperty("[dungeon info]", out value2);
		int[] array2 = (flag ? Integers(sections, "[dungeon info]") : null);
		if (array == null)
		{
			return Reject("Missing or noninteger targets");
		}
		bool allowAlternativeDungeons = type == "[seeking]" && allowMultiDungeonSeeking;
		if (flag && (array2 == null || array2.Length < 2 || array2.Length % 2 != 0
			|| (!allowAlternativeDungeons && array2.Length != 2)
			|| Enumerable.Range(0, array2.Length / 2).Any((int i) => array2[i * 2] <= 0 || array2[(i * 2) + 1] < -1)))
		{
			return Reject("Unsupported dungeon restriction");
		}
		Objective objective = null;
		DungeonEntrance scenario;
		switch (type)
		{
		case "[quest accept]":
		{
			if (!flag && array.Length == 0 && value.GetArrayLength() == 1 && sections.TryGetProperty("[grade]", out var value8) && value8.GetArrayLength() == 1 && value8[0].GetArrayLength() == 1 && value8[0][0].ValueKind == JsonValueKind.String && value8[0][0].GetString() == "[arad odyssey]")
			{
				objective = new Accepted();
			}
			break;
		}
		case "[cube contract]":
			if (!flag && array.Length == 0 && value.GetArrayLength() == 1)
			{
				objective = new CubeContract();
			}
			break;
		case "[use item]":
			if (!flag && array != null && array.Length == 3 && array[0] == 1 && array[1] > 0 && array[2] == 1)
			{
				objective = new UseItem((uint)array[1], array[2]);
			}
			break;
		case "[meet npc]":
			if (!flag && array != null && array.Length == 1 && array[0] > 0)
			{
				objective = new MeetNpc(array[0]);
			}
			break;
		case "[question]":
		{
			if (flag || array == null || array.Length != 1 || array[0] <= 0)
			{
				break;
			}
			int num = 0;
			int? town = null;
			int? area = null;
			if (sections.TryGetProperty("[question info]", out var value3))
			{
				if (value3.GetArrayLength() != 1 || value3[0].GetArrayLength() < 3 || value3[0].EnumerateArray().Any((JsonElement v) => v.ValueKind != JsonValueKind.String))
				{
					break;
				}
				num = value3[0].GetArrayLength() - 2;
				if (num > 256)
				{
					break;
				}
			}
			if (sections.TryGetProperty("[go guide]", out var value4) && value4.GetArrayLength() == 1 && value4[0].GetArrayLength() >= 3 && value4[0][0].TryGetInt32(out var value5) && value4[0][1].TryGetInt32(out var value6) && value4[0][2].TryGetInt32(out var value7) && value7 == array[0])
			{
				town = value5;
				area = value6;
			}
			objective = new Question(array[0], num, town, area);
			break;
		}
		case "[reach the range]":
		{
			if (!flag && array != null && array.Length == 6 && array[0] >= 0 && array[1] >= 0 && array[4] > 0 && array[5] > 0)
			{
				objective = new TownRange(array[0], array[1], array[2], array[3], array[4], array[5]);
				break;
			}
			if (flag || array == null || array.Length != 3 || array[0] <= 0 || array[1] <= 0 || array[2] <= 0)
			{
				break;
			}
			int[] array5 = Integers(sections, "[sub type]");
			if (array5 == null || array5.Length != 1 || array5[0] != 0)
			{
				break;
			}
			scenario = null;
			if (sections.TryGetProperty("[move to dungeon]", out value2))
			{
				int[] array6 = Integers(sections, "[dungeon]");
				if (array6 != null && array6.Length == 1 && array6[0] > 0)
				{
					int[] array7 = Integers(sections, "[int datas]");
					if (array7 != null && array7.Length == 2 && array7[0] >= 0 && array7[1] >= 0 && value.GetArrayLength() == 2 && !(value[1][0].GetString() != "arrive in town"))
					{
						scenario = new DungeonEntrance(array6[0], array7[0], array7[1]);
						goto IL_078d;
					}
				}
				return Reject("Ambiguous NPC scenario entrance");
			}
			goto IL_078d;
		}
		case "[monster kill checkpoint]":
		{
			if (array2 == null)
			{
				break;
			}
			int num5 = array.Length;
			if (num5 <= 0 || num5 > 96 || array.Length % 3 != 0)
			{
				break;
			}
			int[][] array8 = array.Chunk(3).ToArray();
			if (!array8.Any(delegate(int[] t)
			{
				if (t[0] > 0)
				{
					if (t[1] != -1 || t[2] != -1)
					{
						int num6 = t[1];
						if (num6 >= 0 && num6 <= 255)
						{
							num6 = t[2];
							return num6 < 0 || num6 > 255;
						}
						return true;
					}
					return false;
				}
				return true;
			}) && array8.DistinctBy((int[] t) => (t[0], t[1], t[2])).Count() == array8.Length && array8[^1][1] == -1 && array8[^1][2] == -1)
			{
				objective = new Checkpoints(array2[0], array2[1], array8.Select((int[] t) => new CheckpointTarget(t[0], t[1], t[2])).ToArray());
			}
			break;
		}
		case "[clear map]":
			if (array2 != null && array != null && array.Length == 1 && array[0] > 0)
			{
				objective = new ClearMap(array2[0], array2[1], array[0]);
			}
			break;
		case "[clear a dungeon]":
		{
			int[] array5 = Integers(sections, "[sub type]");
			if (array5 == null || array5.Length != 1 || array5[0] != 6 || array.Length == 0 || array.Length % 2 != 0)
			{
				break;
			}
			int[][] source = array.Chunk(2).ToArray();
			if (!source.Any((int[] t) => t[0] < -1 || t[0] == 0 || t[1] < -1))
			{
				objective = new ClearDungeon(source.Select((int[] t) => new DungeonTarget(t[0], t[1])).ToArray(), 1);
			}
			break;
		}
		case "[condition under clear]":
		{
			int[] array5 = Integers(sections, "[sub type]");
			if (array5 != null && array5.Length == 1 && array5[0] == 6 && ((array != null && array.Length == 2 && array[0] >= -1 && array[1] >= -1) || (array != null && array.Length == 3 && array[0] >= -1 && array[1] >= -1 && array[2] > 0)))
			{
				if (array[0] != 0)
				{
					if (array2 != null && (array2[0] != array[0] || array2[1] != array[1]))
					{
						return Reject("Conflicting clear dungeon restriction");
					}
					objective = new ClearDungeon(new DungeonTarget[1]
					{
						new DungeonTarget(array[0], array[1])
					}, (array.Length != 3) ? 1 : array[2]);
				}
				break;
			}
			array5 = Integers(sections, "[sub type]");
			if (array5 != null && array5.Length == 1 && array5[0] == 11 && array != null && array.Length == 3 && array[0] > 0 && array[1] >= -1 && array[2] > 0)
			{
				if (array2 != null && (array2[0] != array[0] || array2[1] != array[1]))
				{
					return Reject("Conflicting clear-room dungeon restrictions");
				}
				objective = new ClearRooms(array[0], array[1], array[2]);
			}
			break;
		}
		case "[clear dungeon index]":
			if (array != null && array.Length == 2 && array[0] > 0 && array[1] > 0)
			{
				if (array2 != null && array2[0] != array[0])
				{
					return Reject("Conflicting dungeon index");
				}
				objective = new ClearDungeon(new DungeonTarget[1]
				{
					new DungeonTarget(array[0], (array2 != null) ? array2[1] : (-1))
				}, array[1]);
			}
			break;
		case "[hunt monster]":
			if (array == null || array.Length != 4 || array[0] < -1 || array[1] < -1 || array[2] <= 0 || array[3] <= 0)
			{
				break;
			}
			goto IL_0b9d;
		case "[hunt enemy]":
			if (array == null || array.Length != 5 || array[0] < -1 || array[1] < -1 || array[2] <= 0 || array[3] <= 0 || array[4] != 1)
			{
				break;
			}
			goto IL_0b9d;
		case "[seek n meet npc]":
		case "[seeking]":
		{
			bool flag2 = type == "[seek n meet npc]";
			int num2 = array.Length - (flag2 ? 1 : 0);
			if (num2 < 2 || num2 % 2 != 0 || (flag2 && array[^1] <= 0))
			{
				break;
			}
			Dictionary<uint, int> dictionary = new Dictionary<uint, int>();
			for (int num3 = 0; num3 < num2; num3 += 2)
			{
				if (array[num3] <= 0 || array[num3 + 1] <= 0)
				{
					return Reject("Invalid collection target");
				}
				uint key = (uint)array[num3];
				long num4 = (long)dictionary.GetValueOrDefault(key) + (long)array[num3 + 1];
				if (num4 > int.MaxValue)
				{
					return Reject("Collection count overflow");
				}
				dictionary[key] = (int)num4;
			}
			objective = new Collect(dictionary.Select((KeyValuePair<uint, int> p) => new ItemNeed(p.Key, p.Value)).ToArray(), flag2 ? new int?(array[^1]) : ((int?)null))
			{
				Dungeon = ((array2 != null && array2.Length == 2) ? new int?(array2[0]) : ((int?)null)),
				Difficulty = ((array2 != null && array2.Length == 2) ? array2[1] : (-1)),
				DungeonAlternatives = ((type == "[seeking]" && array2 != null)
					? Enumerable.Range(0, array2.Length / 2)
						.Select((int i) => new DungeonTarget(array2[i * 2], array2[(i * 2) + 1]))
						.Distinct()
						.ToArray()
					: Array.Empty<DungeonTarget>())
			};
			break;
		}
		case "[look cinematic]":
			{
				if (array == null || array.Length != 1 || array[0] <= 0)
				{
					break;
				}
				if (sections.TryGetProperty("[move to dungeon]", out value2))
				{
					if (!flag)
					{
						int[] array3 = Integers(sections, "[dungeon]");
						if (array3 != null && array3.Length == 1 && array3[0] > 0)
						{
							int[] array4 = Integers(sections, "[int datas]");
							if (array4 != null && array4.Length == 2 && array4[0] >= 0 && array4[1] >= 0 && value.GetArrayLength() == 2 && !(value[1][0].GetString() != "arrive in town"))
							{
								objective = new Cinematic(array[0], array3[0], 0)
								{
									Entrance = (array4[0], array4[1])
								};
								break;
							}
						}
					}
					return Reject("Ambiguous cinematic dungeon entrance");
				}
				objective = new Cinematic(array[0], (array2 != null) ? new int?(array2[0]) : ((int?)null), (array2 != null) ? array2[1] : (-1));
				break;
			}
			IL_0b9d:
			if (array2 != null && ((array[0] != -1 && array2[0] != array[0]) || (array[1] != -1 && array2[1] != -1 && array2[1] != array[1])))
			{
				return Reject("Conflicting hunt dungeon restrictions");
			}
			objective = new Hunt((array[0] == -1 && array2 != null) ? array2[0] : array[0], Math.Max(array[1], (array2 != null) ? array2[1] : (-1)), array[2], array[3]);
			break;
			IL_078d:
			objective = new NpcRange(array[0], array[1], array[2])
			{
				Scenario = scenario
			};
			break;
		}
		if ((object)objective != null)
		{
			return new ParseResult(type, objective, null);
		}
		return Reject("Type or target shape requires further evidence");
		ParseResult Reject(string why)
		{
			return new ParseResult(type, null, why);
		}
	}

	public static DungeonEntrance? Arrival(Objective? rule)
	{
		if (rule is Cinematic { Dungeon: var dungeon } cinematic)
		{
			if (dungeon.HasValue)
			{
				int valueOrDefault = dungeon.GetValueOrDefault();
				(int, int)? entrance = cinematic.Entrance;
				if (entrance.HasValue)
				{
					(int, int) valueOrDefault2 = entrance.GetValueOrDefault();
					return new DungeonEntrance(valueOrDefault, valueOrDefault2.Item1, valueOrDefault2.Item2);
				}
			}
		}
		else if (rule is NpcRange npcRange)
		{
			DungeonEntrance scenario = npcRange.Scenario;
			if ((object)scenario != null)
			{
				return scenario;
			}
		}
		return null;
	}

	private static int[]? Integers(JsonElement sections, string name)
	{
		if (!sections.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 1 || value[0].ValueKind != JsonValueKind.Array)
		{
			return null;
		}
		List<int> list = new List<int>();
		foreach (JsonElement item in value[0].EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var value2))
			{
				return null;
			}
			list.Add(value2);
		}
		return list.ToArray();
	}

	public static bool Contains(TownRange rule, Placement position)
	{
		if (rule.Town == position.Town && rule.Area == position.Area && position.X >= rule.X && position.X < (long)rule.X + (long)rule.Width && position.Y >= rule.Y)
		{
			return position.Y < (long)rule.Y + (long)rule.Height;
		}
		return false;
	}

	public static bool Matches(ClearMap rule, Run run)
	{
		if (rule.Dungeon == run.Dungeon && (rule.Difficulty == -1 || rule.Difficulty == run.Difficulty))
		{
			return rule.Map == run.Map;
		}
		return false;
	}

	public static uint Advance(ClearDungeon rule, Run run, uint remaining)
	{
		if (remaining == 0 || !rule.Alternatives.Any((DungeonTarget t) => (t.Dungeon == -1 || t.Dungeon == run.Dungeon) && run.Difficulty >= t.Difficulty))
		{
			return remaining;
		}
		return remaining - 1;
	}

	public static bool Matches(Hunt rule, Run run, int monster)
	{
		if ((rule.Dungeon == -1 || rule.Dungeon == run.Dungeon) && (rule.Difficulty == -1 || rule.Difficulty == run.Difficulty))
		{
			return rule.Monster == monster;
		}
		return false;
	}

	public static bool Matches(Cinematic rule, int observedScene, Run? run)
	{
		if (rule.Scene == observedScene)
		{
			if (rule.Dungeon.HasValue)
			{
				if (run.HasValue)
				{
					Run valueOrDefault = run.GetValueOrDefault();
					if (rule.Dungeon == valueOrDefault.Dungeon)
					{
						if (rule.Difficulty != -1)
						{
							return rule.Difficulty == valueOrDefault.Difficulty;
						}
						return true;
					}
				}
				return false;
			}
			return !run.HasValue;
		}
		return false;
	}

	public static Consumption[]? PlanConsumption(Collect rule, IReadOnlyList<CarriedItem> inventory)
	{
		if (inventory.Any((CarriedItem i) => i.Instance <= 0 || i.Item == 0 || i.Count <= 0) || inventory.Select((CarriedItem i) => i.Instance).Distinct().Count() != inventory.Count)
		{
			return null;
		}
		List<Consumption> list = new List<Consumption>();
		ItemNeed[] items = rule.Items;
		foreach (ItemNeed need in items)
		{
			int num2 = need.Count;
			foreach (CarriedItem item in from i in inventory
				where i.Item == need.Item
				orderby i.Instance
				select i)
			{
				int num3 = Math.Min(num2, item.Count);
				list.Add(new Consumption(item.Instance, num3));
				num2 -= num3;
				if (num2 == 0)
				{
					break;
				}
			}
			if (num2 != 0)
			{
				return null;
			}
		}
		return list.ToArray();
	}
}
