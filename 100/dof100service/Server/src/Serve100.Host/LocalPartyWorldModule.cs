using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 100CN 城镇组队请求的 Host 适配：C2S 1/10(邀请/菜单)、1/11(应答)、1/14(踢人)、
/// 1/121(转队长)、1/166(刷新血蓝)、1/17(聊天)、1/2(路径回报)。业务状态全部在
/// <see cref="LocalPartyWorld"/> 内串行提交；本类只做有界解析与 BodyProbe。
/// </summary>
public sealed class LocalPartyWorldModule(LocalPartyWorld world) : IFrameHandler,IBodyProbe
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world)
    {
        foreach(var route in inner)yield return route;
        if(world is null)yield break;
        var module=new LocalPartyWorldModule(world);
        // C12 的普通建队体在原生块填充下可能以 0 结尾；用现有解析器挑选
        // 真实的 15B（预设）/19+N（自定义）长度，避免被裁短。
        BodyProbes.Register(12,new ParseBodyProbe(body=>LocalPartyCreatePackets.Read(body)));
        foreach(ushort opcode in new ushort[]{LocalPartyWorldPackets.InviteRequestOpcode,LocalPartyWorldPackets.InviteAnswerOpcode,
            LocalPartyWorldPackets.KickOpcode,LocalPartyWorldPackets.LeaderOpcode,LocalPartyWorldPackets.VitalsRequestOpcode,
            LocalPartyWorldPackets.ChatOpcode,LocalPartyWorldPackets.PathReportOpcode})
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
                case LocalPartyWorldPackets.InviteAnswerOpcode: LocalPartyWorldPackets.ReadPeerAnswer(packet.Body);break;
                case LocalPartyWorldPackets.KickOpcode:
                case LocalPartyWorldPackets.LeaderOpcode: LocalPartyWorldPackets.ReadSlot(packet.Body);break;
                case LocalPartyWorldPackets.VitalsRequestOpcode: LocalPartyWorldPackets.ReadEmpty(packet.Body);break;
                case LocalPartyWorldPackets.ChatOpcode:
                    // 模式 1 悄悄话带目标名尾部，按 LocalFriendPackets 的有界语法探测长度。
                    if(packet.Body.Length>0&&packet.Body[0]==LocalFriendPackets.WhisperMode)LocalFriendPackets.ReadWhisper(packet.Body);
                    else LocalPartyWorldPackets.ReadChat(packet.Body);
                    break;
                case LocalPartyWorldPackets.PathReportOpcode: LocalPartyWorldPackets.ReadPathReport(packet.Body);break;
            }
            return true;
        }
        catch(ProtocolException){return false;}
    }

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        switch(packet.Opcode)
        {
            case LocalPartyWorldPackets.InviteRequestOpcode:
                await world.InviteAsync(context.Session,LocalPartyWorldPackets.ReadPeerRequest(packet.Body),packet.Sequence,token);
                return new("LocalPartyInvite","Handled by town world");
            case LocalPartyWorldPackets.InviteAnswerOpcode:
                await world.AnswerAsync(context.Session,LocalPartyWorldPackets.ReadPeerAnswer(packet.Body),packet.Sequence,token);
                return new("LocalPartyAnswer","Handled by town world");
            case LocalPartyWorldPackets.KickOpcode:
                await world.KickAsync(context.Session,LocalPartyWorldPackets.ReadSlot(packet.Body),packet.Sequence,token);
                return new("LocalPartyKick","Handled by town world");
            case LocalPartyWorldPackets.LeaderOpcode:
                await world.LeaderAsync(context.Session,LocalPartyWorldPackets.ReadSlot(packet.Body),packet.Sequence,token);
                return new("LocalPartyLeader","Handled by town world");
            case LocalPartyWorldPackets.VitalsRequestOpcode:
                LocalPartyWorldPackets.ReadEmpty(packet.Body);
                await world.RefreshVitalsAsync(context.Session,token);
                return new("LocalPartyRefresh","Handled by town world");
            case LocalPartyWorldPackets.ChatOpcode when packet.Body.Length>0&&packet.Body[0]==LocalFriendPackets.WhisperMode:
                await world.WhisperAsync(context.Session,LocalFriendPackets.ReadWhisper(packet.Body),token);
                return new("LocalWhisper","Handled by town world");
            case LocalPartyWorldPackets.ChatOpcode:
                var (mode,text)=LocalPartyWorldPackets.ReadChat(packet.Body);
                await world.ChatAsync(context.Session,mode,text,token);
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
}
