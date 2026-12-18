using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
namespace FreshRoot;

// A live shop belongs to one town session. The offline workshop is separate.
public sealed record NativeDisassemblyShop(int Owner,uint Town,uint Area,byte[] Title,uint Fee,ushort X,ushort Y)
{
    public static uint Durability(CharRow row)=>ExpertJobs.Type(row)==3 ? BitConverter.ToUInt32(ExpertJobs.Info(row),6):0;
    static byte Rank(CharRow row)=>(byte)(BitConverter.ToUInt32(ExpertJobs.Info(row),2)-1);
    public bool Visible(GameSession s)=>s.Selected?.Id==Owner && s.Phase=="Town" &&
        s.Town==Town && s.Area==Area && Durability(s.Selected)>0;
    public static NativeDisassemblyShop? Parse(GameSession s,byte[] b)
    {
        if(b.Length is <15 or >270 || b[0]!=0 || BitConverter.ToUInt32(b,1)!=b.Length-15 ||
            Durability(s.Selected)==0)return null;
        int at=b.Length-10;
        var title=b[5..at];
        if(Encoding.GetEncoding(54936).GetString(title).Any(char.IsControl))return null;
        uint fee=BitConverter.ToUInt32(b,at);
        if(fee>10000)return null;
        return new(s.Selected.Id,s.Town,s.Area,title,fee,BitConverter.ToUInt16(b,at+4),BitConverter.ToUInt16(b,at+6));
    }
    public byte[] Opened(CharRow row)
    {
        var w=new List<byte>{0};Wire.PutU16(w,(ushort)Owner);
        Wire.PutU32(w,(uint)Title.Length);w.AddRange(Title);
        Wire.PutU32(w,Fee);Wire.PutU32(w,Rank(row));Wire.PutU16(w,X);Wire.PutU16(w,Y);
        Wire.PutU32(w,Durability(row));w.Add(0);return w.ToArray();
    }
    public byte[] Entered(CharRow row,bool self)
    {
        var w=new List<byte>{1,0,Rank(row)};
        Wire.PutU32(w,Durability(row));Wire.PutU32(w,self?0:Fee);return w.ToArray();
    }
}

public sealed partial class GameServer
{
    // C236 from the profession NPC has no payload. The machine and price are server-owned.
    private async Task HandleMachineRepairAsync(Stream stream,GameSession s,byte[] body)
    {
        if(body.Length!=0 || !CurrentPlayer(s) || s.Phase!="Town" || ExpertJobs.Type(s.Selected)!=3)
        {
            await SendAsync(stream,s,1,236,Packets.Fail(20),"machine-invalid236");
            return;
        }

        var current=_store.FindCharacter(s.Selected.Id);
        if(current==null || current.AccountId!=s.Account || ExpertJobs.Type(current)!=3)
        {
            await SendAsync(stream,s,1,236,Packets.Fail(20),"machine-owner236");
            return;
        }
        // Use the same atomic fee/durability commit as the profession workshop.
        var repaired=_store.ProfessionAction(current,"repair",0);
        var row=repaired??current;
        ApplyTicketRow(s,row);
        await SendAsync(stream,s,1,236,repaired!=null?Packets.Ack():Packets.Fail(20),
            repaired!=null?"machine-repaired236":"machine-denied236");
        await SendAsync(stream,s,0,205,ExpertJobs.Info(row),"machine-info205");
        await SendAsync(stream,s,0,14,Packets.GoldWallet14((uint)CharStore.GetGold(row)),"machine-gold14");
        if(repaired!=null && s.DisassemblyShop is {} shop && shop.Visible(s))
            await NotifyShopAsync(stream,s,525,shop.Opened(row));
        _log.Write($"DIAG machine-repair236 char={row.Id} old={NativeDisassemblyShop.Durability(current)} new={NativeDisassemblyShop.Durability(row)} paid={CharStore.GetGold(current)-CharStore.GetGold(row)}");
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
            if(op==590 && NativeDisassemblyShop.Parse(s,body) is {} created){
                s.VisitingMachine=null;s.DisassemblyShop=created;
                await SendAsync(stream,s,1,590,new byte[]{1},"shop-open590");
                await NotifyShopAsync(stream,s,525,created.Opened(s.Selected));
                _log.Write($"DIAG shop-open owner={created.Owner} fee={created.Fee} town={s.Town}/{s.Area}");
                return;
            }
            if(op==591 && body.Length==2 && _online.TryGetValue(BitConverter.ToUInt16(body),out var owner) &&
               owner.DisassemblyShop is {} shop && shop.Visible(owner) && (s==owner||SharesTown(s,owner))){
                s.VisitingMachine=shop;
                await SendAsync(stream,s,1,591,shop.Entered(owner.Selected,s==owner),"shop-enter591");
                return;
            }
        }
        _log.Write($"DIAG shop-rejected op={op} phase={s.Phase} len={body.Length} kind={body.FirstOrDefault()}");
        await SendAsync(stream,s,1,op,Packets.Fail(20),"shop-denied"+op);
    }
}
