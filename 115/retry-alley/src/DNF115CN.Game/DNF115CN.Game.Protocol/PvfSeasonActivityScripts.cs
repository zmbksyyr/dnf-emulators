using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 当季六条国服活动的脚本层（只解析，不判定）。
///
/// 每条脚本的原文取值全部来自当前 PVF（work/../evidence 见下），**没有任何默认值/兜底常量**：
///   365 Nationalday_Attendance  live/event/chn/2026/0922_nationalday_attendance/dailymissionevent.evt
///   367 TimeAttendance         live/event/chn/2026/0723_timeattendance/timeattendanceevent.evt
///   2719 DauAttendanceCheck    live/event/chn/2025/0522_dauattendancecheckevent/dauattendancecheckevent.ctp
///   2208 周周惊喜乐开怀        live/event/chn/2025/1016_ggbond/chn_totalattendance.evt
///   2567 魔界雪人的假日扭蛋机  live/else/chn/2025/0612_snowmage_machine/eventcapsulemachine.evt
///   2637 婺女洲福运对对碰      live/event/chn/2022/0526_matchingimg/pandacardmatch.evt
///
/// 解析原则与 PvfActivityEventScriptParser 一致：任何结构不符一律抛 InvalidDataException，
/// 由调用方（Cn115SeasonActivities）转成「该活动脚本不可用」并写一条 Warn，绝不猜默认值。
/// </summary>
public sealed record PvfSeasonActivityScripts(
	PvfNational365Script? National365,
	PvfTime367Script? Time367,
	PvfDau2719Script? Dau2719,
	PvfWeekly2208Script? Weekly2208,
	PvfCapsule2567Script? Capsule2567,
	PvfMatch2637Script? Match2637)
{
	public const int National365Event = 365;
	public const int Time367Event = 367;
	public const int Dau2719Event = 2719;
	public const int Weekly2208Event = 2208;
	public const int Capsule2567Event = 2567;
	public const int Match2637Event = 2637;

	public static readonly PvfSeasonActivityScripts Empty = new PvfSeasonActivityScripts(null, null, null, null, null, null);

	public bool Owns(uint eventId)
	{
		int id = (int)eventId;
		return id == National365Event || id == Time367Event || id == Dau2719Event || id == Weekly2208Event || id == Capsule2567Event || id == Match2637Event;
	}
}

/// <summary>一条奖励槽（道具号 + 数量），与框架 ActivityRewardItem 同构，便于直接走投递层。</summary>
public sealed record PvfSeasonReward(uint Item, uint Count)
{
	public ActivityRewardItem ToRewardItem()
	{
		return new ActivityRewardItem(Item, Count);
	}
}

/// <summary>累计档：达成 N 天/N 周后领取一次。</summary>
public sealed record PvfSeasonAccumulated(int Threshold, PvfSeasonReward Reward, string TitleKey);

// ── 365 ───────────────────────────────────────────────────────────────────
public sealed record PvfNational365Script(
	int Event,
	string Edition,
	string? StartsAt,
	string? EndsAt,
	int LevelLimit,
	PvfSeasonReward[] Daily,
	PvfSeasonAccumulated[] Accumulated,
	bool UseAccumulated,
	string MailTitleKey,
	string MailMessageKey,
	string Path)
{
	public int Days => Daily.Length;
}

// ── 367 ───────────────────────────────────────────────────────────────────
public sealed record PvfTime367Row(DateOnly Start, DateOnly End, PvfSeasonReward[] Items, string TitleKey, string MessageKey);

public sealed record PvfTime367Script(
	int Event,
	string Edition,
	string? StartsAt,
	string? EndsAt,
	int LevelLimit,
	int DailySeconds,
	PvfTime367Row[] Rows,
	string Path)
{
	/// <summary>PVF 里这些行是按绝对日期写的（原文逐行 [daily reward] 起止时间）。</summary>
	public bool WindowsClosed(DateOnly today)
	{
		return Rows.Length != 0 && today > Rows.Max((PvfTime367Row r) => r.End);
	}

	/// <summary>原文窗口内命中今天的行（唯一真相来源）。</summary>
	public PvfTime367Row? Today(DateOnly today)
	{
		foreach (PvfTime367Row row in Rows)
		{
			if (today >= row.Start && today <= row.End)
			{
				return row;
			}
		}
		return null;
	}

}

// ── 2719 ──────────────────────────────────────────────────────────────────
public sealed record PvfDau2719Script(
	int Event,
	string Edition,
	int Max,
	PvfSeasonReward[] Slots,
	PvfSeasonAccumulated[] Accumulated,
	string MailTitleKey,
	string MailMessageKey,
	string AccumulatedTitleKey,
	string AccumulatedMessageKey,
	string Path)
{
	public int SlotsCount => Slots.Length;
}

// ── 2208 ──────────────────────────────────────────────────────────────────
public sealed record PvfWeekly2208Script(
	int Event,
	string Edition,
	int Weeks,
	int DaysPerWeek,
	int UnverifiedSecondCondition,
	PvfSeasonReward[] Weekly,
	PvfSeasonAccumulated[] TotalWeeks,
	int BonusAttendance,
	bool RewardByWeek,
	string MailTitleKey,
	string MailMessageKey,
	string Path);

// ── 2567 ──────────────────────────────────────────────────────────────────
public sealed record PvfCapsule2567Script(
	int Event,
	string Edition,
	uint Ticket,
	uint Coin,
	(int Tier, uint Coins)[] DuplicateCoin,
	(uint Rate, uint Coins)[] CoinRate,
	(int Tier, uint Item, uint Weight)[] Box,
	(int Week, uint[] Items, uint[] Rates)[] Weekly,
	(int Index, uint Item, int Tier)[] CrateMap,
	(int Tier, uint Item, uint Count)[] Collection,
	string MailTitleKey,
	string MailMessageKey,
	string Path)
{
	public (int Tier,uint Item)[] Creatures {get;init;} = Array.Empty<(int,uint)>();
	public uint BoxWeight(int tier)
	{
		return (uint)Box.Where((ValueTuple<int, uint, uint> b) => b.Item1 == tier).Sum((ValueTuple<int, uint, uint> b) => (long)b.Item3);
	}
}

// ── 2637 ──────────────────────────────────────────────────────────────────
public sealed record PvfMatch2637Script(
	int Event,
	string Edition,
	int DailyPlay,
	int DailyClears,
	int MaxPlaySeconds,
	int PlayMillis,
	int BonusMillis,
	int Cards,
	(int Pairs, uint Item, uint Count)[] Rewards,
	string MailTitleKey,
	string MailMessageKey,
	string Path);

public static class PvfSeasonActivityParser
{
	public const string National365Path = "live/event/chn/2026/0922_nationalday_attendance/dailymissionevent.evt";
	public const string Time367Path = "live/event/chn/2026/0723_timeattendance/timeattendanceevent.evt";
	public const string Dau2719Path = "live/event/chn/2025/0522_dauattendancecheckevent/dauattendancecheckevent.ctp";
	public const string Weekly2208Path = "live/event/chn/2025/1016_ggbond/chn_totalattendance.evt";
	public const string Capsule2567Path = "live/else/chn/2025/0612_snowmage_machine/eventcapsulemachine.evt";
	public const string Match2637Path = "live/event/chn/2022/0526_matchingimg/pandacardmatch.evt";

	/// <summary>为每条活动铸造台账版本号（脚本自身没有 [db table name] 段时使用，同时也是发行版本号）。</summary>
	public static string Mint(string prefix, string? controlPanel)
	{
		string seed = string.IsNullOrWhiteSpace(controlPanel) ? "root" : controlPanel!.Trim();
		return "chn-" + prefix + "-" + seed;
	}
	// ── 365 ───────────────────────────────────────────────────────────────
	public static PvfNational365Script National365(IReadOnlyList<PvfToken> tokens, string path, Func<string, string?> findString)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		PvfSection panel = First(sections, "control panel") ?? throw new InvalidDataException("365 script has no [control panel]");
		string? name = panel.Values.Count > 0 ? Str(panel.Values[0]) : null;
		PvfSection daily = First(sections, "daily reward") ?? throw new InvalidDataException("365 script has no [daily reward]");
		List<PvfSeasonReward> list = new List<PvfSeasonReward>();
		if (daily.Values.Count % 5 != 0)
		{
			throw new InvalidDataException($"365 [daily reward] rows must be 5 wide, got {daily.Values.Count} values");
		}
		for (int i = 0; i < daily.Values.Count; i += 5)
		{
			int day = Integer(daily.Values, i, "365 daily day");
			uint item = (uint)Integer(daily.Values, i + 1, "365 daily item");
			uint count = (uint)Integer(daily.Values, i + 2, "365 daily count");
			if (day != list.Count + 1 || item == 0 || count == 0)
			{
				throw new InvalidDataException($"365 [daily reward] row {list.Count} is not day {list.Count + 1} or has a zero item/count");
			}
			list.Add(new PvfSeasonReward(item, count));
		}
		List<PvfSeasonAccumulated> accum = new List<PvfSeasonAccumulated>();
		PvfSection? accumulated = First(sections, "accumulated reward");
		if (accumulated != null)
		{
			if (accumulated.Values.Count % 5 != 0)
			{
				throw new InvalidDataException($"365 [accumulated reward] rows must be 5 wide, got {accumulated.Values.Count} values");
			}
			for (int j = 0; j < accumulated.Values.Count; j += 5)
			{
				int threshold = Integer(accumulated.Values, j, "365 accumulated day");
				uint item = (uint)Integer(accumulated.Values, j + 1, "365 accumulated item");
				uint count = (uint)Integer(accumulated.Values, j + 2, "365 accumulated count");
				if (threshold <= 0 || item == 0 || count == 0)
				{
					throw new InvalidDataException("365 [accumulated reward] has a non-positive day/item/count");
				}
				accum.Add(new PvfSeasonAccumulated(threshold, new PvfSeasonReward(item, count), Str(accumulated.Values[j + 3]) ?? ""));
			}
		}
		string titleKey = "";
		string messageKey = "";
		if (daily.Values.Count >= 5)
		{
			titleKey = Str(daily.Values[3]) ?? "";
			messageKey = Str(daily.Values[4]) ?? "";
		}
		string? starts = panel.Values.Count > 1 ? Str(panel.Values[1]) : null;
		string? ends = panel.Values.Count > 2 ? Str(panel.Values[2]) : null;
		string edition = Mint("365", name);
		return new PvfNational365Script(365, edition, starts, ends, IntegerOf(sections, "level limit"),
			list.ToArray(), accum.ToArray(), IntegerOf(sections, "use accumulated reward") != 0,
			findString(titleKey) ?? titleKey, findString(messageKey) ?? messageKey, path);
	}

	// ── 367 ───────────────────────────────────────────────────────────────
	public static PvfTime367Script Time367(IReadOnlyList<PvfToken> tokens, string path)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		PvfSection panel = First(sections, "control panel") ?? throw new InvalidDataException("367 script has no [control panel]");
		string? name = panel.Values.Count > 0 ? Str(panel.Values[0]) : null;
		PvfSection daily = First(sections, "daily reward") ?? throw new InvalidDataException("367 script has no [daily reward]");
		IReadOnlyList<PvfToken> v = daily.Values;
		List<PvfTime367Row> rows = new List<PvfTime367Row>();
		int i = 0;
		while (i < v.Count)
		{
			if (i + 1 >= v.Count)
			{
				throw new InvalidDataException($"367 [daily reward] truncated at value {i}");
			}
			string startText = Str(v[i]) ?? throw new InvalidDataException($"367 row {rows.Count} start date missing");
			string endText = Str(v[i + 1]) ?? throw new InvalidDataException($"367 row {rows.Count} end date missing");
			DateOnly start = Date(startText, rows.Count, "start");
			DateOnly end = Date(endText, rows.Count, "end");
			i += 2;
			// 行宽（PVF 原文逐行核对）：起始日期、结束日期、条数 N、N×(道具,数量)、邮件标题、邮件正文。
			int entries = Integer(v, i, "367 reward entry count");
			i++;
			if (entries <= 0 || i + entries * 2 + 2 > v.Count)
			{
				throw new InvalidDataException($"367 row {rows.Count} declares {entries} reward entries but the row is truncated");
			}
			List<PvfSeasonReward> items = new List<PvfSeasonReward>();
			for (int n = 0; n < entries; n++)
			{
				uint item = (uint)Integer(v, i, "367 reward item");
				uint count = (uint)Integer(v, i + 1, "367 reward count");
				if (item == 0 || count == 0)
				{
					throw new InvalidDataException($"367 row {rows.Count} has a zero item/count");
				}
				items.Add(new PvfSeasonReward(item, count));
				i += 2;
			}
			string titleKey = Str(v[i]) ?? "";
			string messageKey = Str(v[i + 1]) ?? "";
			if (titleKey.Length == 0 || messageKey.Length == 0)
			{
				throw new InvalidDataException($"367 row {rows.Count} has no mail title/message key");
			}
			i += 2;
			rows.Add(new PvfTime367Row(start, end, items.ToArray(), titleKey, messageKey));
		}
		if (rows.Count == 0)
		{
			throw new InvalidDataException("367 [daily reward] has no rows");
		}
		int seconds = IntegerOf(sections, "daily reward time");
		if (seconds <= 0)
		{
			throw new InvalidDataException("367 [daily reward time] must be positive seconds");
		}
		string edition = Mint("367", name);
		return new PvfTime367Script(367, edition,
			panel.Values.Count > 1 ? Str(panel.Values[1]) : null,
			panel.Values.Count > 2 ? Str(panel.Values[2]) : null,
			IntegerOf(sections, "level limit"), seconds, rows.ToArray(), path);
	}

	// ── 2719（CTP 编译表）─────────────────────────────────────────────────
	public static PvfDau2719Script Dau2719(PvfCompiledTable table, string path)
	{
		int max = (int)Number(Record(table, "[attendance max]"), 0, "2719 [attendance max]");
		PvfCompiledRecord slots = Record(table, "[attendance reward by slot]");
		if (slots.Cells.Length % 3 != 0)
		{
			throw new InvalidDataException($"2719 [attendance reward by slot] must be 3 wide, got {slots.Cells.Length} cells");
		}
		List<PvfSeasonReward> list = new List<PvfSeasonReward>();
		for (int i = 0; i < slots.Cells.Length; i += 3)
		{
			int slot = (int)Number(slots, i, "2719 slot");
			uint item = (uint)Number(slots, i + 1, "2719 slot item");
			uint count = (uint)Number(slots, i + 2, "2719 slot count");
			if (slot != list.Count || item == 0 || count == 0)
			{
				throw new InvalidDataException($"2719 slot row {list.Count} is out of order or zero-valued");
			}
			list.Add(new PvfSeasonReward(item, count));
		}
		if (max != list.Count)
		{
			// 原文 [attendance max]=21 与 21 个槽位一一对应；不一致就是脚本被改坏了，宁可拒绝。
			throw new InvalidDataException($"2719 [attendance max]={max} but {list.Count} slot rewards");
		}
		List<PvfSeasonAccumulated> accum = new List<PvfSeasonAccumulated>();
		PvfCompiledRecord? accumulated = Find(table, "[accumulate reward by attendance]");
		if (accumulated != null)
		{
			if (accumulated.Cells.Length % 3 != 0)
			{
				throw new InvalidDataException("2719 [accumulate reward by attendance] must be 3 wide");
			}
			for (int j = 0; j < accumulated.Cells.Length; j += 3)
			{
				int threshold = (int)Number(accumulated, j, "2719 accumulate threshold");
				uint item = (uint)Number(accumulated, j + 1, "2719 accumulate item");
				uint count = (uint)Number(accumulated, j + 2, "2719 accumulate count");
				if (threshold <= 0 || item == 0 || count == 0)
				{
					throw new InvalidDataException("2719 accumulate row has non-positive threshold/item/count");
				}
				accum.Add(new PvfSeasonAccumulated(threshold, new PvfSeasonReward(item, count), ""));
			}
		}
		return new PvfDau2719Script(2719, "chn-2719-dau-v1", max, list.ToArray(), accum.ToArray(),
			TextKey(table, "[attendance mail title]"), TextKey(table, "[attendance mail contents]"),
			TextKey(table, "[accumulate mail title]"), TextKey(table, "[accumulate mail contents]"), path);
	}

	// ── 2208 ──────────────────────────────────────────────────────────────
	public static PvfWeekly2208Script Weekly2208(IReadOnlyList<PvfToken> tokens, string path, Func<string, string?> findString)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		PvfSection weeks = First(sections, "attendance week") ?? throw new InvalidDataException("2208 script has no [attendance week]");
		if (weeks.Values.Count % 3 != 0)
		{
			throw new InvalidDataException($"2208 [attendance week] rows must be 3 wide, got {weeks.Values.Count}");
		}
		List<PvfSeasonReward> list = new List<PvfSeasonReward>();
		for (int i = 0; i < weeks.Values.Count; i += 3)
		{
			int week = Integer(weeks.Values, i, "2208 week");
			uint item = (uint)Integer(weeks.Values, i + 1, "2208 week item");
			uint count = (uint)Integer(weeks.Values, i + 2, "2208 week count");
			if (week != list.Count + 1 || item == 0 || count == 0)
			{
				throw new InvalidDataException($"2208 week row {list.Count} is not week {list.Count + 1} or zero-valued");
			}
			list.Add(new PvfSeasonReward(item, count));
		}
		List<PvfSeasonAccumulated> total = new List<PvfSeasonAccumulated>();
		PvfSection? totals = First(sections, "total attendance week");
		if (totals != null && totals.Values.Count > 0)
		{
			if (totals.Values.Count % 3 != 0)
			{
				throw new InvalidDataException($"2208 [total attendance week] rows must be 3 wide, got {totals.Values.Count}");
			}
			for (int j = 0; j < totals.Values.Count; j += 3)
			{
				int threshold = Integer(totals.Values, j, "2208 total weeks");
				uint item = (uint)Integer(totals.Values, j + 1, "2208 total item");
				uint count = (uint)Integer(totals.Values, j + 2, "2208 total count");
				if (threshold <= 0 || item == 0 || count == 0)
				{
					throw new InvalidDataException("2208 [total attendance week] has a non-positive threshold/item/count");
				}
				total.Add(new PvfSeasonAccumulated(threshold, new PvfSeasonReward(item, count), ""));
			}
		}
		int duration = IntegerOf(sections, "event duration");
		if (duration != list.Count)
		{
			throw new InvalidDataException($"2208 [event duration]={duration} but {list.Count} weekly rewards");
		}
		PvfSection condition = First(sections, "attendance condition");
		int daysPerWeek = condition != null && condition.Values.Count > 0 ? Integer(condition.Values, 0, "2208 attendance condition") : 0;
		int second = condition != null && condition.Values.Count > 1 ? Integer(condition.Values, 1, "2208 attendance condition second") : 0;
		if (daysPerWeek <= 0)
		{
			throw new InvalidDataException("2208 [attendance condition] has no positive first value");
		}
		PvfSection mail = First(sections, "mail");
		string titleKey = mail != null && mail.Values.Count > 0 ? Str(mail.Values[0]) ?? "" : "";
		string messageKey = mail != null && mail.Values.Count > 1 ? Str(mail.Values[1]) ?? "" : "";
		return new PvfWeekly2208Script(2208, "chn-2208-total-attendance-v1", duration, daysPerWeek, second,
			list.ToArray(), total.ToArray(), IntegerOf(sections, "bonus attendance count"),
			IntegerOf(sections, "reward by the week") != 0,
			findString(titleKey) ?? titleKey, findString(messageKey) ?? messageKey, path);
	}

	// ── 2567 ──────────────────────────────────────────────────────────────
	public static PvfCapsule2567Script Capsule2567(IReadOnlyList<PvfToken> tokens, string path, Func<string, string?> findString)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		uint ticket = (uint)IntegerOf(sections, "ticket info");
		uint coin = (uint)IntegerOf(sections, "coin");
		if (ticket == 0 || coin == 0)
		{
			throw new InvalidDataException("2567 script has no [ticket info] / [coin]");
		}
		List<(int, uint)> duplicate = new List<(int, uint)>();
		PvfSection? dup = First(sections, "duplicate coin");
		if (dup != null)
		{
			if (dup.Values.Count % 2 != 0)
			{
				throw new InvalidDataException("2567 [duplicate coin] must be tier/coin pairs");
			}
			for (int i = 0; i < dup.Values.Count; i += 2)
			{
				duplicate.Add((Integer(dup.Values, i, "2567 duplicate tier"), (uint)Integer(dup.Values, i + 1, "2567 duplicate coins")));
			}
		}
		List<(uint, uint)> rate = new List<(uint, uint)>();
		PvfSection? coinRate = First(sections, "coin rate");
		if (coinRate != null)
		{
			if (coinRate.Values.Count % 2 != 0)
			{
				throw new InvalidDataException("2567 [coin rate] must be rate/coin pairs");
			}
			for (int j = 0; j < coinRate.Values.Count; j += 2)
			{
				rate.Add(((uint)Integer(coinRate.Values, j, "2567 coin rate"), (uint)Integer(coinRate.Values, j + 1, "2567 coin payout")));
			}
		}
		PvfSection box = First(sections, "creature box info") ?? throw new InvalidDataException("2567 script has no [creature box info]");
		if (box.Values.Count % 3 != 0)
		{
			throw new InvalidDataException($"2567 [creature box info] rows must be 3 wide, got {box.Values.Count}");
		}
		List<(int, uint, uint)> crates = new List<(int, uint, uint)>();
		for (int k = 0; k < box.Values.Count; k += 3)
		{
			int tier = Integer(box.Values, k, "2567 crate tier");
			uint item = (uint)Integer(box.Values, k + 1, "2567 crate item");
			uint weight = (uint)Integer(box.Values, k + 2, "2567 crate weight");
			if (tier <= 0 || item == 0 || weight == 0)
			{
				throw new InvalidDataException("2567 [creature box info] has a non-positive tier/item/weight");
			}
			crates.Add((tier, item, weight));
		}
		List<(int, uint[], uint[])> weekly = new List<(int, uint[], uint[])>();
		PvfSection? bonus = First(sections, "weekly bounus rate");
		if (bonus != null && bonus.Values.Count > 0)
		{
			int width = 9;
			if (bonus.Values.Count % width != 0)
			{
				throw new InvalidDataException($"2567 [weekly bounus rate] rows must be {width} wide, got {bonus.Values.Count}");
			}
			for (int m = 0; m < bonus.Values.Count; m += width)
			{
				int week = Integer(bonus.Values, m, "2567 bonus week");
				List<uint> items = new List<uint>();
				List<uint> rates = new List<uint>();
				for (int n = 1; n < width; n += 2)
				{
					items.Add((uint)Integer(bonus.Values, m + n, "2567 bonus item"));
					rates.Add((uint)Integer(bonus.Values, m + n + 1, "2567 bonus rate"));
				}
				weekly.Add((week, items.ToArray(), rates.ToArray()));
			}
		}
		List<(int, uint, int)> map = new List<(int, uint, int)>();
		PvfSection? matching = First(sections, "creaturebox matching info");
		if (matching != null && matching.Values.Count > 0)
		{
			// 原文首值是「未知标记」0，其后是 (槽位, 箱道具, 阶级) 三连。
			int start = matching.Values[0].IsInteger && matching.Values.Count % 3 == 1 ? 1 : 0;
			if ((matching.Values.Count - start) % 3 != 0)
			{
				throw new InvalidDataException("2567 [creaturebox matching info] must be index/item/tier triples");
			}
			for (int q = start; q + 2 < matching.Values.Count; q += 3)
			{
				map.Add((Integer(matching.Values, q, "2567 crate index"),
					(uint)Integer(matching.Values, q + 1, "2567 crate map item"),
					Integer(matching.Values, q + 2, "2567 crate map tier")));
			}
		}
		List<(int, uint, uint)> collection = new List<(int, uint, uint)>();
		PvfSection? collect = First(sections, "collection reward");
		if (collect != null && collect.Values.Count > 0)
		{
			if (collect.Values.Count % 3 != 0)
			{
				throw new InvalidDataException("2567 [collection reward] must be tier/item/count triples");
			}
			for (int r = 0; r < collect.Values.Count; r += 3)
			{
				collection.Add((Integer(collect.Values, r, "2567 collection tier"),
					(uint)Integer(collect.Values, r + 1, "2567 collection item"),
					(uint)Integer(collect.Values, r + 2, "2567 collection count")));
			}
		}
		PvfSection info = First(sections, "mail info") ?? throw new InvalidDataException("2567 script has no [mail info]");
		string titleKey = info.Values.Count > 0 ? Str(info.Values[0]) ?? "" : "";
		string messageKey = info.Values.Count > 1 ? Str(info.Values[1]) ?? "" : "";
		var pets = First(sections, "creatures") ?? throw new InvalidDataException("Missing snow mage creatures");
		if (pets.Values.Count != 2 * map.Count || map.Count == 0) throw new InvalidDataException("Snow mage creature count differs from box mapping");
		var mappedPets = Enumerable.Range(0, map.Count).Select(i => (Integer(pets.Values, i*2, "creature tier"),
			checked((uint)Integer(pets.Values, i*2+1, "creature item")))).ToArray();
		var result = new PvfCapsule2567Script(2567, "chn-2567-capsule-v1", ticket, coin,
			duplicate.ToArray(), rate.ToArray(), crates.ToArray(), weekly.ToArray(), map.ToArray(), collection.ToArray(),
			findString(titleKey) ?? titleKey, findString(messageKey) ?? messageKey, path) { Creatures = mappedPets };
		_ = new Cn115SnowMagePool(result, Cn115LocalActivityCalendar.Anchor);
		return result;
	}

	// ── 2637 ──────────────────────────────────────────────────────────────
	public static PvfMatch2637Script Match2637(IReadOnlyList<PvfToken> tokens, string path, Func<string, string?> findString)
	{
		IReadOnlyList<PvfSection> sections = PvfTokens.Sections(tokens, quotedLabels: false);
		PvfSection reward = First(sections, "reward") ?? throw new InvalidDataException("2637 script has no [reward]");
		if (reward.Values.Count % 2 != 0)
		{
			throw new InvalidDataException($"2637 [reward] must be item/count pairs, got {reward.Values.Count}");
		}
		List<(int, uint, uint)> list = new List<(int, uint, uint)>();
		for (int i = 0; i < reward.Values.Count; i += 2)
		{
			uint item = (uint)Integer(reward.Values, i, "2637 reward item");
			uint count = (uint)Integer(reward.Values, i + 1, "2637 reward count");
			if (item == 0 || count == 0)
			{
				throw new InvalidDataException("2637 [reward] has a zero item/count");
			}
			list.Add((list.Count + 1, item, count));
		}
		int cards = sections.Count((PvfSection s) => s.Name == "card");
		PvfSection mail = First(sections, "mail title") ?? throw new InvalidDataException("2637 script has no [mail title]");
		string titleKey = mail.Values.Count > 0 ? Str(mail.Values[0]) ?? "" : "";
		string messageKey = "";
		PvfSection? content = First(sections, "mail content");
		if (content != null && content.Values.Count > 0)
		{
			messageKey = Str(content.Values[0]) ?? "";
		}
		return new PvfMatch2637Script(2637, "chn-2637-match-v1",
			IntegerOf(sections, "daily play count"), IntegerOf(sections, "daily proper dungeon clear"),
			IntegerOf(sections, "max play time"), IntegerOf(sections, "play time"), IntegerOf(sections, "bonus time"),
			cards, list.ToArray(), findString(titleKey) ?? titleKey, findString(messageKey) ?? messageKey, path);
	}

	// ── 通用取值 ──────────────────────────────────────────────────────────
	private static PvfSection? First(IReadOnlyList<PvfSection> sections, string name)
	{
		foreach (PvfSection section in sections)
		{
			if (section.Name == name)
			{
				return section;
			}
		}
		return null;
	}

	private static int IntegerOf(IReadOnlyList<PvfSection> sections, string name)
	{
		PvfSection? section = First(sections, name);
		if (section == null || section.Values.Count == 0)
		{
			return 0;
		}
		return Integer(section.Values, 0, name);
	}

	private static int Integer(IReadOnlyList<PvfToken> values, int at, string what)
	{
		if (at >= values.Count)
		{
			throw new InvalidDataException("Missing " + what);
		}
		PvfToken token = values[at];
		if (token.IsInteger)
		{
			return token.Bits;
		}
		if (token.Text != null && int.TryParse(token.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
		{
			return value;
		}
		throw new InvalidDataException("Invalid " + what);
	}

	private static string? Str(PvfToken token)
	{
		return token.Text?.Trim();
	}

	/// <summary>PVF 里的日期是 `yyyy-MM-dd HH:mm:ss` 文本；只取日期部分（行是整天覆盖）。</summary>
	private static DateOnly Date(string text, int row, string what)
	{
		if (!DateTime.TryParseExact(text, new string[2] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
		{
			throw new InvalidDataException($"367 row {row} {what} date '{text}' is not yyyy-MM-dd HH:mm:ss");
		}
		return DateOnly.FromDateTime(parsed);
	}

	private static PvfCompiledRecord Record(PvfCompiledTable table, string name)
	{
		return Find(table, name) ?? throw new InvalidDataException($"2719 compiled table has no {name}");
	}

	private static PvfCompiledRecord? Find(PvfCompiledTable table, string name)
	{
		foreach (PvfCompiledRecord record in table.Records)
		{
			if (record.Name == name)
			{
				return record;
			}
		}
		return null;
	}

	private static double Number(PvfCompiledRecord record, int at, string what)
	{
		if (at >= record.Cells.Length || !record.Cells[at].Number.HasValue)
		{
			throw new InvalidDataException("Missing or non-numeric " + what);
		}
		double value = record.Cells[at].Number!.Value;
		if (value < 0 || value > uint.MaxValue || value != Math.Floor(value))
		{
			throw new InvalidDataException("Non-integer " + what);
		}
		return value;
	}

	private static string TextKey(PvfCompiledTable table, string name)
	{
		PvfCompiledRecord? record = Find(table, name);
		if (record == null || record.Cells.Length == 0)
		{
			return "";
		}
		return record.Cells[0].Text ?? "";
	}
}
