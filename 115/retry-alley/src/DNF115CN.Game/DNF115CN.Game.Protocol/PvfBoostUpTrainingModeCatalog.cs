using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpTrainingModeCatalog(string Fingerprint, string EventPath, int GoalLevel, int Town, int Area, PvfBoostUpTrainingModeCatalog.Step[] Steps)
{
	public sealed record Mission(string Type, int[] Conditions, int[] SecondaryConditions, string[] EquipmentTypes, int GroupCount, int[] Groups);

	public sealed record Step(int Number, string GuideType, uint Dungeon, PvfBoostUpTrainingGuideCatalog.SpecificDungeon[] SpecificDungeons, PvfBoostUpTrainingGuideCatalog.Reward[] Rewards, PvfBoostUpTrainingGuideCatalog.Reward[] BufferRewards, bool OpenBox, Mission Mission);

	public sealed record CostDiscount(int Step, int State, int Condition, int Gold, int Material);

	public CostDiscount[] Discounts { get; init; } = Array.Empty<CostDiscount>();

	public Step Find(int number)
	{
		return Steps.Single((Step s) => s.Number == number);
	}

	public uint DungeonFor(int step, string job, int grow, byte branch)
	{
		if (branch > 1)
		{
			throw new InvalidDataException("Unsupported training branch");
		}
		Step step2 = Find(step);
		return step2.SpecificDungeons.SingleOrDefault((PvfBoostUpTrainingGuideCatalog.SpecificDungeon s) => s.Job == job && s.Grow == grow && s.Option == branch)?.Dungeon ?? step2.Dungeon;
	}

	public static PvfBoostUpTrainingModeCatalog Build(string fingerprint, string eventPath, IReadOnlyList<PvfToken> tokens, IReadOnlySet<uint> verified)
	{
		List<Step> list = new List<Step>();
		int num = Enumerable.Range(0, tokens.Count).FirstOrDefault((int i) => Tag(tokens[i], "[step info]"), -1);
		if (num < 0)
		{
			throw new InvalidDataException("Missing training path");
		}
		PvfToken[] tokens2 = tokens.Take(num).ToArray();
		int num2 = Scalar(tokens2, "[goal level]");
		int[] array = Values(tokens2, "[event town area]").Select(Integer).ToArray();
		bool flag = string.IsNullOrWhiteSpace(fingerprint) || string.IsNullOrWhiteSpace(eventPath);
		if (!flag)
		{
			bool flag2 = ((num2 < 1 || num2 > 255) ? true : false);
			flag = flag2;
		}
		if (flag || array.Length != 2 || array.Any((int i) => i < 0))
		{
			throw new InvalidDataException("Invalid training source or destination");
		}
		for (int num3 = num; num3 < tokens.Count; num3++)
		{
			if (!Tag(tokens[num3], "[step info]"))
			{
				continue;
			}
			int num4;
			for (num4 = num3 + 1; num4 < tokens.Count && !Tag(tokens[num4], "[/step info]"); num4++)
			{
				if (Tag(tokens[num4], "[step info]"))
				{
					throw new InvalidDataException("Unclosed training step");
				}
			}
			if (num4 == tokens.Count)
			{
				throw new InvalidDataException("Unclosed training step");
			}
			PvfToken[] array2 = tokens.Skip(num3 + 1).Take(num4 - num3 - 1).ToArray();
			num3 = num4;
			int number = Scalar(array2, "[no]");
			PvfToken[] tokens3 = Block(array2, "guide", required: true);
			PvfToken[] array3 = Block(array2, "mission", required: true);
			string text = Text(tokens3, "[type]");
			switch (text)
			{
			case "none":
			case "normal":
			case "dungeon":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw new InvalidDataException("Unsupported training guide type");
			}
			uint num5 = ((text == "dungeon") ? Positive(Scalar(tokens3, "[dungeon index]")) : 0u);
			PvfToken[] array4 = Block(tokens3, "specific dungeon index", required: false);
			if (array4.Length % 4 != 0)
			{
				throw new InvalidDataException("Incomplete training selector");
			}
			List<PvfBoostUpTrainingGuideCatalog.SpecificDungeon> list2 = new List<PvfBoostUpTrainingGuideCatalog.SpecificDungeon>();
			for (int num6 = 0; num6 < array4.Length; num6 += 4)
			{
				if (array4[num6].Kind != 6 || string.IsNullOrWhiteSpace(array4[num6].Text))
				{
					throw new InvalidDataException("Invalid training job");
				}
				int num7 = Integer(array4[num6 + 1]);
				int num8 = Integer(array4[num6 + 2]);
				uint num9 = Positive(Integer(array4[num6 + 3]));
				flag = num7 < 0;
				if (!flag)
				{
					bool flag2 = ((num8 < 0 || num8 > 1) ? true : false);
					flag = flag2;
				}
				if (flag || !verified.Contains(num9))
				{
					throw new InvalidDataException("Unverified training variant");
				}
				list2.Add(new PvfBoostUpTrainingGuideCatalog.SpecificDungeon(array4[num6].Text, num7, num8, num9));
			}
			if ((text == "dungeon" && !verified.Contains(num5)) || (from s in list2
				group s by (Job: s.Job, Grow: s.Grow, Option: s.Option)).Any((IGrouping<(string Job, int Grow, int Option), PvfBoostUpTrainingGuideCatalog.SpecificDungeon> g) => g.Count() != 1))
			{
				throw new InvalidDataException("Unverified or ambiguous training DGN");
			}
			string text2 = Text(array3.Take(2).ToArray(), "[type]");
			switch (text2)
			{
			case "none":
			case "partset point only equip item and contract":
			case "equip item":
			case "skill vp option":
			case "equip emblem":
			case "equip enchanted item":
			case "disjoint":
			case "transform equip journal or equip item":
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				throw new InvalidDataException("Unsupported training mission");
			}
			PvfToken[] grouping = Block(array3, "equip grouping", required: false);
			PvfToken[] equipment = Block(array3, "equip condition", required: false);
			string[] equipmentTypes = (from j in Enumerable.Range(0, Math.Max(0, equipment.Length - 1))
				where Tag(equipment[j], "[type]")
				select j).Select(delegate(int j)
			{
				if (equipment[j + 1].Kind != 6)
				{
					throw new InvalidDataException("Invalid equipment type");
				}
				return equipment[j + 1].Text;
			}).ToArray();
			int[] array5 = (from j in Enumerable.Range(0, Math.Max(0, grouping.Length - 1))
				where Tag(grouping[j], "[index]")
				select Integer(grouping[j + 1])).ToArray();
			int num10 = ((grouping.Length != 0) ? Scalar(grouping, "[count]") : 0);
			if (num10 < 0 || array5.Any((int g) => g <= 0) || array5.Distinct().Count() != array5.Length)
			{
				throw new InvalidDataException("Invalid grouping");
			}
			flag = ((text2 == "partset point only equip item and contract" || text2 == "skill vp option") ? true : false);
			int[] conditions = (flag ? Block(array3, "condition", required: true).Select(Integer).ToArray() : Array.Empty<int>());
			int[] secondaryConditions = ((text2 == "partset point only equip item and contract") ? Block(array3, "condition2", required: true).Select(Integer).ToArray() : Array.Empty<int>());
			list.Add(new Step(number, text, num5, list2.ToArray(), Rewards(tokens3, "reward", required: true), Rewards(tokens3, "buffer reward", required: false), array2.Any((PvfToken t) => Tag(t, "[box open option]")), new Mission(text2, conditions, secondaryConditions, equipmentTypes, num10, array5)));
		}
		if (!list.Select((Step s) => s.Number).SequenceEqual(Enumerable.Range(1, 11)) || !(from s in list
			where s.GuideType == "dungeon"
			select s.Number).SequenceEqual(new int[4] { 2, 4, 7, 11 }) || list[0].GuideType != "none")
		{
			throw new InvalidDataException("Unsupported complete training topology");
		}
		List<CostDiscount> list3 = new List<CostDiscount>();
		PvfToken[] array6 = Block(tokens2, "discount cost", required: false);
		int num11;
		for (num11 = 0; num11 < array6.Length; num11++)
		{
			if (!Tag(array6[num11], "[step]"))
			{
				throw new InvalidDataException("Unsupported training discount field");
			}
			int num12;
			for (num12 = num11 + 1; num12 < array6.Length && !Tag(array6[num12], "[/step]"); num12++)
			{
			}
			if (num12 == array6.Length)
			{
				throw new InvalidDataException("Unclosed training discount step");
			}
			PvfToken[] subArray = array6[(num11 + 1)..num12];
			num11 = num12;
			CostDiscount discount = new CostDiscount(Scalar(subArray, "[no]"), Scalar(subArray, "[state]"), Scalar(subArray, "[condition]"), Scalar(subArray, "[gold]"), Scalar(subArray, "[material]"));
			int step = discount.Step;
			flag = ((step < 1 || step > 11) ? true : false);
			bool flag2 = flag;
			if (!flag2)
			{
				int state = discount.State;
				bool flag3 = ((state < 0 || state > 2) ? true : false);
				flag2 = flag3;
			}
			bool flag4 = flag2 || discount.Condition != 0;
			if (!flag4)
			{
				int state = discount.Gold;
				bool flag3 = ((state < 0 || state > 100) ? true : false);
				flag4 = flag3;
			}
			bool flag5 = flag4;
			if (!flag5)
			{
				int state = discount.Material;
				bool flag3 = ((state < 0 || state > 100) ? true : false);
				flag5 = flag3;
			}
			if (flag5 || list3.Any((CostDiscount d) => d.Step == discount.Step && d.State == discount.State))
			{
				throw new InvalidDataException("Unsupported training discount");
			}
			list3.Add(discount);
		}
		return new PvfBoostUpTrainingModeCatalog(fingerprint, eventPath, num2, array[0], array[1], list.ToArray())
		{
			Discounts = list3.ToArray()
		};
	}

	private static bool Tag(PvfToken t, string value)
	{
		if (t.Kind == 3)
		{
			return t.Text == value;
		}
		return false;
	}

	private static int Integer(PvfToken t)
	{
		if (t.Kind != 0)
		{
			throw new InvalidDataException("Expected training integer");
		}
		return t.Bits;
	}

	private static uint Positive(int value)
	{
		if (value <= 0)
		{
			throw new InvalidDataException("Nonpositive training value");
		}
		return (uint)value;
	}

	private static PvfToken[] Values(IReadOnlyList<PvfToken> tokens, string tag)
	{
		int[] array = (from i in Enumerable.Range(0, tokens.Count)
			where Tag(tokens[i], tag)
			select i).ToArray();
		if (array.Length != 1)
		{
			throw new InvalidDataException("Missing or duplicate training field " + tag);
		}
		return tokens.Skip(array[0] + 1).TakeWhile((PvfToken t) => t.Kind != 3).ToArray();
	}

	private static int Scalar(IReadOnlyList<PvfToken> tokens, string tag)
	{
		PvfToken[] array = Values(tokens, tag);
		if (array.Length != 1)
		{
			throw new InvalidDataException("Invalid training scalar " + tag);
		}
		return Integer(array[0]);
	}

	private static string Text(IReadOnlyList<PvfToken> tokens, string tag)
	{
		PvfToken[] array = Values(tokens, tag);
		if (array.Length == 1 && array[0].Kind == 6)
		{
			string text = array[0].Text;
			if (text != null)
			{
				return text;
			}
		}
		throw new InvalidDataException("Invalid training text " + tag);
	}

	private static PvfToken[] Block(IReadOnlyList<PvfToken> tokens, string name, bool required)
	{
		int num = -1;
		int num2 = -1;
		for (int i = 0; i < tokens.Count; i++)
		{
			if (Tag(tokens[i], "[" + name + "]"))
			{
				if (num >= 0)
				{
					throw new InvalidDataException("Duplicate training block " + name);
				}
				num = i;
			}
			if (Tag(tokens[i], "[/" + name + "]"))
			{
				if (num < 0 || num2 >= 0)
				{
					throw new InvalidDataException("Invalid training block " + name);
				}
				num2 = i;
			}
		}
		if (num < 0 && !required)
		{
			return Array.Empty<PvfToken>();
		}
		if (num < 0 || num2 <= num)
		{
			throw new InvalidDataException("Missing training block " + name);
		}
		return tokens.Skip(num + 1).Take(num2 - num - 1).ToArray();
	}

	private static PvfBoostUpTrainingGuideCatalog.Reward[] Rewards(IReadOnlyList<PvfToken> tokens, string name, bool required)
	{
		PvfToken[] values = Block(tokens, name, required);
		if (values.Length % 2 != 0 || (required && values.Length == 0))
		{
			throw new InvalidDataException("Invalid training rewards");
		}
		return (from i in Enumerable.Range(0, values.Length / 2)
			select new PvfBoostUpTrainingGuideCatalog.Reward(Positive(Integer(values[i * 2])), Positive(Integer(values[i * 2 + 1])))).ToArray();
	}
}
