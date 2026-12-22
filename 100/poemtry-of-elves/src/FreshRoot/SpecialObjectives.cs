using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class SpecialObjectives
{
    public static bool Tower(uint d) => d is >=7601 and <=7620 or >=7651 and <=7660 or >=7701 and <=7703;
    public static bool Practice(uint id) => id is >=2672 and <=2674 or >=2676 and <=2679;
    public static bool Single(uint id) => Practice(id) || id is 355 or 6401 or 6402 or 6403 or 10024 or 10026;
    public static bool CanEnterTower(CharRow row) => TowerState.Read(row).Floor < 7;

    public sealed class TowerState
    {
        public string Week { get; set; } = "";
        public int Floor { get; set; }
        public int Keys { get; set; }
        public List<int> Chest { get; set; } = new();
        [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public List<TowerState> Pending {get;set;}
        public TowerState Page()=>Pending?.FirstOrDefault()??this;
        public string Stamp()=>Week+"|"+JsonSerializer.Serialize(Page());
        public static TowerState Read(CharRow row)
        {
            string week=CharStore.DungeonCountsWeek(DateTimeOffset.UtcNow);
            var t=JsonNode.Parse(row.StateJson)?["dazzlement"]?.Deserialize<TowerState>();
            if(t?.Week==week)return t;
            var pending=t?.Pending??[];
            if(t is {Keys:>0,Chest.Count:>0}){t.Pending=null;pending.Add(t);}
            return new TowerState{Week=week,Pending=pending.Count>0?pending:null};
        }
    }

    public sealed record Catalogue(int[][] Weapons,int[][][] Drops);
    internal static readonly Lazy<Catalogue> Config = new(() => {
        using var fs=typeof(SpecialObjectives).Assembly.GetManifestResourceStream("FreshRoot.special-objectives.json");
        return JsonSerializer.Deserialize<Catalogue>(fs)!;
    });

    public static int RollTower(uint dungeon)
    {
        var pool=Config.Value.Drops[dungeon<7651?0:dungeon<7701?1:2];
        int roll=Random.Shared.Next(pool.Sum(x=>x[1]));
        return pool.First(x=>(roll-=x[1])<0)[0];
    }
}

public sealed partial class CharStore
{
    internal CharRow TakeTower(CharRow row,SpecialObjectives.TowerState state,List<int> picks)
    {
        var box=state.Page();
        if(row.Level<95 || picks.Count==0 || picks.Count>3 || box.Keys<picks.Count ||
            picks.Distinct().Count()!=picks.Count || picks.Any(i=>i<0 || i>=box.Chest.Count))return null;
        var root=JsonNode.Parse(row.StateJson).AsObject();
        var bag=GetInventory(row);
        foreach(int index in picks.OrderDescending())
        {
            var key=bag.FirstOrDefault(i=>i.ItemId==10307466 && !EpicLocked(root,i.Slot));
            if(key.Count<1 || !EpicSpend(root,bag,key.Slot,10307466,1) ||
                !PlaceInBag(row,bag,box.Chest[index],1,out _))return null;
            box.Chest.RemoveAt(index);
            box.Keys--;
        }
        if(box.Keys==0 || box.Chest.Count==0)state.Pending?.Remove(box);
        if(GetAcceptedQuests(row).Contains(6403u))ProveObjective(root,6403);
        root["dazzlement"]=JsonSerializer.SerializeToNode(state);
        var json=WriteReceivedItems(row,root.ToJsonString(),bag);
        return json==null?null:CommitCharacterState(row,json);
    }

    private static void ProveObjective(JsonObject root,uint id)
    {
        if(root["wisdom_map_ready"] is not JsonObject flags)
            root["wisdom_map_ready"]=flags=new JsonObject();
        flags[id.ToString()]=true;
    }

    // Store the chest debit, the inventory credit and the quest proof together.
    public CharRow TowerAction(CharRow row,uint dungeon,int slot=-1)
    {
        if(row==null || row.Level<95)return null;
        var state = SpecialObjectives.TowerState.Read(row);
        var inv=GetInventory(row);
        var active=GetAcceptedQuests(row);
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(SpecialObjectives.Tower(dungeon))
        {
            if(state.Floor>=7)return null;
            state.Floor++;
            state.Chest.Add(SpecialObjectives.RollTower(dungeon));
            if(!BladeSongGrant(inv,10307465,Random.Shared.Next(4,7),new(),GetExpansionExtraSlots(row)))return null;
            if(state.Floor is 3 or 5 or 7)
            {
                if(!BladeSongGrant(inv,10307466,1,new(),GetExpansionExtraSlots(row)))return null;
                state.Keys++;
                if(active.Contains(6402u))ProveObjective(root,6402);
            }
        }
        else if(slot>=0)
        {
            return TakeTower(row,state,[slot]);
        }
        else
        {
            if(state.Page().Chest.Count==0 || !active.Contains(6401u))return null;
            ProveObjective(root,6401);
        }
        root["dazzlement"]=JsonSerializer.SerializeToNode(state);
        return CommitCharacterState(row,WithInventory(root.ToJsonString(),inv));
    }


}
public sealed partial class GameServer
{
    private async Task TowerPageAsync(Stream stream,GameSession s,bool hold=false)
    {
        if(!CurrentPlayer(s) || s.Selected.Level<95)return;
        var state=SpecialObjectives.TowerState.Read(s.Selected);
        var page=state.Page();
        if(!hold && page.Chest.Count==0 && s.TowerPage==null)return;
        s.TowerPage=(s.Selected.Id,hold?"closed":state.Stamp());
        var packet=new List<byte>{3};
        Wire.PutU32(packet,(uint)state.Floor);
        packet.Add((byte)(!hold && page.Keys>0?1:0));
        packet.Add(0);
        packet.Add((byte)(page==state?0:1));
        packet.Add(4);
        for(int i=0;i<4;i++)
        {
            packet.Add((byte)(i==0?1:0));
            packet.Add((byte)(!hold && i<=page.Keys?1:0));
            Wire.PutU32(packet,i==0?10307465u:0u);
            Wire.PutU32(packet,0);
        }
        Wire.PutU16(packet,(ushort)(hold?0:page.Chest.Count));
        if(!hold)foreach(int item in page.Chest){Wire.PutU32(packet,(uint)item);Wire.PutU32(packet,1);}
        await SendAsync(stream,s,0,1593,packet.ToArray(),"tower-page");
    }

    private async Task SendObjectiveAsync(Stream stream,GameSession s,CharRow next)
    {
        var before=s.Selected;
        ApplyTicketRow(s,next);
        await SendCraftChangesAsync(stream,s,before);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,next),"special-objective561");
    }

    private async Task TowerClearAsync(Stream stream,GameSession s)
    {
        if(!CurrentPlayer(s) || s.MapId!=Packets.DungeonRooms(s.DungeonId)[^1])return;
        var saved=_store.TowerAction(s.Selected,s.DungeonId);
        if(saved!=null)await SendObjectiveAsync(stream,s,saved);
    }

    private static bool IsTrialRoom(GameSession s,uint id)
    {
        if(s.Phase!="Dungeon" || s.PlayerDead || s.SettlementStarted ||
            s.SpecialRunKind!=10 || s.Sirocco is not {TrialMode:true,Finished:false,Failed:false} raid ||
            !s.LoadedStoryRooms.Contains(s.MapId) || !s.AcceptedQuests.Contains(8736u))return false;
        if(id>=8740)
            return raid.Phase==2 && (s.DungeonId is >=100000411 and <=100000413 or >=100000471 and <=100000473 ||
                s.DungeonId>=raid.CoffinStart+8 && s.DungeonId<=raid.CoffinStart+10) &&
                Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item2 is 109011200 or 109011826 or 109012005);
        return raid.Phase==1 && Packets.BaseRoomMonsters(s.MapId).Any(m=>id switch {
            8737=>m.Item2 is 109011189 or 109011822 or 109012001,
            8738=>m.Item2 is 109011209 or 109011831 or 109012010,
            8739=>m.Item2 is 109011374 or 109011369 or 109011870 or 109011869 or 109012049 or 109012048,
            _=>false
        });
    }

    private async Task<bool> SpecialObjectiveAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(!CurrentPlayer(s))return false;
        async Task<bool> Result(bool ok,string name)
        {
            byte[] payload=ok?Packets.Ack():Packets.Fail(7);
            if(ok && op==33)
            {
                uint id=BitConverter.ToUInt16(body,2);
                var ack=new List<byte>{1};Wire.PutU16(ack,(ushort)id);
                Wire.PutU32(ack,EpicQuests.IsHunt(id)?EpicQuests.HuntProgressBits(s.Selected,id):0u);
                payload=ack.ToArray();
            }
            await SendAsync(stream,s,1,op,payload,name);
            return true;
        }
        if(op==33 && body.Length is 6 or 7 && BitConverter.ToUInt16(body)==33)
        {
            uint id=BitConverter.ToUInt16(body,2);
            if(id==6401 && s.AcceptedQuests.Contains(id))
            {
                var saved=s.Phase=="Town"?_store.TowerAction(s.Selected,0):null;
                if(saved!=null)await SendObjectiveAsync(stream,s,saved);
                return await Result(saved!=null,"tower-view33");
            }
            if(id is >=8737 and <=8742)
            {
                if(!IsTrialRoom(s,id) || CharStore.GetCompletedQuests(s.Selected).Contains(id) ||
                    EpicQuests.HuntRemaining(s.Selected,id)==0 || !s.TrialFacts.Add((s.Sirocco,id)))
                    return await Result(false,"trial-rejected33");
                var rem=EpicQuests.HuntRemaining(s.Selected,id);
                await SeriesFactAsync(stream,s,"trial",id);
                bool changed=EpicQuests.HuntRemaining(s.Selected,id)<rem;
                if(!changed)s.TrialFacts.Remove((s.Sirocco,id));
                return await Result(changed,"trial33");
            }
        }
        if(op==1584)
        {
            var state=SpecialObjectives.TowerState.Read(s.Selected);
            var box=state.Page();
            bool legacy=body.Length is 1 or 2 or 4;
            bool valid=s.Phase=="Town" && !EpicReplay(s,op,s.EpicSequence) &&
                (s.TowerPage==null ? legacy && box==state : s.TowerPage==(s.Selected.Id,state.Stamp()));
            var picks=new List<int>();
            if(legacy)picks.Add(body.Length switch {1=>body[0],2=>BitConverter.ToUInt16(body),_=>BitConverter.ToInt32(body)});
            else if(body.Length is 33 or 46 && body[^33]==4)
            {
                for(int i=0;i<4;i++)
                {
                    int at=body.Length-32+i*8;
                    int index=BitConverter.ToInt32(body,at),item=BitConverter.ToInt32(body,at+4);
                    if(index==-1 && (item is -1 or 0 || i==0 && item==10307465))continue;
                    if(i==0 || i>box.Keys || index<0 || index>=box.Chest.Count || box.Chest[index]!=item)valid=false;
                    picks.Add(index);
                }
            }
            var saved=valid?_store.TakeTower(s.Selected,state,picks):null;
            if(saved!=null)
            {
                RememberEpic(s,op,s.EpicSequence);
                await SendObjectiveAsync(stream,s,saved);
                await Result(true,"tower-reward1584");
                await TowerPageAsync(stream,s,box.Week!=state.Page().Week);
                return true;
            }
            return await Result(false,"tower-reward1584");
        }
        if(op==32 || op==7 || op==4)s.PracticeRound=null;
        if(op is not (1262 or 1263 or 1264 or 403) || !IsDuelChannel(s) || s.Phase!="DuelLobby")return false;
        var objectives=s.AcceptedQuests.Where(id=>SpecialObjectives.Practice(id) && !CharStore.WisdomReady(s.Selected,id)).ToArray();
        if(objectives.Length==0)return false;
        if(op==1262)
        {
            if(body.Length is not (1 or 3))return await Result(false,"practice-bad-start");
            uint id=body.Length==3?BitConverter.ToUInt16(body,1):objectives[0];
            if(!objectives.Contains(id) || body[0]>4 || (id==2679 && body[0]<2))return await Result(false,"practice-level");
            s.PracticeRound=(s.Selected.Id,id,false);
            return await Result(true,"practice-start");
        }
        if(s.PracticeRound is not {} round || round.Char!=s.Selected.Id || !objectives.Contains(round.Quest))
            return await Result(false,"practice-no-round");
        if(op==1264){s.PracticeRound=null;return await Result(true,"practice-timeout");}
        if(op==403)
        {
            if(body.Length==0 || body[0]==0)return await Result(false,"practice-combo-invalid");
            s.PracticeRound=(round.Char,round.Quest,true);
            return await Result(true,"practice-combo");
        }
        s.PracticeRound=null;
        bool combo=round.Quest is 2672 or 2674 or 2676 or 2678;
        bool won=body.Length==1 && body[0]==1;
        var ready=won && (!combo || round.Combo && s.PracticeAuto==s.Selected.Id)
            ? _store.SetWisdomReady(s.Selected,round.Quest,true):null;
        if(ready!=null)await SendObjectiveAsync(stream,s,ready);
        return await Result(ready!=null,"practice-result");
    }
}
