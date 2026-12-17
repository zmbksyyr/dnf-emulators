using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalChannelCatalogEntry(ushort Id,byte Type);

/// <summary>Readonly local channel identities from the matching external script; no session state.</summary>
public sealed class LocalChannelCatalog
{
    public const ushort TownId=19,FreeDuelId=251,RankedDuelId=252,OculusId=63,PreyId=67,SirocoId=78;
    private static readonly LocalChannelCatalogEntry[] Required=
        [new(TownId,22),new(FreeDuelId,13),new(RankedDuelId,8)];
    private readonly byte[] _channelScript;
    private LocalChannelCatalog(byte[] channelScript,LocalChannelCatalogEntry[] entries)
    {_channelScript=channelScript;Entries=Array.AsReadOnly(entries);}
    public IReadOnlyList<LocalChannelCatalogEntry> Entries { get; }
    public byte[] ChannelScript=>_channelScript.ToArray();

    public static LocalChannelCatalog Read(string path,bool includeOculus=false,bool includeRaids=false)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("External matching channel script is required",path);
        if(file.Length is <=0 or >65536)throw new InvalidDataException("Channel script exceeds bounded input size");
        return Parse(File.ReadAllText(path,new UTF8Encoding(false,true)),includeOculus,includeRaids);
    }

    public static LocalChannelCatalog Parse(string text,bool includeOculus=false,bool includeRaids=false)
    {
        if(Encoding.UTF8.GetByteCount(text) is <=0 or >65536)
            throw new InvalidDataException("Channel script exceeds bounded input size");
        var sections=Regex.Matches(text,@"(?im)^\s*\[server\]");
        if(sections.Count!=1)throw new InvalidDataException("Channel script must have one local server section");
        int start=sections[0].Index,bodyStart=sections[0].Index+sections[0].Length;
        int end=text.IndexOf("[/server]",bodyStart,StringComparison.OrdinalIgnoreCase);
        if(end<0)throw new InvalidDataException("Channel script has an unterminated server section");
        string body=text[bodyStart..end];
        var rows=new Dictionary<ushort,(byte Type,string Text)>();
        string identities=includeOculus?@"(?m)^[\t ]*(19|501|251|252|63)(?=\s|$)[^\r\n]*":@"(?m)^[\t ]*(19|501|251|252)(?=\s|$)[^\r\n]*";
        foreach(Match candidate in Regex.Matches(body,identities))
        {
            ushort id=ushort.Parse(candidate.Groups[1].Value,CultureInfo.InvariantCulture);
            var row=Regex.Match(candidate.Value.Trim(),@"^\d+\s+`[^`\r\n]*`\s+(\d+)\s+`[^`\r\n]*`[^\r\n]*$");
            if(!row.Success)throw new InvalidDataException("Malformed local channel row "+id);
            if(!byte.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte type))
                throw new InvalidDataException("Invalid channel type");
            // Original251 is an unrelated source row. A previously published251/type13
            // is accepted for idempotent parsing; duplicate501/251 free rows are rejected.
            if(id==FreeDuelId && type!=13)continue;
            if(id==501)id=FreeDuelId;
            if(!rows.TryAdd(id,(type,row.Value.Trim())))
                throw new InvalidDataException("Invalid or duplicate local channel identity "+id);
        }
        foreach(var required in Required)
        {
            if(!rows.TryGetValue(required.Id,out var row))
                throw new InvalidDataException("Required channel is absent from the matching external script: "+required.Id);
            bool typeMatches=required.Id==TownId?row.Type is 1 or 22:row.Type==required.Type;
            if(!typeMatches)throw new InvalidDataException("Unexpected type for local channel "+required.Id);
        }
        var entries=includeOculus?Required.Append(new LocalChannelCatalogEntry(OculusId,63)).ToArray():Required;
        var published=Required.Select(channel=>PublishRow(rows[channel.Id].Text,channel)).ToList();
        if(includeOculus)
        {
            if(rows.TryGetValue(OculusId,out var existing)&&existing.Type!=63)
                throw new InvalidDataException("Unexpected type for local Oculus channel 63");
            // ID63 and its endpoint are local server policy. This row derives
            // from the verified town row; unknown trailing columns stay intact.
            // An existing source63 can supply its own raw columns only with the
            // independently verified native type63 identity.
            published.Add(PublishOculusRow(existing.Text??rows[TownId].Text));
        }
        if(includeRaids)
        {
            entries=[..entries,new(PreyId,67),new(SirocoId,78)];
            published.Add("67 `#ch.67` 67 `[prey_raid]` 0 0 0 0 0 95 100 0 0 0 0 ``");
            published.Add("78 `#ch.78` 78 `[siroco_raid]` 0 0 0 0 0 100 100 0 0 0 0 ``");
        }
        return new(Encoding.UTF8.GetBytes(text[..start]+"[server]\n0\n"+string.Join("\n",published)+"\n[/server]\n"),entries);
    }

    private static string PublishOculusRow(string source)
    {
        var row=Regex.Match(source,@"^\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?<tail>[^\r\n]*)$");
        if(!row.Success)throw new InvalidDataException("Oculus source row is malformed");
        var limits=Regex.Match(row.Groups["tail"].Value,@"^(?<prefix>(?:\s+-?\d+){5}\s+)-?\d+(?<separator>\s+)-?\d+(?=\s|$)(?<tail>.*)$");
        if(!limits.Success)throw new InvalidDataException("Oculus source level limits are missing or malformed");
        return "63 `#ch.63` 63 `[the_oculus]`"+limits.Groups["prefix"].Value
            +LocalOculusLobbyRules.MinimumLevel.ToString(CultureInfo.InvariantCulture)+limits.Groups["separator"].Value
            +LocalOculusLobbyRules.MinimumLevel.ToString(CultureInfo.InvariantCulture)+limits.Groups["tail"].Value;
    }

    private static string PublishRow(string row,LocalChannelCatalogEntry channel)
    {
        if(channel.Id==FreeDuelId)
            row=Regex.Replace(row,@"^\d+\s+`[^`]*`",_=>"251 `#ch.251`");
        row=Regex.Replace(row,@"^(\d+\s+`[^`]*`\s+)\d+",
            match=>match.Groups[1].Value+channel.Type.ToString(CultureInfo.InvariantCulture));
        if(channel.Id!=RankedDuelId)return row;
        // Native auto-select checks the sixth/seventh integers after the category
        // against the character level. The matching source still advertises 50..90.
        // Publish this server's supported range without modifying the resource.
        var limits=Regex.Match(row,@"^(\d+\s+`[^`]*`\s+\d+\s+`[^`]*`(?:\s+-?\d+){5}\s+)-?\d+(\s+)-?\d+(?=\s|$)(.*)$");
        if(!limits.Success)throw new InvalidDataException("Ranked channel level limits are missing or malformed");
        return limits.Groups[1].Value+LocalDuelEntryRules.MinimumLevel.ToString(CultureInfo.InvariantCulture)
            +limits.Groups[2].Value+LocalProgressionRules.MaximumLevel.ToString(CultureInfo.InvariantCulture)+limits.Groups[3].Value;
    }

    public byte[] Directory(Func<ushort,int> actualPort)
    {
        ArgumentNullException.ThrowIfNull(actualPort);
        var channels=Entries.Select(channel=>new ChannelDirectoryView(channel.Id,checked((uint)actualPort(channel.Id)))).ToArray();
        return ChannelDirectoryPackets.Directory(channels);
    }
}
