using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class ChannelListBuilder
{
	public static void WarnIfServerUnknown(ChannelServices services, ChannelConnectionState connection, ChannelInfoRequest? request)
	{
		if ((object)request != null && !services.Catalog.Servers.Any((ChannelServer s) => s.ServerId == request.ServerNo))
		{
			services.Log.Write(ProtocolLogLevel.Warn, "CHANNEL", $"客户端点名的服务器 {request} 不在配置里（已有 {string.Join('/', services.Catalog.Servers.Select((ChannelServer s) => $"{s.ServerId}:{s.WireName}"))}）；" + "目录照样整份回，但 config/server.json 里的 serverId 应当与客户端点的号一致", connection.ConnectionId);
		}
	}

	public static byte[] Build(IReadOnlyList<ChannelServer> servers, ChannelListLayout layout, ChannelInfoRequest? request)
	{
		return layout switch
		{
			ChannelListLayout.Cn115 => ChannelDirectoryBuilder.BuildCn115(servers), 
			ChannelListLayout.Cn90 => ChannelDirectoryBuilder.BuildCn90(servers[0]), 
			ChannelListLayout.Us110Echo => ChannelDirectoryBuilder.BuildUs110(servers, request?.NameField), 
			ChannelListLayout.Bare => ChannelDirectoryBuilder.BuildBare(servers[0]), 
			_ => ChannelDirectoryBuilder.BuildUs110(servers), 
		};
	}

	public static void DumpPlaintext(ChannelServices services, ChannelConnectionState connection, string name, ChannelListLayout layout, byte[] plain)
	{
		services.Log.Dump(connection.ConnectionId, "S2C", "channel", $"{name} 明文 layout={layout}", plain);
	}
}
