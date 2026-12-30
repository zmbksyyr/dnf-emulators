using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Game.Protocol;

namespace DNF115CN.Game.SpecialDungeons;

public sealed class WhiteCloudProgress
{
	public sealed record Checkpoint(string RulesHash, int Difficulty, int Members, PvfWhiteCloudCatalog.Squadron[] Squadrons, int Gauge, uint[] Defeated);

	private readonly PvfWhiteCloudCatalog rules;

	private readonly PvfWhiteCloudCatalog.Squadron[] squadrons;

	private readonly HashSet<uint> defeated = new HashSet<uint>();

	public int Difficulty { get; }

	public int Members { get; }

	public int Gauge { get; private set; }

	public IReadOnlyList<PvfWhiteCloudCatalog.Squadron> Squadrons => squadrons.ToArray();

	public IReadOnlySet<uint> Defeated => defeated.ToHashSet();

	public bool BossDefeated => defeated.Any((uint c) => rules.Find(c)?.Grade == "boss");

	public bool ReinforcementsDefeated => squadrons.Where((PvfWhiteCloudCatalog.Squadron s) => s.Reinforcement).All((PvfWhiteCloudCatalog.Squadron s) => defeated.Contains(s.Monster));

	public int Ceiling => rules.Difficulties[Difficulty].MaximumGauge - squadrons.Where((PvfWhiteCloudCatalog.Squadron s) => s.Reinforcement && !defeated.Contains(s.Monster)).Sum((PvfWhiteCloudCatalog.Squadron s) => rules.Find(s.Monster).Difficulties[Difficulty].Scores[Members]);

	public WhiteCloudProgress(PvfWhiteCloudCatalog rules, int difficulty, int members, Random random)
		: this(rules, difficulty, members, rules.CreateSquadrons(difficulty, random))
	{
	}

	private WhiteCloudProgress(PvfWhiteCloudCatalog rules, int difficulty, int members, PvfWhiteCloudCatalog.Squadron[] squadrons)
	{
		bool flag = !rules.Difficulties.ContainsKey(difficulty);
		if (!flag)
		{
			flag = ((members < 1 || members > 4) ? true : false);
		}
		if (flag)
		{
			throw Bad("difficulty/members");
		}
		this.rules = rules;
		Difficulty = difficulty;
		Members = members;
		this.squadrons = squadrons.ToArray();
	}

	public bool CanEnter(PvfSeonDungeon.Cell cell)
	{
		if (!BossDefeated && rules.Common.Maps.Any((PvfSeonDungeon.Map m) => m.Cell == cell))
		{
			return rules.Monsters.Where((PvfWhiteCloudCatalog.Monster m) => m.Cell == cell).All((PvfWhiteCloudCatalog.Monster m) => Gauge >= m.Difficulties[Difficulty].RequiredGauge && (m.Grade != "named" || (object)m.Intrusion != null || squadrons.Any((PvfWhiteCloudCatalog.Squadron s) => m.Codes.Contains(s.Monster) && Gauge >= s.Gauge)) && (m.Grade != "boss" || ReinforcementsDefeated));
		}
		return false;
	}

	public bool Kill(uint monster, PvfSeonDungeon.Cell cell)
	{
		checked
		{
			if (CanEnter(cell) && !defeated.Contains(monster))
			{
				PvfWhiteCloudCatalog.Monster monster2 = rules.Find(monster);
				if ((object)monster2 != null && !(monster2.Grade == "normal") && !(monster2.Cell != cell))
				{
					defeated.Add(monster);
					Gauge = (int)Math.Min(Ceiling, unchecked((long)Gauge) + unchecked((long)monster2.Difficulties[Difficulty].Scores[Members]));
					return true;
				}
			}
			return false;
		}
	}

	public bool Report(PvfSeonDungeon.Cell cell, IReadOnlyList<(uint Monster, uint Count)> counts)
	{
		if (BossDefeated || cell != rules.Center || counts.Count == 0 || counts.Select(((uint Monster, uint Count) r) => r.Monster).Distinct().Count() != counts.Count)
		{
			return false;
		}
		long num = 0L;
		foreach (var count in counts)
		{
			if (count.Count != 0)
			{
				PvfWhiteCloudCatalog.Monster monster = rules.Find(count.Monster);
				if ((object)monster != null && monster.Grade == "normal")
				{
					num = checked(num + count.Count * monster.Difficulties[Difficulty].Scores[Members]);
					continue;
				}
			}
			return false;
		}
		if (num <= 0 || num > rules.Difficulties[Difficulty].MaximumGauge)
		{
			return false;
		}
		Gauge = (int)Math.Min(Ceiling, Gauge + num);
		return true;
	}

	public Checkpoint Capture()
	{
		return new Checkpoint(rules.Fingerprint, Difficulty, Members, squadrons.ToArray(), Gauge, defeated.Order().ToArray());
	}

	public static WhiteCloudProgress Restore(PvfWhiteCloudCatalog rules, Checkpoint s)
	{
		WhiteCloudProgress whiteCloudProgress = new WhiteCloudProgress(rules, s.Difficulty, s.Members, s.Squadrons);
		PvfWhiteCloudCatalog.Stage[] slots = rules.Difficulties[s.Difficulty].Stages.Where(delegate(PvfWhiteCloudCatalog.Stage t)
		{
			string kind = t.Kind;
			return (kind == "default" || kind == "unlock") ? true : false;
		}).ToArray();
		if (s.RulesHash != rules.Fingerprint || s.Squadrons.Length != slots.Length || s.Squadrons.Select((PvfWhiteCloudCatalog.Squadron r) => r.Monster).Distinct().Count() != s.Squadrons.Length || s.Squadrons.Where(delegate(PvfWhiteCloudCatalog.Squadron r, int i)
		{
			if (r.Gauge == slots[i].Gauge && r.Reinforcement == (slots[i].Kind == "unlock"))
			{
				PvfWhiteCloudCatalog.Monster monster = rules.Find(r.Monster);
				return (object)monster == null || !(monster.Grade == "named") || (object)monster.Intrusion != null;
			}
			return true;
		}).Any() || s.Defeated.Distinct().Count() != s.Defeated.Length || s.Defeated.Any(delegate(uint c)
		{
			PvfWhiteCloudCatalog.Monster monster = rules.Find(c);
			return (object)monster == null || monster.Grade == "normal" || (monster.Grade == "named" && (object)monster.Intrusion == null && !s.Squadrons.Any((PvfWhiteCloudCatalog.Squadron q) => q.Monster == c));
		}))
		{
			throw Bad("checkpoint roster");
		}
		whiteCloudProgress.defeated.UnionWith(s.Defeated);
		whiteCloudProgress.Gauge = s.Gauge;
		if (s.Gauge < 0 || s.Gauge > whiteCloudProgress.Ceiling || s.Defeated.Any((uint c) => s.Gauge < rules.Find(c).Difficulties[s.Difficulty].RequiredGauge || s.Squadrons.Any((PvfWhiteCloudCatalog.Squadron q) => q.Monster == c && s.Gauge < q.Gauge)) || (whiteCloudProgress.BossDefeated && (s.Gauge != rules.Difficulties[s.Difficulty].MaximumGauge || !whiteCloudProgress.ReinforcementsDefeated)))
		{
			throw Bad("checkpoint progress");
		}
		return whiteCloudProgress;
	}

	private static InvalidDataException Bad(string name)
	{
		return new InvalidDataException("Invalid White Cloud progress: " + name);
	}
}
