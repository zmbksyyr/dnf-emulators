using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace FreshRoot;

public sealed partial class GameServer {
    private int SiroccoSupportState(GameSession s,SiroccoRun r,int i){
        if(r.Floor!=3||i==13)return 2;
        if(r.Cleared.Contains(100000355))return 3;
        return LinkedPlayers(s).Any(p=>Visiting(p)&&!p.SettlementStarted&&
            p.DungeonId is 100000357 or 100000358&&p.MapId==SiroccoDungeons.Find(p.DungeonId)?.Boss)?0:1;
    }
    private static void SiroccoPursuitSymbols(SiroccoRun r,AntonRaid a){
        if(r.Floor==2){
            uint mirror=r.FirstGate+(r.FirstGate==SiroccoRun.HardGate?8u:10u);
            a.Symbols[215]=r.Cleared.Contains(mirror)?1:0;
            a.Symbols[216]=r.Cleared.Contains(mirror+1)?1:0;
        }
        if(r.Floor==3){
            if(r.FirstGate==SiroccoRun.HardGate){
                a.Symbols[250]=1;
                a.Symbols[80]=r.Cleared.Contains(SiroccoRun.SkyCastle)?0:10000;
                if(r.Cleared.Contains(100000355))a.Symbols[217]=a.Symbols[218]=1;
            }else{
                if(r.Cleared.Contains(100000243))a.Symbols[217]=1;
                if(r.Cleared.Contains(100000244))a.Symbols[218]=1;
            }
        }
    }
    private void SiroccoCoffinSymbols(GameSession s,SiroccoRun r,AntonRaid a){
        uint b=r.CoffinStart;
        if(r.Floor==5){
            a.Symbols[219]=r.Cleared.Contains(b+4)?1:0;
            a.Symbols[220]=r.Cleared.Contains(b+5)?1:0;
        }
        if(r.Floor!=6)return;
        a.Symbols[226]=r.Finished?0:10000;
        a.Symbols[231]=r.Finished?1:0;
        for(int i=0;i<3;i++){
            uint d=b+8+(uint)i;
            var active=LinkedPlayers(s).Where(p=>Visiting(p)&&p.DungeonId==d&&!p.SettlementStarted).ToArray();
            a.Symbols[237+i]=active.Length>0?1:0;
            a.Symbols[240+i]=active.Any(p=>p.MapId==SiroccoDungeons.Find(d)?.Boss)?1:0;
        }
        if(Enumerable.Range(237,3).Any(k=>a.Symbols[k]!=0))a.Symbols[236]=1;
        a.Symbols[230]=r.Resonance?1:0;
        if(r.Resonance&&r.Cleared.Contains(b+13))a.Symbols[225]=1;
    }
    private async Task<bool> HandleSiroccoCoffinSignal(GameSession s,SiroccoRun run,byte[] body){
        if(body.Length!=9||run.Phase!=2||s.Phase!="Dungeon"||s.DungeonId<run.CoffinStart+8||
            s.DungeonId>run.CoffinStart+10||s.MapId!=SiroccoDungeons.Find(s.DungeonId)?.Boss)return false;
        uint key=BitConverter.ToUInt32(body),value=BitConverter.ToUInt32(body,4);
        // A delayed notification can only confirm a death the server already applied.
        if(key!=231||value!=1||body[8]!=0||!run.Finished||!run.Cleared.Contains(s.DungeonId))return false;
        await SendAsync(s.Stream,s,1,654,Packets.Ack(),"sirocco-confirm-death654");
        return true;
    }
    // N571 carries the instance ID. N621 associates its participants with their
    // squad badges. Build both from the same visit snapshot under RaidMarkLock.
    private async Task SiroccoBattleRows(GameSession viewer,SiroccoRun run,
        IReadOnlyDictionary<int,uint> visits,bool refresh) {
        var groups=DisplayRoster(viewer).Where(a=>visits.ContainsKey(a.Row.Id))
            .GroupBy(a=>(a.Squad,Room:visits[a.Row.Id])).OrderBy(g=>g.Key.Squad).ThenBy(g=>g.Key.Room).ToArray();
        var data=new List<byte>{checked((byte)groups.Length)};
        var rows=new List<string>();
        foreach(var g in groups){
            var ids=g.OrderBy(a=>a.Position).Select(a=>a.Row.Id).ToArray();
            uint d=g.Key.Room;
            uint hp=run.Finished?0u:100u;
            Wire.PutU16(data,g.Key.Squad);
            data.Add(checked((byte)ids.Length));
            foreach(var id in ids)Wire.PutU16(data,checked((ushort)id));
            Wire.PutU32(data,(uint)Math.Max(0,SiroccoDungeons.CoinLimitFor(d)-run.CoinsUsed));
            Wire.PutU32(data,hp);data.Add(1);Wire.PutU32(data,hp);
            rows.Add($"{g.Key.Squad}@{d}({string.Join(",",ids)})");
        }
        var body=data.ToArray();
        if(!refresh&&body.AsSpan().SequenceEqual(viewer.OzmaBattlePacket))return;
        await SendToSessionAsync(viewer,0,621,body,$"sirocco-battle621 viewer={viewer.Selected.Id} phase={run.Phase} rows={string.Join(";",rows)}");
        viewer.OzmaBattlePacket=body;
    }
}
