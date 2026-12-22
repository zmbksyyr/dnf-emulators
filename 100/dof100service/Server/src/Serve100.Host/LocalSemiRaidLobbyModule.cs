using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 半团本频道登录完成后把角色送到招募区。成品服 73 号频道登录后主动下发 N23/N24 到城镇 85/1 (680,130)；
/// 62、71 号频道的包没有解密，坐标取自 PVF [recruiting area]（62）和参考文档的城镇 93/1（71），属于推断。
/// </summary>
public static class LocalSemiRaidLobbyModule
{
    private static LocalTownPoint? Recruiting(int channel)=>channel switch
    {
        LocalChannelCatalog.EvildomWarId=>new(67,1,891,291,5),
        LocalChannelCatalog.ExileId=>new(93,1,990,328,5),
        LocalChannelCatalog.BlackCrowId=>new(85,1,680,130,5),
        _=>null
    };
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Login(route.Value,world)):route;
    }
    private sealed class Login(IFrameHandler inner,LocalPartyWorld? world):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome!="LocalEntryTownReady"||Recruiting(context.ChannelId) is not {} point
                ||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account)return result;
            var owner=context.Session;
            var target=new LocalGmSelection(owner.Id,account.Account,character.Id,account.Epoch,
                owner.Snapshot.Get<LocalChannelState>()?.SelectionGeneration);
            var moved=await owner.SubmitAsync(new LocalSemiRaidLobbyCommand(target,point),token);
            if(moved.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay,State.Selected:{} arrived}
                &&target.Matches(owner.Id,owner.Snapshot))
            {
                var actor=LocalEntryModule.View(arrived);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,23,packet.Sequence,LocalEntryPackets.Area(actor)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,packet.Sequence,LocalEntryPackets.Town(actor)),token);
                if(world is not null)await world.UpdateTownAsync(owner,actor,token);
                await context.RecordResultAsync("SemiRaidLobby",$"channel={context.ChannelId} town={point.Town} area={point.Area}");
            }
            else await context.RecordResultAsync("SemiRaidLobbyRejected",moved.Status);
            return result;
        }
    }
}
