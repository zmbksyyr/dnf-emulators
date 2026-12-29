using System;
using System.Collections.Generic;
using System.Linq;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Channel;

namespace DNF115CN.Game.Protocol.Handlers;

internal static class ChannelListBuilder
{
    private static bool IsCn115BootstrapAlias(ChannelInfoRequest request) =>
        request.ServerNo == 43 &&
        string.Equals(request.ServerName,"china_34",StringComparison.Ordinal);

    public static void WarnIfServerUnknown(ChannelServices services, ChannelConnectionState connection,
        ChannelInfoRequest? request)
    {
        if (request == null || services.Catalog.Servers.Any(server => server.ServerId == request.ServerNo))
            return;

        string published = string.Join('/',services.Catalog.Servers.Select(
            server => $"{server.ServerId}:{server.WireName}"));
        if (IsCn115BootstrapAlias(request))
        {
            // CN 56.0.21.0 asks for the fixed bootstrap identity china_34/43
            // before choosing an entry from the returned directory.  The game
            // socket later carries the selected directory server/channel, so
            // rewriting published server ids to 43 would break valid 13/10
            // listeners rather than fix the request.
            services.Log.Write(ProtocolLogLevel.Info,"CHANNEL",
                $"客户端请求 CN115 引导别名 {request}；返回完整目录 [{published}]，" +
                "后续游戏连接按所选目录项识别，不要求把 serverId 改成 43",
                connection.ConnectionId);
            return;
        }

        services.Log.Write(ProtocolLogLevel.Warn,"CHANNEL",
            $"客户端点名的服务器 {request} 不在配置里（已有 {published}）；" +
            "目录照样整份回，此请求不是已确认的 CN115 引导别名",
            connection.ConnectionId);
    }

    public static byte[] Build(IReadOnlyList<ChannelServer> servers, ChannelListLayout layout,
        ChannelInfoRequest? request)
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

    public static void DumpPlaintext(ChannelServices services, ChannelConnectionState connection,
        string name, ChannelListLayout layout, byte[] plain)
    {
        services.Log.Dump(connection.ConnectionId,"S2C","channel",
            $"{name} 明文 layout={layout}",plain);
    }
}
