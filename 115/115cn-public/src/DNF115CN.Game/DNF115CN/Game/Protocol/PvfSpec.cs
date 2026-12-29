using System;

namespace DNF115CN.Game.Protocol;

public sealed record PvfSpec(int Id, bool Character, PvfSpecReset Reset, int WeeklyDay, string Mission, int[][] Conditions, int Goal, int Loops, int DailyLimit, ActivityRewardItem[] Items, int RewardEvent, uint RewardPoints, string MailTitle, DateTime? From, DateTime? Until, int ExclusiveWith);
