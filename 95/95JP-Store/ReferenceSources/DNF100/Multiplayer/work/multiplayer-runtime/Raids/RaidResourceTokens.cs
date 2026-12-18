using System.Text.Json;
using System.Text.RegularExpressions;

namespace Dnf100.Multiplayer.Raids;

internal sealed record RaidResourceToken(int ByteOffset,byte Type,int Value,string? StringValue);
internal static class RaidResourceTokens
{
    internal static string IndexedScript(string directory,byte type)=>
        ResolveIndexedScript(File.ReadAllText(Path.Combine(directory,"etc_raid_raid.lst.txt")),type);

    internal static string ResolveIndexedScript(string text,byte type)
    {
        var matches=Regex.Matches(text,@"(\d+)\s+`([^`]+)`");
        if(Regex.Replace(text,@"(\d+)\s+`([^`]+)`","").Any(c=>!char.IsWhiteSpace(c)))throw new InvalidDataException("Unsupported raid index syntax");
        var paths=new Dictionary<byte,string>();
        foreach(Match match in matches)
            if(!byte.TryParse(match.Groups[1].Value,out byte id)||!paths.TryAdd(id,NormalizePath(match.Groups[2].Value)))
                throw new InvalidDataException("Duplicate or invalid raid index");
        return paths.TryGetValue(type,out var path)?path:throw new InvalidDataException("Raid type missing from native index");
    }
    internal static RaidResourceToken[] Read(string path)
    {
        var rows=JsonSerializer.Deserialize<RaidResourceToken[]>(File.ReadAllText(path))??throw new InvalidDataException("Missing raid resource tokens");
        if(rows.Length is <1 or >200000)throw new InvalidDataException("Raid token count differs");
        for(int i=0;i<rows.Length;i++)
        {
            var r=rows[i];
            if(r.ByteOffset!=5*i||r.Type is 3 or 6 or 8&&r.StringValue is null)
                throw new InvalidDataException("Raid token position or resolved string is missing");
        }
        return rows;
    }
    internal static Func<int,string> Resolver(params IReadOnlyList<RaidResourceToken>[] inputs)
    {
        var strings=new Dictionary<int,string>();
        foreach(var token in inputs.SelectMany(r=>r).Where(r=>r.StringValue is not null))
        {
            if(strings.TryGetValue(token.Value,out var value)&&value!=token.StringValue)throw new InvalidDataException("PVF string tables differ");
            strings[token.Value]=token.StringValue!;
        }
        return id=>strings.TryGetValue(id,out var value)?value:throw new InvalidDataException("Unresolved raid string");
    }
    internal static string NormalizePath(string path)
    {
        path=path.Replace('\\','/').ToLowerInvariant();
        if(path.StartsWith('/')||path.Split('/').Any(p=>p is ".." or "." or ""))throw new InvalidDataException("Invalid relative raid resource path");
        return path;
    }
}
