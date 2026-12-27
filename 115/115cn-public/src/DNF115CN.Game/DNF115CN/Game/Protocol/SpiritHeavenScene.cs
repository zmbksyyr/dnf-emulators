using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed record SpiritHeavenScene(PvfLegacyRaidScene Scene, SpiritHeavenCn115.Cell[] Cells, uint Seed, byte Difficulty);
