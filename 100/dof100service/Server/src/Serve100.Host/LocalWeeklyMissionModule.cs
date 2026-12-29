using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalWeeklyMissionModule
{
    private sealed class Projection{public byte[]? Body;public long Week;public ushort? Character;}
    private static readonly ConditionalWeakTable<GameSession,Projection> Sent=new();

    public static byte[] State(LocalWeeklyMissionState state,LocalAccountSnapshot account)
    {
        // 客户端用名字判断当前角色是否已绑定，改名后要发新名字。
        string Name(LocalWeeklyMissionClaimer row)=>account.Characters.FirstOrDefault(character=>character.Id==row.Character)?.Name??row.Name;
        return LocalWeeklyMissionPackets.State(LocalWeeklyMissionRules.Points(state),
            state.Claimers.FirstOrDefault(row=>row.Character==account.Selected?.Id)?.Grades??0,
            LocalWeeklyMissionRules.Missions.Select(row=>state.Progress.GetValueOrDefault(row.Id)).ToArray(),
            state.Claimers.Select(row=>new LocalWeeklyMissionRow(row.Character,Name(row))).ToArray());
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> routes,
        TimeProvider? clock=null)
    {
        // 档位 0 的请求末尾全是零，不注册探针会被当作补齐裁掉。
        BodyProbes.Register(LocalWeeklyMissionPackets.ClaimOpcode,new ParseBodyProbe(body=>LocalWeeklyMissionPackets.ReadClaim(body)));
        foreach(var route in routes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:42 or 46 or 71 or 72 or 1715}
                ?new(route.Key,new RefreshHandler(route.Value,clock??TimeProvider.System)):route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalWeeklyMissionPackets.ClaimOpcode),new ClaimHandler());
    }

    /// <summary>发送当前状态。没有接活动存档的宿主或存档损坏时不发；非强制时内容没变也不发。</summary>
    public static async ValueTask<bool> PushAsync(RouteContext context,ushort sequence,bool force,CancellationToken token)
    {
        if(!LocalFestivalCalendar.Active(2615))return false;
        LocalWeeklyMissionOutcome? outcome;
        try{outcome=(await context.Session.SubmitAsync(new LocalWeeklyMissionQuery(),token)).Outcome as LocalWeeklyMissionOutcome;}
        catch(NotSupportedException){return false;}
        return outcome is {Result:LocalWeeklyMissionStatus.Unchanged}&&await SendAsync(context,sequence,outcome,force,token);
    }
    private static async ValueTask<bool> SendAsync(RouteContext context,ushort sequence,LocalWeeklyMissionOutcome outcome,bool force,CancellationToken token)
    {
        byte[] body=State(outcome.State,outcome.Account);
        var last=Sent.GetOrCreateValue(context.Session);
        lock(last)
        {
            if(!force&&last.Week==outcome.State.Week&&last.Character==outcome.Account.Selected?.Id
                &&last.Body is {} previous&&previous.AsSpan().SequenceEqual(body))return false;
            last.Week=outcome.State.Week;
            last.Character=outcome.Account.Selected?.Id;
            last.Body=body;
        }
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,LocalWeeklyMissionPackets.StateOpcode,sequence,body),token);
        return true;
    }

    // 窗口只读最近一次 N2110。翻牌提交特殊奖励，心跳只在换周或还没有当前角色的投影时读库。
    private sealed class RefreshHandler(IFrameHandler inner,TimeProvider clock):IFrameHandler,IBodyProbe
    {
        public bool Accepts(WirePacket packet)=>inner is not IBodyProbe probe||probe.Accepts(packet);
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var result=await inner.HandleAsync(packet,context,token);
            if(packet.Opcode==1715)
            {
                var snapshot=context.Session.Snapshot;
                if(result.Outcome!="LocalPing"||snapshot.Get<LocalAccountSnapshot>() is not {Phase:LocalEntryPhase.TownReady,Selected:{} actor}
                    ||snapshot.Get<LocalChannelState>()?.Kind is LocalChannelKind.FreeDuel or LocalChannelKind.RankedDuel)return result;
                var last=Sent.GetOrCreateValue(context.Session);
                var week=LocalOculusEntryRules.Periods(clock.GetUtcNow()).Week;
                lock(last)if(last.Character==actor.Id&&last.Week>=week)return result;
            }
            await PushAsync(context,packet.Sequence,false,token);
            return result;
        }
    }
    private sealed class ClaimHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            int grade=LocalWeeklyMissionPackets.ReadClaim(packet.Body);
            var last=Sent.GetOrCreateValue(context.Session);
            LocalWeeklyMissionCommand request;
            lock(last)request=new(grade,last.Body==null?null:last.Week,last.Character);
            var result=await context.Session.SubmitAsync(request,token);
            var outcome=result.Outcome as LocalWeeklyMissionOutcome
                ??throw new ProtocolException("Weekly mission claim owner omitted its outcome");
            await context.RecordResultAsync("LocalWeeklyMission"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {outcome.Reason,Grade=grade,Character=outcome.Account.Selected?.Id,ClientUI="NOT_OBSERVED"}));
            bool changed=outcome.Result==LocalWeeklyMissionStatus.Changed;
            await Send(1,LocalWeeklyMissionPackets.ClaimOpcode,LocalWeeklyMissionPackets.Claimed(changed));
            if(changed)
                foreach(var (opcode,body) in LocalCommerceModule.MailboxProjection(outcome.Account))await Send(0,opcode,body);
            if(outcome.State.Version.Length!=0)await SendAsync(context,packet.Sequence,outcome,true,token);
            return new("LocalWeeklyMission"+outcome.Result,outcome.Reason);
            ValueTask Send(byte cls,ushort opcode,byte[] body)
                =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body),token);
        }
    }
}
