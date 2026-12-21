using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed class SiroccoDraw
{
    internal readonly string Key;
    internal readonly byte[] Result;
    internal readonly Dictionary<int,GameSession> Members=new();
    internal readonly Dictionary<int,(uint Item,uint Count)[]> Items=new();
    internal readonly Dictionary<int,byte> Picks=new();
    internal readonly HashSet<int> Skipped=new();
    internal DateTimeOffset Due;
    internal bool Open,Done;
    internal SiroccoDraw(string key,DateTimeOffset now,DateTimeOffset start){
        Key=key;
        Result=AntonPackets.Result(new AntonRaid{Phase=1,ClearSeconds=(int)Math.Max(0,(now-start).TotalSeconds)});
        Due=now.AddSeconds(15);
    }
    internal void Add(GameSession p){
        Members[p.Selected.Id]=p; Rows[p.Selected.Id]=p.Selected;
        p.RaidDraw=this;
    }
    internal bool Has(GameSession p)=>p.Selected!=null && p.RaidDraw==this &&
        Members.GetValueOrDefault(p.Selected.Id)==p && p.Selected.AccountId==p.Account;
    internal IEnumerable<GameSession> Live=>Members.Values.Where(p=>Has(p) && p.Stream!=null);
    internal async Task Broadcast(GameServer server,ushort code,byte[] data,string label){
        foreach(var p in Live.ToArray())await server.SendDrawAsync(p,code,data,label);
    }

    // RAID_REWARD_LIST, one row per eligible character, up to four item slots.
    internal byte[] Cards(byte type,HashSet<int> granted=null){
        var w=new List<byte>{type,checked((byte)Items.Count)};
        foreach(var (id,items) in Items.OrderBy(x=>x.Key)){
            var row=Rows[id];
            Wire.PutU16(w,(ushort)id);
            w.Add(Picks.GetValueOrDefault(id));
            AntonPackets.PutStr(w,row.Name,30);
            w.Add((byte)row.Job);
            bool show=granted?.Contains(id)==true && type==1;
            w.Add(show?(byte)items.Length:(byte)0);
            if(!show)continue;
            foreach(var (item,count) in items){
                w.Add(0);Wire.PutU32(w,item);Wire.PutU16(w,checked((ushort)count));
                w.Add(0);Wire.PutU32(w,0);Wire.PutU32(w,0);
            }
        }
        return w.ToArray();
    }
    internal readonly Dictionary<int,CharRow> Rows=new();
}

public sealed partial class GameServer
{
    internal Task SendDrawAsync(GameSession s,ushort code,byte[] data,string label)=>
        SendToSessionAsync(s,0,code,data,$"sirocco-{label}{code} viewer={s.Selected.Id}");

    private async Task HandleSiroccoDrawAsync(GameSession s,ushort op,byte[] body,DateTimeOffset now){
        var draw=s.RaidDraw;
        if(draw==null || !draw.Has(s) || (op==651 ? body.Length!=1 || body[0]>1 :
            body.Length!=2 || body[0]>1 || body[1]>3 || !draw.Items.ContainsKey(s.Selected.Id))){
            await SendToSessionAsync(s,1,op,Packets.Fail(20),"sirocco-invalid-draw");
            return;
        }
        await SendToSessionAsync(s,1,op,Packets.Ack(),"sirocco-draw-ack");
        if(draw.Done)return;
        if(op==651){
            if(draw.Skipped.Add(s.Selected.Id))
                _log.Write($"DIAG sirocco-skip char={s.Selected.Id} stage={body[0]}");
        }else{
            draw.Skipped.Add(s.Selected.Id);
            draw.Picks.TryAdd(s.Selected.Id,body[1]);
        }
        await AdvanceDrawAsync(draw,now,false);
    }

    private async Task AdvanceDrawAsync(SiroccoDraw draw,DateTimeOffset now,bool timeout){
        if(draw.Done)return;
        if(!draw.Open){
            if(!timeout && draw.Live.Any(p=>!draw.Skipped.Contains(p.Selected.Id)))return;
            draw.Open=true;
            draw.Due=now.AddSeconds(12);
            await draw.Broadcast(this,586,[1],"skip");
            await draw.Broadcast(this,587,draw.Cards(0),"draw-open");
            await draw.Broadcast(this,587,draw.Cards(1),"draw-open");
            timeout=false;
        }
        if(!timeout && draw.Picks.Count<draw.Items.Count)return;
        draw.Done=true;
        draw.Due=DateTimeOffset.MaxValue;
        var granted=new HashSet<int>();
        foreach(var (id,items) in draw.Items){
            draw.Picks.TryAdd(id,(byte)Random.Shared.Next(4));
            var p=draw.Members[id];
            if(!draw.Has(p) || p.Stream==null || !CurrentPlayer(p))continue;
            var before=CharStore.GetInventory(p.Selected);
            var row=_store.RecoverRaidCards(p.Selected,draw.Key);
            if(System.Text.Json.Nodes.JsonNode.Parse(row.StateJson)?["dungeon_reward_receipts"]?[draw.Key]==null)continue;
            ApplyTicketRow(p,row);
            granted.Add(id);
            foreach(var i in CharStore.GetInventory(row).Except(before))
                await SendDrawAsync(p,14,Packets.UpdateItem14(i.Slot,i.ItemId,i.Count,
                    CharStore.GetUnsealed(row),CharStore.GetDurability(row)),"draw-item");
            await SendDrawAsync(p,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"draw-gold");
            _log.Write($"DIAG sirocco-draw char={id} card={draw.Picks[id]} items={string.Join(",",items)}");
        }
        await draw.Broadcast(this,587,draw.Cards(1,granted),"draw-reveal");
        foreach(var p in draw.Members.Values.Where(p=>p.RaidDraw==draw))p.RaidDraw=null;
    }
}

