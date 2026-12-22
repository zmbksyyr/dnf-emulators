using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using State = FreshRoot.CharStore.SeasonState;

namespace FreshRoot;

public static class DestinyRules
{
    // V34 decisionsuntodestiny.evt, in the UI's one-based order.
    private static readonly int[] AngelCost = [5000,6000,3000,5000,3000,3000,3000];
    private static readonly int[] SinValue = [2000,3000,3000,5000,5000,5000,4000];
    private static readonly int[] SinCap = [5,5,5,1,1,3,3];

    // The store keeps unspent points. UI 2055 subtracts each blessing itself.
    public static int Earned(State st) => st.AngelPoints +
        AngelCost.Select((cost,i)=>cost*st.Counts.GetValueOrDefault("angel/"+(i+1))).Sum();
    public static int Sins(State st) => st.Counts.ContainsKey("all/destiny-book")
        ? SinValue.Select((value,i)=>value*st.Counts.GetValueOrDefault("sin/"+(i+1))).Sum() : 0;
    public static int Bonus(int score) => score switch {
        >=60000=>50, >=45000=>40, >=30000=>30, >=15000=>20, >=10000=>10, _=>0
    };

    public static bool Change(State st,int action,int id)
    {
        if(action is <1 or >6) return false;
        bool sin=action>=4;
        if(sin && !st.Counts.ContainsKey("all/destiny-book"))return false;
        string prefix=sin?"sin/":"angel/";
        if(action is 3 or 6){
            if(id!=0)return false;
            if(!sin)st.AngelPoints=Earned(st);
            for(int i=1;i<=7;i++)st.Counts.Remove(prefix+i);
            return true;
        }
        if(id is <1 or >7)return false;
        int cost=sin?0:AngelCost[id-1];
        int max=sin?SinCap[id-1]:id==4?3:5;
        string key=prefix+id;
        int current=st.Counts.GetValueOrDefault(key);
        int delta=action is 1 or 4?1:-1;
        if(current+delta<0 || current+delta>max || st.AngelPoints<cost*delta)return false;
        st.AngelPoints-=cost*delta;
        if(current+delta==0)st.Counts.Remove(key);
        else st.Counts[key]=current+delta;
        return true;
    }
}

public sealed partial class SeasonRun
{
    private static readonly Lazy<Dictionary<int,SeasonCatalog.Node>[][]> PresetData = new(()=>{
        using var input=typeof(SeasonRun).Assembly.GetManifestResourceStream("FreshRoot.destiny-grids.json");
        return JsonSerializer.Deserialize<Dictionary<int,SeasonCatalog.Node>[][]>(input);
    });
    public byte[] Presets {get;internal set;}
    public int SinScore {get;internal set;}
    private bool _startReported;
    private int _shopBalance = -1;
    public int ShopPurchases {get;private set;}
    public bool InShop => Presets!=null && Phase<5 && PresetData.Value[Phase][Presets[Phase]][Node].Kind==5;

    // V34 handles the offers, buffs and local currency. Never convert the
    // reported balance into character gold, inventory items or angel points.
    public bool RecordPurchase(int type,int effect,int price,int remaining)
    {
        if(ResultsShown || !InShop || type is <0 or >2 || effect<0 || price<=0 || remaining<0)return false;
        long before=(long)remaining+price;
        if(before>int.MaxValue || (_shopBalance>=0 && (before>_shopBalance || (_shopBalance-before)%100!=0)))return false;
        _shopBalance=remaining;
        ShopPurchases++;
        return true;
    }
    public bool ReportNode(int phase,int id)
    {
        if(Dungeon.Id!=SeasonCatalog.Destiny || Presets==null || Phase!=phase || phase is <0 or >=5 || InNode)return false;
        var grid=PresetData.Value[phase][Presets[phase]];
        if(id==0 && Node==0 && !_startReported){_startReported=true;return true;}
        if(!grid[Node].Next.Contains(id) || !grid.TryGetValue(id,out var next))return false;
        _shopBalance=-1;
        Node=id;
        _startReported=false;
        return CreditNode(next.Kind);
    }
}

public sealed partial class GameServer
{
    private async Task DestinyPanelActionAsync(Stream stream,GameSession s,byte[] body,int action)
    {
        bool ok=false;
        if(CurrentPlayer(s) && Activities.Active(4171) && !s.PlayerDead &&
            s.Account==s.Selected.AccountId && CharStore.GetCompletedQuests(s.Selected).Contains(8884u)){
            bool running=s.Phase=="Dungeon" && s.DungeonId==SeasonCatalog.Destiny &&
                s.Season?.Presets!=null && !s.SettlementStarted;
            if(action==8 && running && body.Length==24)
                ok=s.Season.RecordPurchase(BitConverter.ToInt32(body,8),BitConverter.ToInt32(body,12),
                    BitConverter.ToInt32(body,16),BitConverter.ToInt32(body,20));
            if((action==7 && body.Length==8 && running) ||
               (action==9 && body.Length==12 && BitConverter.ToUInt32(body,8)<=1 &&
                (running || (s.Phase=="Town" && s.Town==135)))){
                var st=_store.GetSeason(s.Account);
                string key=action==7?"all/destiny-intro":"all/destiny-hint";
                int value=action==7?1:body[8];
                ok=st.Counts.GetValueOrDefault(key)==value;
                if(!ok){
                    st.Counts[key]=value;
                    ok=await CommitSeasonAsync(stream,s,st);
                }
                if(ok)await SendAsync(stream,s,0,2055,Packets.DestinyState(st),"destiny-hint2055");
            }
        }
        _log.Write($"destiny panel action={action} bytes={body.Length} ok={ok}");
        await SendBladeSongReplyAsync(stream,s,681,ok,eventId:4171);
    }

    private async Task DestinyEquipmentAsync(Stream stream,GameSession s,byte[] body)
    {
        bool ok=false;
        if(body.Length==8 && CurrentPlayer(s) && s.Phase=="Town" && s.Town==135 &&
           Activities.Active(4171) && CharStore.GetCompletedQuests(s.Selected).Contains(8884u)){
            int item=BitConverter.ToInt32(body),slot=BitConverter.ToInt32(body,4);
            var st=_store.GetSeason(s.Account);
            // Only special equipment in the player's inventory can enter these virtual slots.
            if(item is >=490023189 and <=490023212)item=400311032+(item-490023189);
            bool owns=item is >=400311032 and <=400311055 && CharStore.GetInventory(s.Selected)
                .Any(x=>x.Count>0 && (x.ItemId==item || x.ItemId==490023189+(item-400311032)));
            if(slot is >=0 and <3 && (item==0 || owns)){
                string key="destiny/equip/"+slot;
                if(item==0)st.Counts.Remove(key);
                else{
                    for(int i=0;i<3;i++)
                        if(st.Counts.GetValueOrDefault("destiny/equip/"+i)==item)st.Counts.Remove("destiny/equip/"+i);
                    st.Counts[key]=item;
                }
                ok=await CommitSeasonAsync(stream,s,st);
            }
        }
        if(ok)await SendAsync(stream,s,0,2055,Packets.DestinyState(_store.GetSeason(s.Account)),"destiny-equip2055");
        await SendAsync(stream,s,1,1895,ok?new byte[]{1}:Packets.Fail(20),"destiny-equip1895");
    }
}
