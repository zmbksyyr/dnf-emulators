using System;
using System.Collections.Generic;
using System.Globalization;

#nullable enable

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 活动期窗口判定（PVF `[event period]` → From/Until）。
///
/// 纯函数：不读配置、不读库、不发包，只回答“此刻这个活动能不能进/能不能领”。
/// 语义与 <see cref="Cn115SpecEvents"/> 里既有的单 spec 窗口 `InWindow(spec)` 完全一致，
/// 避免同一仓出现两套时间口径：
///   · 有 From 且 now &lt; From        → NotYet（未开始）
///   · 有 Until 且 now &gt;= Until     → Expired（右端开区间：Until 那一刻即关）
///   · From/Until 都是 null            → NoPeriod（脚本没写 [event period]，按现状放行）
/// </summary>
public enum ActivityPeriodVerdict
{
	/// <summary>脚本没有 [event period] 段：无窗口可判，保持原行为放行。</summary>
	NoPeriod = 0,

	/// <summary>在期内。</summary>
	Open = 1,

	/// <summary>还没到 From。</summary>
	NotYet = 2,

	/// <summary>已过 Until（含等于）。</summary>
	Expired = 3
}

public static class Cn115ActivityPeriod
{
	private const string TimeFormat = "yyyy-MM-dd HH:mm:ss";

	public static ActivityPeriodVerdict Check(DateTime? from, DateTime? until, DateTime now)
	{
		if (!from.HasValue && !until.HasValue)
		{
			return ActivityPeriodVerdict.NoPeriod;
		}
		if (from.HasValue && now < from.Value)
		{
			return ActivityPeriodVerdict.NotYet;
		}
		if (until.HasValue && now >= until.Value)
		{
			return ActivityPeriodVerdict.Expired;
		}
		return ActivityPeriodVerdict.Open;
	}

	/// <summary>
	/// 是否放行（Open / NoPeriod 都放行）。拒绝 = NotYet / Expired。
	/// </summary>
	public static bool Allows(DateTime? from, DateTime? until, DateTime now)
	{
		ActivityPeriodVerdict verdict = Check(from, until, now);
		return verdict == ActivityPeriodVerdict.Open || verdict == ActivityPeriodVerdict.NoPeriod;
	}

	/// <summary>
	/// 一行结构化日志正文（不含时间戳/连接号，由 IProtocolLog 补）。
	/// 过期：`ACTIVITY-EXPIRED id=388 until=2026-10-22 06:00:00`
	/// 未开：`ACTIVITY-NOT-STARTED id=388 from=... until=...`
	/// 无段：`ACTIVITY-NO-PERIOD id=388`
	/// </summary>
	public static string Describe(ActivityPeriodVerdict verdict, int id, DateTime? from, DateTime? until)
	{
		return verdict switch
		{
			ActivityPeriodVerdict.Expired => "ACTIVITY-EXPIRED id=" + id.ToString(CultureInfo.InvariantCulture) + " until=" + Format(until),
			ActivityPeriodVerdict.NotYet => "ACTIVITY-NOT-STARTED id=" + id.ToString(CultureInfo.InvariantCulture) + " from=" + Format(from) + " until=" + Format(until),
			ActivityPeriodVerdict.NoPeriod => "ACTIVITY-NO-PERIOD id=" + id.ToString(CultureInfo.InvariantCulture),
			_ => ""
		};
	}

	private static string Format(DateTime? value)
	{
		return (value.HasValue ? value.GetValueOrDefault().ToString(TimeFormat, CultureInfo.InvariantCulture) : "-");
	}
}

/// <summary>
/// 期窗口日志去重闸：同一条（verdict + id + 窗口）在进程内只放一次。
/// 面板每次登录/每次领都会走判定，不去重会把日志刷爆；同时保证“null 放行”也有且只有一条痕迹。
/// </summary>
public sealed class ActivityPeriodLogGate
{
	private readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);

	/// <summary>首次见到返回该行文本，重复见到返回 null。</summary>
	public string? Observe(ActivityPeriodVerdict verdict, int id, DateTime? from, DateTime? until)
	{
		if (verdict == ActivityPeriodVerdict.Open)
		{
			return null;
		}
		string line = Cn115ActivityPeriod.Describe(verdict, id, from, until);
		lock (seen)
		{
			return seen.Add(line) ? line : null;
		}
	}
}
