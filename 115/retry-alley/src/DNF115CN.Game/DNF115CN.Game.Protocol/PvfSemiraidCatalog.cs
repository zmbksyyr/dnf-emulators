using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfSemiraidCatalog
{
	public enum Family
	{
		EvildomWar,
		Exile
	}

	public sealed record Area(int Town, int Index, int X, int Y);

	public sealed record Dungeon(int Id, int Type);

	public sealed record Mode(int Id, int Level, int PartyMemberCount, int Seconds, int Fatigue, int DailyLimit, int WeeklyLimit, int BossRewardLimit, int CounterDungeon, Area Recruit, Area Waiting, Dungeon[] Dungeons, int HiddenDungeon, int HiddenChance, int[] RewardGroups);

	public sealed record Reward(int Slot, int Kind, int Item, int Count, int Weight);

	public sealed record ActiveBuff(string Symbol, int MaximumGauge, int MaximumCount, int StartGauge, int DecreaseDelay, int Duration, int Cooldown, bool EnableDeadCondition, int[] PassiveObjects);

	public const string EvildomPath = "etc/semiraid/evildomwar/evildomwar.etc";

	public const string ExilePath = "etc/semiraid/mtrangeofexile/mtrangeofexile.cos";

	public Family Kind { get; }

	public string Fingerprint { get; }

	public FrozenDictionary<int, Mode> Modes { get; }

	public FrozenDictionary<int, Reward[]> RewardGroups { get; }

	public int MovieSeconds { get; }

	public int DisconnectSeconds { get; }

	public int RetryItem { get; }

	public int ReturnSeconds { get; }

	public int LastBoss { get; }

	public int SwordBuff { get; }

	public int ShieldBuff { get; }

	public int ChallengeSwordBuff { get; }

	public int ChallengeShieldBuff { get; }

	public ActiveBuff? Buff { get; }

	public IEnumerable<int> Dungeons => Modes.Values.SelectMany((Mode m) => m.Dungeons.Select((Dungeon d) => d.Id).Concat((m.HiddenDungeon <= 0) ? ((IEnumerable<int>)Array.Empty<int>()) : ((IEnumerable<int>)new int[1] { m.HiddenDungeon }))).Distinct();

	public PvfSemiraidCatalog(Family family, IReadOnlyList<PvfToken> tokens)
	{
		Kind = family;
		if (!Enum.IsDefined(family))
		{
			throw Bad("family");
		}
		MovieSeconds = Number(tokens, "movie time");
		DisconnectSeconds = Number(tokens, "disconnect wait time");
		RetryItem = Number(tokens, "disconnect retry item");
		if (MovieSeconds <= 0 || DisconnectSeconds <= 0 || RetryItem <= 0)
		{
			throw Bad("lifecycle");
		}
		Dictionary<int, Reward[]> groups = new Dictionary<int, Reward[]>();
		Dictionary<int, Mode> dictionary;
		if (family == Family.EvildomWar)
		{
			foreach (IReadOnlyList<PvfToken> item in PvfSpecialFields.Blocks(tokens, "reward group items"))
			{
				int[] array = Numbers(item);
				if (array.Length < 6 || (array.Length - 1) % 5 != 0)
				{
					throw Bad("reward group");
				}
				Reward[] array2 = (from r in array.Skip(1).Chunk(5)
					select new Reward(r[0], r[1], r[2], r[3], r[4])).ToArray();
				if (array[0] < 0 || !groups.TryAdd(array[0], array2) || array2.Any(delegate(Reward r)
				{
					bool flag2 = r.Slot < 0;
					if (!flag2)
					{
						int kind = r.Kind;
						bool flag3 = ((kind < 0 || kind > 1) ? true : false);
						flag2 = flag3;
					}
					return flag2 || r.Weight < 0 || ((r.Item <= 0) ? (r.Item != -1 || r.Count != 0) : (r.Count <= 0));
				}) || (from r in array2
					group r by r.Slot).Any((IGrouping<int, Reward> g) => ((IEnumerable<Reward>)g).Sum((Func<Reward, long>)((Reward r) => r.Weight)) <= 0))
				{
					throw Bad("reward choices");
				}
			}
			Dictionary<int, int[]> rewards = PvfSpecialFields.Blocks(tokens, "reward data list").Select(Numbers).ToDictionary((int[] r) => r[0], (int[] r) => r.Skip(1).ToArray());
			Dictionary<int, int> levels = Rows(tokens, "limit level", 2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
			Dictionary<int, int> members = Rows(tokens, "party member count", 2).ToDictionary((int[] r) => r[0], (int[] r) => r[1]);
			Dictionary<int, int[]> hidden = Rows(tokens, "hidden dungeon", 3).ToDictionary((int[] r) => r[0]);
			dictionary = (from r in Rows(tokens, "dungeon list", 3)
				group r by r[0]).ToDictionary((IGrouping<int, int[]> g) => g.Key, (IGrouping<int, int[]> g) => new Mode(g.Key, levels[g.Key], members[g.Key], Number(tokens, "limit time"), Number(tokens, "need fatigue"), Number(tokens, "limit daily enter count"), Number(tokens, "limit weekly enter count"), 0, Number(tokens, "incount dungeon index"), ReadArea(tokens, "recruiting area"), ReadArea(tokens, "waiting area"), g.Select((int[] r) => new Dungeon(r[2], r[1])).ToArray(), hidden[g.Key][1], hidden[g.Key][2], rewards[g.Key]));
			if (groups.Count == 0 || dictionary.Values.Any(delegate(Mode m)
			{
				bool flag2 = m.Dungeons.Count((Dungeon d) => d.Type == 0) != 4 || m.Dungeons.Count((Dungeon d) => d.Type == 1) != 1 || m.HiddenDungeon <= 0 || m.Dungeons.Any((Dungeon d) => d.Id == m.HiddenDungeon);
				if (!flag2)
				{
					int hiddenChance = m.HiddenChance;
					bool flag3 = ((hiddenChance < 0 || hiddenChance > 10000) ? true : false);
					flag2 = flag3;
				}
				return flag2 || m.RewardGroups.Length == 0 || m.RewardGroups.Distinct().Count() != m.RewardGroups.Length || m.RewardGroups.Any((int g) => !groups.ContainsKey(g));
			}))
			{
				throw Bad("Evildom mode");
			}
			SwordBuff = Number(tokens, "sword dungeon buff rate");
			ShieldBuff = Number(tokens, "shield dungeon buff rate");
			ChallengeSwordBuff = Number(tokens, "challenge sword dungeon buff rate");
			ChallengeShieldBuff = Number(tokens, "challenge shield dungeon buff rate");
		}
		else
		{
			dictionary = (from b in PvfSpecialFields.Blocks(PvfSpecialFields.Blocks(tokens, "dungeon table").Single(), "dungeon")
				select new Mode(Number(b, "type"), Number(b, "limit level"), Number(b, "party member count"), Number(b, "play time"), Number(b, "need fatigue"), Number(b, "limit daily enter count"), Number(b, "limit weekly enter count"), Number(b, "limit weekly boss reward count"), Number(b, "incount dungeon index"), ReadArea(b, "recruiting area"), ReadArea(b, "waiting area"), (from r in Rows(b, "list", 2)
					select new Dungeon(r[1], r[0])).ToArray(), 0, 0, Array.Empty<int>())).ToDictionary((Mode m) => m.Id);
			if (dictionary.Values.Any((Mode m) => m.Dungeons.Count((Dungeon d) => d.Type == 0) != 3 || m.Dungeons.Count((Dungeon d) => d.Type == 1) != 1 || m.Dungeons.Count((Dungeon d) => d.Type == 2) != 1 || m.BossRewardLimit <= 0))
			{
				throw Bad("Exile mode");
			}
			ReturnSeconds = Number(tokens, "return to village time");
			LastBoss = Number(tokens, "last boss index");
			SwordBuff = Number(tokens, "sub dungeon active buff rate");
			ShieldBuff = Number(tokens, "sub dungeon passive buff rate");
			IReadOnlyList<PvfToken> readOnlyList = PvfSpecialFields.Blocks(tokens, "active buff").Single();
			int num = Number(readOnlyList, "enable dead condition");
			Buff = new ActiveBuff(PvfSpecialFields.Text(readOnlyList, "symbol"), Number(readOnlyList, "max gauge"), Number(readOnlyList, "max count"), Number(readOnlyList, "start gauge"), Number(readOnlyList, "decrese delay"), Number(readOnlyList, "duration"), Number(readOnlyList, "cooltime"), num == 1, PvfSpecialFields.Integers(readOnlyList, "passive index"));
			bool flag = LastBoss <= 0 || ReturnSeconds < 0 || Buff.MaximumGauge <= 0 || Buff.MaximumCount <= 0 || Buff.StartGauge < 0 || Buff.StartGauge > Buff.MaximumGauge || Buff.DecreaseDelay <= 0 || Buff.Duration <= 0 || Buff.Cooldown < 0;
			if (!flag)
			{
				flag = ((num < 0 || num > 1) ? true : false);
			}
			if (flag || Buff.PassiveObjects.Length == 0 || Buff.PassiveObjects.Any((int p) => p <= 0))
			{
				throw Bad("Exile buff");
			}
		}
		if (dictionary.Count == 0 || dictionary.Values.Any(delegate(Mode m)
		{
			int id = m.Id;
			bool flag2 = ((id < 0 || id > 255) ? true : false);
			bool flag3 = flag2 || m.Level <= 0;
			if (!flag3)
			{
				int partyMemberCount = m.PartyMemberCount;
				bool flag4 = ((partyMemberCount < 1 || partyMemberCount > 4) ? true : false);
				flag3 = flag4;
			}
			return flag3 || m.Seconds <= 0 || m.Fatigue < 0 || m.DailyLimit <= 0 || m.WeeklyLimit <= 0 || m.CounterDungeon <= 0 || m.Dungeons.Length != 5 || m.Dungeons.Any((Dungeon d) => d.Id <= 0) || m.Dungeons.Select((Dungeon d) => d.Id).Distinct().Count() != 5;
		}) || SwordBuff < 0 || ShieldBuff < 0 || ChallengeSwordBuff < 0 || ChallengeShieldBuff < 0)
		{
			throw Bad("directory");
		}
		Modes = dictionary.ToFrozenDictionary();
		RewardGroups = groups.ToFrozenDictionary();
		Fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
		{
			family = family,
			tokens = tokens.Select((PvfToken t) => new { t.Kind, t.Bits, t.Text })
		}))).ToLowerInvariant();
	}

	private static int Number(IReadOnlyList<PvfToken> t, string name)
	{
		return PvfSpecialFields.Integer(t, name);
	}

	private static int[] Numbers(IReadOnlyList<PvfToken> t)
	{
		if (!t.All((PvfToken v) => v.IsInteger))
		{
			throw Bad("non-numeric row");
		}
		return t.Select((PvfToken v) => v.Bits).ToArray();
	}

	private static int[][] Rows(IReadOnlyList<PvfToken> t, string name, int width)
	{
		int[] array = PvfSpecialFields.Integers(t, name);
		if (array.Length == 0 || array.Length % width != 0)
		{
			throw Bad(name);
		}
		return array.Chunk(width).ToArray();
	}

	private static Area ReadArea(IReadOnlyList<PvfToken> t, string name)
	{
		int[] array = Rows(t, name, 4).Single();
		if (array[0] <= 0 || !array.Skip(1).All((int n) => n >= 0))
		{
			throw Bad(name);
		}
		return new Area(array[0], array[1], array[2], array[3]);
	}

	private static InvalidDataException Bad(string name)
	{
		return new InvalidDataException("Invalid current semi-raid " + name);
	}
}
