using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>302 破浪者 / 2698 女蓝拳使者：<c>NewCharacterPassEvent.evt</c>（国服新角色通行券，40 级）。</summary>
/// <remarks>
/// <para><b>PVF 取证</b>（<c>list/event.lst</c> → 路径；两份文件同构，实测 cell 宽度一致）：</para>
/// <list type="bullet">
/// <item>802 → <c>live/else/chn/2026/0611_newcharacterpass/breaker/newcharacterpassevent.evt</c>（9 638 B）</item>
/// <item>2698 → <c>live/else/chn/2026/0611_newcharacterpass/atinfighter/newcharacterpassevent.evt</c>（9 654 B）</item>
/// <item><c>[control panel]</c>：3 格，第 1 格空、后两格是活动期。实测 802 =
/// <c>2026-05-18 06:00:00 .. 2026-08-06 06:00:00</c>（已过期；本地按 GM <c>on</c> 永久化处理）。</item>
/// <item><c>[pass level info]</c>：单行 80 格 = 40 组 (等级, 经验)。实测 <c>1 0 / 2 500 / … / 40 19500</c>，
/// 每级 +500。**语义缺口**：PVF 没说这列是「升到该级所需累计」还是「该级升下一级的增量」；
/// 因为等距线性，两种解释给出的等级门槛完全相同（到 N 级 = 500×(N−1)），故不构成猜测。</item>
/// <item><c>[reward table]</c>：单行 **560 格 = 80 组 × 7 格** =
/// (档位标记, 等级, 物品, 数量, 等级副本, 邮件标题码, 邮件正文码)。实测前 40 组档位标记 0、后 40 组 1
/// （=免费档/付费档两档，各 40 级），且第 5 格恒等于第 2 格 —— 三条都当硬不变量断言。</item>
/// <item><c>[daily random mission]</c>：4 格一组 (id, 名称, 目标, 经验)，名称是 quoted string。
/// <c>[weekly fixed mission]</c> / <c>[weekly random mission]</c>：5 格一组 (id, 名称, 目标, 经验, 标记)。</item>
/// <item><c>[pass item index]</c>：3 格 <c>490719450 490719450 0</c>。第 3 格是 0，「两格同值 + 一个 0」的
/// 三格语义**没有证据**；按「第一格是通行券道具本身」这一结构口径取它当 <see cref="PvfPassEvent.Certificate"/>
/// （与 PassEventSystem 族 <c>[certificate index]</c> 同名同事），并在 <c>Cn115PassActivities</c> 里用
/// <c>CertificateInferred</c> 标出来源，GM 可关。</item>
/// <item><c>[top reward List]</c> 8 件、<c>[reward beryl info]</c> (物品 + 两个邮件码)、
/// <c>[reward beryl max count]</c> 100000、<c>[reward beryl prob]</c> 4 组 (概率, 档位) —— 只做取证记录，
/// 因为「概率 → 档位」的抽取规则没有证据。</item>
/// </list>
/// </remarks>
internal sealed record Cn115NewCharacterPass
{
	internal required int Event { get; init; }

	internal required string Path { get; init; }

	internal required DateTimeOffset Start { get; init; }

	internal required DateTimeOffset End { get; init; }

	internal required int GrowType { get; init; }

	internal required int GrowGrowth { get; init; }

	internal required int VariousBuffIndex { get; init; }

	internal required int GrowMinimumLevel { get; init; }

	internal required int ReselectableLevel { get; init; }

	internal required int LevelCap { get; init; }

	internal required int[] LevelExperience { get; init; }

	internal required (int Flag, int Level, uint Item, uint Count, string MailTitle, string MailText)[] Rewards { get; init; }

	internal required (int Id, string Name, int Goal, int Exp)[] DailyMissions { get; init; }

	internal required (int Id, string Name, int Goal, int Exp, int Flag)[] WeeklyMissions { get; init; }

	internal required uint[] TopRewards { get; init; }

	internal required uint BerylItem { get; init; }

	internal required int BerylMaximum { get; init; }

	internal required (int Probability, int Grade)[] BerylProbability { get; init; }

	internal required uint[] PassItemIndex { get; init; }

	internal required uint[] PreviewEquipment { get; init; }

	internal required string PassWindowXui { get; init; }

	internal string Edition => "cn115-ncpass-" + Event.ToString(CultureInfo.InvariantCulture) + "@" + Start.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

	internal static Cn115NewCharacterPass Parse(int eventId, string path, IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<Cn115PassTokenSections.Section> roots = Cn115PassTokenSections.Read(tokens);

		string[] panel = Cn115PassTokenSections.Single(roots, "control panel");
		if (panel.Length < 3)
		{
			throw Cn115PassTokenSections.Bad($"[control panel] needs 3 cells, got {panel.Length}");
		}
		DateTimeOffset start = Cn115PassTokenSections.Date(panel, panel.Length - 2, "[control panel] start");
		DateTimeOffset end = Cn115PassTokenSections.Date(panel, panel.Length - 1, "[control panel] end");
		if (end <= start)
		{
			throw Cn115PassTokenSections.Bad("[control panel] is not a positive window");
		}

		string[] growType = Cn115PassTokenSections.Single(roots, "grow type");
		if (growType.Length != 2)
		{
			throw Cn115PassTokenSections.Bad("[grow type] must be 2 cells");
		}
		string[] passLevel = Cn115PassTokenSections.Single(roots, "pass level info");
		IReadOnlyList<string[]> levelPairs = Cn115PassTokenSections.Chunk(passLevel, 2, "[pass level info]");
		if (levelPairs.Count < 2)
		{
			throw Cn115PassTokenSections.Bad("[pass level info] needs at least 2 levels");
		}
		int cap = levelPairs.Count;
		int[] deltas = new int[cap];
		for (int i = 0; i < cap; i++)
		{
			int level = Cn115PassTokenSections.Int(levelPairs[i], 0, "[pass level info] level");
			int experience = Cn115PassTokenSections.Int(levelPairs[i], 1, "[pass level info] experience");
			if (level != i + 1)
			{
				throw Cn115PassTokenSections.Bad($"[pass level info] level {level} is out of order at #{i + 1}");
			}
			if (experience < 0)
			{
				throw Cn115PassTokenSections.Bad("[pass level info] has a negative experience");
			}
			if (i > 0)
			{
				// 第 0 格实测为 0（=1 级门槛），其后每级递增；框架要的是「升下一级所需」，
				// 所以取相邻两级差值，并把末级置 0（满级不再需要经验）。
				if (experience < Cn115PassTokenSections.Int(levelPairs[i - 1], 1, "[pass level info] previous experience"))
				{
					throw Cn115PassTokenSections.Bad("[pass level info] experience is not monotonic");
				}
				deltas[i - 1] = experience - Cn115PassTokenSections.Int(levelPairs[i - 1], 1, "[pass level info] previous experience");
			}
			else if (experience != 0)
			{
				throw Cn115PassTokenSections.Bad("[pass level info] first level must start at 0 experience");
			}
		}
		deltas[cap - 1] = 0;
		if (deltas.Take(cap - 1).Any(value => value <= 0))
		{
			throw Cn115PassTokenSections.Bad("[pass level info] has a non-positive step");
		}

		string[] table = Cn115PassTokenSections.Single(roots, "reward table");
		IReadOnlyList<string[]> rewardRows = Cn115PassTokenSections.Chunk(table, 7, "[reward table]");
		List<(int, int, uint, uint, string, string)> rewards = new List<(int, int, uint, uint, string, string)>();
		HashSet<(int, int)> seen = new HashSet<(int, int)>();
		foreach (string[] row in rewardRows)
		{
			int flag = Cn115PassTokenSections.Int(row, 0, "[reward table] flag");
			int level = Cn115PassTokenSections.Int(row, 1, "[reward table] level");
			uint item = Cn115PassTokenSections.UInt(row, 2, "[reward table] item");
			uint count = Cn115PassTokenSections.UInt(row, 3, "[reward table] count");
			int mirror = Cn115PassTokenSections.Int(row, 4, "[reward table] level mirror");
			if (level < 1 || level > cap || (flag != 0 && flag != 1) || item == 0 || count == 0)
			{
				throw Cn115PassTokenSections.Bad($"[reward table] row for level {level} is out of range or empty");
			}
			if (mirror != level)
			{
				// 实测第 5 格恒等于等级；不等说明版式变了，宁可拒也不猜。
				throw Cn115PassTokenSections.Bad($"[reward table] level mirror {mirror} != level {level}");
			}
			if (!seen.Add((level, flag)))
			{
				throw Cn115PassTokenSections.Bad($"[reward table] duplicate reward level {level} tier {flag}");
			}
			rewards.Add((flag, level, item, count, Cn115PassTokenSections.Text(row, 5, "[reward table] mail title"), Cn115PassTokenSections.Text(row, 6, "[reward table] mail text")));
		}
		// 实测 80 组 = 2 档 × 40 级（前 40 组档位标记 0，后 40 组 1），每档每级各一条。
		if (rewards.Count != cap * 2)
		{
			throw Cn115PassTokenSections.Bad($"[reward table] has {rewards.Count} rows for {cap} levels × 2 tiers");
		}
		for (int level = 1; level <= cap; level++)
		{
			if (!seen.Contains((level, 0)) || !seen.Contains((level, 1)))
			{
				throw Cn115PassTokenSections.Bad($"[reward table] level {level} is missing a tier");
			}
		}

		List<(int, string, int, int)> daily = new List<(int, string, int, int)>();
		foreach (string[] row in Cn115PassTokenSections.Chunk(Cn115PassTokenSections.Single(roots, "daily random mission"), 4, "[daily random mission]"))
		{
			daily.Add((Cn115PassTokenSections.Int(row, 0, "[daily random mission] id"), Cn115PassTokenSections.Text(row, 1, "[daily random mission] name"), Cn115PassTokenSections.Int(row, 2, "[daily random mission] goal"), Cn115PassTokenSections.Int(row, 3, "[daily random mission] experience")));
		}
		if (daily.Count == 0 || daily.Any(row => row.Item1 <= 0 || row.Item3 <= 0 || row.Item4 <= 0))
		{
			throw Cn115PassTokenSections.Bad("[daily random mission] is empty or has a non-positive id/goal/experience");
		}

		List<(int, string, int, int, int)> weekly = new List<(int, string, int, int, int)>();
		foreach (string sectionName in new[] { "weekly fixed mission", "weekly random mission" })
		{
			string[]? cells = Cn115PassTokenSections.Optional(roots, sectionName);
			if (cells == null)
			{
				continue;
			}
			foreach (string[] row in Cn115PassTokenSections.Chunk(cells, 5, "[" + sectionName + "]"))
			{
				int flag = Cn115PassTokenSections.Int(row, 4, "[" + sectionName + "] flag");
				if (flag != 0 && flag != 1)
				{
					throw Cn115PassTokenSections.Bad($"[{sectionName}] flag {flag} is not 0/1");
				}
				weekly.Add((Cn115PassTokenSections.Int(row, 0, "[" + sectionName + "] id"), Cn115PassTokenSections.Text(row, 1, "[" + sectionName + "] name"), Cn115PassTokenSections.Int(row, 2, "[" + sectionName + "] goal"), Cn115PassTokenSections.Int(row, 3, "[" + sectionName + "] experience"), flag));
			}
		}

		uint[] top = Cn115PassTokenSections.Single(roots, "top reward List").Select(cell => uint.Parse(cell, CultureInfo.InvariantCulture)).ToArray();
		string[] beryl = Cn115PassTokenSections.Single(roots, "reward beryl info");
		if (beryl.Length != 3)
		{
			throw Cn115PassTokenSections.Bad("[reward beryl info] must be 3 cells");
		}
		int berylMaximum = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "reward beryl max count"), 0, "[reward beryl max count]");
		(int, int)[] berylProbability = Cn115PassTokenSections.Chunk(Cn115PassTokenSections.Single(roots, "reward beryl prob"), 2, "[reward beryl prob]")
			.Select(row => (Cn115PassTokenSections.Int(row, 0, "[reward beryl prob] probability"), Cn115PassTokenSections.Int(row, 1, "[reward beryl prob] grade")))
			.ToArray();
		if (berylMaximum <= 0 || berylProbability.Length == 0)
		{
			throw Cn115PassTokenSections.Bad("[reward beryl max count]/[reward beryl prob] are empty");
		}

		return new Cn115NewCharacterPass
		{
			Event = eventId,
			Path = path,
			Start = start,
			End = end,
			GrowType = Cn115PassTokenSections.Int(growType, 0, "[grow type]"),
			GrowGrowth = Cn115PassTokenSections.Int(growType, 1, "[grow type] growth"),
			VariousBuffIndex = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "various buff index"), 0, "[various buff index]"),
			GrowMinimumLevel = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "grow min level"), 0, "[grow min level]"),
			ReselectableLevel = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "reselectable pass level"), 0, "[reselectable pass level]"),
			LevelCap = cap,
			LevelExperience = deltas,
			Rewards = rewards.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4, row.Item5, row.Item6)).ToArray(),
			DailyMissions = daily.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4)).ToArray(),
			WeeklyMissions = weekly.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4, row.Item5)).ToArray(),
			TopRewards = top,
			BerylItem = Cn115PassTokenSections.UInt(beryl, 0, "[reward beryl info] item"),
			BerylMaximum = berylMaximum,
			BerylProbability = berylProbability,
			PassItemIndex = Cn115PassTokenSections.Single(roots, "pass item index").Select(cell => uint.Parse(cell, CultureInfo.InvariantCulture)).ToArray(),
			PreviewEquipment = Cn115PassTokenSections.Single(roots, "preview equip").Select(cell => uint.Parse(cell, CultureInfo.InvariantCulture)).ToArray(),
			PassWindowXui = Cn115PassTokenSections.Text(Cn115PassTokenSections.Single(roots, "pass window xui path"), 0, "[pass window xui path]"),
		};
	}

	/// <summary>投影成框架通用的 <see cref="PvfPassEvent"/>（等级/经验/两档奖励/任务/台账全部复用）。</summary>
	internal PvfPassEvent ToPassEvent(string title)
	{
		PvfPassEvent.Mission[] missions = DailyMissions
			.Select(row => new PvfPassEvent.Mission(row.Id, row.Goal, row.Exp, row.Id, row.Name, Weekly: false))
			.Concat(WeeklyMissions.Select(row => new PvfPassEvent.Mission(row.Id + 1000, row.Goal, row.Exp, row.Id + 1000, row.Name, Weekly: true)))
			.ToArray();
		int[] dailySchedule = DailyMissions.Select(row => row.Id).Take(PvfPassEvent.DailySlots).ToArray();
		int[] repeatSchedule = WeeklyMissions.Select(row => row.Id + 1000).Take(PvfPassEvent.RepeatSlots).ToArray();
		return new PvfPassEvent(
			Event,
			Edition,
			Start,
			End,
			missions,
			dailySchedule,
			repeatSchedule,
			Array.Empty<int>(),
			Array.Empty<int>(),
			LevelExperience,
			Rewards.Select(row => new PvfPassEvent.Reward(row.Level, row.Flag, row.Item, row.Count)).ToArray(),
			// 结构性推断（见类注释 [pass item index]）：取第一格当证书；GM 侧可关闭付费档。
			PassItemIndex.Length > 0 ? PassItemIndex[0] : 0u,
			title,
			string.Empty,
			string.Empty);
	}
}

/// <summary>2966 艾娜的奇迹加速特训营：<c>BoostUpPass.etc</c>（20 级、两档奖励、证书 490720095）。</summary>
/// <remarks>
/// <para><b>PVF 取证</b>：<c>list/event.lst</c> 2966 → <c>live/else/chn/2026/0910_boostuppass/boostuppass.etc</c>（本 PVF 5 079 B，
/// 比 <see cref="Cn115BoostUpPass"/> 类注释里记录的 0910 版 2 175 B 更大 ⇒ 是更新的版本，但仍满足同一套段版式）。实测：</para>
/// <list type="bullet">
/// <item><c>[event period]</c> <c>2026-08-11 06:00:00 .. 2026-11-12 05:59:59</c>（今天 2026-10-27 在期内）。</item>
/// <item><c>[certificate index]</c> 490720095；<c>[certificate ipg num]</c> 106974；<c>[purchase reward]</c> 490720096 ×1。</item>
/// <item><c>[level reward]</c> 20 行 × 7 格 = (等级, 0, 物品A, 数量A, 1, 物品B, 数量B) ⇒ 一档 A / 一档 B。
/// 哪一档要证书<b>没有证据</b>：本类把 A 记为 Tier 0、B 记为 Tier 1，付费判定留给调用方（同 <see cref="Cn115BoostUpPass"/> 的 A/B 口径）。</item>
/// <item><c>[exp table]</c> 40 格 = 20 组 (等级, 经验)，末项 0 ⇒ 满级 20、总经验 1 900。</item>
/// <item><c>[mission]</c> 每行 (名称, 经验, 目标数, 目标…)：<c>Clear Dungeon 1 1 100004307</c>、
/// <c>Clear Dungeon 5 4 …</c>、<c>Clear Joongcheon Higher Dungeon 50 0</c>、<c>Clear Legion Dungeon 75 2 106 107</c>、
/// <c>Clear Raid 100 4 12 13 14 15</c>。目标 id 是副本 id，<b>没有任务 id 列</b> ⇒ 用序号当 id。</item>
/// <item><c>[login reward]</c> 10 格 = 2 组 (标记, 物品, 数量, 码, 码)；<c>[level reward postal info]</c> 4 格。</item>
/// <item><c>[raid extra reward]</c> 84 格 = 14 组 × 6；<c>[semi raid extra reward]</c> 45 格 = 9 组 × 5；
/// <c>[various buff index]</c> 1515。</item>
/// </list>
/// </remarks>
internal sealed record Cn115BoostUpPassActivity
{
	internal required int Event { get; init; }

	internal required string Path { get; init; }

	internal required DateTimeOffset Start { get; init; }

	internal required DateTimeOffset End { get; init; }

	internal required uint CertificateItem { get; init; }

	internal required int CertificateIpg { get; init; }

	internal required (uint Item, uint Count) PurchaseReward { get; init; }

	internal required int LevelCap { get; init; }

	internal required int[] LevelExperience { get; init; }

	internal required (int Level, int Slot, uint Item, uint Count)[] Rewards { get; init; }

	internal required (string Name, int Points, int[] Targets)[] Missions { get; init; }

	internal required (int Flag, uint Item, uint Count, string FirstMail, string SecondMail)[] LoginRewards { get; init; }

	internal required int? VariousBuffIndex { get; init; }

	internal required int RaidExtraGroups { get; init; }

	internal required int SemiRaidExtraGroups { get; init; }

	internal string Edition => "cn115-boostuppass-" + Event.ToString(CultureInfo.InvariantCulture) + "@" + Start.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

	internal static Cn115BoostUpPassActivity Parse(int eventId, string path, IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<Cn115PassTokenSections.Section> roots = Cn115PassTokenSections.Read(tokens);

		string[] period = Cn115PassTokenSections.Single(roots, "event period");
		if (period.Length != 2)
		{
			throw Cn115PassTokenSections.Bad("[event period] must be 2 cells");
		}
		DateTimeOffset start = Cn115PassTokenSections.Date(period, 0, "[event period] start");
		DateTimeOffset end = Cn115PassTokenSections.Date(period, 1, "[event period] end");
		if (end <= start)
		{
			throw Cn115PassTokenSections.Bad("[event period] is not a positive window");
		}

		int certificate = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "certificate index"), 0, "[certificate index]");
		int ipg = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "certificate ipg num"), 0, "[certificate ipg num]");
		if (certificate <= 0 || ipg <= 0)
		{
			throw Cn115PassTokenSections.Bad("[certificate index]/[certificate ipg num] must be positive");
		}
		string[] purchase = Cn115PassTokenSections.Single(roots, "purchase reward");
		if (purchase.Length != 2)
		{
			throw Cn115PassTokenSections.Bad("[purchase reward] must be 2 cells");
		}

		string[] exp = Cn115PassTokenSections.Single(roots, "exp table");
		IReadOnlyList<string[]> pairs = Cn115PassTokenSections.Chunk(exp, 2, "[exp table]");
		int[] deltas = new int[pairs.Count];
		for (int i = 0; i < pairs.Count; i++)
		{
			int level = Cn115PassTokenSections.Int(pairs[i], 0, "[exp table] level");
			int experience = Cn115PassTokenSections.Int(pairs[i], 1, "[exp table] experience");
			if (level != i + 1)
			{
				throw Cn115PassTokenSections.Bad($"[exp table] level {level} is out of order at #{i + 1}");
			}
			if (i == pairs.Count - 1)
			{
				if (experience != 0)
				{
					throw Cn115PassTokenSections.Bad("[exp table] does not terminate with 0");
				}
				deltas[i] = 0;
			}
			else
			{
				if (experience <= 0)
				{
					throw Cn115PassTokenSections.Bad("[exp table] has a non-positive step");
				}
				deltas[i] = experience;
			}
		}
		int cap = pairs.Count;

		List<(int, int, uint, uint)> rewards = new List<(int, int, uint, uint)>();
		HashSet<(int, int)> seen = new HashSet<(int, int)>();
		foreach (string[] row in Cn115PassTokenSections.Rows(roots, "level reward"))
		{
			if (row.Length != 7)
			{
				throw Cn115PassTokenSections.Bad($"[level reward] row width {row.Length} != 7");
			}
			int level = Cn115PassTokenSections.Int(row, 0, "[level reward] level");
			int flagA = Cn115PassTokenSections.Int(row, 1, "[level reward] flag A");
			uint itemA = Cn115PassTokenSections.UInt(row, 2, "[level reward] item A");
			uint countA = Cn115PassTokenSections.UInt(row, 3, "[level reward] count A");
			int flagB = Cn115PassTokenSections.Int(row, 4, "[level reward] flag B");
			uint itemB = Cn115PassTokenSections.UInt(row, 5, "[level reward] item B");
			uint countB = Cn115PassTokenSections.UInt(row, 6, "[level reward] count B");
			if (level < 1 || level > cap || flagA != Cn115BoostUpPass.SlotA || flagB != Cn115BoostUpPass.SlotB || itemA == 0 || itemB == 0 || countA == 0 || countB == 0)
			{
				throw Cn115PassTokenSections.Bad($"[level reward] row for level {level} violates the 7-cell pattern");
			}
			if (!seen.Add((level, flagA)) || !seen.Add((level, flagB)))
			{
				throw Cn115PassTokenSections.Bad($"[level reward] duplicate level {level}");
			}
			rewards.Add((level, flagA, itemA, countA));
			rewards.Add((level, flagB, itemB, countB));
		}
		if (rewards.Count != cap * 2)
		{
			throw Cn115PassTokenSections.Bad($"[level reward] has {rewards.Count} entries for {cap} levels × 2 slots");
		}

		List<(string, int, int[])> missions = new List<(string, int, int[])>();
		foreach (string[] row in Cn115PassTokenSections.Rows(roots, "mission"))
		{
			if (row.Length < 3)
			{
				throw Cn115PassTokenSections.Bad($"[mission] row width {row.Length} < 3");
			}
			string name = Cn115PassTokenSections.Text(row, 0, "[mission] name");
			int points = Cn115PassTokenSections.Int(row, 1, "[mission] points");
			int targetCount = Cn115PassTokenSections.Int(row, 2, "[mission] target count");
			if (name.Length == 0 || points <= 0 || targetCount < 0)
			{
				throw Cn115PassTokenSections.Bad("[mission] has an empty name / non-positive points / negative count");
			}
			if (row.Length - 3 != targetCount)
			{
				throw Cn115PassTokenSections.Bad($"[mission] '{name}' declares {targetCount} targets but carries {row.Length - 3}");
			}
			int[] targets = Enumerable.Range(0, targetCount).Select(i => Cn115PassTokenSections.Int(row, 3 + i, "[mission] target")).ToArray();
			missions.Add((name, points, targets));
		}
		if (missions.Count == 0)
		{
			throw Cn115PassTokenSections.Bad("[mission] is missing");
		}

		string[] login = Cn115PassTokenSections.Single(roots, "login reward");
		if (login.Length != 10)
		{
			throw Cn115PassTokenSections.Bad($"[login reward] width {login.Length} != 10");
		}
		(int, uint, uint, string, string)[] loginRewards = new (int, uint, uint, string, string)[2];
		for (int i = 0; i < 2; i++)
		{
			int at = i * 5;
			int flag = Cn115PassTokenSections.Int(login, at, "[login reward] flag");
			uint item = Cn115PassTokenSections.UInt(login, at + 1, "[login reward] item");
			uint count = Cn115PassTokenSections.UInt(login, at + 2, "[login reward] count");
			if (item == 0 || count == 0)
			{
				throw Cn115PassTokenSections.Bad("[login reward] has an empty item");
			}
			loginRewards[i] = (flag, item, count, Cn115PassTokenSections.Text(login, at + 3, "[login reward] mail"), Cn115PassTokenSections.Text(login, at + 4, "[login reward] mail"));
		}

		int raidGroups = Cn115PassTokenSections.Rows(roots, "raid extra reward").Sum(row => row.Length) / 6;
		int semiGroups = Cn115PassTokenSections.Rows(roots, "semi raid extra reward").Sum(row => row.Length) / 5;
		string[]? buff = Cn115PassTokenSections.Optional(roots, "various buff index");

		return new Cn115BoostUpPassActivity
		{
			Event = eventId,
			Path = path,
			Start = start,
			End = end,
			CertificateItem = (uint)certificate,
			CertificateIpg = ipg,
			PurchaseReward = (Cn115PassTokenSections.UInt(purchase, 0, "[purchase reward] item"), Cn115PassTokenSections.UInt(purchase, 1, "[purchase reward] count")),
			LevelCap = cap,
			LevelExperience = deltas,
			Rewards = rewards.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4)).ToArray(),
			Missions = missions.Select(row => (row.Item1, row.Item2, row.Item3)).ToArray(),
			LoginRewards = loginRewards,
			VariousBuffIndex = (buff == null || buff.Length == 0) ? null : int.Parse(buff[0], CultureInfo.InvariantCulture),
			RaidExtraGroups = raidGroups,
			SemiRaidExtraGroups = semiGroups,
		};
	}

	internal PvfPassEvent ToPassEvent(string title)
	{
		PvfPassEvent.Mission[] missions = Missions
			.Select((row, index) => new PvfPassEvent.Mission(index + 1, 1, row.Points, index + 1, row.Name, Weekly: false, Targets: row.Targets.ToArray()))
			.ToArray();
		return new PvfPassEvent(
			Event,
			Edition,
			Start,
			End,
			missions,
			missions.Select(m => m.Id).Take(PvfPassEvent.DailySlots).ToArray(),
			Array.Empty<int>(),
			Array.Empty<int>(),
			Array.Empty<int>(),
			LevelExperience,
			Rewards.Select(row => new PvfPassEvent.Reward(row.Level, row.Slot, row.Item, row.Count)).ToArray(),
			CertificateItem,
			title,
			string.Empty,
			string.Empty);
	}
}

/// <summary>3154 魔界雪人冲浪特训法：<c>SnowMageSurfer.evt</c>（按日/周累计「达标副本」次数的签到族，不是等级通行证）。</summary>
/// <remarks>
/// <para><b>PVF 取证</b>：<c>list/event.lst</c> 3154 → <c>live/event/chn/2025/0626_snowmagesurfer/snowmagesurfer.evt</c>（9 973 B）。实测：</para>
/// <list type="bullet">
/// <item><c>[db table name]</c> <c>event_proper_dungeon_daily_attendance</c>（策划给的台账表名，服务端不用）。</item>
/// <item><c>[event period]</c> <c>2025-06-26 06:00:00 .. 2025-08-07 06:00:00</c>（早已过期 ⇒ 需要 GM 永久化才可能显示）。</item>
/// <item><c>[level limit]</c> 15；<c>[proper dungeon count]</c> 3（每天最多计 3 次）；
/// <c>[allowed dungeon type kind]</c> 174 175 180 181 191 195（只有这 6 类副本算「达标」）；
/// <c>[use weekly arrive reward]</c> 1。</item>
/// <item><c>[mission info]</c> 单行 42 格 = 6 组 × 7 格 = (周起, 周止, 累计次数, 物品, 数量, 邮件码, 邮件码)；
/// 累计次数 3/6/9/12/15/18（每周 +3，即每天 3 次 × 6 周）。</item>
/// <item><c>[daily reward]</c> 单行 15 格 = 3 组 × 5 格 = (当日第几次, 物品, 数量, 邮件码, 邮件码)；
/// 第 2 组物品是 0（实测「第 2 次空手」），这类空行不当奖励。</item>
/// <item><c>[week_1..6]</c> 是 <c>.ani</c> 表现资源，与奖励无关。</item>
/// </list>
/// <para><b>未接线</b>：累计次数要由「通关达标副本」推进，而副本结算钩子在
/// <c>PvfAdventureBuilder</c> / <c>Cn115QuestAdventure</c>（本轮禁改）⇒ 本类只提供
/// <see cref="Cn115SnowSurferActivity.Note"/> 记账入口与领取，主线程接上钩子后即可推进。</para>
/// </remarks>
internal sealed record Cn115SnowSurferActivity
{
	internal required int Event { get; init; }

	internal required string Path { get; init; }

	internal required DateTimeOffset Start { get; init; }

	internal required DateTimeOffset End { get; init; }

	internal required int LevelLimit { get; init; }

	internal required int ProperDungeonCount { get; init; }

	internal required int[] AllowedDungeonKinds { get; init; }

	internal required bool WeeklyArriveReward { get; init; }

	internal required (DateTimeOffset Start, DateTimeOffset End, int Clears, uint Item, uint Count, string MailTitle, string MailText)[] Milestones { get; init; }

	internal required (int Index, uint Item, uint Count, string MailTitle, string MailText)[] Dailies { get; init; }

	internal string Edition => "cn115-snowsurf-" + Event.ToString(CultureInfo.InvariantCulture) + "@" + Start.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

	internal static Cn115SnowSurferActivity Parse(int eventId, string path, IReadOnlyList<PvfToken> tokens)
	{
		IReadOnlyList<Cn115PassTokenSections.Section> roots = Cn115PassTokenSections.Read(tokens);

		string[] period = Cn115PassTokenSections.Single(roots, "event period");
		if (period.Length != 2)
		{
			throw Cn115PassTokenSections.Bad("[event period] must be 2 cells");
		}
		DateTimeOffset start = Cn115PassTokenSections.Date(period, 0, "[event period] start");
		DateTimeOffset end = Cn115PassTokenSections.Date(period, 1, "[event period] end");
		if (end <= start)
		{
			throw Cn115PassTokenSections.Bad("[event period] is not a positive window");
		}
		int levelLimit = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "level limit"), 0, "[level limit]");
		int properCount = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "proper dungeon count"), 0, "[proper dungeon count]");
		if (levelLimit <= 0 || properCount <= 0)
		{
			throw Cn115PassTokenSections.Bad("[level limit]/[proper dungeon count] must be positive");
		}
		int[] kinds = Cn115PassTokenSections.Single(roots, "allowed dungeon type kind").Select(cell => int.Parse(cell, CultureInfo.InvariantCulture)).ToArray();
		if (kinds.Length == 0 || kinds.Any(kind => kind <= 0))
		{
			throw Cn115PassTokenSections.Bad("[allowed dungeon type kind] is empty or contains a non-positive kind");
		}
		int weekly = Cn115PassTokenSections.Int(Cn115PassTokenSections.Single(roots, "use weekly arrive reward"), 0, "[use weekly arrive reward]");
		if (weekly != 0 && weekly != 1)
		{
			throw Cn115PassTokenSections.Bad("[use weekly arrive reward] is not 0/1");
		}

		(DateTimeOffset, DateTimeOffset, int, uint, uint, string, string)[] milestones = Cn115PassTokenSections
			.Chunk(Cn115PassTokenSections.Single(roots, "mission info"), 7, "[mission info]")
			.Select(row => (
				Cn115PassTokenSections.Date(row, 0, "[mission info] start"),
				Cn115PassTokenSections.Date(row, 1, "[mission info] end"),
				Cn115PassTokenSections.Int(row, 2, "[mission info] clears"),
				Cn115PassTokenSections.UInt(row, 3, "[mission info] item"),
				Cn115PassTokenSections.UInt(row, 4, "[mission info] count"),
				Cn115PassTokenSections.Text(row, 5, "[mission info] mail title"),
				Cn115PassTokenSections.Text(row, 6, "[mission info] mail text")))
			.ToArray();
		if (milestones.Length == 0 || milestones.Any(row => row.Item2 <= row.Item1 || row.Item3 <= 0 || row.Item4 == 0 || row.Item5 == 0))
		{
			throw Cn115PassTokenSections.Bad("[mission info] has an empty or non-positive group");
		}
		for (int i = 1; i < milestones.Length; i++)
		{
			if (milestones[i].Item3 <= milestones[i - 1].Item3)
			{
				throw Cn115PassTokenSections.Bad("[mission info] clear thresholds are not increasing");
			}
		}

		(int, uint, uint, string, string)[] dailies = Cn115PassTokenSections
			.Chunk(Cn115PassTokenSections.Single(roots, "daily reward"), 5, "[daily reward]")
			.Select(row => (
				Cn115PassTokenSections.Int(row, 0, "[daily reward] index"),
				Cn115PassTokenSections.UInt(row, 1, "[daily reward] item"),
				Cn115PassTokenSections.UInt(row, 2, "[daily reward] count"),
				Cn115PassTokenSections.Text(row, 3, "[daily reward] mail title"),
				Cn115PassTokenSections.Text(row, 4, "[daily reward] mail text")))
			.ToArray();
		if (dailies.Length == 0 || dailies.Select(row => row.Item1).Distinct().Count() != dailies.Length || dailies.Any(row => row.Item1 <= 0))
		{
			throw Cn115PassTokenSections.Bad("[daily reward] indices are empty or not distinct");
		}

		return new Cn115SnowSurferActivity
		{
			Event = eventId,
			Path = path,
			Start = start,
			End = end,
			LevelLimit = levelLimit,
			ProperDungeonCount = properCount,
			AllowedDungeonKinds = kinds,
			WeeklyArriveReward = weekly == 1,
			Milestones = milestones.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4, row.Item5, row.Item6, row.Item7)).ToArray(),
			Dailies = dailies.Select(row => (row.Item1, row.Item2, row.Item3, row.Item4, row.Item5)).ToArray(),
		};
	}

	/// <summary>这个副本类型是否是「达标副本」（PVF <c>[allowed dungeon type kind]</c>）。</summary>
	internal bool Accepts(int dungeonKind)
	{
		return Array.IndexOf(AllowedDungeonKinds, dungeonKind) >= 0;
	}
}
