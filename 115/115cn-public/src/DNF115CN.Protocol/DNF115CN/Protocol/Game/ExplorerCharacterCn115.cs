namespace DNF115CN.Protocol.Game;

public sealed record ExplorerCharacterCn115(byte Job, byte Growth, uint Key, uint Id, byte[] Name, byte Server, ushort Awakening, uint Level);
