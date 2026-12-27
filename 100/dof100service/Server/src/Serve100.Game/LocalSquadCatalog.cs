using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalSquadStage(int Region,int Previous,int Mode,int Floor,int Experience,int Coins)
{
    public int Key=>Region+10000*Mode;
}
public sealed record LocalSquadSettlement(int Coins,bool NewRecord,bool ShopOpened);
public sealed record LocalSquadCatalog(ImmutableDictionary<int,LocalSquadStage> Stages,
    ImmutableArray<(uint Item,int Price,int Weight)> Offers,int OpenRate,int DailyLimit)
{
    public bool CanStart(LocalAdventureNormal state,int region,int dungeon,int option,int mode)
    {
        if(!Stages.TryGetValue(dungeon,out var stage)||stage.Region!=region||stage.Mode!=mode)return false;
        if(stage.Previous>0&&state.Floors.GetValueOrDefault(stage.Previous+mode*10000)<50)return false;
        int record=state.Floors.GetValueOrDefault(stage.Key);
        int expected=option switch
        {
            0=>1,
            1=>Math.Min(50,record+1),
            2 when Stages.TryGetValue(state.LastClear,out var prior)&&prior.Key==stage.Key=>prior.Floor%50+1,
            _=>0
        };
        return stage.Floor==expected&&stage.Floor<=record+1;
    }

    public LocalMercenaryResult? Clear(LocalMercenaryRules rules,LocalMercenaryState state,LocalSquadRun active,
        DateTimeOffset now,uint gold,int elapsed,Func<int,int> draw)
    {
        if(!Stages.TryGetValue(active.Dungeon,out var stage)||active.Region!=stage.Region||stage.Mode!=active.Tier
            ||stage.Floor>state.Normal.Floors.GetValueOrDefault(stage.Key)+1||active.Members.IsDefaultOrEmpty)return null;
        bool higher=stage.Floor>state.Normal.Floors.GetValueOrDefault(stage.Key);
        int reward=Math.Min(stage.Coins,rules.TokenLimit-state.Tokens),tokens=state.Tokens+reward;
        var roles=state.Roles.ToBuilder();
        foreach(long member in active.Members)
        {
            int seat=-1;
            for(int i=0;i<roles.Count;i++)
            {
                var unit=roles[i];
                if((unit.Character==0?unit.Id:LocalSquadParty.CharacterBase+unit.Character)==member){seat=i;break;}
            }
            if(seat<0)return null;
            var role=roles[seat];
            var xp=rules.Experience[role.Grade==4?2:role.Grade];
            long gain=Math.Max(0,Math.Min(stage.Experience,xp[^1]-role.Experience));
            role=role with {Experience=role.Experience+gain};
            tokens+=LocalMercenary.ClaimLevelRewards(rules,role,rules.TokenLimit-tokens,out role);
            roles[seat]=role;
        }
        var shop=state.Gabriel;
        int day=LocalAdventureRotation.DayKey(LocalAdventureRotation.Day(now));
        if(shop is {Day:>0}&&shop.Day<day)shop=shop with {Day=day,DailyOpens=0};
        bool opened=false;
        if(shop?.Open!=true&&(shop?.DailyOpens??0)<DailyLimit&&!Offers.IsDefaultOrEmpty&&draw(100)<OpenRate)
        {
            int ticket=draw(Offers.Sum(row=>row.Weight));
            foreach(var offer in Offers)
            {
                ticket-=offer.Weight;
                if(ticket>=0)continue;
                if(!rules.GabrielItems.ContainsKey(offer.Item))break;
                shop=new(day,(shop?.DailyOpens??0)+1,true,offer.Item,offer.Price,0);
                opened=true;
                break;
            }
        }
        var normal=state.Normal with {Run=null,Tokens=tokens,LastClear=active.Dungeon,
            Floors=higher?state.Normal.Floors.SetItem(stage.Key,stage.Floor):state.Normal.Floors};
        return new(state with {Normal=normal,Roles=roles.ToImmutable(),Gabriel=shop},gold,elapsed,[])
            {Settlement=new(reward,higher,opened)};
    }
}
