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

	public sealed record Reward(uint Experience, long Gold, Item[] Items, int? SlotExpansion = null, int? ExpertJob = null, PvfCreatureEvolutionRule? CreatureEvolution = null);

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

	public Reward Read(ushort quest, CharacterRecord character, ushort selection = ushort.MaxValue)
	{
		PvfContentRecord record = _content.FindQuest(quest) ?? throw new InvalidDataException("Missing quest configuration");
		Item? selected = PvfQuestSelection.Select(record.Sections, character, selection);
		if (!record.Sections.TryGetProperty("[difficulty]", out _) && PvfQuestAcceptanceGift.Item(record) != 0)
		{
			// Hidden handoffs author one item and no XP/gold difficulty table.
			var row = record.Sections.GetProperty("[reward int data]")[0];
			return new Reward(0u, 0L, new[] { new Item(row[0].GetUInt32(),row[1].GetInt32()) });
		}
		if (PvfQuestChain.RewardType(record.Sections) == "[percent exp]")
		{
			int rate = PvfQuestChain.PercentExperience(record.Sections)
				?? throw new InvalidDataException("Invalid automission percentage");
			if (selected != null || character.Level is 0 or > 150)
				throw new InvalidDataException("Invalid automission selection or level");
			// [SERVER_POLICY] Floor this level's cost times the percentage; never use cumulative XP.
			long width = character.Level == 150 ? 0L : MinimumExperience((byte)(character.Level + 1)) - MinimumExperience(character.Level);
			long gained = checked(width * rate) / 100L;
			return new Reward((uint)Math.Min(gained, uint.MaxValue), 0L, Array.Empty<Item>());
		}
		// Creature-evolution QSTs intentionally omit the normal difficulty/reward
		// tables. Their authored source species, level and target species are the
		// complete reward contract; the state transition is committed by the quest
		// transaction after a unique owned instance is resolved.
		if (PvfQuestChain.RewardType(record.Sections) == "[creature evolution]")
		{
			return new Reward(0u, 0L, Array.Empty<Item>(), CreatureEvolution: PvfCreatureEvolutionRule.Read(record));
		}
		// The four original expert-job unlock QSTs are authored under this exact
		// PVF family with [reward type]=[expert job], a single index 1..4, and no
		// [difficulty]. They have no reward-table difficulty to index; preserve
		// the explicit unlock and do not invent experience/gold from a level.
		if (IsAuthoredExpertJobUnlock(record))
		{
			int? expertJob = PvfQuestChain.ExpertJobIndex(record.Sections);
			if (!expertJob.HasValue)
			{
				throw new InvalidDataException("Invalid PVF expert-job unlock reward");
			}
			return new Reward(0u, 0L, Array.Empty<Item>(), ExpertJob: expertJob);
		}
		bool flag = First("[grade]")[0].GetString() == "[epic]";
		bool emptyAuthoredRewardRows = PvfQuestChain.IsAuthoredEmptyRewardSeeking(record);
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
		if (!record.Sections.TryGetProperty("[difficulty]", out var _) && PvfQuestChain.IsEmptyItemReward(record.Sections))
		{
			return new Reward(0u, 0L, Array.Empty<Item>());
		}
		bool flag2 = !flag && record.Sections.TryGetProperty("[ignore quest level 4 exp]", out value2);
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
		string[] array4 = (flag2 ? Array.Empty<string>() : ((!flag) ? new string[2] { "[green level penalty]", "[grey level penalty]" } : new string[2] { "[epic green level penalty]", "[epic grey level penalty]" }));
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
		int num6;
		checked
		{
			experience = (uint)unchecked(checked(array2[num * 2].GetInt64() * num2.Value * int2) / 10000);
			int? num4 = PvfQuestChain.SlotExpansionIndex(record.Sections);
			if (num4.HasValue)
			{
				int valueOrDefault = num4.GetValueOrDefault();
				return new Reward(experience, 0L, Array.Empty<Item>(), valueOrDefault);
			}
			if (PvfQuestChain.RewardType(record.Sections) == "[expert job]")
			{
				int? expertJob = PvfQuestChain.ExpertJobIndex(record.Sections);
				if (!expertJob.HasValue)
				{
					throw new InvalidDataException("Invalid expert-job quest reward");
				}
				return new Reward(experience, 0L, Array.Empty<Item>(), ExpertJob: expertJob);
			}
			if (PvfQuestChain.RewardType(record.Sections) == "[circle dungeon]")
			{
				// 循环地下城入场资格（[circle]，480 个）。客户端凭 reward 解锁入口，
				// 服务端不保存额外状态，任务本身完成即代表已开放。
				return new Reward(0u, 0L, Array.Empty<Item>());
			}
			if (PvfQuestChain.IsChallengeUnlock(record))
			{
				// [SERVER_POLICY] Apply the ordinary G difficulty and authored gold multiplier.
				// The completion row is the only pass; mode checks and entry costs remain independent.
				if (selected != null || !record.Sections.TryGetProperty("[gold multiple]", out var prices)
					|| prices.GetArrayLength() != 1 || prices[0].GetArrayLength() != 1
					|| !prices[0][0].TryGetInt32(out int scale) || scale is not (150 or 200))
					throw new InvalidDataException("Unexpected challenge quest reward");
				long amount = Math.Max(0L, array3[num].GetInt64() * scale / 100 * int2 / 100);
				return new Reward(experience, amount, Array.Empty<Item>());
			}
			if (PvfQuestChain.RewardType(record.Sections) != "[item]")
			{
				throw new InvalidDataException("Unsupported quest reward type");
			}
			flag3 = record.Sections.TryGetProperty("[gold multiple]", out var value3) && value3[0][0].GetInt32() > 0;
			num5 = (flag3 ? value3[0][0].GetInt32() : 100);
			jsonElement2 = emptyAuthoredRewardRows ? default : First("[reward int data]");
			list = new List<Item>();
			gold = 0L;
			num6 = 0;
		}
		while (!emptyAuthoredRewardRows && num6 < jsonElement2.GetArrayLength())
		{
			uint uInt = jsonElement2[num6++].GetUInt32();
			bool flag4 = true;
			if (num6 < jsonElement2.GetArrayLength() && jsonElement2[num6].ValueKind == JsonValueKind.String && jsonElement2[num6].GetString() == "[job]")
			{
				num6++;
				int int3 = jsonElement2[num6++].GetInt32();
				int int4 = jsonElement2[num6++].GetInt32();
				flag4 = (int3 < 0 || int3 == character.Job) && (int4 < 0 || int4 == character.Growth);
			}
			int int5 = jsonElement2[num6++].GetInt32();
			if (int5 < 0)
			{
				throw new InvalidDataException("Negative quest reward count");
			}
			if (!flag4)
			{
				continue;
			}
			if (uInt == 0)
			{
				if (flag && int5 != 0)
				{
					throw new InvalidDataException("Unsupported fixed gold marker");
				}
				gold = (flag ? array3[num].GetInt64() : (((int5 > 0) | flag3) ? Math.Max(0L, array3[num].GetInt64() * num5 / 100 * int2 / 100) : 0));
			}
			else if (int5 > 0)
			{
				list.Add(new Item(uInt, int5));
			}
		}
		if (selected != null) list.Add(selected);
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

	private static bool IsAuthoredExpertJobUnlock(PvfContentRecord record)
	{
		string path = record.Path.Replace('\\', '/');
		string expected = record.Id switch
		{
			2702 => "n_quest/expertjob/normal_60_expert_job_enchanter_2.qst",
			2708 => "n_quest/expertjob/normal_60_expert_job_archemist_2.qst",
			2710 => "n_quest/expertjob/normal_60_expert_job_disjointer_2.qst",
			2712 => "n_quest/expertjob/normal_60_expert_job_doll_2.qst",
			_ => ""
		};
		return expected.Length != 0
			&& path.Equals(expected, StringComparison.OrdinalIgnoreCase)
			&& !record.Sections.TryGetProperty("[difficulty]", out _)
			&& PvfQuestChain.RewardType(record.Sections) == "[expert job]"
			&& PvfQuestChain.ExpertJobIndex(record.Sections).HasValue;
	}
}
