using System.Collections.Immutable;
using System.Globalization;

namespace Dnf100.Multiplayer.Raids;

internal sealed class OzmaBiddingRules
{
    private readonly record struct WeightedItem(int Template,int Weight,int Count);
    private sealed record Tier(ImmutableArray<(int Lots,int Weight)> Counts,int PoolTemplate,ImmutableArray<WeightedItem> Pool);
    private readonly ImmutableDictionary<int,Tier> tiers;
    internal int StartDelay { get; }
    internal int BreakTime { get; }
    internal int WaitTime { get; }
    internal int WarningTime { get; }
    internal int MailDays { get; }
    internal ClientTerms Client { get; }
    internal sealed record ClientTerms(int WindowSeconds,int MinimumOpeningGold,decimal BidMultiplier,int MinimumRaiseGold)
    {
        internal int? MinimumOffer(int openingGold,int currentGold)
        {
            if(openingGold<MinimumOpeningGold||currentGold<0||currentGold!=0&&currentGold<openingGold)
                throw new InvalidDataException("Invalid starting or current Ozma bid");
            if(currentGold==0)return openingGold;
            // C1901 auto-bid calculation at 231185..2311e1 uses ceil of
            // the rate and enforces the independent absolute raise floor.
            double next=Math.Max(Math.Ceiling(currentGold*(double)BidMultiplier),(long)currentGold+MinimumRaiseGold);
            return next>int.MaxValue?null:(int)next;
        }
    }

    private OzmaBiddingRules(ImmutableDictionary<int,Tier> tiers,int start,int pause,int wait,int warning,int mail,ClientTerms client)
    {
        this.tiers=tiers;
        StartDelay=start;BreakTime=pause;WaitTime=wait;WarningTime=warning;MailDays=mail;Client=client;
    }

    internal static OzmaBiddingRules Read(IReadOnlyList<RaidResourceToken> raid,string clientFile,Func<int,IReadOnlyList<RaidResourceToken>> readPool)
    {
        var counts=Block(raid,"[BIDDING REWARD COUNT]");
        var tierCounts=new Dictionary<int,ImmutableArray<(int Lots,int Weight)>>();
        int at=0;
        while(at<counts.Length)
        {
            Tag(counts,ref at,"[HARD]");
            int level=Number(counts,ref at);
            Tag(counts,ref at,"[RATE LIST]");
            var options=ImmutableArray.CreateBuilder<(int Lots,int Weight)>();
            while(at<counts.Length&&!IsTag(counts[at],"[/RATE LIST]"))
            {
                int lots=Number(counts,ref at),weight=Number(counts,ref at);
                if(lots is <1 or >RaidBiddingClient100Wire.MaximumItems||weight<=0||options.Any(o=>o.Lots==lots))
                    throw new InvalidDataException("Invalid Ozma auction lot-count row");
                options.Add((lots,weight));
            }
            Tag(counts,ref at,"[/RATE LIST]");
            Tag(counts,ref at,"[/HARD]");
            if(level is <1 or >3||options.Count==0||options.Sum(o=>(long)o.Weight)!=100_000||!tierCounts.TryAdd(level,options.ToImmutable()))
                throw new InvalidDataException("Invalid Ozma auction lot-count tier");
        }

        // The ordinary final phase owns the three bidding_item rows. The
        // later guide and squad phase declarations use separate markers.
        var phaseEnds=Enumerable.Range(0,raid.Count).Where(i=>IsTag(raid[i],"[/PHASE]")).ToArray();
        if(phaseEnds.Length!=2)throw new InvalidDataException("Unexpected ordinary Ozma phase count");
        var rewards=Block(raid.Skip(phaseEnds[0]+1).Take(phaseEnds[1]-phaseEnds[0]-1).ToArray(),"[CLEAR REWARD ITEM]");
        var tiers=ImmutableDictionary.CreateBuilder<int,Tier>();
        for(int i=0;i+1<rewards.Length;i++)
        {
            if(!IsTag(rewards[i],"[STATE REWARD]")||rewards[i+1] is not {Type:6,StringValue:"bidding_item"})continue;
            int cursor=i+2;
            int level=Number(rewards,ref cursor),rate=Number(rewards,ref cursor),template=Number(rewards,ref cursor);
            if(!tierCounts.TryGetValue(level,out var options)||rate!=10_000||template<=0||
               Number(rewards,ref cursor)!=0||Number(rewards,ref cursor)!=0||tiers.ContainsKey(level))
                throw new InvalidDataException("Invalid Ozma auction pool declaration");
            tiers.Add(level,new(options,template,ReadPool(readPool(template))));
        }
        if(tiers.Count!=3||tiers.Values.Select(t=>t.PoolTemplate).Distinct().Count()!=3)
            throw new InvalidDataException("Ozma auction requires one distinct pool per chaos tier");

        int wait=Scalar(raid,"[BIDDING WAIT TIME]"),warning=Scalar(raid,"[BIDDING WARNING TIME]");
        if(warning>=wait)throw new InvalidDataException("Ozma auction warning must precede expiry");
        int start=Scalar(raid,"[BIDDING START DELAY TIME]"),pause=Scalar(raid,"[BIDDING BREAK TIME]"),mail=Scalar(raid,"[BIDDIING MAIL PREV DAY]");
        return new(tiers.ToImmutable(),start,pause,wait,warning,mail,ReadClient(clientFile,start,pause,mail));
    }

    private static ClientTerms ReadClient(string text,int start,int pause,int mail)
    {
        // 22ee90 loads Contents/2021/Ozma_Raid/Etc/BiddingSystem.cos
        // for client display and bid entry. Its window is independent of
        // the server-side wait declared in ozma.etc.
        var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(string rawLine in text.Split('\n'))
        {
            var line=rawLine.AsSpan().Trim().Trim('\0').Trim();
            if(line.IsEmpty)continue;
            int end=line.IndexOf(']');
            if(line[0]!='['||end<2||!fields.TryAdd(line[1..end].ToString(),line[(end+1)..].Trim().ToString()))
                throw new InvalidDataException("Malformed Ozma bidding client resource");
        }
        int Field(string name)
        {
            if(fields.TryGetValue(name,out string? value)&&int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int number)&&number>0)
                return number;
            throw new InvalidDataException("Invalid Ozma client setting "+name);
        }
        if(Field("bidding item max")!=RaidBiddingClient100Wire.MaximumItems||Field("bidding start delay time")!=start||
           Field("bidding break time")!=pause||Field("bidding mail prev day")!=mail)
            throw new InvalidDataException("Ozma client and raid policy disagree on shared settings");
        if(!fields.TryGetValue("bidding add gold percent",out string? raw)||
           !decimal.TryParse(raw,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal rate)||rate<=1||rate>2)
            throw new InvalidDataException("Invalid Ozma bid multiplier");
        return new(Field("bidding time"),Field("bidding start min price"),rate,Field("bidding gold default"));
    }

    internal ImmutableArray<RaidBiddingClient100Wire.Item> Draw(int chaos,Func<int,int> nextRoll)
    {
        if(chaos==0)return [];
        if(!tiers.TryGetValue(chaos,out var tier))throw new ArgumentOutOfRangeException(nameof(chaos));
        int count=Pick(tier.Counts,100_000,nextRoll,entry=>entry.Weight).Lots;
        var result=ImmutableArray.CreateBuilder<RaidBiddingClient100Wire.Item>(count);
        for(int i=0;i<count;i++)
        {
            var item=Pick(tier.Pool,1_000_000,nextRoll,entry=>entry.Weight);
            result.Add(new(item.Template,item.Count));
        }
        return result.MoveToImmutable();
    }

    internal bool AllowsPrize(int chaos,RaidBiddingClient100Wire.Item item)=>
        tiers.TryGetValue(chaos,out var tier)&&tier.Pool.Any(p=>p.Template==item.Template&&p.Count==item.Count);

    internal static int OpeningGold(IReadOnlyList<RaidResourceToken> item)=>Scalar(item,"[bidding start price]");

    private static T Pick<T>(ImmutableArray<T> entries,int total,Func<int,int> nextRoll,Func<T,int> weight)
    {
        int roll=nextRoll(total);
        if(roll<0||roll>=total)throw new InvalidDataException("Ozma reward roll lies outside its native weight range");
        foreach(var entry in entries)
        {
            roll-=weight(entry);
            if(roll<0)return entry;
        }
        throw new InvalidDataException("Ozma reward weight is incomplete");
    }

    private static ImmutableArray<WeightedItem> ReadPool(IReadOnlyList<RaidResourceToken> resource)
    {
        var booster=Block(resource,"[booster info]");
        var rows=Block(booster,"[etc]");
        int at=0;
        if(Number(rows,ref at)!=1)throw new InvalidDataException("Unexpected Ozma bidder reward draw count");
        var pool=ImmutableArray.CreateBuilder<WeightedItem>();
        var templates=new HashSet<int>();
        while(at<rows.Length)
        {
            int template=Number(rows,ref at),weight=Number(rows,ref at),count=Number(rows,ref at);
            if(template<=0||weight<=0||count<=0||!templates.Add(template))
                throw new InvalidDataException("Invalid Ozma auction pool row");
            pool.Add(new(template,weight,count));
        }
        if(pool.Sum(row=>(long)row.Weight)!=1_000_000)throw new InvalidDataException("Ozma bidding pool weights do not total one million");
        return pool.ToImmutable();
    }

    private static int Scalar(IReadOnlyList<RaidResourceToken> rows,string tag)
    {
        int at=Unique(rows,tag)+1;
        int value=Number(rows,ref at);
        if(value<=0||at<rows.Count&&rows[at].Type!=3)throw new InvalidDataException("Invalid Ozma auction timing for "+tag);
        return value;
    }

    private static RaidResourceToken[] Block(IReadOnlyList<RaidResourceToken> rows,string open)
    {
        int first=Unique(rows,open)+1,last=Unique(rows,"[/"+open[1..]);
        if(first>last)throw new InvalidDataException("Invalid Ozma auction block order for "+open);
        return rows.Skip(first).Take(last-first).ToArray();
    }

    private static int Unique(IReadOnlyList<RaidResourceToken> rows,string name)
    {
        var indices=Enumerable.Range(0,rows.Count).Where(i=>IsTag(rows[i],name)).ToArray();
        return indices.Length==1?indices[0]:throw new InvalidDataException("Missing or duplicate Ozma auction tag "+name);
    }

    private static bool IsTag(RaidResourceToken token,string tag)=>token.Type==3&&
        string.Equals(token.StringValue,tag,StringComparison.OrdinalIgnoreCase);
    private static void Tag(IReadOnlyList<RaidResourceToken> rows,ref int at,string value)
    {
        if(at>=rows.Count||!IsTag(rows[at++],value))throw new InvalidDataException("Expected Ozma auction tag "+value);
    }
    private static int Number(IReadOnlyList<RaidResourceToken> rows,ref int at)
    {
        if(at>=rows.Count||rows[at].Type!=0)throw new InvalidDataException("Missing Ozma auction integer");
        return rows[at++].Value;
    }
}
