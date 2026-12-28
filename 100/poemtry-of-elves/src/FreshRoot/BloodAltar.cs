using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// FIX-0001. Use the client's altar actor list, not the empty ordinary-room
// placement list. A C255 can contain several kills for the current list.
internal sealed partial class BloodAltar
{
    private sealed record WaveEntry(byte Index,uint Code,byte Kind,byte Copies,ushort X,ushort Y,ushort Z,
        int Gap,byte Group,int Delay,byte Choice);
    internal readonly record struct Enemy(byte Index,ushort Actor,uint Code,byte Kind,byte Level,
        ushort Time,ushort X,ushort Y,ushort Z);

    internal readonly uint Dungeon;
    private readonly int owner;
    private readonly uint[] maps;
    internal readonly Dictionary<ushort,Enemy> Active = new();
    private WaveEntry[][] rows;
    private ushort nextActor=400;
    internal bool Ultimate => Dungeon==11007;
    internal int CoinLimit => Ultimate ? 7 : 5;
    internal int CoinsUsed = 0;
    internal int Room { get; private set; }
    internal int Round { get; private set; }
    internal int MaxRounds => Ultimate ? 7 : 15;
    internal uint Map => maps[Room];
    internal bool Loaded { get; set; }
    internal bool Waiting => !Won && !RoomDone && Loaded && Active.Count==0;
    internal bool RoomDone { get; private set; }
    internal bool Won => Round==MaxRounds;
    internal bool NeedChoice => Ultimate && Round is >=1 and <=5;
    internal byte Choice;
    internal bool Prepared;

    internal BloodAltar(int character,uint dungeon)
    {
        owner=character;
        Dungeon=dungeon;
        maps=Ultimate ? [17030u] :
            [(uint)Random.Shared.Next(16348,16351),(uint)Random.Shared.Next(16351,16354),16354u];
        rows=Table(Map);
    }

    internal static bool CanEnter(GameSession s,uint dungeon) => s.Town==38 && s.Area==5 &&
        s.Phase=="Town" && s.SpecialRunKind==0 && s.SpecialRunPartyId==0 && s.Altar==null &&
        s.Selected!=null && s.Selected.Level>=(dungeon==11006 ? 60 : 65);
    internal SirocoQuestChain.Layout Route()=>new(0,Dungeon,maps[0],maps[^1],0,
        maps.Select((id,i)=>new SirocoQuestChain.Room(id,(byte)i,0,false)).ToArray(),0);

    internal bool InRoom(GameSession s) => s.Altar==this && s.Selected?.Id==owner &&
        s.Account==s.Selected.AccountId && s.DungeonId==Dungeon && s.MapId==Map &&
        s.Phase=="Dungeon" && Loaded;
    internal bool Current(GameSession s) => InRoom(s) && !s.SettlementStarted && !s.PlayerDead;

    // N211 has its own map header and two zero counts. All combatants arrive in N210.
    internal byte[] StartMap()
    {
        var packet=new List<byte>{(byte)Room,0};
        Wire.PutU32(packet,(uint)Random.Shared.Next());
        packet.AddRange(new byte[]{2,0});
        Wire.PutU32(packet,Map);
        packet.AddRange(new byte[]{0,0,0});
        return packet.ToArray();
    }

    internal byte[] Interval()
    {
        var packet=new List<byte>{(byte)(Round+1)};
        Wire.PutU32(packet,NeedChoice ? 5000u : 3000u);
        return packet.ToArray();
    }

    internal byte[] StartRound()
    {
        if (!Waiting || !Prepared || NeedChoice && Choice==0) return null;
        // Clear the free-slot chain as well as the live entries. Otherwise a new round
        // can enumerate in reverse death order rather than the script's phase order.
        Active.Clear();
        var selected=rows[Ultimate ? Round : Round%5].Where(e=>e.Choice==0 || e.Choice==Choice);
        var groupTimes=new Dictionary<byte,int>();
        int start=0;
        foreach (var e in selected)
        {
            if (!groupTimes.TryGetValue(e.Group,out int time))
            {
                time=start+e.Delay;
                groupTimes[e.Group]=time;
                start=time;
            }
            for (int i=0;i<e.Copies;i++)
            {
                ushort actor=checked(++nextActor);
                var unit=new Enemy(e.Index,actor,e.Code,e.Kind,(byte)(Ultimate ? 70 : 60),
                    checked((ushort)(time+e.Gap*i)),e.X,e.Y,e.Z);
                Active.Add(actor,unit);
            }
        }
        if (Active.Count==0) throw new InvalidDataException("Missing altar phase.");
        var packet=new List<byte>();
        Wire.PutU16(packet,checked((ushort)Active.Count));
        foreach (var enemy in Active.Values)
        {
            packet.Add(enemy.Index);
            Wire.PutU16(packet,enemy.Actor);
            Wire.PutU32(packet,enemy.Code);
            packet.Add(enemy.Kind);
            packet.Add(enemy.Level);
            Wire.PutU16(packet,enemy.Time);
            Wire.PutU16(packet,enemy.X);
            Wire.PutU16(packet,enemy.Y);
            Wire.PutU16(packet,enemy.Z);
        }
        Wire.PutU16(packet,0);
        return packet.ToArray();
    }

    internal Enemy[] Deaths(byte[] body)
    {
        if (body.Length<3 || body.Length!=1+2*body[0] || body[0]>Active.Count) return [];
        var seen=new HashSet<ushort>();
        var batch=new Enemy[body[0]];
        for (int i=0;i<batch.Length;i++)
        {
            ushort actor=BitConverter.ToUInt16(body,1+2*i);
            if (!seen.Add(actor) || !Active.TryGetValue(actor,out batch[i])) return [];
        }
        return batch;
    }

    internal void Advance()
    {
        if (Active.Count!=0 || Won || RoomDone || !Prepared) return;
        Prepared=false;
        Choice=0;
        Round++;
        RoomDone=Won || !Ultimate && Round%5==0;
    }

    internal bool NextRoom(byte[] body)
    {
        if (body.Length<2 || Won || !RoomDone || body[0]!=Room+1 || body[1]!=0) return false;
        Room++;
        rows=Table(Map);
        Loaded=RoomDone=false;
        return true;
    }
}
