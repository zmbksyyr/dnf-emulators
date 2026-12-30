using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSkillCatalog
{
	public sealed record Grant(ushort Id, byte Level, int RequiredLevel, int Growth, int Awakening);

	public sealed record FixedLevelRule(int Interval, int Increment, bool ApplyContract);

	public sealed record VariationRule(int[] Intensions, int[] Options);

	public sealed record Skill(ushort Id, int[] Cost, int RequiredLevel, int LevelStep, int Maximum, int[] GrowthMaximum, int[] AwakeningMaximum, int[] Growths, int[] Awakenings, int[] Prerequisites, bool Passive, bool Expert, byte[] Command, FixedLevelRule? FixedLevel = null, ushort[]? ComboSet = null, VariationRule? Variation = null, double[]? CoolTime = null)
	{
		public int BaseCooldownMilliseconds()
		{
			// [SERVER_POLICY] Use the largest dungeon [cool time] value in milliseconds.
			// Legacy catalogs without that field use a one-second admission interval.
			// Equipment/variation adjustments require their own authoritative inputs.
			if (CoolTime is not { Length: > 0 }) return 1000;
			if (CoolTime.Any(value => !double.IsFinite(value) || value < 0 || value > int.MaxValue))
				throw new InvalidDataException("Invalid PVF skill cool time");
			return checked((int)Math.Ceiling(CoolTime.Max()));
		}

		public int CostAt(int level)
		{
			if (Cost.Length != 0)
			{
				return Cost[Math.Min(level - 1, Cost.Length - 1)];
			}
			throw new InvalidDataException("Skill is not purchasable");
		}

		private int ProfessionCap(int growth, int awakening)
		{
			bool flag = Expert;
			if (!flag)
			{
				bool flag2 = ((growth < 0 || growth > 5) ? true : false);
				flag = flag2;
			}
			bool flag3 = flag;
			if (!flag3)
			{
				bool flag2 = ((awakening < 0 || awakening > 3) ? true : false);
				flag3 = flag2;
			}
			if (flag3)
			{
				return 0;
			}
			int num = ((growth < GrowthMaximum.Length) ? GrowthMaximum[growth] : 0);
			if (awakening > 0 && AwakeningMaximum.Length == 18)
			{
				num = Math.Max(num, AwakeningMaximum[(awakening - 1) * 6 + growth]);
			}
			if (Awakenings.Length != 0 && awakening < Awakenings.Min())
			{
				return 0;
			}
			return Math.Min(Maximum, num);
		}

		public int FixedLevelAt(int growth, int awakening, int level, int bonus)
		{
			FixedLevelRule fixedLevel = FixedLevel;
			if ((object)fixedLevel == null)
			{
				return 0;
			}
			int num = level + (fixedLevel.ApplyContract ? bonus : 0) - RequiredLevel;
			if (num >= 0)
			{
				return Math.Min(ProfessionCap(growth, awakening), 1 + num / fixedLevel.Interval * fixedLevel.Increment);
			}
			return 0;
		}

		public int Limit(int growth, int awakening, int level, int bonus)
		{
			if ((object)FixedLevel != null)
			{
				return FixedLevelAt(growth, awakening, level, bonus);
			}
			if (Cost.Length == 0)
			{
				return 0;
			}
			int num = level + bonus - RequiredLevel;
			if (num >= 0)
			{
				return Math.Min(ProfessionCap(growth, awakening), num / Math.Max(1, LevelStep) + 1);
			}
			return 0;
		}
	}

	public sealed record Profession(byte Job, string Name, string JobToken, int[] Growths, int MaxGrowth, int[][] AwakeningStages, Grant[] Grants, Skill[] Skills)
	{
		public IReadOnlyDictionary<ushort, Skill> ById { get; } = Skills.ToDictionary((Skill s) => s.Id);

		public bool SupportsAwakening(byte growth, byte stage)
		{
			if (Growths.Contains(growth) && growth <= MaxGrowth && growth < AwakeningStages.Length)
			{
				return AwakeningStages[growth].Contains(stage);
			}
			return false;
		}
	}

	private sealed record Document(int Schema, int[] SpTotals, Profession[] Professions);

	private readonly Document document;

	public IReadOnlyList<Profession> Professions => document.Professions;

	public int MaximumSp => document.SpTotals.Max();

	public Profession For(byte job)
	{
		return document.Professions.SingleOrDefault((Profession p) => p.Job == job) ?? throw new InvalidDataException("Profession is absent from the current 115CN skill catalog");
	}

	public int TotalSp(int level)
	{
		if (level <= 0 || level >= document.SpTotals.Length)
		{
			throw new InvalidDataException("Level is absent from the PVF SP table");
		}
		return document.SpTotals[level];
	}

	public PvfSkillCatalog(string path)
		: this(PvfCatalogInput.Read(path))
	{
	}

	public PvfSkillCatalog(JsonElement source)
	{
		document = source.Deserialize<Document>(new JsonSerializerOptions
		{
			PropertyNameCaseInsensitive = true
		}) ?? throw new InvalidDataException("Missing skill catalog");
		if (document.Schema != 2 || document.Professions.Length != 18 || !((IEnumerable<Profession>)document.Professions).Select((Func<Profession, int>)((Profession p) => p.Job)).Order().SequenceEqual(Enumerable.Range(0, 18)) || document.SpTotals.Length < 2 || document.SpTotals.Any((int v) => v < 0 || v > 65535) || document.SpTotals.Zip(document.SpTotals.Skip(1)).Any(((int First, int Second) v) => v.Second < v.First))
		{
			throw new InvalidDataException("Skill catalog does not match the verified 115CN profession/SP tables");
		}
		Profession[] professions = document.Professions;
		foreach (Profession profession in professions)
		{
			int maxGrowth = profession.MaxGrowth;
			bool flag = ((maxGrowth < 0 || maxGrowth > 5) ? true : false);
			if (flag || profession.AwakeningStages.Length != 6 || profession.AwakeningStages.Any((int[] stages) => !stages.SequenceEqual(Enumerable.Range(1, stages.Length)) || stages.Length > 3))
			{
				throw new InvalidDataException("Invalid PVF awakening stages");
			}
			Skill[] skills = profession.Skills;
			maxGrowth = 0;
			while (maxGrowth < skills.Length)
			{
				Skill skill = skills[maxGrowth];
				flag = skill.Cost.Any((int c) => c < 0) || skill.Prerequisites.Length % 2 != 0 || skill.LevelStep < 0 || skill.Maximum < 0 || skill.Command.Length > 32;
				if (!flag)
				{
					FixedLevelRule fixedLevel = skill.FixedLevel;
					bool flag2 = (((object)fixedLevel != null && (fixedLevel.Interval <= 0 || fixedLevel.Increment <= 0)) ? true : false);
					flag = flag2;
				}
				if (!flag)
				{
					VariationRule variation = skill.Variation;
					if ((object)variation == null || (!variation.Intensions.Any((int x) => (x < 1 || x > 2) ? true : false) && !variation.Options.Any((int x) => (x < 1 || x > 2) ? true : false)))
					{
						maxGrowth++;
						continue;
					}
				}
				throw new InvalidDataException("Invalid normalized skill rule");
			}
		}
	}

	public Dictionary<ushort, byte> FreeSkills(CharacterRecord character, int awakening, int bonus = 0)
	{
		Profession profession = For(character.Job);
		if (!profession.Growths.Contains(character.Growth))
		{
			throw new InvalidDataException("Invalid profession growth");
		}
		Dictionary<ushort, byte> dictionary = (from g in profession.Grants
			where (g.Growth < 0 || g.Growth == character.Growth) && g.Awakening <= awakening && g.RequiredLevel <= character.Level && (g.Awakening == 0 || profession.ById[g.Id].RequiredLevel <= character.Level)
			group g by g.Id).ToDictionary((IGrouping<ushort, Grant> g) => g.Key, (IGrouping<ushort, Grant> g) => g.Max((Grant x) => x.Level));
		foreach (Skill item in profession.Skills.Where((Skill s) => (object)s.FixedLevel != null))
		{
			int num = item.FixedLevelAt(character.Growth, awakening, character.Level, bonus);
			if (num > 0)
			{
				dictionary[item.Id] = checked((byte)Math.Max(dictionary.GetValueOrDefault(item.Id), num));
			}
		}
		return dictionary;
	}
}
