using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalChannelCatalogEntry(ushort Id,byte Type);

/// <summary>Readonly local channel identities from the matching external script; no session state.</summary>
public sealed class LocalChannelCatalog
{
    public const ushort TownId=19,FreeDuelId=501,RankedDuelId=252;
    private static readonly LocalChannelCatalogEntry[] Required=
        [new(TownId,22),new(FreeDuelId,13),new(RankedDuelId,8)];
    private readonly byte[] _channelScript;
    private LocalChannelCatalog(byte[] channelScript)=>_channelScript=channelScript;
    public IReadOnlyList<LocalChannelCatalogEntry> Entries { get; }=Array.AsReadOnly(Required);
    public byte[] ChannelScript=>_channelScript.ToArray();

    public static LocalChannelCatalog Read(string path)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("External matching channel script is required",path);
        if(file.Length is <=0 or >65536)throw new InvalidDataException("Channel script exceeds bounded input size");
        return Parse(File.ReadAllText(path,new UTF8Encoding(false,true)));
    }

    public static LocalChannelCatalog Parse(string text)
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
        foreach(Match candidate in Regex.Matches(body,@"(?m)^[\t ]*(19|501|252)(?=\s|$)[^\r\n]*"))
        {
            ushort id=ushort.Parse(candidate.Groups[1].Value,CultureInfo.InvariantCulture);
            var row=Regex.Match(candidate.Value.Trim(),@"^\d+\s+`[^`\r\n]*`\s+(\d+)\s+`[^`\r\n]*`[^\r\n]*$");
            if(!row.Success)throw new InvalidDataException("Malformed local channel row "+id);
            if(!byte.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte type)
                || !rows.TryAdd(id,(type,row.Value.Trim())))
                throw new InvalidDataException("Invalid or duplicate local channel identity "+id);
        }
        foreach(var required in Required)
        {
            if(!rows.TryGetValue(required.Id,out var row))
                throw new InvalidDataException("Required channel is absent from the matching external script: "+required.Id);
            bool typeMatches=required.Id==TownId?row.Type is 1 or 22:row.Type==required.Type;
            if(!typeMatches)throw new InvalidDataException("Unexpected type for local channel "+required.Id);
        }
        var published=Required.Select(channel=>Regex.Replace(rows[channel.Id].Text,@"^(\d+\s+`[^`]*`\s+)\d+",
            match=>match.Groups[1].Value+channel.Type.ToString(CultureInfo.InvariantCulture)));
        return new(Encoding.UTF8.GetBytes(text[..start]+"[server]\n0\n"+string.Join("\n",published)+"\n[/server]\n"));
    }

    public byte[] Directory(Func<ushort,int> actualPort)
    {
        ArgumentNullException.ThrowIfNull(actualPort);
        var channels=Required.Select(channel=>new ChannelDirectoryView(channel.Id,checked((uint)actualPort(channel.Id)))).ToArray();
        return ChannelDirectoryPackets.Directory(channels);
    }
}
