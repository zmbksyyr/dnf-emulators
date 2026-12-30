using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfContentRewardRecipe
{
	public sealed record Candidate(int Item, int Weight, uint Count);

	public sealed record EquipmentContext(int GrowthGroup, int Rarity, int GrowthColumn, int[] NativeFields, int EffectiveCount, int EffectiveGroup);

	public sealed record Group(int Draws, Candidate[] Candidates, EquipmentContext? Equipment);

	public sealed record Selection(uint Item, uint Count, EquipmentContext? Equipment);

	public uint Id { get; }

	public string SourcePath { get; }

	public Group[] Groups { get; }

	public PvfContentRewardRecipe(PvfContentRecord source) : this(source, false) { }

    // Dedicated PVF carrier for two verified weekly dungeons. Do not widen the generic booster entry point.
    internal static PvfContentRewardRecipe WeeklySmart(PvfContentRecord source, string dungeonType)
    {
        string expected = source.Id switch
        {
            10313337 or 10313348 => "PLACE_OF_GENT",
            10313338 or 10313349 => "LAND_OF_MEMORY",
            10313339 or 10313350 => "MINE_OF_ABYSS",
            _ => throw new InvalidDataException("Unknown weekly special carrier")
        };
        if (dungeonType.ToUpperInvariant().Replace(' ', '_') != expected ||
            !source.Sections.TryGetProperty("[smart drop dungeon type]",out var tag) || tag.GetArrayLength()!=1 ||
            tag[0].GetArrayLength()!=1 || tag[0][0].GetString()!=expected)
            throw new InvalidDataException("Weekly smart reward type mismatch");
        var recipe = new PvfContentRewardRecipe(source, true);
        bool gent=expected=="PLACE_OF_GENT";
        int width=source.Id==10313337 ? 7 : 5;
        int weight=gent ? 1000*width : 10000;
        if (recipe.Groups.Length!=2 || recipe.Groups.Any(g=>g.Equipment!=null || g.Draws!=1 || g.Candidates.Length!=width ||
            g.Candidates.Any(c=>c.Weight<=0 || c.Count==0) || g.Candidates.Sum(c=>c.Weight)!=weight) ||
            recipe.Groups[0].Candidates.Any(c=>c.Item!=(gent?10313056:10313057)) ||
            recipe.Groups[1].Candidates.Any(c=>c.Item!=(gent?490023243:490023244)))
            throw new InvalidDataException("Weekly smart reward materials mismatch");
        return recipe;
    }

    private PvfContentRewardRecipe(PvfContentRecord source, bool weeklySmart)
    {
		Id = checked((uint)source.Id);
		SourcePath = source.Path;
		JsonElement value = default(JsonElement);
		bool flag = Id == 0 || !source.Sections.TryGetProperty("[stackable type]", out value) || value.GetArrayLength() != 1;
		if (!flag)
		{
			string text = value[0][0].GetString();
			flag = weeklySmart ? text != "[smart drop]" : text != "[booster]" && text != "[booster random]";
		}
		if (flag)
		{
			throw new InvalidDataException("Content reward is not a registered recipe: " + Id);
		}
		int num = 0;
		int num2 = 0;
		if (source.Sections.TryGetProperty("[effective random option booster]", out var value2))
		{
			if (value2.GetArrayLength() != 1 || value2[0].GetArrayLength() != 2)
			{
				throw new InvalidDataException("Truncated effective option recipe");
			}
			num = value2[0][0].GetInt32();
			num2 = value2[0][1].GetInt32();
			if (((num < 0 || num > 4) ? true : false) || num2 < 0)
			{
				throw new InvalidDataException("Invalid effective option context");
			}
		}
		bool flag2 = false;
		bool flag3 = false;
		string text2 = null;
		List<int> list = new List<int>();
		List<Group> list2 = new List<Group>();
		foreach (JsonElement item in source.Tokens.EnumerateArray())
		{
			if (item[0].GetInt32() != 3)
			{
				if (flag2)
				{
					if (text2 == null || item[0].GetInt32() != 0)
					{
						throw new InvalidDataException("Non-numeric content recipe");
					}
					list.Add(item[1].GetInt32());
				}
				continue;
			}
			string text3 = item[1].GetString();
			if (text3 == "[booster info]")
			{
				if (flag2 | flag3)
				{
					throw new InvalidDataException("Repeated content recipe");
				}
				flag2 = (flag3 = true);
			}
			else
			{
				if (!flag2)
				{
					continue;
				}
				if (text3 == "[/booster info]")
				{
					if (text2 != null)
					{
						throw new InvalidDataException("Unclosed recipe group");
					}
					flag2 = false;
					continue;
				}
				if (text2 == null)
				{
					switch (text3)
					{
					case "[etc]":
					case "[stackable]":
					case "[equipment]":
					case "[equipment random option]":
						flag = true;
						break;
					default:
						flag = false;
						break;
					}
					if (!flag)
					{
						throw new InvalidDataException("Unmapped content recipe group: " + text3);
					}
					text2 = text3;
					list.Clear();
					continue;
				}
				if (text3 != "[/" + text2.Substring(1))
				{
					throw new InvalidDataException("Mismatched content recipe group");
				}
				bool num3 = text2 == "[equipment random option]";
				int num4 = ((!num3) ? 1 : 11);
				flag = list.Count <= num4 || (list.Count - num4) % 3 != 0;
				if (!flag)
				{
					int num5 = list[num4 - 1];
					bool flag4 = ((num5 < 1 || num5 > 1024) ? true : false);
					flag = flag4;
				}
				if (flag)
				{
					throw new InvalidDataException("Truncated content reward triples");
				}
				EquipmentContext equipmentContext = (num3 ? new EquipmentContext(list[0], list[1], list[2], list.Skip(3).Take(7).ToArray(), num, num2) : null);
				if (((object)equipmentContext != null && (equipmentContext.GrowthGroup < 0 || equipmentContext.GrowthColumn < 0 || equipmentContext.Rarity < 0)) ? true : false)
				{
					throw new InvalidDataException("Invalid equipment reward context");
				}
				Candidate[] array = list.Skip(num4).Chunk(3).Select(delegate(int[] row)
				{
					if (row[0] < -1 || row[1] < 0 || row[2] <= 0)
					{
						throw new InvalidDataException("Invalid content reward candidate");
					}
					return new Candidate(row[0], row[1], checked((uint)row[2]));
				})
					.ToArray();
				if (((IEnumerable<Candidate>)array).Sum((Func<Candidate, long>)((Candidate c) => c.Weight)) <= 0)
				{
					throw new InvalidDataException("Empty content reward pool");
				}
				list2.Add(new Group(list[num4 - 1], array, equipmentContext));
				text2 = null;
			}
		}
		if (flag2 || !flag3 || list2.Count == 0)
		{
			throw new InvalidDataException("Incomplete content reward recipe");
		}
		Groups = list2.ToArray();
	}

	public Selection[] Roll(uint count, Random random, Func<Group, Random, Candidate?>? choose = null)
	{
		bool flag = ((count > 1024 || count == 0) ? true : false);
		if (flag || count * ((IEnumerable<Group>)Groups).Sum((Func<Group, long>)((Group g) => g.Draws)) > 65536)
		{
			throw new InvalidDataException("Excessive reward expansion");
		}
		List<Selection> list = new List<Selection>();
		for (uint num = 0u; num < count; num++)
		{
			Group[] groups = Groups;
			foreach (Group obj in groups)
			{
				for (int num3 = 0; num3 < obj.Draws; num3++)
				{
					Candidate candidate;
					if (choose != null)
					{
						candidate = choose(obj, random);
					}
					else
					{
						long ticket = random.NextInt64(((IEnumerable<Candidate>)obj.Candidates).Sum((Func<Candidate, long>)((Candidate c) => c.Weight)));
						candidate = obj.Candidates.First((Candidate c) => (ticket -= c.Weight) < 0);
					}
					if ((object)candidate != null && candidate.Item > 0)
					{
						list.Add(new Selection(checked((uint)candidate.Item), candidate.Count, obj.Equipment));
					}
				}
			}
		}
		return list.ToArray();
	}
}
