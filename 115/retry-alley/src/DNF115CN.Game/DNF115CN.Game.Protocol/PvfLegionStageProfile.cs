using System;

namespace DNF115CN.Game.Protocol;

public sealed record PvfLegionStageProfile(QuestAdventureProfile Profile, uint Boss, uint BossMap, bool IndividualMovement, bool MoveWithEnemies, int CoinLimit, int TimeoutSeconds)
{
	public sealed record PhaseRecoveryRule(ushort HpPerMille, ushort MpPerMille, int MaximumTagCount, string SourceHash);

	public sealed record DynamicMonster(int Room, uint Code, byte Level, byte Rank);

	public PhaseRecoveryRule? PhaseRecovery { get; init; }

	public byte ContinuationPreservationMask { get; init; }

	public DynamicMonster[] DynamicMonsters { get; init; } = Array.Empty<DynamicMonster>();
}
