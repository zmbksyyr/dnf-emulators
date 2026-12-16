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
    // 90CN's current social path answers C290 with ACK + 0/274 friend row;
    // the 100 client uses the same opcode pair with a name-based request body.
    public const ushort FriendNoticeOpcode=274;
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null)
    {
        foreach(var route in inner)yield return route;
        foreach(ushort opcode in new ushort[]{LocalSocialPackets.SocialOpenOpcode,LocalSocialPackets.AddFriendOpcode,
            LocalSocialPackets.PartySearchOpcode,LocalSocialPackets.GuildBoardRequestOpcode,
            LocalSocialPackets.GuildBoardDetailOpcode,LocalSocialPackets.GuildBoardLegacyOpcode})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(world));
    }

    private sealed class Handler(LocalPartyWorld? world):IFrameHandler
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
                    await context.RecordResultAsync("LocalSocialObserved","social window opened; no finished-server reply");
                    return new("PENDING","Social window has no server reply in the finished capture");
                case LocalSocialPackets.AddFriendOpcode:
                    var nameBytes=LocalSocialPackets.ReadAddFriend(packet.Body);
                    string name=NameEncoding.GetString(nameBytes);
                    ushort? target=null;bool online=false;
                    if(world is not null&&await world.FindPeerByNameAsync(context.Session,name,token) is {} peer)
                    {
                        target=peer.Actor;name=peer.Name;online=true;
                    }
                    if(target is null)
                    {
                        var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
                        var character=account?.Characters.FirstOrDefault(c=>LocalEntryRules.NameKey(c.Name)==LocalEntryRules.NameKey(name));
                        if(character is not null){target=character.Id;name=character.Name;}
                    }
                    if(target is null)
                    {
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                            LocalSocialPackets.AddFriendOpcode,packet.Sequence,[0,0x15]),token);
                        await context.RecordResultAsync("LocalAddFriendNotFound",$"name={name}; no matching online/local character");
                        return new("LocalAddFriendNotFound","Friend target was not found");
                    }
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                        LocalSocialPackets.AddFriendOpcode,packet.Sequence,[1]),token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,FriendNoticeOpcode,packet.Sequence,
                        FriendNotice(target.Value,nameBytes,online)),token);
                    await context.RecordResultAsync("LocalAddFriend",$"actor={target}; name={name}; online={online}");
                    return new("LocalAddFriend",$"Friend row sent for actor {target}");
                case LocalSocialPackets.PartySearchOpcode:
                    LocalSocialPackets.ReadPartySearch(packet.Body);
                    // ACK1396 成功分支客户端不读尾部；列表本身由 0/9 目录快照提供（同台服 SendPartyList）。
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                        LocalSocialPackets.PartySearchOpcode,packet.Sequence,[1]),token);
                    if(world is not null)await world.SendDirectoryAsync(context.Session,token);
                    await context.RecordResultAsync("LocalPartySearch","ACK1396 + 0/9 party directory snapshot");
                    return new("LocalPartySearch","Party directory sent");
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
        private static byte[] FriendNotice(ushort actor,ReadOnlySpan<byte> name,bool online)
        {
            var writer=new PacketWriter(48).U16(actor).U8(0).U32((uint)name.Length).Raw(name).U8(online?(byte)1:(byte)0);
            return writer.Bytes();
        }
    }
}
