using System;
using System.Collections.Generic;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Channels;

public sealed class ChannelCatalog
{
	private readonly Dictionary<int, (ChannelServer Server, ChannelEndpoint Channel)> _byGamePort = new Dictionary<int, (ChannelServer, ChannelEndpoint)>();

	public IReadOnlyList<ChannelServer> Servers { get; }

	public byte[] ScriptPlaintext { get; }

	public IEnumerable<int> GamePorts => _byGamePort.Keys;

	public ChannelCatalog(IReadOnlyList<ChannelServer> servers, byte[] scriptPlaintext)
	{
		if (servers.Count == 0)
		{
			throw new ArgumentException("频道目录为空", "servers");
		}
		Servers = servers;
		ScriptPlaintext = scriptPlaintext;
		foreach (ChannelServer server in servers)
		{
			foreach (ChannelEndpoint channel in server.Channels)
			{
				_byGamePort[channel.Port] = (server, channel);
			}
		}
	}

	public (ChannelServer Server, ChannelEndpoint Channel)? FindByGamePort(int port)
	{
		if (!_byGamePort.TryGetValue(port, out (ChannelServer, ChannelEndpoint) value))
		{
			return null;
		}
		return value;
	}
}
