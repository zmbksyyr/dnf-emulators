using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Social and guild window entry requests. Guild window queries have finished-
/// server acknowledgements; the friend/party-search requests are intentionally
/// silent because the reference server sends no response for them either.
/// </summary>
public static class LocalSocialModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)yield return route;
        foreach(ushort opcode in new ushort[]{LocalSocialPackets.SocialOpenOpcode,LocalSocialPackets.AddFriendOpcode,
            LocalSocialPackets.PartySearchOpcode,LocalSocialPackets.GuildBoardRequestOpcode,
            LocalSocialPackets.GuildBoardDetailOpcode,LocalSocialPackets.GuildBoardLegacyOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler());
    }

    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            switch(packet.Opcode)
            {
                case LocalSocialPackets.SocialOpenOpcode:
                    LocalSocialPackets.ReadSocialOpen(packet.Body);
                    await context.RecordResultAsync("LocalSocialObserved","social window opened; no finished-server reply");
                    return new("PENDING","Social window has no server reply in the finished capture");
                case LocalSocialPackets.AddFriendOpcode:
                    var name=LocalSocialPackets.ReadAddFriend(packet.Body);
                    await context.RecordResultAsync("LocalSocialObserved",$"add-friend name={name.Length}B; no finished-server reply");
                    return new("PENDING","Add friend has no server reply in the finished capture");
                case LocalSocialPackets.PartySearchOpcode:
                    LocalSocialPackets.ReadPartySearch(packet.Body);
                    await context.RecordResultAsync("LocalSocialObserved","party search; no finished-server reply");
                    return new("PENDING","Party search has no server reply in the finished capture");
                case LocalSocialPackets.GuildBoardRequestOpcode:
                    LocalSocialPackets.ReadGuildBoardRequest(packet.Body);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                        LocalSocialPackets.GuildBoardRequestOpcode,packet.Sequence,LocalSocialPackets.GuildAccepted()),token);
                    await context.RecordResultAsync("LocalGuildBoard","1/1445 accepted with the native empty board");
                    return new("LocalGuildBoard","Guild-board request accepted");
                case LocalSocialPackets.GuildBoardDetailOpcode:
                    LocalSocialPackets.ReadGuildBoardDetail(packet.Body);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                        LocalSocialPackets.GuildBoardDetailOpcode,packet.Sequence,LocalSocialPackets.GuildAccepted()),token);
                    await context.RecordResultAsync("LocalGuildBoard","1/1446 accepted with the native empty board");
                    return new("LocalGuildBoard","Guild-board detail accepted");
                case LocalSocialPackets.GuildBoardLegacyOpcode:
                    LocalSocialPackets.ReadGuildBoardLegacy(packet.Body);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                        LocalSocialPackets.GuildBoardNoticeOpcode,packet.Sequence,LocalSocialPackets.EmptyGuildBoard()),token);
                    await context.RecordResultAsync("LocalGuildBoard","1/365 pushed the empty 0/308 guild board");
                    return new("LocalGuildBoard","Guild-board status pushed");
                default:throw new ProtocolException("Unregistered social opcode");
            }
        }
    }
}
