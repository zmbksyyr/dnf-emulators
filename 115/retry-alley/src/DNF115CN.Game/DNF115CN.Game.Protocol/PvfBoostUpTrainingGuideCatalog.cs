using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record PvfBoostUpTrainingGuideCatalog(string Fingerprint, int EventId, string EventPath, PvfBoostUpTrainingGuideCatalog.Guide[] Guides)
{
	public sealed record Reward(uint Item, uint Count);

	public sealed record SpecificDungeon(string Job, int Grow, int Option, uint Dungeon);

	public sealed record Guide(int Step, uint Dungeon, int SkillCodeOption, int RewardType, Reward[] Rewards, Reward[] BufferRewards, SpecificDungeon[] SpecificDungeons, string MissionType);

	public static PvfBoostUpTrainingGuideCatalog Build(string fingerprint, int eventId, string eventPath, IReadOnlyList<PvfToken> tokens, IReadOnlySet<uint> trainingDungeons)
	{
		if (string.IsNullOrWhiteSpace(fingerprint) || eventId <= 0 || string.IsNullOrWhiteSpace(eventPath) || trainingDungeons.Count == 0)
		{
			throw new InvalidDataException("Training guide source and verified training DGN set are required");
		}
		Dictionary<int, Guide> dictionary = new Dictionary<int, Guide>();
		for (int i = 0; i < tokens.Count; i++)
		{
			if (!Tag(tokens[i], "[step info]"))
			{
				continue;
			}
			int j;
			for (j = i + 1; j < tokens.Count && !Tag(tokens[j], "[/step info]"); j++)
			{
				if (Tag(tokens[j], "[step info]"))
				{
					throw new InvalidDataException("Nested or unclosed BoostUp step");
				}
			}
			if (j == tokens.Count)
			{
				throw new InvalidDataException("Unclosed BoostUp step");
			}
			PvfToken[] tokens2 = tokens.Skip(i + 1).Take(j - i - 1).ToArray();
			i = j;
			PvfToken[] tokens3 = Block(tokens2, "guide", required: true);
			if (Text(tokens3, "[type]") != "dungeon")
			{
				continue;
			}
			uint num = Positive(Number(tokens3, "[dungeon index]"));
			PvfToken[] array = Block(tokens3, "specific dungeon index", required: false);
			List<SpecificDungeon> list = new List<SpecificDungeon>();
			if (array.Length % 4 != 0)
			{
				throw new InvalidDataException("Incomplete authored training dungeon selector");
			}
			int num2 = 0;
			while (num2 < array.Length)
			{
				if (array[num2].Kind == 6)
				{
					string text = array[num2].Text;
					if (text != null && text.Length > 0 && array[num2 + 1].Kind == 0 && array[num2 + 2].Kind == 0 && array[num2 + 3].Kind == 0 && array[num2 + 1].Bits >= 0 && array[num2 + 2].Bits >= 0)
					{
						list.Add(new SpecificDungeon(text, array[num2 + 1].Bits, array[num2 + 2].Bits, Positive(array[num2 + 3].Bits)));
						num2 += 4;
						continue;
					}
				}
				throw new InvalidDataException("Invalid authored training dungeon selector");
			}
			if (trainingDungeons.Contains(num) || list.Any((SpecificDungeon v) => trainingDungeons.Contains(v.Dungeon)))
			{
				if (!trainingDungeons.Contains(num) || list.Any((SpecificDungeon v) => !trainingDungeons.Contains(v.Dungeon)))
				{
					throw new InvalidDataException("Training guide refers to an unverified DGN mode");
				}
				if ((from v in list
					group v by (Job: v.Job, Grow: v.Grow, Option: v.Option)).Any((IGrouping<(string Job, int Grow, int Option), SpecificDungeon> g) => g.Count() > 1))
				{
					throw new InvalidDataException("Ambiguous authored training dungeon selector");
				}
				int num3 = Number(tokens2, "[no]");
				if (num3 <= 0)
				{
					throw new InvalidDataException("Invalid BoostUp guide step number");
				}
				PvfToken[] tokens4 = Block(tokens2, "mission", required: true);
				Guide guide = new Guide(num3, num, Number(tokens3, "[skill code option]"), Number(tokens3, "[reward type]"), Rewards(tokens3, "reward", required: true), Rewards(tokens3, "buffer reward", required: false), list.ToArray(), MissionType(tokens4));
				if (guide.RewardType < 0 || guide.SkillCodeOption < 0 || !dictionary.TryAdd(num3, guide))
				{
					throw new InvalidDataException("Duplicate or invalid BoostUp training guide");
				}
			}
		}
		return new PvfBoostUpTrainingGuideCatalog(fingerprint, eventId, eventPath, dictionary.Values.OrderBy((Guide g) => g.Step).ToArray());
	}

	private static string MissionType(IReadOnlyList<PvfToken> tokens)
	{
		if (tokens.Count >= 2 && Tag(tokens[0], "[type]") && tokens[1].Kind == 6)
		{
			string text = tokens[1].Text;
			if (text != null)
			{
				return text;
			}
		}
		throw new InvalidDataException("Missing authored BoostUp mission type");
	}

	private static bool Tag(PvfToken token, string name)
	{
		if (token.Kind == 3)
		{
			return token.Text == name;
		}
		return false;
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
					throw new InvalidDataException("Duplicate BoostUp " + name);
				}
				num = i;
			}
			if (Tag(tokens[i], "[/" + name + "]"))
			{
				if (num < 0 || num2 >= 0)
				{
					throw new InvalidDataException("Invalid BoostUp " + name + " boundary");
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
			throw new InvalidDataException("Missing or unclosed BoostUp " + name);
		}
		return tokens.Skip(num + 1).Take(num2 - num - 1).ToArray();
	}

	private static PvfToken[] Values(IReadOnlyList<PvfToken> tokens, string name)
	{
		int num = -1;
		for (int i = 0; i < tokens.Count; i++)
		{
			if (Tag(tokens[i], name))
			{
				if (num >= 0)
				{
					throw new InvalidDataException("Duplicate BoostUp field " + name);
				}
				num = i;
			}
		}
		if (num < 0)
		{
			throw new InvalidDataException("Missing BoostUp field " + name);
		}
		List<PvfToken> list = new List<PvfToken>();
		while (++num < tokens.Count && tokens[num].Kind != 3)
		{
			list.Add(tokens[num]);
		}
		return list.ToArray();
	}

	private static int Number(IReadOnlyList<PvfToken> tokens, string name)
	{
		PvfToken[] array = Values(tokens, name);
		if (array.Length != 1 || array[0].Kind != 0)
		{
			throw new InvalidDataException("Invalid BoostUp number " + name);
		}
		return array[0].Bits;
	}

	private static string Text(IReadOnlyList<PvfToken> tokens, string name)
	{
		PvfToken[] array = Values(tokens, name);
		if (array.Length == 1 && array[0].Kind == 6)
		{
			string text = array[0].Text;
			if (text != null)
			{
				return text;
			}
		}
		throw new InvalidDataException("Invalid BoostUp text " + name);
	}

	private static uint Positive(int value)
	{
		if (value <= 0)
		{
			throw new InvalidDataException("Nonpositive BoostUp item/count/DGN");
		}
		return (uint)value;
	}

	private static Reward[] Rewards(IReadOnlyList<PvfToken> tokens, string name, bool required)
	{
		PvfToken[] values = Block(tokens, name, required);
		if ((required && values.Length == 0) || values.Length % 2 != 0 || values.Any((PvfToken t) => t.Kind != 0))
		{
			throw new InvalidDataException("Invalid BoostUp reward pairs");
		}
		return (from i in Enumerable.Range(0, values.Length / 2)
			select new Reward(Positive(values[2 * i].Bits), Positive(values[2 * i + 1].Bits))).ToArray();
	}
}
