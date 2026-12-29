using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>快捷聊天（C368）、游戏开关（C1932）、城镇队伍列表（C105、C379）和通知查询（C469）。</summary>
public static class LocalMenuModule
{
    private const ushort Parties=105, PartyRefresh=379, Notice=469, NoticeState=402;
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(ILocalDocumentStore store,LocalPartyWorld? world)
    {
        BodyProbes.Register(LocalGameOptionPackets.PhraseOpcode,new ParseBodyProbe(body=>LocalGameOptionPackets.ReadPhrases(body)));
        BodyProbes.Register(LocalGameOptionPackets.SwitchOpcode,new ParseBodyProbe(body=>LocalGameOptionPackets.WithSwitch(0,body)));
        foreach(ushort opcode in new[]{LocalGameOptionPackets.PhraseOpcode,LocalGameOptionPackets.SwitchOpcode,Parties,PartyRefresh,Notice})
            yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode),new Handler(store,world));
    }

    private sealed class Handler(ILocalDocumentStore store,LocalPartyWorld? world):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            switch(packet.Opcode)
            {
                case LocalGameOptionPackets.PhraseOpcode when account is not null:
                    var (page,data)=LocalGameOptionPackets.ReadPhrases(packet.Body);
                    await LocalQuickPhrases.SaveAsync(store,account,old=>page==0?old with {First=data}:old with {Second=data},token);
                    break;
                case LocalGameOptionPackets.SwitchOpcode when account is not null:
                    await LocalQuickPhrases.SaveAsync(store,account,old=>old with {Flags=LocalGameOptionPackets.WithSwitch(old.Flags,packet.Body)},token);
                    break;
                case Parties or PartyRefresh when world is not null:
                    await world.SendDirectoryAsync(context.Session,token);
                    break;
                case Notice:
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,NoticeState,packet.Sequence,[0]),token);
                    break;
            }
            return new("LocalMenu",packet.Opcode.ToString());
        }
    }
}
