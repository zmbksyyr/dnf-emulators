using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Serve100.Game;

// FreshRoot fe7b0a06 Activities03/GameServer.JoustRounds03 and JoustWindow03.
// The current race has one durable draw for every player on this server.
public sealed record LocalJoustRace(long Opens,ushort Number,byte[] Roster,byte[] Condition,byte[] Results,byte Hidden,long First=0)
{
    public int Phase(long now)=>First==0||now<First+45?1:now<First+50?2:now<First+95?3:4;
    public long Next(long now)=>First==0?0:First+(Phase(now) switch {1=>45,2=>50,3=>95,_=>110});
}

public sealed record LocalJoustHistory(ushort Number,byte Winner,float Rate);
public sealed record LocalJoustPrize(long Season,long Opens,ushort Number,uint Count);
public sealed record LocalJoustWager(byte Knight,int Slot,int Amount);
public sealed record LocalJoustState
{
    public long Season {get;init;}
    public LocalJoustRace? Race {get;init;}
    public bool Settled {get;init;}
    public ushort[] Wins {get;init;}=new ushort[12];
    public ushort[] Losses {get;init;}=new ushort[12];
    public LocalJoustHistory[] History {get;init;}=[];
    public Dictionary<string,int[]> Votes {get;init;}=new();
    public Dictionary<string,LocalJoustPrize> Pending {get;init;}=new();
    [JsonIgnore] public long Version {get;init;}
    [JsonIgnore] public string Player {get;init;}="";
    public int[] Own()=>Votes.GetValueOrDefault(Player)??new int[12];
    public long[] Totals()
    {
        var totals=new long[12];
        foreach(var votes in Votes.Values)for(int i=0;i<12;i++)totals[i]+=votes[i];
        return totals;
    }
}

public static class LocalJoustRules
{
    public static readonly ImmutableArray<uint> RewardTemplates=[
        490009180,490009181,490009182,490009183,490009185,490009186,490009187,490009188,490009189,490009190];
    private static LocalJoustRace Draw(long now,ushort number)
    {
        // chn_joust.evt provides 12 knights and four animations per outcome.
        // Taiwan's equal odds are a server rule, not an official weight table.
        byte[] list=[0,1,2,3,4,5,6,7];
        Random.Shared.Shuffle(list.AsSpan());
        int pick=Random.Shared.Next(5);
        byte hidden=pick==0?list[7]:(byte)(7+pick);
        list[7]=hidden;
        Random.Shared.Shuffle(list.AsSpan());
        byte[] conditions=new byte[8],matches=new byte[28],wave=[..list];
        for(int i=0;i<8;i++)conditions[i]=(byte)Random.Shared.Next(5);
        int at=0;
        for(int n=8;n>=2;n/=2)
            for(int i=0;i<n;i+=2)
            {
                int winner=Random.Shared.Next(2);
                byte a=wave[i+winner],b=wave[i+1-winner];
                matches[at++]=a;
                matches[at++]=(byte)Random.Shared.Next(4);
                matches[at++]=b;
                matches[at++]=(byte)Random.Shared.Next(4);
                wave[i/2]=a;
            }
        return new(now,number,list,conditions,matches,hidden);
    }

    public static int Tenths(long[] totals,byte knight)=>totals[knight]==0?70:
        (int)Math.Clamp(10L*(totals.Sum()-totals[knight])/totals[knight],10L,int.MaxValue/100);

    public static LocalJoustState Visit(LocalJoustState book,long now,long season,bool open)
    {
        var race=book.Race;
        if(race!=null)
        {
            if(race.Opens>now||race.First>now||book.Settled&&race.Phase(now)!=4)
                throw new InvalidDataException("赛程时间异常。");
            if(!book.Settled&&race.Phase(now)==4)
            {
                byte winner=race.Results[24];
                var pending=new Dictionary<string,LocalJoustPrize>(book.Pending);
                int rate=Tenths(book.Totals(),winner);
                foreach(var (player,votes) in book.Votes)
                {
                    uint count=checked((uint)((long)votes[winner]*rate/10));
                    if(count!=0)pending.Add(player,new(book.Season,race.Opens,race.Number,count));
                }
                ushort[] wins=[..book.Wins],losses=[..book.Losses];
                for(int i=0;i<28;i+=4)
                {
                    int win=race.Results[i],loss=race.Results[i+2];
                    if(wins[win]<ushort.MaxValue)wins[win]++;
                    if(losses[loss]<ushort.MaxValue)losses[loss]++;
                }
                book=book with {Settled=true,Pending=pending,Wins=wins,Losses=losses,
                    History=[..book.History.TakeLast(499),new(race.Number,winner,rate/10f)]};
            }
            // A pending award is collected on the next visit before this character can support again.
            if(!open||!book.Settled&&race.First!=0||season==book.Season&&(!book.Settled||now<race.First+110))
                return book;
        }
        if(!open)return book;
        if(book.Season!=season)book=new(){Season=season,Pending=book.Pending,Player=book.Player,Version=book.Version};
        int last=book.History.LastOrDefault()?.Number??0;
        return book with {Race=Draw(now,(ushort)(last==ushort.MaxValue?1:last+1)),Settled=false,Votes=new()};
    }

    public static (LocalJoustState Book,LocalAssetDebit Debit) Support(LocalJoustState book,LocalJoustWager wager,
        LocalAssetsSnapshot assets,long now)
    {
        int[] votes=[..book.Own()];
        if(book.Race is not {} race||book.Settled||race.Phase(now)!=1||!race.Roster.Contains(wager.Knight))
            throw new InvalidDataException("请重新选择本场骑士。");
        if(wager.Amount<=0||wager.Amount>1000-votes.Sum())throw new InvalidDataException("本场支援上限为 1000 个。");
        var stack=assets.Items.SingleOrDefault(i=>i.Location==0&&i.Slot==wager.Slot);
        if(stack==null||stack.Template.TemplateId is not (490009181 or 490009182)||stack.Count<wager.Amount)
            throw new InvalidDataException("请确认骑士大晶体的背包位置和数量。");
        if(stack.Template.TemplateId==490009181&&assets.Items.Any(i=>i.Location==0&&i.Template.TemplateId==490009182&&i.Count>0))
            throw new InvalidDataException("请先使用活动骑士大晶体。");
        votes[wager.Knight]+=wager.Amount;
        return (book with {Race=race.First==0?race with {First=now}:race,Votes=new(book.Votes){[book.Player]=votes}},
            new(stack.InstanceId,(uint)wager.Amount,stack));
    }
}
