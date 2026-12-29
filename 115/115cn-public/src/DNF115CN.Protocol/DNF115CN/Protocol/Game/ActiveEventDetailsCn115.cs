namespace DNF115CN.Protocol.Game;

public sealed record ActiveEventDetailsCn115(byte Kind, byte Flag, byte[] Title, byte[] Description, byte[] Url, uint StartsAt, uint EndsAt, byte[] Window, byte[] Parameters, byte Calendar);
