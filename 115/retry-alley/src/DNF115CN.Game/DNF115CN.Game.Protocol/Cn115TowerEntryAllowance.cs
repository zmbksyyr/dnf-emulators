using System;
using System.Collections.Generic;
using System.Threading;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 塔类副本的每日/每周入场次数旁路。
///
/// 判定依据是 PVF <c>[dungeon type]</c> 段（副本 .dgn 原文）：
///   <c>contents/2026/toweroforigin/dungeon/2026_toweroforigin.dgn</c> → <c>[dungeon type] `tower of origin`</c>（契约之塔，objectId 400002302）
///   <c>dungeon/towers/towerofdazzlementnormal01.dgn</c>       → <c>[dungeon type] `tower of dazzlement`</c>（眩惑之塔，7601~7620 / 7651~7660 / 7701~7703）
/// 两个塔类目录在构造时就以该段自校验：
///   PvfOriginCatalog.cs:145  <c>PvfSpecialFields.Text(readOnlyList, "dungeon type") != "tower of origin"</c> → 抛错
///   PvfDazzlementCatalog.cs:149 <c>... != "tower of dazzlement"</c> → 抛错
/// 所以本类不认副本名/副本号，只认"该副本的 PVF 段值是不是 tower of ..."，注册也发生在上述校验通过之后。
///
/// 额度落库语义（re103_src/DNF115CN.Persistence/DNF115CN.Persistence/SqliteInventoryStore.cs:3171）：
///   <c>INSERT ... ON CONFLICT DO UPDATE SET count=count+$amount WHERE count &lt;= $maximum-$amount</c>
///   ⇒ 上界是 SpecialDungeonUsage.Maximum。旁路 = 把上界抬到 int.MaxValue：
///   计数照写（结算/奖励侧的读数、去重、分层进度都不变），但永不因次数被拦。
/// </summary>
public sealed record Cn115TowerEntryAllowance(bool IgnoreDaily, bool IgnoreWeekly)
{
	/// <summary>旁路时的额度上界。落库条件 <c>count &lt;= maximum - amount</c> 用它等于永不为假。</summary>
	public const int Unlimited = int.MaxValue;

	private const int MaximumTypeLength = 128;

	/// <summary>PVF 塔类副本 type 段的公共前缀（<c>tower of origin</c> / <c>tower of dazzlement</c>）。</summary>
	private const string TowerPrefix = "tower of ";

	private static readonly object Gate = new object();

	private static readonly Dictionary<int, string> Types = new Dictionary<int, string>();

	/// <summary>M2：全局入场与奖励——默认取消每日/每周入场次数对塔类副本生效。</summary>
	private static Cn115TowerEntryAllowance current = new Cn115TowerEntryAllowance(IgnoreDaily: true, IgnoreWeekly: true);

	/// <summary>不旁路：塔类副本按 PVF 原值计次（GM 想要恢复原版额度时用 <see cref="Use" /> 切回）。</summary>
	public static Cn115TowerEntryAllowance Enforced { get; } = new Cn115TowerEntryAllowance(IgnoreDaily: false, IgnoreWeekly: false);

	public static Cn115TowerEntryAllowance Current => Volatile.Read(ref current);

	/// <summary>GM 侧切换"全局入场与奖励"。</summary>
	public static void Use(Cn115TowerEntryAllowance allowance)
	{
		ArgumentNullException.ThrowIfNull(allowance);
		Volatile.Write(ref current, allowance);
	}

	/// <summary>记下副本的 PVF <c>[dungeon type]</c>。由塔类目录在自己的段校验通过后登记，早于任何入场路径。</summary>
	public static void Register(int dungeon, string? dungeonType)
	{
		if (dungeon <= 0 || dungeon == int.MaxValue || string.IsNullOrWhiteSpace(dungeonType) || dungeonType.Length > MaximumTypeLength)
		{
			return;
		}
		lock (Gate)
		{
			Types[dungeon] = dungeonType;
		}
	}

	/// <summary>PVF 段判定：只有 <c>[dungeon type]</c> 以 <c>tower of </c> 开头的副本才参与旁路。</summary>
	public static bool IsTower(string? dungeonType)
	{
		return !string.IsNullOrWhiteSpace(dungeonType) && dungeonType.StartsWith(TowerPrefix, StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>
	/// 取副本的额度策略。未登记（非塔类、或目录尚未构造）时返回 <see cref="Enforced" />，
	/// 即完全保持 PVF 原额度，不会把"读不出类型"当成"可以无限刷"。
	/// </summary>
	public static Cn115TowerEntryAllowance For(int dungeon)
	{
		string? value;
		lock (Gate)
		{
			Types.TryGetValue(dungeon, out value);
		}
		return IsTower(value) ? Current : Enforced;
	}

	/// <summary>每日次数上界。</summary>
	public int Daily(int native)
	{
		return IgnoreDaily ? Unlimited : native;
	}

	/// <summary>每周次数上界。</summary>
	public int Weekly(int native)
	{
		return IgnoreWeekly ? Unlimited : native;
	}
}
