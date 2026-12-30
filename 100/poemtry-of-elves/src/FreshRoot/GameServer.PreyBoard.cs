using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    private static string PreyColor(int index)=>index switch{0=>"红队",1=>"黄队",2=>"绿队",_=>""};

    private static bool PreyPingTarget(PreyRun run,int area) =>
        area==-1 || (run.Phase==1 ? area is >=301 and <=316 : area is >=317 and <=320);

    // The raid chat feed is non-modal. N488 is a blocking confirmation in V34.
    // A server-generated line has no player as its sender.
    private static byte[] PreyFeed(string line)
    {
        var data=new List<byte>{57,0,0,0};
        ChatString(data,line);
        ChatString(data,"攻坚战况");
        return data.ToArray();
    }

    private async Task SendPreyEntryAsync(GameSession viewer,PreyFlight flight,int member,uint room)
    {
        var squad=DisplayRoster(viewer).Where(seat=>seat.Row.Id==member).Select(seat=>(int)seat.Squad).FirstOrDefault();
        int area=flight.Stops.FirstOrDefault(kv=>kv.Value==room).Key;
        if(squad is <1 or >3 || area==0)return;
        string line=$"{PreyColor(squad-1)}进入{flight.StopName(area)}";
        await SendToSessionAsync(viewer,0,12,PreyFeed(line),$"prey-entry12 squad={squad} area={area}");
    }

    private bool LivePreyMember(GameSession p,PreyRun run,int port) =>
        p.Prey==run && p.GamePort==port && p.Stream!=null && p.Selected!=null &&
        p.PartyId!=0 && p.PartyId==p.SpecialRunPartyId && CurrentPlayer(p) &&
        run.Link.Seats.GetValueOrDefault(p.Selected.Id)==p.PartyId;

    // Called under RaidMarkLock. N752 describes online state independently
    // of the city actor list. Do not manufacture a participant for empty seats.
    private async Task SendPreyMembersAsync(GameSession viewer,PreyRun run,bool refresh)
    {
        var data=new List<byte>();
        Wire.PutU32(data,(uint)run.Link.Seats.Count);
        foreach(int id in run.Link.Seats.Keys.Order()){
            Wire.PutU16(data,checked((ushort)id));
            data.Add(_online.TryGetValue(id,out var p) && LivePreyMember(p,run,viewer.GamePort)?(byte)0:(byte)1);
        }
        var body=data.ToArray();
        if(!refresh && body.AsSpan().SequenceEqual(viewer.OzmaMembersPacket))return;
        await SendToSessionAsync(viewer,0,752,body,$"prey-members752 viewer={viewer.Selected.Id}");
        viewer.OzmaMembersPacket=body;
    }

    // Use the same N621 layout and per-run packet cache as the other team
    // raids. N571 names the room. N621 supplies its raid-local squad and seats.
    private async Task SendPreyRowsAsync(GameSession viewer,PreyRun run,
        IReadOnlyDictionary<int,uint> visits,bool refresh)
    {
        var groups=DisplayRoster(viewer).Where(a=>visits.ContainsKey(a.Row.Id))
            .GroupBy(a=>(a.Squad,Room:visits[a.Row.Id])).OrderBy(g=>g.Key.Squad).ToArray();
        var data=new List<byte>{checked((byte)groups.Length)};
        foreach(var group in groups){
            var seats=group.OrderBy(a=>a.Position).ToArray();
            uint party=run.Link.Seats[seats[0].Row.Id];
            Wire.PutU16(data,group.Key.Squad);
            data.Add(checked((byte)seats.Length));
            foreach(var member in seats)Wire.PutU16(data,checked((ushort)member.Row.Id));
            Wire.PutU32(data,(uint)Math.Max(0,PreyRun.CoinLimit-run.UsedCoins(party)));
            // No per-hit health report for ordinary rooms. The visit ends on clear.
            Wire.PutU32(data,100);data.Add(1);Wire.PutU32(data,100);
        }
        var body=data.ToArray();
        if(!refresh && body.AsSpan().SequenceEqual(viewer.OzmaBattlePacket))return;
        var rows=string.Join(",",groups.Select(g=>$"{g.Key.Squad}@{g.Key.Room}"));
        await SendToSessionAsync(viewer,0,621,body,$"prey-battle621 viewer={viewer.Selected.Id} rows={rows}");
        viewer.OzmaBattlePacket=body;
    }

    // V34 sends these two SETs on entry to 306001666. They describe the
    // opening animation, never a client-selected health change or a clear.
    private async Task<bool> HandlePreyNestSignalAsync(GameSession s,PreyRun run,byte[] body)
    {
        int key=body.Length==9?BitConverter.ToInt32(body,0):-1;
        int value=body.Length==9?BitConverter.ToInt32(body,4):-1;
        bool valid=(key,value) is (215,0) or (216,1) && body[8]==0 &&
            run is {Phase:2,Flight:not null} && LiveRun(run,DateTimeOffset.UtcNow) &&
            LivePreyMember(s,run,s.GamePort) && s.Phase=="Dungeon" &&
            s.DungeonId==5003 && s.MapId==306001666 && !s.SettlementStarted &&
            SpecialMembers(s).FirstOrDefault()==s;
        await SendToSessionAsync(s,1,654,valid?Packets.Ack():Packets.Fail(20),
            $"prey-signal654 char={s.Selected.Id} key={key} value={value} valid={valid}");
        if(!valid || key==216 && run.Flight.NestIncoming)return true;
        if(key==216)run.Flight.NestIncoming=true;
        var delta=new AntonRaid();
        delta.Symbols[key]=value;
        foreach(var viewer in LinkedPlayers(s))
            await SendToSessionAsync(viewer,0,570,AntonPackets.Symbols(delta),$"prey-signal570 key={key}");
        return true;
    }
}
