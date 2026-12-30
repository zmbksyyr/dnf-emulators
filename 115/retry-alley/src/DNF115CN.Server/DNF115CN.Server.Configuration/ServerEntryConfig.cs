using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace DNF115CN.Server.Configuration;

public sealed class ServerEntryConfig
{
	public int ServerId { get; set; } = 1;

	public string WireName { get; set; } = "cain";

	public string DisplayName { get; set; } = "Cain";

	public List<ChannelEntryConfig> Channels { get; set; }

	public ServerEntryConfig()
	{
		int num = 1;
		List<ChannelEntryConfig> list = new List<ChannelEntryConfig>(num);
		CollectionsMarshal.SetCount(list, num);
		CollectionsMarshal.AsSpan(list)[0] = new ChannelEntryConfig();
		Channels = list;
		// object base constructor is implicit.
	}
}

