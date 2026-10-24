using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Read-only projection of <c>etc/itemdropinfo_clearreward.etc</c>.
///
/// This resource is the native clear-reward source, separate from ordinary
/// monster drops and from the card settlement owners.  The projection keeps
/// the source scales and rows intact; it deliberately exposes no server-side
/// roll or grant method until the native clear trigger and packet sequence are
/// confirmed.
/// </summary>
public sealed class LocalDungeonClearRewardSource
{
    public const string ResourcePath="etc/itemdropinfo_clearreward.etc";
    private const int Budget=1024*1024;

    public sealed record ProbabilityRange(byte MinimumLevel,byte MaximumLevel,uint Probability,uint Auxiliary);
    public sealed record ProbabilityProfile(string Name,ImmutableArray<ProbabilityRange> Ranges);
    public sealed record PartyBonus(int DungeonType,ImmutableArray<decimal> Multipliers);
    public sealed record MapCountRate(uint MaximumCount,uint Rate);
    public sealed record Snapshot(string Hash,ImmutableArray<ProbabilityProfile> Profiles,
        ImmutableArray<uint> DropKindProbabilities,ImmutableArray<uint> DropItemTypeProbabilities,
        ImmutableArray<decimal> DifficultyDropBonuses,ImmutableArray<uint> RarityThresholds,
        ImmutableArray<PartyBonus> PartyBonuses,ImmutableArray<decimal> GoldDropBonuses,
        ImmutableArray<MapCountRate> MapCountRates);

    private readonly Snapshot _snapshot;
    private LocalDungeonClearRewardSource(Snapshot snapshot)=>_snapshot=snapshot;
    public Snapshot Native=>_snapshot;
    public string Hash=>_snapshot.Hash;
    public ImmutableArray<ProbabilityProfile> Profiles=>_snapshot.Profiles;

    public static LocalDungeonClearRewardSource Prepare(PvfResourceProvider resources)
    {
        string text=resources.ReadText(ResourcePath,Budget);
        return Parse(text,resources.Probe(ResourcePath).Sha256);
    }

    public static LocalDungeonClearRewardSource Parse(string text,string sourceHash,bool allowZeroTail=false)
    {
        if(text.Length>Budget||!ValidHash(sourceHash))
            throw new InvalidDataException("PVF clear-reward source exceeds the preparation bound or lacks its byte hash");
        int rangeCount=PositiveInt(SectionTokens(text,"drop prob count"),"drop prob count",64);
        var profiles=ParseProfiles(Section(text,"drop prob"),rangeCount);
        var kind=Unsigned(SectionTokens(text,"drop kind prob"),"drop kind prob",64);
        var itemType=Unsigned(SectionTokens(text,"drop item type prob"),"drop item type prob",64);
        var difficulty=Decimals(SectionTokens(text,"dungeon difficulty drop bonusrate"),"dungeon difficulty drop bonusrate",5);
        var rarity=Unsigned(SectionTokens(text,"basis of rarity dicision"),"basis of rarity dicision",8);
        if(rarity.Any(value=>value>1000004)||(!allowZeroTail&&!rarity.SequenceEqual(rarity.Order()))
            ||allowZeroTail&&!OrderedWithZeroTail(rarity))
            throw new InvalidDataException("PVF clear-reward rarity thresholds are not ordered: "+string.Join(' ',rarity));
        var party=ParsePartyBonuses(Section(text,"party member drop bonusrate"));
        var gold=Decimals(SectionTokens(text,"dungeon difficulty gold drop bonusrate"),"dungeon difficulty gold drop bonusrate",5);
        var counts=Unsigned(SectionTokens(text,"reward item rate per map max count"),"reward item rate per map max count",64);
        if(counts.Length==0||counts.Length%2!=0)
            throw new InvalidDataException("PVF clear-reward map count table is incomplete");
        var map=ImmutableArray.CreateBuilder<MapCountRate>(counts.Length/2);
        for(int at=0;at<counts.Length;at+=2)
        {
            if(counts[at]==0||counts[at+1]==0)throw new InvalidDataException("PVF clear-reward map count row is not positive");
            map.Add(new(counts[at],counts[at+1]));
        }
        string identity=ResourcePath+"|"+sourceHash.ToUpperInvariant()+"\n"+text;
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        return new(new(hash,profiles,kind,itemType,difficulty,rarity,party,gold,map.ToImmutable()));
    }

    private static ImmutableArray<ProbabilityProfile> ParseProfiles(string body,int rangeCount)
    {
        var result=ImmutableArray.CreateBuilder<ProbabilityProfile>();int consumed=0;
        foreach(Match match in Regex.Matches(body,@"\G\s*`(?<name>[^`]*)`\s*(?<values>[^`]*)(?=`|$)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            string name=match.Groups["name"].Value;
            if(name.Length==0||!result.All(row=>row.Name!=name))throw new InvalidDataException("PVF clear-reward profile is repeated or unnamed");
            var values=Unsigned(match.Groups["values"].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries),"drop prob",rangeCount*4);
            var rows=ImmutableArray.CreateBuilder<ProbabilityRange>(rangeCount);int next=1;
            for(int at=0;at<values.Length;at+=4)
            {
                if(values[at]!=next||values[at+1]<values[at]||values[at+1]>byte.MaxValue||values[at+2]>10000)
                    throw new InvalidDataException("PVF clear-reward profile range is not contiguous or uses an invalid probability");
                rows.Add(new((byte)values[at],(byte)values[at+1],values[at+2],values[at+3]));
                next=checked((int)values[at+1]+1);
            }
            result.Add(new(name,rows.ToImmutable()));consumed=match.Index+match.Length;
        }
        if(result.Count==0||!string.IsNullOrWhiteSpace(body[consumed..]))
            throw new InvalidDataException("PVF clear-reward profile table is incomplete or has unsupported syntax");
        return result.ToImmutable();
    }

    private static ImmutableArray<PartyBonus> ParsePartyBonuses(string body)
    {
        var result=ImmutableArray.CreateBuilder<PartyBonus>();int consumed=0;
        foreach(Match match in Regex.Matches(body,@"(?ms)^\[dungeon type\]\s*(?<values>.*?)^\[/dungeon type\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
        {
            string[] tokens=Tokens(match.Groups["values"].Value);if(tokens.Length!=5)throw new InvalidDataException("PVF clear-reward party bonus row is incomplete");
            if(!int.TryParse(tokens[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int dungeonType))throw new InvalidDataException("PVF clear-reward party dungeon type is invalid");
            var values=Decimals(tokens[1..],"party member drop bonusrate",4);result.Add(new(dungeonType,values));consumed=match.Index+match.Length;
        }
        if(result.Count==0||!string.IsNullOrWhiteSpace(body[consumed..]))throw new InvalidDataException("PVF clear-reward party bonus table is incomplete");
        return result.ToImmutable();
    }

    private static string Section(string text,string tag)=>LocalGameplayResourceText.Section(text,tag);
    private static string[] SectionTokens(string text,string tag)=>Tokens(Section(text,tag));
    private static string[] Tokens(string value)=>value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
    private static int PositiveInt(string[] values,string tag,int maximum)
        =>values.Length==1&&int.TryParse(values[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out int number)&&number>0&&number<=maximum
            ?number:throw new InvalidDataException("PVF clear-reward "+tag+" is invalid");
    private static ImmutableArray<uint> Unsigned(string[] values,string tag,int expectedMaximum)
    {
        if(values.Length==0||values.Length>expectedMaximum||values.Any(value=>!uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out _)))
            throw new InvalidDataException("PVF clear-reward "+tag+" is invalid");
        return values.Select(value=>uint.Parse(value,NumberStyles.None,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static ImmutableArray<decimal> Decimals(string[] values,string tag,int expected)
    {
        if(values.Length!=expected||values.Any(value=>!decimal.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out decimal number)||number<0))
            throw new InvalidDataException("PVF clear-reward "+tag+" is invalid");
        return values.Select(value=>decimal.Parse(value,NumberStyles.Float,CultureInfo.InvariantCulture)).ToImmutableArray();
    }
    private static bool ValidHash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
    private static bool OrderedWithZeroTail(ImmutableArray<uint> values)
    {
        var prefix=values.TakeWhile(value=>value!=0).ToArray();
        return values.Skip(prefix.Length).All(value=>value==0)
            &&prefix.SequenceEqual(prefix.Order());
    }
}
