using System;

#nullable enable

namespace DNF115CN.Game.Protocol;

/// <summary>
/// 2833 漂流者小镇棋盘。From/Until 来自该 ctp 自己的 `[event period]` 两行时间
/// （证据见 work/evidence/activity_period_gate.md）；段缺失 = null = 无窗口，按现状放行。
/// </summary>
public sealed record PvfWanderingBandTown(int Event, string Edition, string MailTitle, PvfWanderingBandTown.Block[][] Villages, PvfWanderingBandTown.Block[] Sub, DateTime? From = null, DateTime? Until = null)
{
	public sealed record Block(uint Energy, ActivityRewardItem Reward);

	public const int SubVillage = 4;
}
