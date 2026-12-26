using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
namespace FreshRoot;

// A live shop belongs to one town session. The offline workshop is separate.
public sealed record NativeDisassemblyShop(int Owner,uint Town,uint Area,byte Kind,uint Fee,ushort X,ushort Y)
{
    public const byte Machine=0, Enchant=3;
    public static uint Durability(CharRow row)=>ExpertJobs.Type(row)==3 ? BitConverter.ToUInt32(ExpertJobs.Info(row),6):0;
    private static JsonObject State(CharRow row)=>JsonNode.Parse(row.StateJson)!.AsObject();
    private uint Remaining(CharRow row)=>Kind==Machine ? Durability(row) :
        (uint)Math.Max(0, State(row)["expert_job_durability"]?.GetValue<int>()??0);
    private byte Rank(CharRow row)=>(byte)(Kind==Machine ? ExpertJobs.MachineLevel(State(row)) :
        Math.Clamp(State(row)["expert_job_level"]?.GetValue<int>()??1,1,11));
    public bool Visible(GameSession s)=>s.Selected?.Id==Owner && s.Phase=="Town" &&
        s.Town==Town && s.Area==Area && ExpertJobs.Type(s.Selected)==(Kind==Machine?3:1) && Remaining(s.Selected)>0;

    public static NativeDisassemblyShop? Parse(GameSession s,byte[] b)
    {
        // V34 C590 writes the low byte of the shop level as a length-prefixed
        // string. This is not user text. Trust the stored level, never the echo.
        if(s.Selected==null || b.Length!=16 || b[0] is not (Machine or Enchant) ||
           BitConverter.ToUInt32(b,1)!=1 || b[5] is <1 or >11)return null;
        uint fee=BitConverter.ToUInt32(b,6);
        if(fee>10000)return null;
        var shop=new NativeDisassemblyShop(s.Selected.Id,s.Town,s.Area,b[0],fee,
            BitConverter.ToUInt16(b,10),BitConverter.ToUInt16(b,12));
        return shop.Visible(s)?shop:null;
    }
    public static byte[] Grades(CharRow row)=>ExpertJobs.EnchantGrades(State(row));
    public byte[] Opened(CharRow row)
    {
        var w=new List<byte>{Kind};Wire.PutU16(w,(ushort)Owner);
        Wire.PutU32(w,1);w.Add(Rank(row));
        Wire.PutU32(w,Town);Wire.PutU32(w,Area);Wire.PutU16(w,X);Wire.PutU16(w,Y);
        Wire.PutU32(w,Fee);w.Add(0);
        if(Kind==Enchant){
            var grades=Grades(row);
            w.Add((byte)grades.Length);w.AddRange(grades);
        }
        return w.ToArray();
    }
    public byte[] Entered(CharRow row,bool self)
    {
        var w=new List<byte>{1,Kind};
        if(Kind==Enchant) Wire.PutU16(w,(ushort)Owner);
        else w.Add(Rank(row));
        Wire.PutU32(w,self?0:Fee);
        if(Kind==Machine) Wire.PutU32(w,Remaining(row));
        return w.ToArray();
    }
}

public sealed partial class GameServer
{
    // Both NPC requests have empty bodies. Only the machine reply carries wallet and durability.
    private async Task HandleShopRepairAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        int job=op==236?3:1;
        if(body.Length!=0 || !CurrentPlayer(s) || s.Phase!="Town" || ExpertJobs.Type(s.Selected)!=job)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(7),"shop-repair-invalid"+op);
            return;
        }
        var current=_store.FindCharacter(s.Selected.Id);
        if(current==null || current.AccountId!=s.Account || ExpertJobs.Type(current)!=job)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(7),"shop-repair-owner"+op);
            return;
        }
        var repaired=_store.ProfessionAction(current,"repair",0);
        var row=repaired??current;
        ApplyTicketRow(s,row);
        var gold=(uint)CharStore.GetGold(row);
        var reply=new List<byte>{1};
        if(job==3){
            Wire.PutU32(reply,gold);
            Wire.PutU32(reply,NativeDisassemblyShop.Durability(row));
        }
        await SendAsync(stream,s,1,op,repaired!=null?reply.ToArray():Packets.Fail(7),"shop-repair"+op);
        await SendAsync(stream,s,0,205,ExpertJobs.Info(row),"shop-repair-info205");
        await SendAsync(stream,s,0,14,Packets.GoldWallet14(gold),"shop-repair-gold14");
        if(repaired!=null && s.DisassemblyShop is {} shop && shop.Visible(s))
            await NotifyShopAsync(stream,s,525,shop.Opened(row));
    }

    private async Task NotifyShopAsync(Stream stream,GameSession s,ushort op,byte[] data)
    {
        await SendAsync(stream,s,0,op,data,"native-shop"+op);
        foreach(var peer in _online.Values.Distinct().Where(p=>SharesTown(s,p)))
            await SendToSessionAsync(peer,0,op,data,"peer-shop"+op);
    }
    private async Task CloseNativeShopAsync(Stream stream,GameSession s)
    {
        s.DisassemblyShop=null;s.VisitingMachine=null;
        await NotifyShopAsync(stream,s,526,BitConverter.GetBytes((ushort)s.Selected.Id));
    }
    private async Task HandleNativeShopAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if(CurrentPlayer(s) && s.Phase=="Town"){
            if(op==592 && body.Length==0){
                if(s.DisassemblyShop!=null)await CloseNativeShopAsync(stream,s);
                else {s.VisitingMachine=null;await SendAsync(stream,s,0,526,BitConverter.GetBytes((ushort)s.Selected.Id),"shop-idle526");}
                return;
            }
            if(op==590 && s.DisassemblyShop==null && NativeDisassemblyShop.Parse(s,body) is {} created){
                s.VisitingMachine=null;s.DisassemblyShop=created;
                await SendAsync(stream,s,1,590,new byte[]{1},"shop-open590");
                await NotifyShopAsync(stream,s,525,created.Opened(s.Selected));
                _log.Write($"DIAG shop-open owner={created.Owner} fee={created.Fee} town={s.Town}/{s.Area}");
                return;
            }
            if(op==593){
                await UseNativeEnchantAsync(stream,s,body);
                return;
            }
            if(op==591)s.VisitingMachine=null;
            if(op==591 && body.Length==2 && _online.TryGetValue(BitConverter.ToUInt16(body),out var owner) &&
               owner.DisassemblyShop is {} shop && shop.Visible(owner) && (s==owner||SharesTown(s,owner))){
                s.VisitingMachine=shop;
                await SendAsync(stream,s,1,591,shop.Entered(owner.Selected,s==owner),"shop-enter591");
                return;
            }
        }
        _log.Write($"DIAG shop-rejected op={op} phase={s.Phase} len={body.Length} kind={body.FirstOrDefault()} job={(s.Selected==null?0:ExpertJobs.Type(s.Selected))}");
        await SendAsync(stream,s,1,op,Packets.Fail((byte)(op==590 && s.DisassemblyShop!=null?20:7)),"shop-denied"+op);
    }
}

public sealed partial class CharStore
{
    internal (CharRow Buyer,CharRow Seller) CommitShopEnchant(CharRow buyer,CharRow seller,
        NativeDisassemblyShop shop,int recipe,int source,int target)
    {
        if(shop.Kind!=NativeDisassemblyShop.Enchant || seller.Id!=shop.Owner || buyer.AccountId==seller.AccountId ||
           buyer.Id==seller.Id || shop.Fee>10000 || GetGold(buyer)<shop.Fee ||
           (long)GetGold(seller)+shop.Fee>int.MaxValue || recipe<=0 || target is <9 or >64 ||
           !GearSlotsOpen(buyer,target)) return default;
        var artisan=JsonNode.Parse(seller.StateJson)!.AsObject();
        int durability=artisan["expert_job_durability"]?.GetValue<int>()??0;
        if(durability<=0)return default;
        // Validate the learned scroll, the actual card, grade, equipment slot
        // and material cost before committing the two character revisions.
        var next=PlanEnchantment(buyer,source,0,target,0,recipe,artisan);
        if(next==null)return default;
        Professions.Gain(artisan,seller.Level,1);
        artisan["expert_job_durability"]=durability-1;
        var updated=buyer with{StateJson=WithGold(next,GetGold(buyer)-(int)shop.Fee)};
        var vendor=seller with{StateJson=WithGold(artisan.ToJsonString(),GetGold(seller)+(int)shop.Fee)};
        return SaveServicePair(buyer,updated,seller,vendor)?(updated,vendor):default;
    }
}

public sealed partial class GameServer
{
    private async Task UseNativeEnchantAsync(Stream stream,GameSession s,byte[] body)
    {
        // V34 C593: owner, enchant scroll, two (inventory, slot) pairs.
        var shop=s.VisitingMachine;
        if(body.Length!=13 || body[6]!=2 || body[7]!=0 || body[10]!=0 ||
           shop is not {Kind:NativeDisassemblyShop.Enchant} || shop.Owner!=BitConverter.ToUInt16(body) ||
           !_online.TryGetValue(shop.Owner,out var owner) || !CurrentPlayer(owner) ||
           !ReferenceEquals(owner.DisassemblyShop,shop) || !shop.Visible(owner) || !SharesTown(s,owner)){
            await SendAsync(stream,s,1,593,Packets.Fail(7),"enchant-shop-invalid593");
            return;
        }
        int recipe=BitConverter.ToInt32(body,2), source=BitConverter.ToUInt16(body,8), target=BitConverter.ToUInt16(body,11);
        var oldGrades=NativeDisassemblyShop.Grades(owner.Selected);
        var (buyer,vendor)=_store.CommitShopEnchant(s.Selected,owner.Selected,shop,recipe,source,target);
        if(buyer==null){
            _log.Write($"DIAG enchant-shop-rejected recipe={recipe} source={source} target={target}");
            await SendAsync(stream,s,1,593,Packets.Fail(7),"enchant-shop-denied593");
            return;
        }
        ApplyTicketRow(s,buyer);
        ApplyTicketRow(owner,vendor);
        var state=JsonNode.Parse(vendor.StateJson)!;
        int remaining=state["expert_job_durability"]!.GetValue<int>();
        var grades=NativeDisassemblyShop.Grades(vendor);
        var result=new List<byte>{1,0};
        Wire.PutU32(result,(uint)CharStore.GetGold(buyer));
        result.Add(0);
        Wire.PutU32(result,(uint)remaining);
        Wire.PutU32(result,(uint)state["expert_job_level"]!.GetValue<int>());
        Wire.PutU32(result,grades.Except(oldGrades).FirstOrDefault());
        await SendAsync(stream,s,1,593,result.ToArray(),"shop-enchanted593");
        var inventory=CharStore.GetInventory(buyer);
        await SendAsync(stream,s,0,13,Packets.ItemMain13Town((uint)CharStore.GetGold(buyer),inventory,
            CharStore.GetExpansionExtraSlots(buyer),CharStore.GetUnsealed(buyer),CharStore.GetDurability(buyer),
            CharStore.GetItemEnchant(buyer),CharStore.GetBagSortLocks(buyer)),"shop-enchant-bag13");
        await SendToSessionAsync(owner,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(vendor)),"shop-enchant-gold14");
        await SendToSessionAsync(owner,0,205,ExpertJobs.Info(vendor),"shop-enchant-info205");
        await SendToSessionAsync(owner,0,2,UserInfo637For(owner,2),"shop-enchant-owner2");
        if(remaining==0)await CloseNativeShopAsync(owner.Stream,owner);
        else if(!oldGrades.SequenceEqual(grades))await NotifyShopAsync(owner.Stream,owner,525,shop.Opened(vendor));
    }
}
