using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 半团本频道登录完成后把角色送到招募区。成品服 73 号频道登录后主动下发 N23/N24 到城镇 85/1 (680,130)；
/// 62、71 号频道的包没有解密，坐标取自 PVF [recruiting area]（62）和参考文档的城镇 93/1（71），属于推断。
/// </summary>
public static class LocalSemiRaidLobbyModule
{
    // A stored town transition is deliberately separate from an inventory
    // transaction. Only the host chooses a point, never a packet coordinate.
    internal static async ValueTask WaitingAsync(RouteContext context,ushort sequence,LocalPartyWorld? world,CancellationToken token)
    {
        LocalTownPoint? point=context.ChannelId switch
        {
            LocalChannelCatalog.EvildomWarId=>new(67,2,468,208,5),
            LocalChannelCatalog.ExileId=>LocalExileReconnectCommand.Waiting,
            LocalChannelCatalog.BlackCrowId=>new(85,2,350,220,5),
            _=>null
        };
        var owner=context.Session;
        if(point is not {} waiting||owner.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} c} account
            ||LocalTownRules.Point(c)==waiting)return;
        var target=new LocalGmSelection(owner.Id,account.Account,c.Id,account.Epoch,owner.Snapshot.Get<LocalChannelState>()?.SelectionGeneration);
        var moved=await owner.SubmitAsync(new LocalSemiRaidLobbyCommand(target,waiting),token);
        if(moved.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay,State.Selected:{} arrived}
            ||!target.Matches(owner.Id,owner.Snapshot))
        {
            await context.RecordResultAsync("SemiRaidWaitingRejected",moved.Status);
            return;
        }
        var view=LocalEntryModule.View(arrived);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,23,sequence,LocalEntryPackets.Area(view)),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,sequence,LocalEntryPackets.Town(view)),token);
        if(world is not null)await world.UpdateTownAsync(owner,view,token);
    }

    internal static bool PendingBoss(RouteContext context)
    {
        var snapshot=context.Session.Snapshot;
        return snapshot.Get<LocalDungeonState>() is {} run&&snapshot.Get<LocalAccountSnapshot>() is {} account
            &&snapshot.Get<LocalDungeonPendingConfirmationState>()?.Current(account,run)==true;
    }

    internal static LocalTownPoint? Recruiting(int channel)=>channel switch
    {
        LocalChannelCatalog.EmpireArenaId=>new(48,0,543,255,5),
        LocalChannelCatalog.NormalFiendwarId=>new(115,0,862,345,5),
        LocalChannelCatalog.DarkDimensionId=>new(79,0,1080,360,5),
        LocalChannelCatalog.AeternaId=>new(47,0,474,234,5),
        LocalRoad.NormalChannel=>new(65,0,474,234,5),
        LocalRoad.TrialChannel=>new(129,0,474,234,5),
        LocalChannelCatalog.EvildomWarId=>new(67,1,891,291,5),
        LocalChannelCatalog.ExileId=>new(93,1,990,328,5),
        LocalChannelCatalog.BlackCrowId=>new(85,1,680,130,5),
        _=>null
    };
    // 进城后再发一次 N23/N24 会清掉客户端排队的小地图初始化，所以永恒大陆的首个场景直接给 47/0。
    internal static LocalTownPoint? FirstScene(int channel,LocalCharacter character)
        =>channel==LocalChannelCatalog.AeternaId&&LocalAeternaEncounter.Unlocked(character)?Recruiting(channel):null;
    internal static async ValueTask SendDarkBoard(RouteContext context,ushort sequence,LocalDarkBoard board,CancellationToken token)
    {
        // 本版 N1867 为 i16，N1933 为狩猎状态、周四重置秒、个人贡献、阻截进度、下一次元。
        var state=new byte[20];
        BitConverter.TryWriteBytes(state,2);
        BitConverter.TryWriteBytes(state.AsSpan(4),board.Reset);
        BitConverter.TryWriteBytes(state.AsSpan(8),board.Personal);
        BitConverter.TryWriteBytes(state.AsSpan(12),Math.Min(110,board.Total));
        BitConverter.TryWriteBytes(state.AsSpan(16),board.Next);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1867,sequence,BitConverter.GetBytes((short)board.Guard)),token);
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1933,sequence,state),token);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner,
        LocalPartyWorld? world=null,LocalSemiRaidReconnect? reconnect=null,ILocalAssetsStore? assets=null)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:120 or 143}
                ?new(route.Key,new Login(route.Value,world,reconnect,assets)):route;
    }
    private sealed class Login(IFrameHandler inner,LocalPartyWorld? world,LocalSemiRaidReconnect? reconnect,ILocalAssetsStore? assets):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(result.Outcome!="LocalEntryTownReady"
                ||context.Session.Snapshot.Get<LocalAccountSnapshot>() is not {Selected:{} character} account)return result;
            if(reconnect is not null&&await reconnect.ResumeAsync(context,packet,world,token))return result;
            if(Recruiting(context.ChannelId) is not {} point)return result;
            if(LocalRoad.Channel(context.ChannelId)&&(!LocalRoad.Unlocked(character)||!LocalFestivalCalendar.Active(LocalRoad.Event)))
                return result;
            var owner=context.Session;
            var target=new LocalGmSelection(owner.Id,account.Account,character.Id,account.Epoch,
                owner.Snapshot.Get<LocalChannelState>()?.SelectionGeneration);
            var moved=await owner.SubmitAsync(new LocalSemiRaidLobbyCommand(target,point),token);
            if(moved.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.TownAreaChanged or LocalEntryStatus.TownAreaReplay,State.Selected:{} arrived}
                &&target.Matches(owner.Id,owner.Snapshot))
            {
                var actor=LocalEntryModule.View(arrived);
                if(FirstScene(context.ChannelId,character) is null)
                {
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,23,packet.Sequence,LocalEntryPackets.Area(actor)),token);
                    await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,24,packet.Sequence,LocalEntryPackets.Town(actor)),token);
                }
                if(world is not null)await world.UpdateTownAsync(owner,actor,token);
                if(context.ChannelId==LocalChannelCatalog.DarkDimensionId&&assets is not null&&LocalDarkDimension.Allowed(arrived))
                {
                    var history=await assets.ReadAbaddonHistoryAsync(owner.Snapshot.Get<LocalAccountSnapshot>()!,token);
                    if(target.Matches(owner.Id,owner.Snapshot))
                        await SendDarkBoard(context,packet.Sequence,LocalDarkDimension.Read(history,arrived.Id,DateTimeOffset.UtcNow),token);
                }
                await context.RecordResultAsync("SemiRaidLobby",$"channel={context.ChannelId} town={point.Town} area={point.Area}");
            }
            else await context.RecordResultAsync("SemiRaidLobbyRejected",moved.Status);
            return result;
        }
    }
}
