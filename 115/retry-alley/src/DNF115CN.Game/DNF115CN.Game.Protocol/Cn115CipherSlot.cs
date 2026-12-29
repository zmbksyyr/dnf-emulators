namespace DNF115CN.Game.Protocol;

public sealed record Cn115CipherSlot(int AlgoId, string Name, int MaterialOffset, int KeySize, int BlockSize);
