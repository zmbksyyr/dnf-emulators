using System.Collections.Generic;

namespace DNF115CN.Protocol.Channel;

public sealed record ChannelServer(int ServerId, string WireName, string DisplayName, IReadOnlyList<ChannelEndpoint> Channels);
