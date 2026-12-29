namespace DNF115CN.Game.Protocol;

public sealed record GameServiceOptions(FirstPacketMode FirstPacket, string AdvertiseHost, byte[]? KeyBlob, byte[]? HexFilePacket, uint Cn115Field5 = 46241u, uint Cn115UdpPort1 = 2311u, uint Cn115UdpPort2 = 2312u);
