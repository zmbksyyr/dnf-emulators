using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class CharStore
{
    // One account revision and one balance change, including the file fallback.
    internal CharRow PurchasePass21(CharRow row,SeasonState st){
        if(row==null || st.AccountId!=row.AccountId || st.BladePass.Premium ||
           GetCera(row)<SummerNative.Price)return null;
        var pass=st.BladePass;
        // 368 designates the event character at creation. 802 may still be
        // empty when the player buys directly from the shop before opening it.
        bool first=pass.Character==0;
        if(first && (!string.IsNullOrEmpty(pass.Owner) || GetBladeSong(row.AccountId).CharId!=row.Id ||
                     !pass.Designate(row.AccountId,row)))return null;
        if(!pass.Matches(row))return null;
        pass.Premium=true;
        var result=CommitSeasonState(row,st,row,SummerNative.Price);
        if(result==null){
            pass.Premium=false;
            if(first){pass.Owner="";pass.Character=0;}
        }
        return result;
    }
}
public static class SummerNative
{
    public const uint Product=1999008;
    public const int Price=9900;
    public const int Npc=1601, Shop=100000387, Goods=490022823;
    public static int Show(DateTimeOffset clock){
        var local=clock.ToOffset(TimeSpan.FromHours(8));
        return local.Hour switch{
            9 or 13 when local.Minute<10=>local.Hour,
            19 or 21 when local.Minute<30=>local.Hour,
            _=>0};
    }
    public static bool Encounter(CharRow row,uint dungeon,int roll)=>
        roll is >=0 and <500 && Stella21.Eligible(row,dungeon);
    public static byte[] Stock(){
        // N280, one stackable line. The material cost is read from the .stk.
        byte[] list=new byte[26];
        BitConverter.GetBytes(1).CopyTo(list,0);
        BitConverter.GetBytes(Goods).CopyTo(list,4);
        BitConverter.GetBytes(1).CopyTo(list,9);
        return list;
    }
}
public sealed partial class GameServer
{
    private async Task PurchasePass21Async(Stream stream,GameSession s){
        const uint product=SummerNative.Product;
        var st=_store.GetSeason(s.Account);
        var row=Activities.Active(802)&&s.Phase=="Town"&&CurrentPlayer(s)&&!IsDuelChannel(s)
            ?_store.PurchasePass21(s.Selected,st):null;
        if(row!=null)ApplyTicketRow(s,row);
        await SendAsync(stream,s,1,64,row==null?Packets.CashShopRejected(20,product):
            Packets.CashShopPurchased(product,0,0),"pass21-store64");
        await SendAsync(stream,s,0,53,Wallet53(s,_store.GetCera(s.Selected)),"pass21-balance53");
        _log.Write($"DIAG pass21-purchase char={s.Selected?.Id} bound={st.BladePass.Character} premium={st.BladePass.Premium} success={row!=null}");
        if(row!=null)await SendPass21(stream,s,st);
        else await ActivityFeedbackAsync(stream,s,"请用已指定的刃影角色购买，确认点券充足且尚未开通尊享通行券。");
    }
    private async Task StellaShowAsync(Stream stream,GameSession s,DateTimeOffset now){
        if(s.Phase!="Town"||s.Town!=39||s.Area!=0||s.Selected==null){
            s.StellaShow=-1;return;
        }
        int show=SummerNative.Show(now);
        if(show==s.StellaShow&&s.StellaViewer==s.Selected.Id)return;
        if(!CurrentPlayer(s)||!Activities.Active(426)||IsDuelChannel(s))return;
        bool wasShowing=s.StellaViewer==s.Selected.Id&&s.StellaShow>0;
        s.StellaViewer=s.Selected.Id;s.StellaShow=show;
        // Client event 157 owns the local stage, animations and show clock.
        // Initialize its two daily counters without awarding 2022 collection items.
        await SendAsync(stream,s,0,1334,new byte[2],"stella-busking1334");
        if(show>0||wasShowing)await ActivityFeedbackAsync(stream,s,show>0?
            "希曼·斯特拉正在赫顿玛尔广场进行街头表演！":"本场街头表演已结束，感谢大家的应援！");
    }
    private bool StellaShopAvailable(GameSession s)=>s.StellaEncounter&&s.Phase=="Dungeon"&&
        s.SettlementPublished&&CurrentPlayer(s)&&Activities.Active(426)&&s.StellaRun==s.DungeonEnteredAt&&
        s.StellaOwner==s.Selected.Id&&s.StellaDungeon==s.DungeonId;
    private async Task StellaResultAsync(Stream stream,GameSession s,int roll){
        if(!CurrentPlayer(s)||!Activities.Active(426))return;
        s.StellaEncounter=SummerNative.Encounter(s.Selected,s.DungeonId,roll);
        s.StellaOwner=s.StellaEncounter?s.Selected.Id:0;s.StellaRun=s.DungeonEnteredAt;s.StellaDungeon=s.DungeonId;
        // secretshopwonheeevent: stage 1, list key 0 -> 1601. -1 clears the override.
        await SendAsync(stream,s,0,1720,new byte[4],"stella-step1720");
        await SendAsync(stream,s,0,1721,BitConverter.GetBytes(s.StellaEncounter?0:-1),"stella-key1721");
        if(s.StellaEncounter){
            await SendAsync(stream,s,0,279,BitConverter.GetBytes(SummerNative.Npc),"stella-spawn279");
            _log.Write($"DIAG stella-encounter char={s.StellaOwner} dungeon={s.DungeonId}");
        }
    }
    private async Task StellaSecretAsync(Stream stream,GameSession s,ushort op,byte[] body){
        if(op==297){
            bool valid=body.Length==1&&(body[0]==0||body[0]==1&&StellaShopAvailable(s));
            if(valid&&body[0]==1)await SendAsync(stream,s,0,280,SummerNative.Stock(),"stella-products280");
            await SendAsync(stream,s,1,297,valid?[1]:[0,4,0,0],"stella-window297");return;
        }
        if(!StellaShopAvailable(s)||body.Length!=8||BitConverter.ToUInt32(body)!=SummerNative.Goods||
           BitConverter.ToUInt32(body,4)!=1){
            await SendAsync(stream,s,1,296,Packets.Fail(20),"stella-invalid296");return;
        }
        byte[] order=new byte[17];body.CopyTo(order,0);
        BitConverter.GetBytes(SummerNative.Shop).CopyTo(order,8);
        BitConverter.GetBytes(SummerNative.Npc).CopyTo(order,12);
        await HandleDaphneBuyAsync(stream,s,order,296);
    }
}
