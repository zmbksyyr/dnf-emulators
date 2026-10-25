using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen PVF ordinary-equipment generation weights, not an independent-drop chance.</summary>
public sealed class LocalDungeonEquipmentGenerationParameters
{
    public const string Policy="PVFOrdinaryEquipmentUpgrade/v1;older-main-monster-caller;first-weight-f32-gap-factor;inclusive-weighted-reference;no-secondary-or-card-upgrade";
    public sealed record UpgradeWeight(byte Level,int Weight);
    public sealed record GapRate(int Gap,float Factor);
    public string Hash {get;}
    public ImmutableDictionary<int,ImmutableArray<UpgradeWeight>> Rarities {get;}
    public ImmutableArray<GapRate> Rates {get;}
    private LocalDungeonEquipmentGenerationParameters(string hash,
        ImmutableDictionary<int,ImmutableArray<UpgradeWeight>> rarities,ImmutableArray<GapRate> rates)
    {Hash=hash;Rarities=rarities;Rates=rates;}

    public static LocalDungeonEquipmentGenerationParameters Prepare(PvfResourceProvider resources)
        =>Parse(resources.ReadText(LocalDungeonLuckParameters.Path,1024*1024),resources.Probe(LocalDungeonLuckParameters.Path).Sha256);

    public static LocalDungeonEquipmentGenerationParameters Parse(string text,string sourceHash)
    {
        if(text.Length>1024*1024||sourceHash.Length!=64||!sourceHash.All(Uri.IsHexDigit))throw Invalid("source identity");
        string body=LocalGameplayResourceText.Section(text,"drop upgrade rarity");
        string rateBody=LocalGameplayResourceText.Section(text,"drop bonus of dungeon level increase");
        var lexemes=Regex.Matches(body,@"`[^`]*`|[^\s`]+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        int consumed=0;
        foreach(Match token in lexemes)
        {
            if(!string.IsNullOrWhiteSpace(body[consumed..token.Index]))throw Invalid("rarity token");
            consumed=token.Index+token.Length;
        }
        if(!string.IsNullOrWhiteSpace(body[consumed..]))throw Invalid("rarity tail");
        var tokens=lexemes.Select(m=>m.Value).ToArray();
        if(tokens.Length>4096)throw Invalid("rarity size");
        string[] labels=["common","uncommon","rare","unique","epic","chronicle","legendary","mythology"];
        var rarities=ImmutableDictionary.CreateBuilder<int,ImmutableArray<UpgradeWeight>>();
        for(int at=0;at<tokens.Length;)
        {
            int rarity=Array.FindIndex(labels,label=>tokens[at]=="`["+label+"]`");
            if(rarity<0||rarities.ContainsKey(rarity))throw Invalid("rarity label or duplicate");
            at++;string close="`[/"+labels[rarity]+"]`";
            var weights=ImmutableArray.CreateBuilder<UpgradeWeight>();long total=0;
            while(at<tokens.Length&&tokens[at]!=close)
            {
                if(at+1>=tokens.Length||!int.TryParse(tokens[at],NumberStyles.None,CultureInfo.InvariantCulture,out int level)
                    ||level is <0 or >31||!int.TryParse(tokens[at+1],NumberStyles.None,CultureInfo.InvariantCulture,out int weight)
                    ||weight<0||(total+=weight)>int.MaxValue)throw Invalid("upgrade pair");
                weights.Add(new((byte)level,weight));at+=2;
            }
            if(at>=tokens.Length)throw Invalid("unclosed rarity");
            at++;rarities.Add(rarity,weights.ToImmutable());
        }
        var rateTokens=rateBody.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(rateTokens.Length>4096||rateTokens.Length%2!=0)throw Invalid("gap rate width");
        var rates=ImmutableArray.CreateBuilder<GapRate>();int? previous=null;
        for(int at=0;at<rateTokens.Length;at+=2)
        {
            if(!int.TryParse(rateTokens[at],NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out int gap)
                ||!float.TryParse(rateTokens[at+1],NumberStyles.Float,CultureInfo.InvariantCulture,out float factor)
                ||!float.IsFinite(factor)||factor<0||previous is {} prior&&gap>=prior)throw Invalid("gap rate order or value");
            rates.Add(new(gap,factor));previous=gap;
        }
        foreach(var weights in rarities.Values.Where(row=>!row.IsEmpty))
            foreach(var rate in rates)
            {
                float first=(float)weights[0].Weight*rate.Factor;
                if(!float.IsFinite(first)||first>=2147483648f
                    ||weights.Sum(row=>(long)row.Weight)-weights[0].Weight+(long)first>int.MaxValue)
                    throw Invalid("unrepresentable scaled pool");
            }
        // Missing legacy sections are inactive, not a server-owned replacement pool.
        string identity=Policy+"\n"+sourceHash.ToUpperInvariant()+"\n"+string.Join("\n",rarities.OrderBy(r=>r.Key)
            .Select(r=>r.Key+":"+string.Join(' ',r.Value.Select(w=>w.Level+":"+w.Weight))))
            +"\n"+string.Join(' ',rates.Select(r=>r.Gap+":"+r.Factor.ToString("R",CultureInfo.InvariantCulture)));
        return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))),rarities.ToImmutable(),rates.ToImmutable());
    }

    public float LookupFactor(int gap)
    {
        if(Rates.IsEmpty)return 1;
        if(gap>Rates[0].Gap)return Rates[0].Factor;
        if(gap<Rates[^1].Gap)return Rates[^1].Factor;
        foreach(var row in Rates)if(row.Gap==gap)return row.Factor;
        return 1; // The reconstructed caller does not interpolate missing interior keys.
    }

    public byte Roll(int rarity,int gap,Func<ulong,ulong> draw)
    {
        if(rarity is <0 or >7)throw Invalid("rarity input");
        if(!Rarities.TryGetValue(rarity,out var weights)||weights.IsEmpty)return 0;
        long total=weights.Sum(row=>(long)row.Weight);
        if(total==0)return 0;
        float first=(float)weights[0].Weight*LookupFactor(gap);
        if(!float.IsFinite(first)||first<0||first>=2147483648f)throw Invalid("scaled first weight");
        int adjusted=(int)first;total=total-weights[0].Weight+adjusted;
        if(total>int.MaxValue)throw Invalid("scaled total weight");
        // The older generator uses randInt(total) and <= cumulative. Preserve
        // that inclusive domain explicitly; this is not the million-denominator
        // independent table. Its exact N9 RNG/caller remains unproven.
        ulong bound=checked((ulong)total+1),roll=draw(bound);
        if(roll>=bound)throw Invalid("draw outside frozen weighted domain");
        ulong cumulative=0;
        for(int at=0;at<weights.Length;at++)
        {
            cumulative+=checked((ulong)(at==0?adjusted:weights[at].Weight));
            if(roll<=cumulative)return weights[at].Level;
        }
        throw Invalid("weighted result missing");
    }
    private static InvalidDataException Invalid(string reason)=>new("PVF ordinary equipment generation: "+reason);
}
