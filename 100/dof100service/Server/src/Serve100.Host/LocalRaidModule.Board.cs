using Serve100.Game;
using Serve100.Protocol;
using static Serve100.Protocol.LocalRaidPackets;

namespace Serve100.Host;

public static partial class LocalRaidModule
{
    internal static async ValueTask PositionsAsync(RouteContext context,bool restore=false)
    {
        if(Connected.TryGetValue(context.Session,out var p)&&p.Team is {} team)
            await p.Directory.UpdateBoard(p,team,restore);
    }

    internal static async ValueTask<bool> ReportThroneAsync(RouteContext context,uint symbol,uint value,CancellationToken token)
    {
        if(!Connected.TryGetValue(context.Session,out var p)||p.Team is not {} team)return false;
        return await p.Directory.Throne(p,team,symbol,value,token);
    }

    private sealed partial class Directory
    {
        public async ValueTask<bool> Throne(Peer peer,Lobby team,uint symbol,uint value,CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                var snapshot=peer.Context.Session.Snapshot;
                if(!peer.Live||peer.Team!=team
                    ||team.State is not {ValidOzma:true,Guide.Normal:true,PaidEntry:LocalOzmaGuide.Ticket,Timer:{Running:true} clock}
                    ||clock.Elapsed(time)>=team.State.Limit
                    ||snapshot.Get<LocalRaidState>() is not {} current||current.Instance!=team.State.Instance||current.LastRun!=team.State.LastRun
                    ||snapshot.Get<LocalAccountSnapshot>() is not {Selected.Gameplay.Progression.Hp:>0} account
                    ||snapshot.Get<LocalDungeonState>() is not {} run||!run.Current(account))return false;
                int squad=team.Seats.Single(s=>s.Online==peer).Squad;
                int elapsed=clock.Elapsed(time);
                var tick=ThronePositions(team,elapsed);
                long? counterMs=symbol==257&&team.Seats.Count>1?Environment.TickCount64:null;
                var guide=tick.ReportThrone(run,squad,symbol,value,elapsed,counterMs);
                await SyncThrone(team,guide??tick,elapsed);
                return guide!=null;
            }
            finally{gate.Release();}
        }

        private static LocalOzmaRun ThronePositions(Lobby team,int elapsed)
        {
            byte squads=0,rooms=0;
            foreach(var seat in team.Seats)
            {
                if(seat.Squad is <1 or >3||seat.Online is not {Live:true} member
                    ||member.Context.Session.Snapshot.Get<LocalDungeonState>() is not {Definition:{} map} run
                    ||!LocalOzmaRun.OccupiesThrone(run))continue;
                squads|=(byte)(1<<(seat.Squad-1));
                rooms|=(byte)(1<<(int)(map.Id-100000610));
            }
            return team.State.Guide.AdvanceThrone(elapsed,squads,rooms,team.Seats.Count==1);
        }

        private async ValueTask SyncThrone(Lobby team,LocalOzmaRun guide,int elapsed)
        {
            var previous=team.State.Guide;
            if(ReferenceEquals(previous,guide))return;
            team.State=team.State with {Guide=guide};
            var progress=OzmaProgress(team.State);
            bool full=previous.Battle!=guide.Battle||previous.GardenBuff!=guide.GardenBuff;
            var damage=full?null:OzmaThroneSymbols(progress);
            var open=full?guide.Available(elapsed).ToHashSet():null;
            foreach(var member in team.Active)
            {
                var update=await member.Context.Session.SubmitAsync(new LocalRaidBind(team.Key,team.State,member.Id){ThroneOnly=true});
                if(update.Outcome is not LocalRaidOutcome {Status:"Bound"})continue;
                var run=member.Context.Session.Snapshot.Get<LocalDungeonState>();
                if(damage!=null)
                {
                    if(run is {Phase:LocalDungeonPhase.Ready,Definition:{} map,Room:{} room}
                        &&LocalOzmaRun.IsThrone(map.Id)&&map.IsBossRoom(room))await Notify(member,570,damage);
                    continue;
                }
                uint id=run?.Definition?.Id??0;
                var clock=new LocalRaidClock(team.State.Timer!.StartedAt,elapsed,open!.Contains(id)?id:0);
                if(previous.Battle.Timer!=0&&previous.Battle.Timer!=guide.Battle.Timer)
                    await Notify(member,583,OzmaTimer(clock,previous.Battle.Timer,100000610,0));
                foreach(var row in NormalOzmaNotices(clock,member.Actor,progress,open,changed:true))
                    if(row.Opcode is 570 or 572 or 583)await Notify(member,row.Opcode,row.Body);
            }
            if(previous.Battle.Support!=guide.Battle.Support||previous.Battle.Squads!=guide.Battle.Squads)
                await Persist(team);
        }

        public async ValueTask UpdateBoard(Peer peer,Lobby team,bool restore)
        {
            await gate.WaitAsync();
            try
            {
                if(peer.Team==team)await Positions(team,restore?peer:null);
            }
            finally{gate.Release();}
        }

        private static async ValueTask Order(Lobby team,byte type,LocalRaidMapOrder order)
        {
            if(order.Node>255&&!(type is 2 or 3?team.State.Classic?.Available(team.State.Timer!.Reported).Contains((uint)order.Node)==true:type==6?team.State.Siroco?.Single==false&&order.Node>=0&&LocalSirocoRun.IsMap((uint)order.Node)&&LocalSirocoRun.IsHard((uint)order.Node)==team.State.Siroco.Hard
                                         :order.Node is >=100000592 and <=100000612))return;
            if(order.Remove)
            {
                if(!team.Orders.TryGetValue(order.Marker,out var node)||node!=order.Node)return;
                team.Orders.Remove(order.Marker);
            }
            else team.Orders[order.Marker]=order.Node;
            byte[] notice=MapOrder(type,order);
            foreach(var peer in team.Active)await Notify(peer,MapOrderNotice,notice);
        }

        // 以已入图的副本号计数，同一小队只冻结一次，最后一人退场才释放。
        private async ValueTask FiendPositions(Lobby team,LocalClassicRaidRun prior)
        {
            var members=team.Active;
            var battles=members.Select(p=>p.Context.Session.Snapshot.Get<LocalDungeonState>())
                .Where(r=>r is {Gate:LocalClassicRaidRun.FiendGate,FiendWave:not null,DungeonCleared:false,
                    Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready})
                .Select(r=>r!.FiendWave!).DistinctBy(w=>w.Visit).OrderBy(w=>w.End-w.BattleSeconds).ToArray();
            if(battles.Length==0&&!prior.Forces.Any(w=>w.Visit!=Guid.Empty))return;
            int elapsed=team.State.Timer!.Elapsed(time);
            var field=prior;
            foreach(var wave in battles)
                if(wave.End>elapsed)
                    field=field.Advance(wave.End-wave.BattleSeconds).Engage(wave);
            foreach(var wave in field.Forces.Where(w=>w.Visit!=Guid.Empty&&!battles.Any(b=>b.Visit==w.Visit)))
                field=field.Retreat(wave.Visit,elapsed);
            field=field.Advance(elapsed);
            if(ReferenceEquals(prior,field))return;
            team.State=team.State with {Classic=field};
            foreach(var member in members)
            {
                var current=member.Context.Session.Snapshot.Get<LocalRaidState>()?.Classic;
                if(current!=null&&current.Forces.SequenceEqual(field.Forces))continue;
                await member.Context.Session.SubmitAsync(new LocalRaidBind(team.Key,team.State,member.Id){FiendFieldOnly=true});
            }
            await Persist(team);
        }

        // N571 按整组撤销，再发布变化后的整组。相同地图可以有多个小队。
        private async ValueTask Positions(Lobby team,Peer? restore=null,Peer? cleared=null)
        {
            if(team.State.Timer is not {Running:true})return;
            if(cleared==null&&team.State is {ValidOzma:true,Guide:{Normal:true,Phase:1,Finished:false}})
            {
                int elapsed=team.State.Timer.Elapsed(time);
                await SyncThrone(team,ThronePositions(team,elapsed),elapsed);
            }
            if(team.State.Classic is {Prey:false,Single:false} field)await FiendPositions(team,field);
            var groups=from seat in team.Seats
                       let member=seat.Online
                       where member is {Live:true}
                       let run=member.Context.Session.Snapshot.Get<LocalDungeonState>()
                       where run is {Definition:not null,Phase:LocalDungeonPhase.Loading or LocalDungeonPhase.Ready}
                           &&run.Gate==team.State.Gate
                       group (member.Id,Run:run) by (seat.Squad,run.Definition!.Id) into party
                       orderby party.Key.Squad,party.Key.Id
                       select new LocalRaidRoom(party.Key.Squad,party.Key.Id,party.Select(a=>a.Id).ToArray(),
                           checked((uint)party.Sum(a=>(long)a.Run.DeathCycle-(a.Run.Death is null?0:1))));
            var now=groups.ToArray();
            static bool Same(LocalRaidRoom a,LocalRaidRoom b)=>a.Dungeon==b.Dungeon&&a.Actors.AsSpan().SequenceEqual(b.Actors);
            var changes=team.Rooms.Where(a=>!now.Any(b=>Same(a,b))).Select(a=>(a,(byte)0))
                .Concat(now.Where(a=>!team.Rooms.Any(b=>Same(a,b))).Select(a=>(a,(byte)1))).ToArray();
            var status=SquadStatus(now);
            bool statusChanged=!status.AsSpan().SequenceEqual(SquadStatus(team.Rooms));
            team.Rooms=now;
            var won=cleared==null?null:now.FirstOrDefault(r=>r.Actors.Contains(cleared.Id));
            foreach(var peer in team.Active)
            {
                if(peer==restore)
                {
                    foreach(var (marker,node) in team.Orders)
                        await Notify(peer,MapOrderNotice,MapOrder(peer.Type,new(false,marker,node)));
                    await Notify(peer,ParticipationOpcode,Participation(now.Select(r=>(r,(byte)2)).ToArray()));
                }
                else if(changes.Length>0)await Notify(peer,ParticipationOpcode,Participation(changes));
                if(statusChanged||peer==restore)await Notify(peer,SquadStatusOpcode,status);
                if(won!=null)await Notify(peer,ParticipationOpcode,Participation([(won,4)]));
            }
        }
    }
}
