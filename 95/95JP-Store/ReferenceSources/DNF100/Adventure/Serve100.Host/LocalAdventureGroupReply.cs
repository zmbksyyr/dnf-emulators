namespace Serve100.Host;

public readonly record struct LocalAdventureGroupReply(ushort Opcode, byte Class, byte[] Body);
