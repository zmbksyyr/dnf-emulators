using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 100CN 城镇组队请求的 Host 适配：C2S 1/10(邀请/菜单)、1/11(应答)、1/14(踢人)、
/// 1/121(转队长)、1/166(刷新血蓝)、1/17(聊天)、1/416(带物品的聊天和喇叭)、1/2(路径回报)。业务状态全部在
/// <see cref="LocalPartyWorld"/> 内串行提交；本类只做有界解析与 BodyProbe。
/// </summary>
public sealed class LocalPartyWorldModule(LocalPartyWorld world) : IFrameHandler,IBodyProbe
{
    // N9 creates the local party panel. N153 supplies its shared town condition
    // (one byte per member), independent of in-dungeon HP and MP.
    internal static byte[] SoloVitals(LocalCharacter actor)=>
        LocalPartyWorldPackets.Vitals([new(actor.Id,LocalEntryModule.View(actor).Stats[84],0,0,0)]);

    internal static async ValueTask SendSoloRosterAsync(RouteContext context,ushort sequence,LocalCharacter actor,
        byte[] roster,CancellationToken token)
    {
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,9,sequence,roster),token);
        if(context.NativePartyNotices)
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                LocalPartyWorldPackets.VitalsNoticeOpcode,sequence,SoloVitals(actor)),token);
    }

    private static byte[]? RaidLobbyVitals(RouteContext context)
    {
        // A solo raid has a native local party but no squad in LocalPartyWorld.
        var snapshot=context.Session.Snapshot;
        if(!context.NativePartyNotices||snapshot.Get<LocalRaidState>() is not {Key:>0} raid||raid.Channel!=context.ChannelId
            ||!(raid.ValidClassic||raid.ValidSiroco||raid.ValidOzma)
            ||snapshot.Get<LocalChannelState>() is not {Ready:true,Position:{} position} channel
            ||!LocalRaid.IsLobby(channel.Kind)||position.Town!=LocalRaid.Town(channel.Kind)
            ||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor} account
            ||!LocalEntryRules.Owns(account,context.Session.Id,context.Session.Account)
            ||snapshot.Get<LocalDungeonState>() is {Phase:not LocalDungeonPhase.Idle}
            ||snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||LocalRaidModule.OnlineMembers(context) is not [{Actor:var member}]||member!=actor.Id)return null;
        return SoloVitals(actor);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world)
    {
        if(world is null)
        {
            foreach(var route in inner)yield return route;
            yield break;
        }
        var module=new LocalPartyWorldModule(world);
        foreach(ushort opcode in LocalUpgradeRoomPackets.Commands)
        {
            BodyProbes.Register(opcode,new ParseBodyProbe(body=>LocalUpgradeRoomPackets.Read(opcode,body)));
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),module);
        }
        var moveKey=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,19);
        // C19：交易栏（list 4）的进出由交易 owner 处理；交易进行中拒绝其他背包移动，其余照常交给原处理器。
        foreach(var route in inner)yield return route.Key==moveKey?new(route.Key,new TradeMoveHandler(world,route.Value)):route;
        var stateKey=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,LocalTradePackets.StateOpcode);
        if(!inner.Any(r=>r.Key==stateKey))
        {
            yield return new(stateKey,module);
            BodyProbes.Register(LocalTradePackets.StateOpcode,module);
        }
        // C12 的普通建队体在原生块填充下可能以 0 结尾；用现有解析器挑选
        // 真实的 15B（预设）/19+N（自定义）长度，避免被裁短。
        BodyProbes.Register(12,new ParseBodyProbe(body=>LocalPartyCreatePackets.Read(body)));
        foreach(ushort opcode in new ushort[]{LocalPartyWorldPackets.InviteRequestOpcode,LocalPartyWorldPackets.InviteAnswerOpcode,
            LocalPartyWorldPackets.KickOpcode,LocalPartyWorldPackets.LeaderOpcode,LocalPartyWorldPackets.VitalsRequestOpcode,
            LocalPartyWorldPackets.ChatOpcode,LocalMegaphonePackets.LinkedRequest,LocalPartyWorldPackets.PathReportOpcode,
            LocalPartyWorldPackets.ReserveLeaveOpcode})
        {
            var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,opcode);
            if(inner.Any(r=>r.Key==key))continue;
            yield return new(key,module);
            BodyProbes.Register(opcode,module);
        }
    }

    public bool Accepts(WirePacket packet)
    {
        if(packet.Transport!=TransportKind.Game)return true;
        try
        {
            switch(packet.Opcode)
            {
                case LocalPartyWorldPackets.InviteRequestOpcode: LocalPartyWorldPackets.ReadPeerRequest(packet.Body);break;
                case LocalPartyWorldPackets.InviteAnswerOpcode when packet.Body.Length>=3&&packet.Body[2]==LocalTradePackets.Kind:
                    LocalTradePackets.ReadAnswer(packet.Body);break;
                case LocalPartyWorldPackets.InviteAnswerOpcode: LocalPartyWorldPackets.ReadPeerAnswer(packet.Body);break;
                case LocalPartyWorldPackets.KickOpcode:
                case LocalPartyWorldPackets.LeaderOpcode: LocalPartyWorldPackets.ReadSlot(packet.Body);break;
                case LocalPartyWorldPackets.ReserveLeaveOpcode: LocalPartyWorldPackets.ReadReserveLeave(packet.Body);break;
                case LocalPartyWorldPackets.VitalsRequestOpcode: LocalPartyWorldPackets.ReadEmpty(packet.Body);break;
                case LocalMegaphonePackets.LinkedRequest:
                    if(!Serve100.Protocol.Native.NativeGameCodec.Enabled)return false;
                    if(packet.Body.Length>0&&LocalMegaphonePackets.IsMode(packet.Body[0]))
                        return LocalMegaphonePackets.TryRead(packet.Body,true,out _,out _,out _);
                    if(IsWhisper(packet))LocalFriendPackets.ReadWhisper(packet.Body,true);
                    else LocalPartyWorldPackets.ReadLinkedChat(packet.Body);
                    break;
                case LocalPartyWorldPackets.ChatOpcode:
                    if(IsWhisper(packet))LocalFriendPackets.ReadWhisper(packet.Body);
                    else if(!NativeMegaphone(packet))LocalPartyWorldPackets.ReadChat(packet.Body);
                    break;
                case LocalPartyWorldPackets.PathReportOpcode: LocalPartyWorldPackets.ReadPathReport(packet.Body);break;
                case LocalTradePackets.StateOpcode: LocalTradePackets.ReadState(packet.Body);break;
            }
            return true;
        }
        catch(ProtocolException){return false;}
    }

    private static bool NativeMegaphone(WirePacket packet)=>Serve100.Protocol.Native.NativeGameCodec.Enabled
        &&LocalPartyWorldPackets.IsMegaphoneRequest(packet.Body);
    private static bool IsWhisper(WirePacket packet)=>packet.Body.Length>0&&LocalFriendPackets.IsWhisperMode(packet.Body[0]);

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        if(LocalUpgradeRoomPackets.Commands.Contains(packet.Opcode))
            return await world.UpgradeRoomAsync(packet,context,token);
        switch(packet.Opcode)
        {
            case LocalPartyWorldPackets.InviteRequestOpcode:
                await world.InviteAsync(context.Session,LocalPartyWorldPackets.ReadPeerRequest(packet.Body),packet.Sequence,token);
                return new("LocalPartyInvite","Handled by town world");
            case LocalPartyWorldPackets.InviteAnswerOpcode when packet.Body.Length>=3&&packet.Body[2]==LocalTradePackets.Kind:
                var tradeAnswer=LocalTradePackets.ReadAnswer(packet.Body);
                await world.TradeAnswerAsync(context.Session,tradeAnswer,packet.Sequence,token);
                return new("LocalTradeAnswer",tradeAnswer.Refused?"refused":"accepted");
            case LocalTradePackets.StateOpcode:
                byte state=LocalTradePackets.ReadState(packet.Body);
                await world.TradeStateAsync(context.Session,state,packet.Sequence,token);
                return new("LocalTradeState",$"state={state}");
            case LocalPartyWorldPackets.InviteAnswerOpcode:
                await world.AnswerAsync(context.Session,LocalPartyWorldPackets.ReadPeerAnswer(packet.Body),packet.Sequence,token);
                return new("LocalPartyAnswer","Handled by town world");
            case LocalPartyWorldPackets.KickOpcode:
                await world.KickAsync(context.Session,LocalPartyWorldPackets.ReadSlot(packet.Body),packet.Sequence,token);
                return new("LocalPartyKick","Handled by town world");
            case LocalPartyWorldPackets.ReserveLeaveOpcode:
                await world.ReserveLeaveAsync(context.Session,LocalPartyWorldPackets.ReadReserveLeave(packet.Body),packet.Sequence,token);
                return new("LocalPartyReserveLeave");
            case LocalPartyWorldPackets.LeaderOpcode:
                await world.LeaderAsync(context.Session,LocalPartyWorldPackets.ReadSlot(packet.Body),packet.Sequence,token);
                return new("LocalPartyLeader","Handled by town world");
            case LocalPartyWorldPackets.VitalsRequestOpcode:
                LocalPartyWorldPackets.ReadEmpty(packet.Body);
                if(context.Session.Snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Oculus
                    &&!await world.PartyHasMultipleMembersAsync(context.Session,token))
                {
                    if(LocalOculusModule.LobbyVitals(context) is {} body)
                        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                            LocalPartyWorldPackets.VitalsNoticeOpcode,packet.Sequence,body),token);
                    return new("LocalOculusPartyRefresh");
                }
                if(context.Session.Snapshot.Get<LocalRaidState>() is {Key:>0}
                    &&!await world.PartyHasMultipleMembersAsync(context.Session,token)
                    &&RaidLobbyVitals(context) is {} vitals)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,
                        LocalPartyWorldPackets.VitalsNoticeOpcode,packet.Sequence,vitals),token);
                    return new("LocalRaidPartyRefresh");
                }
                await world.RefreshVitalsAsync(context.Session,token);
                return new("LocalPartyRefresh","Handled by town world");
            case LocalPartyWorldPackets.ChatOpcode or LocalMegaphonePackets.LinkedRequest when
                (packet.Opcode==LocalMegaphonePackets.LinkedRequest&&!Serve100.Protocol.Native.NativeGameCodec.Enabled)
                ||packet.Body.Length==0||!LocalMegaphonePackets.IsMode(packet.Body[0])&&!Accepts(packet):
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                    LocalPartyWorldPackets.ChatUnavailable()),token);
                return new("LocalChatRejected");
            case LocalPartyWorldPackets.ChatOpcode or LocalMegaphonePackets.LinkedRequest when IsWhisper(packet):
                await world.WhisperAsync(context.Session,LocalFriendPackets.ReadWhisper(packet.Body,
                    packet.Opcode==LocalMegaphonePackets.LinkedRequest),token,packet.Sequence);
                return new("LocalWhisper","Handled by town world");
            case LocalMegaphonePackets.LinkedRequest or LocalPartyWorldPackets.ChatOpcode when LocalMegaphonePackets.IsMode(packet.Body[0]):
                if(Serve100.Protocol.Native.NativeGameCodec.Enabled
                    &&LocalMegaphonePackets.TryRead(packet.Body,packet.Opcode==LocalMegaphonePackets.LinkedRequest,
                        out ushort slot,out var message,out var links)
                    &&await world.MegaphoneAsync(context.Session,packet.Body[0],slot,message,links,packet.Sequence,token))
                    return new("LocalMegaphoneCommitted");
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,packet.Opcode,packet.Sequence,
                    packet.Body is [LocalMegaphone.ChannelMode,..]?LocalMegaphonePackets.ChannelRejected():LocalPartyWorldPackets.ChatUnavailable()),token);
                return new("LocalMegaphoneRejected");
            case LocalMegaphonePackets.LinkedRequest:
                var linked=LocalPartyWorldPackets.ReadLinkedChat(packet.Body);
                await world.ChatAsync(context.Session,linked.Mode,linked.Text,token,packet.Sequence,linked.Links);
                return new("LocalLinkedChat","Handled by town world");
            case LocalPartyWorldPackets.ChatOpcode:
                var (mode,text,room)=LocalPartyWorldPackets.ReadChat(packet.Body);
                await world.ChatAsync(context.Session,mode,text,token,packet.Sequence,liveRoomId:room);
                return new("LocalPartyChat","Handled by town world");
            case LocalPartyWorldPackets.PathReportOpcode:
                var report=LocalPartyWorldPackets.ReadPathReport(packet.Body);
                if(!await world.PathReportAsync(context.Session,report,packet.Sequence,token))
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,
                        LocalPartyWorldPackets.PathReportOpcode,packet.Sequence,LocalPartyWorldPackets.PathReportAccepted()),token);
                return new("LocalPartyPathReport",$"nat={report.Nat}; mtu={report.Mtu}; port={report.Port}");
            default:throw new ProtocolException("Unregistered town world opcode");
        }
    }

    private sealed class TradeMoveHandler(LocalPartyWorld world,IFrameHandler inner) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var move=LocalAssetsPackets.ReadMove(packet.Body);
            if(await world.TradeMoveAsync(context.Session,move,packet.Sequence,token))
                return new("LocalTradeMove",$"{move.SourceList}/{move.SourceSlot}->{move.DestinationList}/{move.DestinationSlot} count={move.Count}");
            if(await world.InTradeAsync(context.Session,token))
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,
                    LocalAssetsPackets.MoveRejected(move.SourceList,move.DestinationList)),token);
                return new("LocalTradeMoveBlocked","Inventory is frozen while trading");
            }
            return await inner.HandleAsync(packet,context,token);
        }
    }
}
