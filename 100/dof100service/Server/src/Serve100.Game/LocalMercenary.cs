using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalMercenaryRole(int Id,[property:JsonPropertyName("Template")]int CharacterId,byte Job,byte Branch,int Grade,
    long Experience=0,int ClaimedLevel=0,long ReadyAt=0,int Regroups=0)
{
    public long Character {get;init;}
    [JsonIgnore] public bool Summoned=>Character==0 && Grade!=4;
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;init;}
}

public sealed record LocalAdventureNormal
{
    public int LoginDay {get;init;}
    public int Tokens {get;init;}
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;init;}
}

public sealed record LocalMercenaryState
{
    public ImmutableArray<LocalMercenaryRole> Roles {get;init;}=[];
    [JsonIgnore] public IEnumerable<LocalMercenaryRole> Summoned=>Roles.Where(r=>r.Summoned);
    public int Capsules {get;init;}
    public int GoldRecruits {get;init;}
    public bool FreeRecruit {get;init;} // Set after the free multi-draw has been used.
    public LocalAdventureNormal Normal {get;init;}=new();
    [JsonIgnore] public int LoginDay=>Normal.LoginDay;
    [JsonIgnore] public int Tokens {get=>Normal.Tokens;init=>Normal=Normal with {Tokens=value};}
    // The source document's Day, Week and Observed stay untouched in Extra.
    [JsonPropertyName("S9A1GoldWeek")] public int Week {get;init;}
    [JsonPropertyName("S9A1RubyBalance")] public int Rubies {get;init;}
    [JsonPropertyName("S9A1RubyMonth")] public int Month {get;init;}
    [JsonPropertyName("S9A1RubyPurchases")] public int Bought {get;init;}
    // 冒险小队编队：队号 -> 客户端 C1798 提交的 69 字节队伍行（hex），N1879 原样回显。
    [JsonPropertyName("S9A1Parties")] public ImmutableDictionary<int,string> Parties {get;init;}=ImmutableDictionary<int,string>.Empty;
    [JsonPropertyName("S9A1SquadRun")] public LocalSquadRun? Run {get;init;}
    [JsonExtensionData] public Dictionary<string,JsonElement>? Extra {get;init;}
}

// C1793 开战时的区域/地下城/难度/阶级和四个成员（角色为 1000000+角色号，佣兵为佣兵号）。
public sealed record LocalSquadRun(int Region,int Dungeon,int Difficulty,int Tier,long Started,ImmutableArray<long> Members);

public sealed record LocalMercenaryTemplate(int CharacterId,byte Job,byte Branch);
public sealed record LocalMercenaryDraw(int Id,int Grade,byte Job,byte Branch,bool Duplicate);
public sealed record LocalMercenaryResult(LocalMercenaryState State,uint Gold,int AddedTokens,ImmutableArray<LocalMercenaryDraw> Draws);

/// <summary>商店一行：PVF 五元组“模板、冒险团等级、价格、每月限购、类型”中的前四项。</summary>
public sealed record LocalAdventureShopItem(byte Shop,uint Template,int Level,int Price,int Limit,LocalItemTemplate Item);

public sealed record LocalMercenaryRules(ImmutableArray<LocalMercenaryTemplate> Pool,ImmutableArray<int> Weights,
    ImmutableArray<int> Duplicates,ImmutableArray<int> Power,ImmutableArray<ImmutableArray<int>> Experience,
    int LevelPower,int CapsuleLimit,int WeeklyGoldLimit,int GoldPrice,int SinglePrice,int MultiPrice,
    int ConnectTokens,int TokenLimit,int RubyPrice,int RubyLimit)
{
    public LocalItemTemplate? Ruby {get;init;}
    /// <summary>冒险团商店（PVF adventurersystem2018 的 0 骁勇结晶、1 荣耀结晶、3 冒险硬币），不含佣兵红宝石。</summary>
    public ImmutableArray<LocalAdventureShopItem> Shop {get;init;}=[];
    public (int Level,int Power) Project(LocalMercenaryRole role)
    {
        if(role.Grade is <0 or >3 || role.Experience<0)throw new InvalidDataException("Invalid mercenary grade or experience");
        int level=1+Experience[role.Grade].Count(n=>role.Experience>=n);
        return(level,checked(Power[role.Grade]+LevelPower*level));
    }
}

public static class LocalMercenary
{
    private static int LoginKey(int previous,DateOnly day)
    {
        // Keep the calendar representation of imported login counters.
        if(previous>=1_000_000_000)
            return checked((int)new DateTimeOffset(day.Year,day.Month,day.Day,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds());
        return previous>=10_000_000?day.Year*10000+day.Month*100+day.Day:day.DayNumber;
    }

    // Local reset policy uses the Chinese game day, Thursday gold attempts and a monthly shop quota.
    public static LocalMercenaryState Current(LocalMercenaryState state,DateTimeOffset now)
    {
        var day=DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime);
        int week=day.DayNumber-((7+(int)day.DayOfWeek-(int)DayOfWeek.Thursday)%7);
        int month=day.Year*100+day.Month;
        if(state.Normal==null || state.Roles.IsDefault || state.Roles.Any(r=>r==null))
            throw new InvalidDataException("Invalid mercenary account data");
        if(state.Week>week || state.Month>month || state.LoginDay>LoginKey(state.LoginDay,day))
            throw new InvalidDataException("Mercenary calendar is ahead of the server clock");
        return state with
        {
            Week=week,GoldRecruits=state.Week!=0 && state.Week!=week?0:state.GoldRecruits,
            Month=month,Bought=state.Month!=0 && state.Month!=month?0:state.Bought
        };
    }

    public const int PartyCount=6,PartyBytes=69;
    private static int ReadI32(ReadOnlySpan<byte> body,int at)=>System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(body[at..]);

    public static LocalMercenaryResult? Apply(LocalMercenaryState before,ushort op,int argument,uint gold,
        DateTimeOffset now,LocalMercenaryRules rules,Func<int,int>? random=null,ReadOnlySpan<byte> payload=default)
    {
        var state=Current(before,now);
        if(state.Capsules<0 || state.Capsules>rules.CapsuleLimit || state.Tokens<0 || state.Tokens>rules.TokenLimit
            || state.Rubies<0 || state.Bought<0 || state.GoldRecruits<0
            || state.Summoned.Count()>4*rules.Pool.Length || state.Summoned.Any(r=>r.Grade is <0 or >3
                || r.Experience<0 || r.CharacterId is <0 or >=1000 || r.Id!=1+r.CharacterId+1000*r.Grade)
            || state.Summoned.Select(r=>r.Id).Distinct().Count()!=state.Summoned.Count())
            throw new InvalidDataException("Invalid mercenary account state");
        if(op==1800 && argument==0)return new(state,gold,0,[]);
        if(op==1798)
        {
            if(argument is <0 or >=PartyCount || payload.Length<4+PartyBytes)return null;
            var row=payload.Slice(4,PartyBytes);
            var parties=row.IndexOfAnyExcept((byte)0)<0?state.Parties.Remove(argument)
                :state.Parties.SetItem(argument,Convert.ToHexString(row));
            return new(state with {Parties=parties},gold,0,[]);
        }
        if(op==1793)
        {
            // 72 字节：u32 区域、u32 地下城、u32 难度、u32 阶级、u32 保留，然后四个 12 字节成员（u32 是否角色、u32 角色号、u32 佣兵号）。
            if(state.Run is not null || payload.Length<68)return null;
            var members=ImmutableArray.CreateBuilder<long>(4);
            var squad=state.Summoned.Select(r=>r.Id).ToHashSet();
            for(int i=0;i<4;i++)
            {
                var m=payload.Slice(20+12*i,12);
                uint isCharacter=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(m);
                uint character=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(m[4..]);
                int mercenary=System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(m[8..]);
                if(isCharacter==1&&character>0)members.Add(1_000_000L+character);
                else if(isCharacter==0&&mercenary>0)
                {
                    if(!squad.Contains(mercenary))return null;
                    members.Add(mercenary);
                }
                else if(isCharacter!=0||character!=0||mercenary!=0)return null;
            }
            if(members.Count==0)return null;
            var run=new LocalSquadRun(ReadI32(payload,0),ReadI32(payload,4),ReadI32(payload,8),ReadI32(payload,12),
                now.ToUnixTimeSeconds(),members.ToImmutable());
            return new(state with {Run=run},gold,0,[]);
        }
        if(op==1794)
        {
            // 结束小队战斗只清掉进行中的记录，不入账奖励。AddedTokens 带回本次用时（秒）供回包使用。
            if(state.Run is not {} active)return null;
            int elapsed=(int)Math.Clamp(now.ToUnixTimeSeconds()-active.Started,0,int.MaxValue);
            return new(state with {Run=null},gold,elapsed,[]);
        }
        if(op==1805 && argument==0)
        {
            int day=LoginKey(state.LoginDay,DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6).DateTime));
            int add=state.LoginDay==day?0:Math.Min(rules.ConnectTokens,rules.TokenLimit-state.Tokens);
            return new(state with {Normal=state.Normal with {LoginDay=day,Tokens=state.Tokens+add}},gold,add,[]);
        }
        if(op==1406)
        {
            if(argument<=0 || argument>rules.RubyLimit-state.Bought || argument>state.Tokens/rules.RubyPrice
                || argument>int.MaxValue-state.Rubies)return null;
            return new(state with {Tokens=state.Tokens-argument*rules.RubyPrice,
                Rubies=state.Rubies+argument,Bought=state.Bought+argument},gold,0,[]);
        }
        if(op!=1801 || argument is <0 or >2)return null;
        if(argument==2)
        {
            if(state.GoldRecruits>=rules.WeeklyGoldLimit || gold<rules.GoldPrice)return null;
            gold-=checked((uint)rules.GoldPrice);
            state=state with {GoldRecruits=state.GoldRecruits+1};
        }
        else if(argument==1 && !state.FreeRecruit)state=state with {FreeRecruit=true};
        else
        {
            int cost=argument==0?rules.SinglePrice:rules.MultiPrice;
            if(state.Rubies<cost)return null;
            state=state with {Rubies=state.Rubies-cost};
        }
        var known=state.Summoned.Select(r=>r.Id).ToHashSet();
        var roles=state.Roles.ToBuilder();
        int capsules=state.Capsules;
        var draws=ImmutableArray.CreateBuilder<LocalMercenaryDraw>(argument==0?1:11);
        random??=RandomNumberGenerator.GetInt32;
        while(draws.Count<draws.Capacity)
        {
            int roll=random(10000),grade=0;
            while(grade<3 && roll>=rules.Weights[grade])roll-=rules.Weights[grade++];
            var template=rules.Pool[random(rules.Pool.Length)];
            int id=template.CharacterId+1+1000*grade;
            bool duplicate=!known.Add(id);
            if(duplicate)
            {
                int gain=rules.Duplicates[grade];
                if(gain>rules.CapsuleLimit-capsules)return null;
                capsules+=gain;
            }
            else roles.Add(new(id,template.CharacterId,template.Job,template.Branch,grade));
            draws.Add(new(id,grade,template.Job,template.Branch,duplicate));
        }
        return new(state with {Roles=roles.ToImmutable(),Capsules=capsules},
            gold,0,draws.MoveToImmutable());
    }
}
