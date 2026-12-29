using System;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 一条 spec 任务。
///
/// <para>
/// <see cref="RaidChecks"/> = PVF <c>[multi raid check]</c> 段解出来的 <b>(raid 区域, 难度)</b> 对，
/// 空数组 = 该 spec 没有声明 raid 校验（旧方言 / 非 raid 任务）。
/// 解析依据见 <see cref="PvfSpecEventScriptParser"/>：段内第一个整数是“对数”，随后是 N 组
/// <c>&lt;area&gt; &lt;difficulty&gt;</c>。510 的 <c>[multi raid check] 1 15 4</c> ⇒ 一组 (15, 4)。
/// </para>
/// </summary>
public sealed record PvfSpec(int Id, bool Character, PvfSpecReset Reset, int WeeklyDay, string Mission, int[][] Conditions, int Goal, int Loops, int DailyLimit, ActivityRewardItem[] Items, int RewardEvent, uint RewardPoints, string MailTitle, DateTime? From, DateTime? Until, int ExclusiveWith, int[][]? RaidChecks = null)
{
	/// <summary>[multi raid check] 解出的 (area, difficulty) 对；永不返回 null。</summary>
	public int[][] RaidCheckPairs => RaidChecks ?? Array.Empty<int[]>();
}
