using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;


































public sealed class Cn115CashShopLimits(Cn115CashShopLimitRules rules, TimeProvider clock = null)
{
	/// <summary>本地时区偏移（UTC+08）。</summary>
	public static readonly TimeSpan ResetOffset = TimeSpan.FromHours(8);

	/// <summary>日界/周界锚点：UTC+08 06:00（与本服 fatigue/asrahan/每周重置同口径）。</summary>
	public static readonly TimeSpan ResetHour = TimeSpan.FromHours(6);

	/// <summary>周期块锚点：2024-01-04 06:00 (+08)，星期四 ⇒ N=7 的窗口固定周四 06:00 换窗。</summary>
	public static readonly DateTime Epoch = new DateTime(2024, 1, 4, 6, 0, 0, DateTimeKind.Unspecified);

	/// <summary>period 上限（天）。超过视为损坏数据，按未核验拒绝。</summary>
	public const int MaxPeriodDays = 3660;

	public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

	public Cn115CashShopLimitRules Rules => rules;

	/// <summary>
	/// 结账用：给一条 <c>[buy restrict item]</c> 原始行，算出可直接喂给
	/// <c>SqliteCashShopStore.Purchase(limit:)</c> 的限购描述。
	/// 返回 false 时 <paramref name="reason"/> 是人话，此时**不得放行**。
	/// </summary>
	public bool TryPlan(int[] row, uint quantity, out CashPurchaseLimit limit, out string reason, DateTimeOffset? now = null)
	{
		limit = null;
		reason = null;
		if (row == null)
		{
			return true;
		}
		if (row.Length != Cn115CashShopLimitRules.RowWidth)
		{
			reason = "限购行宽度不为 5。";
			return false;
		}
		if (quantity == 0)
		{
			reason = "购买数量必须大于 0。";
			return false;
		}
		uint commodity = unchecked((uint)row[1]);
		if (commodity == 0)
		{
			reason = "限购行商品号为 0。";
			return false;
		}
		if (!rules.TryFind(commodity, out Cn115CashShopLimitRules.Rule rule))
		{
			// 有行但码位没核过（被隔离）⇒ 一律拒绝，绝不静默放行。
			if (rules.Restricted(commodity))
			{
				reason = "未核验的限购周期。";
				return false;
			}
			return true;
		}
		if (rule.Maximum <= 0)
		{
			reason = "限购上限无效。";
			return false;
		}
		string window = Window(rule.PeriodDays, now ?? Clock.GetUtcNow());
		if (window == null)
		{
			reason = "未核验的限购周期。";
			return false;
		}
		limit = new CashPurchaseLimit(rule.AccountWide, window, rule.Maximum, quantity);
		return true;
	}

	




	public static string Window(int periodDays, DateTimeOffset now)
	{
		if (periodDays < 0 || periodDays > MaxPeriodDays)
		{
			return null;
		}
		DateTime anchorDay = Anchor(now);
		if (periodDays == 0)
		{
			return "once";
		}
		if (periodDays == 1)
		{
			return "daily:" + anchorDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		}
		DateTime start = BlockStart(anchorDay, periodDays);
		return "days" + periodDays.ToString(CultureInfo.InvariantCulture) + ":" + start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
	}

	/// <summary>下一个窗口开始的本地时刻（=「解禁时间」）。<c>0</c>（不重置）返回 null。</summary>
	public static DateTimeOffset? NextReset(int periodDays, DateTimeOffset now)
	{
		if (periodDays <= 0 || periodDays > MaxPeriodDays)
		{
			return null;
		}
		DateTime start = BlockStart(Anchor(now), periodDays).AddDays(periodDays);
		return new DateTimeOffset(start, ResetOffset);
	}

	/// <summary>周四 06:00 起算的一周（与本地其他「每周」重置口径一致）。</summary>
	public static DateTime WeekStart(DateTime anchorDay)
	{
		int delta = ((int)anchorDay.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7;
		return anchorDay.AddDays(-delta);
	}

	/// <summary>纯计算：给定已用数量返回剩余；无上限时返回 <see cref="int.MaxValue"/>。</summary>
	public static int Remaining(Cn115CashShopLimitRules.Rule rule, long used)
	{
		if (rule == null || rule.Maximum <= 0)
		{
			return int.MaxValue;
		}
		long left = rule.Maximum - used;
		return left <= 0 ? 0 : (int)Math.Min(left, int.MaxValue);
	}

	public string Describe(uint commodity, DateTimeOffset? now = null)
	{
		if (!rules.TryFind(commodity, out Cn115CashShopLimitRules.Rule rule))
		{
			return $"commodity={commodity} limit=none";
		}
		DateTimeOffset at = now ?? Clock.GetUtcNow();
		string reset = NextReset(rule.PeriodDays, at)?.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture) ?? "never";
		return $"commodity={commodity} periodDays={rule.PeriodDays} scope={(rule.AccountWide ? "account" : "character")} max={rule.Maximum} window={Window(rule.PeriodDays, at) ?? "unsupported"} reset={reset}";
	}

	/// <summary>UTC+08 06:00 为界的锚点日（06:00 之前算前一天）。</summary>
	private static DateTime Anchor(DateTimeOffset now)
	{
		DateTime local = now.ToOffset(ResetOffset).DateTime;
		return (local.TimeOfDay >= ResetHour ? local.Date : local.Date.AddDays(-1)).Add(ResetHour);
	}

	/// <summary>周期块首日：自 <see cref="Epoch"/> 起按 periodDays 取整分块（负数用 floor，避免 0 前偏移）。</summary>
	private static DateTime BlockStart(DateTime anchorDay, int periodDays)
	{
		long days = (long)(anchorDay - Epoch).TotalDays;
		long block = (long)Math.Floor(days / (double)periodDays);
		return Epoch.AddDays(block * periodDays);
	}
}







public sealed class Cn115CashShopLimitRules
{
	public const string Script = "etc/(r)cerashop.etc";

	public const string Section = "buy restrict item";

	/// <summary>每行整数个数。</summary>
	public const int RowWidth = 5;

	public sealed record Rule(uint Index, uint Commodity, int PeriodDays, bool AccountWide, int Maximum, int[] Raw);

	private readonly Dictionary<uint, Rule> rules = [];

	private readonly HashSet<uint> unsupported = [];

	public IReadOnlyCollection<Rule> All => rules.Values;

	/// <summary>无法解释而隔离的 commodity。</summary>
	public IReadOnlyCollection<uint> UnsupportedPeriods => unsupported;

	public int RowCount { get; }

	public string SourceHash { get; }

	/// <summary>严格口径：只接受已核的 <c>0/1</c> 周期码（<c>DFO_CASHSHOP_LIMITS_STRICT=1</c>）。</summary>
	public bool Strict { get; }

	/// <summary>从商城目录的 <c>Product.Restriction</c>（<c>[buy restrict item]</c> 原样 5 列行）建表。</summary>
	public Cn115CashShopLimitRules(IEnumerable<int[]> rows, string sourceHash = null, bool strict = false)
	{
		ArgumentNullException.ThrowIfNull(rows);
		SourceHash = sourceHash ?? string.Empty;
		Strict = strict;
		foreach (int[] row in rows)
		{
			if (row == null)
			{
				continue;
			}
			RowCount++;
			Flush(row);
		}
	}

	private void Flush(int[] row)
	{
		if (row.Length != RowWidth)
		{
			throw new InvalidDataException("Invalid shop restriction row width");
		}
		int commodity = row[1];
		if (commodity <= 0)
		{
			return;
		}
		uint id = unchecked((uint)commodity);
		int periodDays = row[2];
		int maximum = row[3];
		int scope = row[4];
		bool supported = periodDays >= 0 && periodDays <= Cn115CashShopLimits.MaxPeriodDays && maximum > 0 && (scope == 0 || scope == 1);
		if (supported && Strict && periodDays > 1)
		{
			// 严格口径：0/1 之外的码位没有可核原实现 ⇒ 隔离（拒绝而不是猜）。
			supported = false;
		}
		if (!supported || rules.ContainsKey(id))
		{
			// 码位越界/歧义一律不猜：记为「不支持」，结账时按拒绝处理，绝不静默放行。
			rules.Remove(id);
			unsupported.Add(id);
			return;
		}
		rules[id] = new Rule(unchecked((uint)row[0]), id, periodDays, scope == 1, maximum, (int[])row.Clone());
	}

	public bool TryFind(uint commodity, out Rule rule)
	{
		bool found = rules.TryGetValue(commodity, out Rule value);
		rule = value!;
		return found;
	}

	public bool Restricted(uint commodity)
	{
		return rules.ContainsKey(commodity) || unsupported.Contains(commodity);
	}

	/// <summary>目录视图：把规则表与商品表对齐，供 GM/前端显示「限购 N/周期/范围」。孤儿行会被报出来。</summary>
	public IReadOnlyList<uint> Orphans(IReadOnlySet<uint> commodities)
	{
		return rules.Keys.Where(k => !commodities.Contains(k)).OrderBy(k => k).ToArray();
	}
}
