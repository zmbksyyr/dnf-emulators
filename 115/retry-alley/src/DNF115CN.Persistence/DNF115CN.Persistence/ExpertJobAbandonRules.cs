using System.Collections.Generic;

namespace DNF115CN.Persistence;

/// <summary>Current-PVF rules resolved for the profession read under the writer lock.</summary>
public sealed record ExpertJobAbandonRules(uint Cost, IReadOnlyList<uint> ClearQuestIds,
    IReadOnlyList<uint> DeleteItemIds, IReadOnlyList<ushort> SkillIds);

public enum ExpertJobAbandonStatus { Applied, AlreadyAbsent, NotOwned, RulesUnavailable, InsufficientGold, ShopOpen }

public sealed record ExpertJobAbandonResult(ExpertJobAbandonStatus Status, uint Gold = 0, uint Cost = 0)
{
    public bool Success => Status is ExpertJobAbandonStatus.Applied or ExpertJobAbandonStatus.AlreadyAbsent;
}