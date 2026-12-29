namespace DNF115CN.Protocol.Game;

public sealed record ActiveEventCn115(ushort Id, uint Color, byte[] StartMessage, byte[] EndMessage, ActiveEventDetailsCn115? Details = null);
