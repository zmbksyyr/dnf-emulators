using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

// A scheduled event only controls visibility. A dated entitlement must already exist on this account.
internal sealed record PrivilegePass(long Start,long Until,int Season)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Forever {get;init;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string GmRevision {get;init;}
    public int LastDay {get;set;}
    public int Days {get;set;}
    public int Daily {get;set;}
    public int Claimed {get;set;}
    public int Renter {get;set;}
    public int Main {get;set;}=-1;
    public int Buff {get;set;}=-1;
    public long NextTravel {get;set;}
    internal bool Active(long now)=>Season==8 && Start>0 && Start<=now && (Forever || (now<Until && Until<=int.MaxValue));
    internal byte[] Panel(int actor)
    {
        List<byte> b=[];
        Wire.PutU32(b,0);Wire.PutU32(b,(Forever ? (uint)int.MaxValue : (uint)Until));
        b.Add((byte)(Daily==LastDay?1:0));
        Wire.PutU32(b,(uint)Days);Wire.PutU32(b,(uint)Claimed);Wire.PutU32(b,8);
        Wire.PutU32(b,(uint)Math.Max(1,Math.Ceiling((Until-DateTimeOffset.UtcNow.ToUnixTimeSeconds())/86400d)));
        b.Add((byte)(Renter==0 || Renter==actor?1:0));
        return b.ToArray();
    }
}

internal sealed partial class AdventureLedger
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public PrivilegePass Privilege {get;set;}
}

public sealed partial class CharStore
{
    internal PrivilegePass OpenPrivilege(CharRow row)
    {
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            var pass=team.Data.Privilege;
            int day=TrialDay();
            if(pass?.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds())!=true || pass.LastDay>day)return null;
            if(pass.LastDay==day)return pass;
            pass.Days++;pass.LastDay=day;pass.Renter=0;pass.Main=pass.Buff=-1;
            return CommitTeamAndCharacter(row,team,row.StateJson,row.Level)==null?null:pass;
        }
    }

    internal CharRow PrivilegeAction(CharRow row,PrivilegePass view,ushort op,byte[] body,out TownResume landing,out int[] slots)
    {
        landing=null;slots=new int[12];
        lock(_gate)
        {
            var team=AdventureData(row.AccountId);
            var pass=team.Data.Privilege;
            var now=DateTimeOffset.UtcNow;
            int day=TrialDay();
            if(pass?.Active(now.ToUnixTimeSeconds())!=true || pass.LastDay!=day ||
                view==null || view.LastDay!=day || pass.Start!=view.Start || pass.Until!=view.Until || pass.GmRevision!=view.GmRevision)return null;
            var state=row.StateJson;
            if(op==1632 && body.Length==21)
            {
                int kind=BitConverter.ToInt32(body,13),threshold=BitConverter.ToInt32(body,17);
                int item;
                if(kind==0 && threshold==0 && pass.Daily!=day){pass.Daily=day;item=490709062;}
                else
                {
                    int n=Array.IndexOf(new[]{5,15,25},threshold);
                    if(kind!=1 || n<0 || pass.Days<threshold || (pass.Claimed&(1<<n))!=0)return null;
                    pass.Claimed|=1<<n;
                    item=490708182+n;
                }
                var bag=GetInventory(row);
                if(!PlaceInBag(row,bag,item,1,out _) || WriteReceivedItems(row,state,bag) is not {} json)return null;
                state=json;
            }
            else if(op==1633 && body.Length==22 && pass.NextTravel<=now.ToUnixTimeMilliseconds())
            {
                var request=new TownResume(BitConverter.ToUInt32(body,13),body[17],BitConverter.ToUInt16(body,18),
                    BitConverter.ToUInt16(body,20),5);
                landing=request.PrivilegeLanding(row,out _);
                if(landing==null)return null;
                pass.NextTravel=now.ToUnixTimeMilliseconds()+5000;
            }
            else if(op==1769 && body.Length==17 && body[13]==row.Job && body[15]<=1 && body[16]<=1 &&
                (pass.Renter==0 || pass.Renter==row.Id))
            {
                int index=body[14];bool buff=body[15]==1;
                var cn=now.ToOffset(TimeSpan.FromHours(8));
                long end=Math.Min(pass.Forever?long.MaxValue:pass.Until,new DateTimeOffset(cn.AddHours(-6).Date.AddDays(1).AddHours(6),cn.Offset).ToUnixTimeSeconds());
                if((buff?pass.Buff:pass.Main)==index || PrivilegeRentals.Find(row.Job,index,buff) is not {} pieces ||
                    PlanPrivilegeLease(row,pieces,buff,end,slots,_=>{}) is not {} after)return null;
                state=after.StateJson;
                pass.Renter=row.Id;
                if(buff)pass.Buff=index;else pass.Main=index;
            }
            else return null;
            return CommitTeamAndCharacter(row,team,state,row.Level);
        }
    }

    internal CharRow ExpirePrivilege(CharRow row,long now)
    {
        if(!row.StateJson.Contains("PrivilegeLease"))return row;
        var expired=GetCraftState(row).Where(p=>p.Value.PrivilegeLease is 9 or 10 &&
            p.Value.GrowthUntil>0 && p.Value.GrowthUntil<=now && p.Value.NoDisassembly &&
            p.Value.NoEpicExchange && PrivilegeRentals.Contains(p.Value.Item)).ToArray();
        if(expired.Length==0)return row;
        var root=JsonNode.Parse(row.StateJson).AsObject();
        var bag=GetInventory(row);var worn=GetEquipment(row).ToList();
        foreach(var (slot,mark) in expired)
        {
            int removed=slot>=65536?worn.RemoveAll(i=>i.EquipSlot==slot-65536 && i.ItemId==mark.Item):
                bag.RemoveAll(i=>i.Slot==slot && i.ItemId==mark.Item && i.Count==1);
            if(removed!=1)return null;
            foreach(string field in new[]{"sort_lock","equipment_lock","inventory_locks"})
                (root[field] as JsonObject)?.Remove(slot.ToString());
            if(!ClearBagPosition(root,row,slot,false))return null;
        }
        var state=WriteReceivedItems(row,WithEquipment(root.ToJsonString(),worn),bag);
        if(state==null)return null;
        var (skill,parts)=ProjectSkillSwitch(row);
        if(parts.Any(p=>p.List==0 && expired.Any(x=>x.Key==p.Slot && x.Value.Item==p.Item)))
            state=WithSkillSwitch(state,skill,parts.Where(p=>p.List!=0 || !expired.Any(x=>x.Key==p.Slot && x.Value.Item==p.Item)));
        return CommitCharacterState(row,state);
    }
}

public sealed partial class GameServer
{
    private async Task PublishPrivilegeAsync(Stream stream,GameSession s)
    {
        s.PrivilegeView=null;
        if(!CurrentPlayer(s) || !Activities.Active(2484))return;
        s.PrivilegeView=_store.OpenPrivilege(s.Selected);
        if(s.PrivilegeView!=null)await SendAsync(stream,s,0,1632,s.PrivilegeView.Panel(s.Selected.Id),"privilege-panel");
    }
    private async Task PrivilegeAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(StandardEquipmentTown(s) && !IsDuelChannel(s) && !ExpeditionChannel(s) && Activities.Active(2484) &&
            (op!=1769 || Activities.Active(2483)) && !EpicReplay(s,op,s.EpicSequence) &&
            _store.PrivilegeAction(s.Selected,s.PrivilegeView,op,body,out var landing,out var slots) is {} saved)
        {
            RememberEpic(s,op,s.EpicSequence);
            var before=s.Selected;
            ApplyTicketRow(s,saved);
            var ack=new byte[op==1633?9:op==1632?5:125];ack[0]=1;
            if(op==1769)
            {
                Array.Fill(ack,byte.MaxValue,1,120);
                for(int i=0;i<12;i++){int at=37+i*3;ack[at]=0;BitConverter.GetBytes((ushort)slots[i]).CopyTo(ack,at+1);}
                await SendAsync(stream,s,0,13,Packets.WornSnapshot13(saved),"rent-worn");
            }
            await SendAsync(stream,s,1,op,ack,"privilege");
            if(landing!=null)
            {
                s.Town=landing.Town;s.Area=landing.Area;s.X=landing.X;s.Y=landing.Y;s.Dir=landing.Dir;
                await SendTownAreaAsync(stream,s);
                await SyncTownPresenceAsync(s,36,[]);
            }
            else await SendCraftChangesAsync(stream,s,before);
        }
        else await SendAsync(stream,s,1,op,Packets.Fail(20),"privilege-denied");
        await PublishPrivilegeAsync(stream,s);
    }
}
