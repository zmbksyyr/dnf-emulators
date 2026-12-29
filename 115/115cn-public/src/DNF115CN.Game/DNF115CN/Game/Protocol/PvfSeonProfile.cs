using System;

namespace DNF115CN.Game.Protocol;

public sealed record PvfSeonProfile(QuestAdventureProfile Profile, PvfSeonDungeon.Cell Start, PvfSeonDungeon.Cell Boss, uint[] ClearMonsters)
{
	public PvfSeonDungeon.Cell[] YujinCells { get; set; } = Array.Empty<PvfSeonDungeon.Cell>();

	public PvfSeonDungeon.Cell[] BonusCells { get; set; } = Array.Empty<PvfSeonDungeon.Cell>();
}
