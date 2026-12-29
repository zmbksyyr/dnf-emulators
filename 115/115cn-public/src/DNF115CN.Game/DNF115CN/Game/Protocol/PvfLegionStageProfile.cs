using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public sealed record PvfLegionStageProfile(QuestAdventureProfile Profile, uint Boss, uint BossMap, bool IndividualMovement, bool MoveWithEnemies, int CoinLimit, int TimeoutSeconds)
{
	public sealed record PhaseRecoveryRule(ushort HpPerMille, ushort MpPerMille, int MaximumTagCount, string SourceHash);

	public sealed record DynamicMonster(int Room, uint Code, byte Level, byte Rank);

	public PhaseRecoveryRule? PhaseRecovery { get; set; }

	public byte ContinuationPreservationMask { get; set; }

	public DynamicMonster[] DynamicMonsters { get; set; } = Array.Empty<DynamicMonster>();

	public IReadOnlyDictionary<uint, long>? BaseMonsterHp { get; set; }

	public long ResolveBaseMonsterHp(uint code, byte level)
	{
		if (BaseMonsterHp != null && BaseMonsterHp.TryGetValue(code, out long baseHp) && baseHp > 0)
		{
			return baseHp;
		}
		return Math.Max(100L, (long)Math.Max((byte)1, level) * 100L);
	}
}
