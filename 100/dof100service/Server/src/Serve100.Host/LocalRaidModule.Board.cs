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

    private sealed partial class Directory
    {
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

        // N571 按整组撤销，再发布变化后的整组。相同地图可以有多个小队。
        private static async ValueTask Positions(Lobby team,Peer? restore=null,Peer? cleared=null)
        {
            if(team.State.Timer is not {Running:true})return;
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
