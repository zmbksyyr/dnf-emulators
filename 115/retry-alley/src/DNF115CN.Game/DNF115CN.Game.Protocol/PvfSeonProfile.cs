using System;

namespace DNF115CN.Game.Protocol;

public sealed record PvfSeonProfile(QuestAdventureProfile Profile, PvfSeonDungeon.Cell Start, PvfSeonDungeon.Cell Boss, uint[] ClearMonsters)
{
	public PvfSeonDungeon.Cell[] YujinCells { get; init; } = Array.Empty<PvfSeonDungeon.Cell>();

	public PvfSeonDungeon.Cell[] BonusCells { get; init; } = Array.Empty<PvfSeonDungeon.Cell>();
}
