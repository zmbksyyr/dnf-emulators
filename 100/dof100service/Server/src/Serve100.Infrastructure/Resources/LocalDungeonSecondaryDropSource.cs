using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Read-only inventory of PVF drop resources that do not share the ordinary
/// monster-death grammar.  It intentionally exposes source rows and hashes but
/// has no roll or grant method until the native event and packet consumer are
/// identified.
/// </summary>
public sealed class LocalDungeonSecondaryDropSource
{
    public static readonly ImmutableArray<string> Paths =
    [
        "etc/itemdropinfo_monseter_extra.etc",
        "etc/itemdropinfo_monster_hell.etc",
        "etc/itemdropinfo_object.etc",
        "etc/itemdropinfo_togclearreward.etc"
    ];
    private const int Budget=1024*1024;

    public sealed record Profile(string Name,ImmutableArray<decimal> Values);
    public sealed record Snapshot(string Path,string Hash,string ProbabilityTag,int DeclaredCount,
        ImmutableArray<Profile> Profiles,ImmutableHashSet<string> Sections);

    private readonly ImmutableArray<Snapshot> _sources;
    private LocalDungeonSecondaryDropSource(ImmutableArray<Snapshot> sources)=>_sources=sources;
    public ImmutableArray<Snapshot> Sources=>_sources;

    public static LocalDungeonSecondaryDropSource Prepare(PvfResourceProvider resources)
    {
        var result=ImmutableArray.CreateBuilder<Snapshot>(Paths.Length);
        foreach(string path in Paths)
        {
            string text=resources.ReadText(path,Budget);
            result.Add(Parse(path,text,resources.Probe(path).Sha256));
        }
        return new(result.ToImmutable());
    }

    public static Snapshot Parse(string path,string text,string sourceHash)
    {
        if(string.IsNullOrWhiteSpace(path)||text.Length>Budget||!ValidHash(sourceHash))
            throw new InvalidDataException("PVF secondary drop source lacks a bounded text or byte hash");
        var sections=SectionNames(text);
        string probabilityTag=sections.Contains("drop prob")?"drop prob":
            sections.Contains("dungeon difficulty drop prob")?"dungeon difficulty drop prob":
            throw new InvalidDataException("PVF secondary drop source has no probability section");
        string[] countTokens=Body(text,"drop prob count").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(countTokens.Length!=1||!int.TryParse(countTokens[0],NumberStyles.None,CultureInfo.InvariantCulture,out int count)||count<=0||count>64)
            throw new InvalidDataException("PVF secondary drop probability count is invalid");
        var profiles=ParseProfiles(Body(text,probabilityTag));
        if(profiles.IsDefaultOrEmpty||profiles.Any(profile=>profile.Values.IsDefaultOrEmpty))
            throw new InvalidDataException("PVF secondary drop probability rows are empty");
        string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path+"|"+sourceHash.ToUpperInvariant()+"\n"+text)));
        return new(path,hash,probabilityTag,count,profiles,sections);
    }

    private static ImmutableArray<Profile> ParseProfiles(string body)
    {
        var result=ImmutableArray.CreateBuilder<Profile>();
        var matches=Regex.Matches(body,"`(?<name>[^`]*)`(?<values>[^`]*)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(matches.Count==0)
        {
            result.Add(new("",Numbers(body,"secondary drop probability")));
            return result.ToImmutable();
        }
        foreach(Match match in matches)
        {
            string name=match.Groups["name"].Value;
            if(name.Length==0||result.Any(profile=>profile.Name==name))
                throw new InvalidDataException("PVF secondary drop profile is unnamed or repeated");
            result.Add(new(name,Numbers(match.Groups["values"].Value,"secondary drop probability")));
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<decimal> Numbers(string text,string label)
    {
        string[] tokens=text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length==0||tokens.Any(token=>!decimal.TryParse(token,NumberStyles.Float,CultureInfo.InvariantCulture,out decimal value)||value<0))
            throw new InvalidDataException(label+" contains an invalid numeric token");
        return tokens.Select(token=>decimal.Parse(token,NumberStyles.Float,CultureInfo.InvariantCulture)).ToImmutableArray();
    }

    private static string Body(string text,string tag)
    {
        Match match=Regex.Match(text,"(?ms)^\\["+Regex.Escape(tag)+"\\]\\s*(.*?)(?=^\\[|\\z)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(!match.Success)throw new InvalidDataException("PVF secondary drop section is missing: "+tag);
        return match.Groups[1].Value;
    }

    private static ImmutableHashSet<string> SectionNames(string text)
        =>Regex.Matches(text,"(?m)^\\[([^/\\r\\n][^\\r\\n]*)\\]",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1))
            .Select(match=>match.Groups[1].Value.Trim()).ToImmutableHashSet(StringComparer.Ordinal);
    private static bool ValidHash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
}
