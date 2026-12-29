using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfQuestRewards
{
	public sealed record Item(uint Id, int Count);

	public sealed record Reward(uint Experience, long Gold, Item[] Items, int? SlotExpansion = null, byte? ExpertJob = null);

	private readonly PvfContentStore _content;

	private readonly long[] _thresholds;

	private readonly Dictionary<string, JsonElement[]> _parameters = new Dictionary<string, JsonElement[]>();

	public PvfQuestRewards(PvfContentStore content)
	{
		_content = content;
		JsonElement[] array = content.Metadata("character/exptable.tbl").EnumerateArray().ToArray();
		List<long> list = new List<long>();
		for (int i = 0; i < array.Length; i++)
		{
			if (array[i][0].GetInt32() == 0)
			{
				list.Add(array[i][1].GetInt64());
				continue;
			}
			if (array[i][0].GetInt32() == 9 && i + 1 < array.Length && array[i + 1][0].GetInt32() == 9)
			{
				ulong num = ((ulong)(uint)array[i][1].GetInt32() << 32) | (uint)array[++i][1].GetInt32();
				list.Add(checked((long)num));
				continue;
			}
			throw new InvalidDataException("Invalid experience table token");
		}
		_thresholds = list.ToArray();
		if (_thresholds.Length != 150 || _thresholds[0] != 1000 || _thresholds.Zip(_thresholds.Skip(1)).Any(((long First, long Second) p) => p.First >= p.Second))
		{
			throw new InvalidDataException("Invalid CN115 experience curve");
		}
		string section = null;
		List<JsonElement> values = new List<JsonElement>();
		string[] required = new string[8] { "[difficulty]", "[exp reward table]", "[gold reward table]", "[basic level penalty]", "[epic green level penalty]", "[epic grey level penalty]", "[green level penalty]", "[grey level penalty]" };
		foreach (JsonElement item in content.Metadata("n_quest/questparameter.etc").EnumerateArray())
		{
			if (item[0].GetInt32() == 3)
			{
				Save();
				section = item[1].GetString();
				values.Clear();
				if (section.StartsWith("[/", StringComparison.Ordinal))
				{
					section = null;
				}
			}
			else if (section != null)
			{
				values.Add(item[1].Clone());
			}
		}
		Save();
		void Save()
		{
			if (section != null && required.Contains(section))
			{
				_parameters.Add(section, values.ToArray());
			}
		}
	}

	public byte Level(long experience)
	{
		if (experience < 0)
		{
			throw new ArgumentOutOfRangeException("experience");
		}
		int i;
		for (i = 1; i < 150 && experience >= _thresholds[i - 1]; i++)
		{
		}
		return (byte)i;
	}

	public long MaximumExperience(byte level)
	{
		if (level <= 0 || level >= 150)
		{
			throw new ArgumentOutOfRangeException("level");
		}
		return _thresholds[level - 1] - 1;
	}

	public long MinimumExperience(byte level)
	{
		if (level <= 0 || level > 150)
		{
			throw new ArgumentOutOfRangeException("level");
		}
		if (level != 1)
		{
			return _thresholds[level - 2];
		}
		return 0L;
	}

	internal static IEnumerable<Item> FixedItemRows(JsonElement rows, CharacterRecord character)
    {
        for (int index = 0; index < rows.GetArrayLength();)
        {
            uint item = rows[index++].GetUInt32();
            bool applicable = true;
            if (index < rows.GetArrayLength() && rows[index].ValueKind == JsonValueKind.String &&
                rows[index].GetString() == "[job]")
            {
                index++;
                int job = rows[index++].GetInt32();
                int growth = rows[index++].GetInt32();
                applicable = (job < 0 || job == character.Job) && (growth < 0 || growth == character.Growth);
            }
            int count = rows[index++].GetInt32();
            if (count < 0) throw new InvalidDataException("Negative quest reward count");
            if (applicable) yield return new Item(item, count);
        }
    }

    public Reward Read(ushort quest, CharacterRecord character)
	{
		PvfContentRecord record = _content.FindQuest(quest) ?? throw new InvalidDataException("Missing quest configuration");
		bool flag = First("[grade]")[0].GetString() == "[epic]";
		JsonElement jsonElement = First("[level]");
		JsonElement value2;
		int @int;
		if (!record.Sections.TryGetProperty("[imagine level]", out var value))
		{
			value2 = jsonElement[0];
			@int = value2.GetInt32();
		}
		else
		{
			value2 = value[0][0];
			@int = value2.GetInt32();
		}
		int num = @int;
		bool flag2 = !flag && HasNonZeroIgnoreQuestLevelForExp(record.Sections);
		if (flag2)
		{
			num = character.Level;
		}
		string b = First("[difficulty]")[0].GetString();
		JsonElement[] array = _parameters["[difficulty]"];
		int? num2 = null;
		for (int i = 0; i + 1 < array.Length; i += 2)
		{
			if (string.Equals(array[i].GetString(), b, StringComparison.OrdinalIgnoreCase))
			{
				num2 = array[i + 1].GetInt32();
			}
		}
		JsonElement[] array2 = _parameters["[exp reward table]"];
		JsonElement[] array3 = _parameters["[gold reward table]"];
		if (!num2.HasValue || num < 0 || num * 2 + 1 >= array2.Length || num >= array3.Length || array2[num * 2 + 1].GetInt32() != -1)
		{
			throw new InvalidDataException("Unsupported quest reward table index");
		}
		int int2 = _parameters["[basic level penalty]"][0].GetInt32();
		string[] array4;
		if (flag2)
		{
			array4 = Array.Empty<string>();
		}
		else
		{
			array4 = ((!flag) ? new string[2] { "[green level penalty]", "[grey level penalty]" } : new string[2] { "[epic green level penalty]", "[epic grey level penalty]" });
		}
		foreach (string key in array4)
		{
			JsonElement[] array5 = _parameters[key];
			int num3 = character.Level - num;
			if (num3 >= array5[0].GetInt32() && num3 <= array5[1].GetInt32())
			{
				int2 = array5[2].GetInt32();
			}
		}
		uint experience;
		bool flag3;
		int num5;
		JsonElement jsonElement2;
		List<Item> list;
		long gold;
		checked
		{
			experience = (uint)unchecked(checked(array2[num * 2].GetInt64() * num2.Value * int2) / 10000);
			if (HasNotGiveExpAttribute(record.Sections))
			{
				experience = 0u;
			}
            if (Cn110ExpertJobCatalog.QuestJob(record.Sections) is byte expertJob)
                return new Reward(experience, 0, [], ExpertJob: expertJob);
			if (Cn110HellChallengeReward.Matches(record.Sections))
				return new Reward(experience, 0L, Array.Empty<Item>());
			int? num4 = PvfQuestChain.SlotExpansionIndex(record.Sections);
			if (num4.HasValue)
			{
				int valueOrDefault = num4.GetValueOrDefault();
				return new Reward(experience, 0L, Array.Empty<Item>(), valueOrDefault);
			}
			if (PvfQuestChain.RewardType(record.Sections) != "[item]")
			{
				throw new InvalidDataException("Unsupported quest reward type");
			}
			if (PvfQuestChain.IsNoneRewardType(record.Sections) && (!record.Sections.TryGetProperty("[reward int data]", out var noneRewardGroups) || noneRewardGroups.GetArrayLength() == 0))
			{
				return new Reward(experience, 0L, Array.Empty<Item>());
			}
			flag3 = record.Sections.TryGetProperty("[gold multiple]", out var value3) && value3[0][0].GetInt32() > 0;
			num5 = (flag3 ? value3[0][0].GetInt32() : 100);
			jsonElement2 = First("[reward int data]");
			list = new List<Item>();
			gold = 0L;
		}
		foreach (Item row in FixedItemRows(jsonElement2, character))
		{
			uint uInt = row.Id;
			int int5 = row.Count;
			if (uInt == 0)
			{
				if (flag && int5 != 0)
				{
					throw new InvalidDataException("Unsupported fixed gold marker");
				}
				if (flag)
				{
					gold = array3[num].GetInt64();
				}
				else
				{
					gold = (((int5 > 0) | flag3) ? Math.Max(0L, array3[num].GetInt64() * num5 / 100 * int2 / 100) : 0);
				}
			}
			else if (int5 > 0)
			{
				list.Add(new Item(uInt, int5));
			}
		}
		return new Reward(experience, gold, list.ToArray());
		JsonElement First(string text)
		{
			if (!record.Sections.TryGetProperty(text, out var groups) || groups.GetArrayLength() <= 0 || (groups.GetArrayLength() != 1 && (!(text == "[reward int data]") || !groups.EnumerateArray().Skip(1).All((JsonElement group) => JsonElement.DeepEquals(group, groups[0])))))
			{
				throw new InvalidDataException("Ambiguous quest field: " + text);
			}
			return groups[0];
		}
	}

	private static bool HasNonZeroIgnoreQuestLevelForExp(JsonElement sections)
	{
		if (!sections.TryGetProperty("[ignore quest level 4 exp]", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() == 0)
		{
			return false;
		}
		JsonElement firstGroup = groups[0];
		if (firstGroup.ValueKind != JsonValueKind.Array || firstGroup.GetArrayLength() == 0)
		{
			return false;
		}
		JsonElement firstValue = firstGroup[0];
		return firstValue.ValueKind == JsonValueKind.Number && firstValue.TryGetInt32(out int flagValue) && flagValue != 0;
	}

	private static bool HasNotGiveExpAttribute(JsonElement sections)
	{
		if (!sections.TryGetProperty("[attribute]", out JsonElement groups) || groups.ValueKind != JsonValueKind.Array)
		{
			return false;
		}
		foreach (JsonElement group in groups.EnumerateArray())
		{
			if (group.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			foreach (JsonElement element in group.EnumerateArray())
			{
				if (element.ValueKind == JsonValueKind.String)
				{
					string? text = element.GetString();
					if (string.Equals(text, "not give exp quest", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "[not give exp quest]", StringComparison.OrdinalIgnoreCase))
					{
						return true;
					}
				}
			}
		}
		return false;
	}
}
