using System;

namespace DNF115CN.Game.Protocol;

public sealed record GmToolQuestEdit(long AccountId, Guid RequestId, string Revision, string Action, int[] QuestIds, bool Cascade = false);
