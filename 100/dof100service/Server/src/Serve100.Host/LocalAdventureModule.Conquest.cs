using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class LocalAdventureModule
{
    private sealed record ConquestAlarm(long Due,LocalMercenaryRules Rules);
    private static readonly ConditionalWeakTable<GameSession,ConquestAlarm> Alarms=new();
    private static int RestUntil(LocalMercenaryRole? role,DateTimeOffset now)
        =>role!=null&&role.ReadyAt>now.ToUnixTimeSeconds()?(int)Math.Min(role.ReadyAt,int.MaxValue):0;

    internal static LocalMercenaryPackets.ConquestView? ConquestView(LocalMercenaryState state,LocalMercenaryRules rules)
    {
        if(state.Conquest is not {} book||rules.Conquest is not {} catalog)return null;
        var rows=new List<LocalMercenaryPackets.ConquestRow>();
        foreach(var stage in catalog.Stages.Values)
        {
            var run=book.Runs.FirstOrDefault(r=>r.Dungeon==stage.Dungeon);
            var seats=new PacketWriter();
            if(run!=null)
                foreach(long key in run.Members)
                    if(key>LocalSquadParty.CharacterBase)seats.I32(0).I32(1).U32((uint)(key-LocalSquadParty.CharacterBase));
                    else seats.I32((int)key).I32(0).I32(0);
            rows.Add(new(stage.Area,stage.Position,stage.Dungeon,book.Cleared.Contains(stage.Dungeon),
                run?.Attributes??[],(int)(run?.Started??0),(int)(run?.Started+stage.Duration??0),
                (int)(run?.Online??0),(int)(run?.Last??0),run==null?0:catalog.Score(run),run?.Ready==true,
                seats.Bytes(),stage.Reward.TemplateId,stage.Quantity,stage.Rubies,stage.Box.TemplateId));
        }
        return new(book.Area,rows,book.Claims);
    }

    // 在既有连接时钟上只安排最近一次就绪或整备结束。进城后先恢复未领取队伍，不自动发奖。
    private static void PlanConquest(GameSession session,LocalMercenaryState state,LocalMercenaryRules rules,bool login=false)
    {
        if(state.Conquest is not {} book||rules.Conquest==null){Alarms.Remove(session);return;}
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long next=book.Runs.Where(r=>!r.Ready).Select(r=>r.Last+(r.Ends-r.Last+1)/2)
            .Concat(state.Roles.Where(r=>r.ReadyAt>now).Select(r=>r.ReadyAt)).DefaultIfEmpty(0).Min();
        if(login&&(!book.Runs.IsEmpty||next>0))next=now;
        if(next<=0)Alarms.Remove(session);
        else Alarms.AddOrUpdate(session,new(next,rules));
    }

    internal static bool ConquestDue(GameSession session,long now)
        =>Alarms.TryGetValue(session,out var alarm)&&now>=alarm.Due&&
            session.Snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,Selected:not null}
            &&session.Snapshot.Get<LocalDungeonState>() is not {Phase:not LocalDungeonPhase.Idle};

    internal static async ValueTask ConquestPulseAsync(RouteContext context,CancellationToken token)
    {
        var session=context.Session;
        if(!ConquestDue(session,DateTimeOffset.UtcNow.ToUnixTimeSeconds())||!Alarms.TryGetValue(session,out var alarm))return;
        Alarms.Remove(session);
        var effect=await session.SubmitAsync(new LocalAdventureCommand(LocalAdventurePackets.ProfileOpcode),token);
        if(effect.Outcome is not LocalAdventureOutcome {Accepted:true,Profile:{} profile} outcome||
            !ReferenceEquals(session.Snapshot.Get<LocalAccountSnapshot>(),outcome.Account))return;
        PlanConquest(session,profile.Mercenary,alarm.Rules);
        foreach(var row in SquadPackets(outcome.Account,profile,alarm.Rules))
            if(row.Op is 1880 or 1882 or 1969 or 1970)
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,row.Op,0,row.Body),token);
    }
}
