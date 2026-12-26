using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Prepared once with the shared provider. Missing levels never become
/// fabricated EXP. Penalty/type rates are the explicitly inherited local100 policy.</summary>
public sealed class LocalDungeonExperienceCatalog(PvfResourceProvider resources,int experienceMultiplier=1) : ILocalDungeonExperienceCatalog,ILocalDungeonClearExperienceCatalog
{
    private readonly LocalExperienceEventPolicy _experienceEvent=new(experienceMultiplier);
    public int EventMultiplier=>_experienceEvent.Multiplier;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,uint>? _levels;
    private string? _hash;
    private LocalDungeonClearExperienceRate? _clear;
    private LocalDungeonExperienceRates? _rates;
    private LevelPenalty? _cappedPenalty;
    private LocalDungeonRankExperienceRate? _rank;
    public LocalDungeonClearExperienceRate ClearExperience {get{lock(_gate)return _clear??throw new InvalidOperationException("Clear experience must be prepared outside the owner");}}
    public LocalDungeonRankExperienceRate RankExperience {get{lock(_gate)return _rank??throw new InvalidOperationException("Rank experience must be prepared outside the owner");}}
    public string Hash {get{lock(_gate)return _hash??throw new InvalidOperationException("Monster experience must be prepared outside the owner");}}
    public int Prepare()
    {
        lock(_gate)
        {
            if(_levels is not null)return _levels.Count;
            string text=resources.ReadText("monster/monsterexp.tbl",1024*1024);
            var levels=Parse(text);
            string parameters=resources.ReadText("etc/(r)serverparameter.etc",1024*1024);
            var clear=ParseClearExperience(parameters);var rates=ParseRates(parameters);
            var rank=ParseRank(parameters,resources.ReadText("etc/ranksysteminfo.etc",1024*1024));
            string penalties=resources.ReadText("etc/worldmapexppenaltytable.etc",1024*1024);
            var capped=ParseLevelPenalty(penalties);
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("LocalDungeonExperience/Proficiency/v4\n"+text+"\n"+parameters+"\n"+penalties)));
            if(_experienceEvent.Multiplier!=1)
            {
                string source="LocalExperienceEvent/v1\nResourceHash:"+hash+"\nMultiplier:"
                    +_experienceEvent.Multiplier.ToString(CultureInfo.InvariantCulture)+"\n";
                hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
            }
            _levels=levels;_hash=hash;_clear=clear;_rates=rates;_rank=rank;_cappedPenalty=capped;return levels.Count;
        }
    }
    public static LocalDungeonClearExperienceRate ParseClearExperience(string text)
    {
        var matches=Regex.Matches(text,@"(?im)^\s*\[clear exp bonusrate\]\s*([^\[]*)");
        if(matches.Count!=1||!decimal.TryParse(matches[0].Groups[1].Value.Trim(),NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture,out decimal rate)||rate<0||rate>1000)
            throw new InvalidDataException("Missing, repeated or invalid PVF clear experience rate");
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))),rate);
    }
    public uint Reward(uint monsterLevel,uint playerLevel,uint type,decimal multiplier)
    {
        lock(_gate)
        {
            if(_levels is null)throw new InvalidOperationException("Monster experience must be prepared outside the owner");
            uint ordinaryReward=Reward(_levels,monsterLevel,playerLevel,type,multiplier,_cappedPenalty);
            return _experienceEvent.Apply(ordinaryReward);
        }
    }
    public uint Reward(LocalDungeonDefinition dungeon,uint monsterLevel,uint playerLevel,uint type)
    {
        lock(_gate)
        {
            if(_levels is null||_rates is null)throw new InvalidOperationException("Dungeon experience must be prepared outside the owner");
            // Special owners retain their existing EXP contract. The ordinary
            // profile covers both unconnected mazes and qualified quest mazes.
            decimal multiplier=dungeon.UsesOrdinaryRewards?Multiplier(dungeon,_rates):dungeon.ExperienceMultiplier;
            if(multiplier==0)return 0;
            return _experienceEvent.Apply(Reward(_levels,monsterLevel,playerLevel,type,multiplier,_cappedPenalty));
        }
    }
    public uint Reward(LocalDungeonDefinition dungeon,LocalDungeonMonster monster,uint playerLevel)
        =>Reward(dungeon,monster.Level,playerLevel,LocalDungeonNamedExperienceRules.IsNamed(dungeon,monster)?2U:monster.Type);
    internal static LocalDungeonRankExperienceRate ParseRank(string parameters,string rankText)
    {
        string[] Tokens(string text,string tag)
        {
            var matches=Regex.Matches(text,@"(?im)^\s*\["+Regex.Escape(tag)+@"\]\s*([^\[]*)");
            if(matches.Count!=1)throw new InvalidDataException("Missing or repeated rank resource: "+tag);
            return matches[0].Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        }
        var rates=ImmutableArray.CreateBuilder<decimal>();
        foreach(string token in Tokens(parameters,"clear rank exp bonusrate"))
        {
            if(!decimal.TryParse(token,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value))
                throw new InvalidDataException("Invalid rank rate");
            rates.Add(value);
        }
        var grades=ImmutableArray.CreateBuilder<byte>();
        foreach(string token in Tokens(rankText,"rank grade"))
        {
            if(!byte.TryParse(token,NumberStyles.None,CultureInfo.InvariantCulture,out byte value))throw new InvalidDataException("Invalid rank grade");
            grades.Add(value);
        }
        var result=new LocalDungeonRankExperienceRate(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "ClientDelegatedRank/PvfTopFive/v1\n"+parameters+"\n"+rankText))),grades.ToImmutable(),rates.ToImmutable());
        LocalDungeonClearExperienceRules.ValidateRank(result);return result;
    }
    internal static LocalDungeonExperienceRates ParseRates(string text)
    {
        ImmutableArray<decimal> Read(string tag,int minimum,int maximum)
        {
            var sections=Regex.Matches(text,@"(?im)^\s*\["+Regex.Escape(tag)+@"\]\s*([^\[]*)");
            if(sections.Count!=1)throw new InvalidDataException("Missing or repeated dungeon experience parameter: "+tag);
            var tokens=sections[0].Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(tokens.Length<minimum||tokens.Length>maximum)throw new InvalidDataException("Invalid dungeon experience parameter width: "+tag);
            var values=ImmutableArray.CreateBuilder<decimal>();
            foreach(string token in tokens)
            {
                if(!decimal.TryParse(token,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value)||value<0||value>1000)
                    throw new InvalidDataException("Invalid dungeon experience parameter value: "+tag);
                values.Add(value);
            }
            return values.ToImmutable();
        }
        return new(Read("monster exp bonusrate",1,1)[0],Read("dungeon difficulty exp bonusrate",1,16));
    }
    internal static decimal Multiplier(LocalDungeonDefinition dungeon,LocalDungeonExperienceRates rates)
    {
        if(dungeon.Difficulty>=rates.Difficulties.Length)throw new InvalidDataException("Dungeon EXP difficulty has no PVF rate");
        decimal story=1;
        if(dungeon.StoryExperience is {} profile)
        {
            if(profile.BonusPercents.IsDefault||dungeon.Difficulty>=profile.BonusPercents.Length)
                throw new InvalidDataException("Story EXP difficulty has no PVF rate");
            story+=profile.BonusPercents[dungeon.Difficulty]/100m;
        }
        return checked(dungeon.ExperienceMultiplier*rates.Monster*rates.Difficulties[dungeon.Difficulty]*story);
    }
    public static ImmutableDictionary<uint,uint> Parse(string text)
    {
        string body=Regex.Replace(text,@"(?m)^\s*#PVF_File\s*$","");
        var tokens=Regex.Matches(body,@"\S+").Select(m=>m.Value).ToArray();
        if(tokens.Length==0 || tokens.Length%2!=0)throw new InvalidDataException("Monster experience table requires complete level/amount pairs");
        var levels=ImmutableDictionary.CreateBuilder<uint,uint>();
        for(int i=0;i<tokens.Length;i+=2)
        {
            // The matching table includes levels1..300 although START_MAP's
            // ordinary actor level is U8. Preserve all resource rows.
            if(!uint.TryParse(tokens[i],NumberStyles.None,CultureInfo.InvariantCulture,out uint level) || level is 0 or >ushort.MaxValue
                || !uint.TryParse(tokens[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint amount) || amount==0
                || !levels.TryAdd(level,amount))throw new InvalidDataException("Invalid or repeated monster experience table row");
        }
        return levels.ToImmutable();
    }
    internal sealed record LevelPenalty(int Minimum,ImmutableArray<decimal> Rates)
    {
        public decimal At(long difference)=>Rates[(int)Math.Clamp(difference-Minimum,0,Rates.Length-1)];
    }
    internal static LevelPenalty ParseLevelPenalty(string text)
    {
        var fields=LocalGameplayResourceText.Section(text,"penalty table info").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length is 0 or >1022||fields.Length%2!=0)throw new InvalidDataException("Incomplete level penalty table");
        var rates=ImmutableArray.CreateBuilder<decimal>(fields.Length/2);
        int first=0;
        for(int i=0;i<fields.Length;i+=2)
        {
            if(!int.TryParse(fields[i],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int difference)
                ||difference is <-255 or >255||i!=0&&difference!=first+rates.Count
                ||!decimal.TryParse(fields[i+1],NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal rate)
                ||rate is <=0 or >1)throw new InvalidDataException("Invalid level penalty row");
            if(i==0)first=difference;
            rates.Add(rate);
        }
        if(first>0||first+rates.Count<=0)throw new InvalidDataException("Missing equal-level penalty");
        return new(first,rates.MoveToImmutable());
    }
    public static uint Reward(ImmutableDictionary<uint,uint> levels,uint monsterLevel,uint playerLevel,uint type,decimal multiplier)
        =>Reward(levels,monsterLevel,playerLevel,type,multiplier,null);
    private static uint Reward(ImmutableDictionary<uint,uint> levels,uint monsterLevel,uint playerLevel,uint type,decimal multiplier,LevelPenalty? capped)
    {
        if(monsterLevel is 0 or >255 || playerLevel is 0 or >255 || type>3 || multiplier<=0
            || !levels.TryGetValue(monsterLevel,out uint basis))throw new InvalidDataException("Monster experience source or reward inputs are unsupported");
        long difference=(long)monsterLevel-playerLevel;
        decimal penalty=playerLevel==LocalProgressionRules.MaximumLevel&&capped is not null?capped.At(difference):difference switch
        {
            <=-7=>0.05m,-6=>0.20m,-5=>0.50m,-4=>0.75m,
            -3 or -2 or -1 or 0=>1m,1 or 2 or 3=>1.12m,4 or 5=>1m,
            6=>0.75m,7=>0.70m,8=>0.60m,9=>0.50m,_=>0.05m
        };
        decimal raw;
        try{raw=decimal.Truncate(basis*multiplier*penalty);}catch(OverflowException){throw new InvalidDataException("Monster experience multiplier exceeds supported decimal capacity");}
        uint normal=(uint)Math.Clamp(raw,1m,uint.MaxValue);
        return (uint)Math.Min(uint.MaxValue,(ulong)normal*(type+1));
    }
}
internal sealed record LocalDungeonExperienceRates(decimal Monster,ImmutableArray<decimal> Difficulties);
