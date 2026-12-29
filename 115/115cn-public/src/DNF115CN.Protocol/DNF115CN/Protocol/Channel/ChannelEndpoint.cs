namespace DNF115CN.Protocol.Channel;

public sealed record ChannelEndpoint(int ChannelNo, string WireName, int MaxUsers, int CurrentUsers, string Host, int Port);
