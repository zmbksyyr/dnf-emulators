using System.Text;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// Social and guild window entry requests. Guild window queries have finished-
/// server acknowledgements; party search answers ACK1396 and the 0/9 party
/// directory snapshot (TW CGameManager::SendPartyList semantics).
/// </summary>
public static class LocalSocialModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null,ILocalSocialStore? store=null)
    {
        BodyProbes.Register(LocalSocialPackets.PartySearchOpcode,new ParseBodyProbe(body=>LocalSocialPackets.ReadPartySearch(body)));
        BodyProbes.Register(LocalSocialPackets.AddFriendOpcode,new ParseBodyProbe(body=>LocalSocialPackets.ReadAddFriend(body)));
        BodyProbes.Register(LocalFriendPackets.DeleteFriendOpcode,new ParseBodyProbe(body=>LocalFriendPackets.ReadDeleteFriend(body)));
        BodyProbes.Register(LocalFriendPackets.FollowChannelOpcode,new ParseBodyProbe(body=>LocalFriendPackets.ReadFollowChannel(body)));
        foreach(var route in inner)yield return route;
        var friends=world is not null&&store is not null?new LocalFriendService(world,store):null;
        if(friends is not null)
        {
            world!.PresenceChanged=friends.OnPresenceAsync;
            foreach(ushort opcode in new ushort[]{LocalAccountFriendPackets.Add,LocalAccountFriendPackets.Accept,
                LocalAccountFriendPackets.Delete,LocalAccountFriendPackets.RefuseCancel,LocalAccountFriendPackets.Update,
                LocalAccountFriendPackets.UpdateGroups})
            {
                BodyProbes.Register(opcode,new ParseBodyProbe(body=>LocalAccountFriendPackets.Read(opcode,body)));
                yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),friends);
            }
        }
        var handler=new Handler(world,friends,store);
        foreach(ushort opcode in new ushort[]{LocalSocialPackets.SocialOpenOpcode,LocalSocialPackets.AddFriendOpcode,
            LocalFriendPackets.DeleteFriendOpcode,LocalFriendPackets.FollowChannelOpcode,
            LocalSocialPackets.PartySearchOpcode,LocalSocialPackets.GuildBoardRequestOpcode,
            LocalSocialPackets.GuildBoardDetailOpcode,LocalSocialPackets.GuildBoardLegacyOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),handler);
    }

    private sealed class Handler(LocalPartyWorld? world,LocalFriendService? friends,ILocalSocialStore? store):IFrameHandler
    {
        private static readonly Encoding NameEncoding=CreateNameEncoding();
        private static Encoding CreateNameEncoding()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(54936,EncoderFallback.ReplacementFallback,DecoderFallback.ReplacementFallback);
        }

        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            switch(packet.Opcode)
            {
                case LocalSocialPackets.SocialOpenOpcode:
                    LocalSocialPackets.ReadSocialOpen(packet.Body);
                    // 社交窗口本身没有 ACK；打开时按当前在线状态整表刷新好友名单(0/273 子类型 0)。
                    if(friends is not null&&SelectedId(context) is {} viewer)
                    {
                        await friends.SendListAsync(context,viewer,token);
                        await friends.SendAccountListAsync(context,viewer,token);
                    }
                    await context.RecordResultAsync("LocalSocialObserved","social window opened; friend list refreshed");
                    return new("LocalSocialOpen","Social window opened");
                case LocalSocialPackets.AddFriendOpcode:
                {
                    var nameBytes=LocalSocialPackets.ReadAddFriend(packet.Body);
                    if(friends is null||SelectedId(context) is not {} owner)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalSocialPackets.AddFriendOpcode,
                            packet.Sequence,LocalFriendPackets.Failure(LocalFriendPackets.FriendErrorNotFound)),token);
                        return new("LocalAddFriendUnavailable","Friend storage is not available");
                    }
                    var (code,detail)=await friends.AddAsync(context,owner,NameEncoding.GetString(nameBytes),packet.Sequence,token);
                    await context.RecordResultAsync(code,detail);
                    return new(code,detail);
                }
                case LocalFriendPackets.DeleteFriendOpcode:
                {
                    var nameBytes=LocalFriendPackets.ReadDeleteFriend(packet.Body);
                    if(friends is null||SelectedId(context) is not {} owner)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,LocalFriendPackets.DeleteFriendOpcode,
                            packet.Sequence,LocalFriendPackets.Failure(LocalFriendPackets.FriendErrorNotFound)),token);
                        return new("LocalDeleteFriendUnavailable","Friend storage is not available");
                    }
                    var (code,detail)=await friends.DeleteAsync(context,owner,NameEncoding.GetString(nameBytes),packet.Sequence,token);
                    await context.RecordResultAsync(code,detail);
                    return new(code,detail);
                }
                case LocalFriendPackets.FollowChannelOpcode:
                {
                    byte[]? found=null;
                    try
                    {
                        var (region,name)=LocalFriendPackets.ReadFollowChannel(packet.Body);
                        if(world is not null&&store is not null)
                            found=await world.FollowChannelAsync(context.Session,store,region,NameEncoding.GetString(name),token);
                    }
                    catch(ProtocolException){return await Reply(null);}
                    return await Reply(found);

                    async ValueTask<RouteResult> Reply(byte[]? channel)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,
                            packet.Sequence,channel??LocalFriendPackets.Failure(1)),token);
                        return channel is null?new("LocalFollowChannelUnavailable"):new("LocalFollowChannel",$"channel={channel[^1]}");
                    }
                }
                case LocalSocialPackets.PartySearchOpcode:
                    bool directory;string keyword;
                    try{directory=LocalSocialPackets.ReadPartySearch(packet.Body,out keyword);}
                    catch(ProtocolException)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,
                            packet.Sequence,LocalPartyWorldPackets.CommandRejected()),token);
                        return new("LocalPartySearchRejected","Invalid native search body");
                    }
                    if(directory&&world is null)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,
                            packet.Sequence,LocalPartyWorldPackets.CommandRejected()),token);
                        return new("LocalPartySearchUnavailable","Party world unavailable");
                    }
                    // ACK1396 成功分支客户端不读尾部；列表本身由 0/9 目录快照提供（同台服 SendPartyList）。
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                        LocalSocialPackets.PartySearchOpcode,packet.Sequence,[1]),token);
                    bool sent=directory&&world is not null&&await world.SendDirectoryAsync(context.Session,token,keyword,packet.Body);
                    return new("LocalPartySearch",sent?"ACK1396 + 0/9 party directory snapshot":"ACK1396");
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
        private static ushort? SelectedId(RouteContext context)
            =>context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected?.Id is {} id and not 0?id:null;
    }
}
