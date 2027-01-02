using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record LocalChannelCatalogEntry(ushort Id,byte Type);
/// <summary>发布脚本中的一条频道行：名称、类型、[分类] 与其余数值列。</summary>
public sealed record LocalChannelCatalogRow(ushort Id,string Name,byte Type,string Category,string Tail);

/// <summary>Readonly local channel identities from the matching external script; no session state.</summary>
public sealed class LocalChannelCatalog
{
    public const ushort TownId=19,FreeDuelId=251,RankedDuelId=252,OculusId=63;
    // The complete channel script advertises channel 65 with type 63. Small catalogs use 63 for both.
    public const ushort NativeOculusId=65;
    public static bool IsOculus(int channel)=>channel is OculusId or NativeOculusId;
    public const ushort EmpireArenaId=49,NormalFiendwarId=52,DarkDimensionId=167,AeternaId=80;
    public const ushort FiendwarId=45,PreyId=50;
    public const ushort SirocoId=67,SirocoGuideId=68,OzmaGroupId=76,OzmaId=78;
    public const ushort CapitalId=8,CentralParkId=24,HarlemId=150;
    public const ushort WulingId=55,EvildomWarId=62,WeiyangId=69,ExileId=71,BlackCrowId=73;
    // 1.7 为 38.9.12 活动，未验证的 37.9.13 客户端保留原目录，成套资源联调时显式打开。
    public static bool RoadChannels {get;}=Environment.GetEnvironmentVariable("SERVE100_ROAD_CHANNELS")=="1";
    // Published byte-sized local identities from the full channel catalog. Their
    // default endpoints remain distinct even though the native server used one
    // port for every address: each client connection is identified by IP+port.
    public static readonly ushort[] NativeCatalogIds=
    [
        1,3,4,5,6,7,8,9,10,11,15,20,24,28,19,30,31,32,33,34,35,39,40,41,42,43,
        251,252,45,49,150,52,50,55,57,62,64,NativeOculusId,69,167,67,68,71,72,73,76,78,80,180,181,
        ..(RoadChannels?new ushort[]{LocalRoad.NormalChannel,LocalRoad.TrialChannel}:Array.Empty<ushort>())
    ];
    public static int DefaultPort(ushort id)=>id==FreeDuelId?10501:10000+id;
    private static readonly LocalChannelCatalogEntry[] Required=
        [new(TownId,22),new(FreeDuelId,13),new(RankedDuelId,8)];
    private readonly byte[] _channelScript;
    private LocalChannelCatalog(byte[] channelScript,LocalChannelCatalogRow[] rows)
    {_channelScript=channelScript;Rows=Array.AsReadOnly(rows);Entries=Array.AsReadOnly(rows.Select(row=>new LocalChannelCatalogEntry(row.Id,row.Type)).ToArray());}
    public IReadOnlyList<LocalChannelCatalogEntry> Entries { get; }
    public IReadOnlyList<LocalChannelCatalogRow> Rows { get; }
    public byte[] ChannelScript=>_channelScript.ToArray();

    public static LocalChannelCatalog Read(string path,bool includeOculus=false,bool includeRaids=false,bool includeTowns=false,bool publishAll=false)
    {
        var file=new FileInfo(path);
        if(!file.Exists)throw new FileNotFoundException("External matching channel script is required",path);
        if(file.Length is <=0 or >65536)throw new InvalidDataException("Channel script exceeds bounded input size");
        return Parse(File.ReadAllText(path,new UTF8Encoding(false,true)),includeOculus,includeRaids,includeTowns,publishAll);
    }

    public static LocalChannelCatalog Parse(string text,bool includeOculus=false,bool includeRaids=false,bool includeTowns=false,bool publishAll=false)
    {
        if(Encoding.UTF8.GetByteCount(text) is <=0 or >65536)
            throw new InvalidDataException("Channel script exceeds bounded input size");
        if(publishAll)return ParseAll(text);
        var sections=Regex.Matches(text,@"(?im)^\s*\[server\]");
        if(sections.Count!=1)throw new InvalidDataException("Channel script must have one local server section");
        int bodyStart=sections[0].Index+sections[0].Length;
        int end=text.IndexOf("[/server]",bodyStart,StringComparison.OrdinalIgnoreCase);
        if(end<0)throw new InvalidDataException("Channel script has an unterminated server section");
        string body=text[bodyStart..end];
        var rows=new Dictionary<ushort,(byte Type,string Tail)>();
        string identities=includeOculus?@"(?m)^[\t ]*(19|501|251|252|63)(?=\s|$)[^\r\n]*":@"(?m)^[\t ]*(19|501|251|252)(?=\s|$)[^\r\n]*";
        foreach(Match candidate in Regex.Matches(body,identities))
        {
            ushort id=ushort.Parse(candidate.Groups[1].Value,CultureInfo.InvariantCulture);
            var row=Regex.Match(candidate.Value.Trim(),@"^\d+\s+`[^`\r\n]*`\s+(\d+)\s+`[^`\r\n]*`(?<tail>[^\r\n]*)$");
            if(!row.Success)throw new InvalidDataException("Malformed local channel row "+id);
            if(!byte.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte type))
                throw new InvalidDataException("Invalid channel type");
            // Original251 is an unrelated source row. A previously published251/type13
            // is accepted for idempotent parsing; duplicate501/251 free rows are rejected.
            if(id==FreeDuelId && type!=13)continue;
            if(id==501)id=FreeDuelId;
            if(!rows.TryAdd(id,(type,row.Groups["tail"].Value)))
                throw new InvalidDataException("Invalid or duplicate local channel identity "+id);
        }
        foreach(var required in Required)
        {
            if(!rows.TryGetValue(required.Id,out var row))
                throw new InvalidDataException("Required channel is absent from the matching external script: "+required.Id);
            bool typeMatches=required.Id==TownId?row.Type is 1 or 22:row.Type==required.Type;
            if(!typeMatches)throw new InvalidDataException("Unexpected type for local channel "+required.Id);
        }
        // Client channel script (op10) carries GBK names, including the dungeon
        // labels. The directory (op18) still uses ASCII #ch.<id> as a lookup key.
        var rowsList=new List<LocalChannelCatalogRow>();
        foreach(var channel in Required)
        {
            string tail=rows[channel.Id].Tail;
            switch(channel.Id)
            {
                case TownId:
                    // Native auto-selection checks the cached script before opening the game socket.
                    Add(channel,"贝尔玛尔公国南部","south_bel_myre",
                        includeTowns?WithLimits(tail,0,LocalProgressionRules.MaximumLevel):tail);
                    break;
                case FreeDuelId: Add(channel,"自由练习场","none",tail);break;
                case RankedDuelId: Add(channel,"无双决斗场","none",WithLimits(tail,LocalDuelEntryRules.MinimumLevel,LocalProgressionRules.MaximumLevel));break;
            }
        }
        const string townLimits=" 0 0 0 0 0 0 100 0 0 0 0 ``";
        if(includeTowns)
        {
            Add(new(CapitalId,22),"皇都","ispin_island",townLimits);
            Add(new(CentralParkId,22),"中央公园","central_park",townLimits);
            Add(new(HarlemId,22),"哈林","new_harlem",townLimits);
            Add(new(WeiyangId,69),"云上长安","miang",WithLimits(townLimits,100,100));
        }
        if(includeOculus)
        {
            if(rows.TryGetValue(OculusId,out var existing)&&existing.Type!=63)
                throw new InvalidDataException("Unexpected type for local Oculus channel 63");
            string tail=existing.Tail??rows[TownId].Tail;
            Add(new(OculusId,63),"洞察之眼","oculus",WithLimits(tail,LocalOculusLobbyRules.MinimumLevel,LocalProgressionRules.MaximumLevel));
        }
        if(includeRaids)
        {
            const string raidLimits=" 0 0 0 0 0 100 100 0 0 0 0 ``";
            Add(new(SirocoId,67),"希洛克攻坚战","siroco_raid",raidLimits);
            Add(new(SirocoGuideId,68),"希洛克攻坚战(单人)","siroco_guide",raidLimits);
            Add(new(OzmaGroupId,76),"奥兹玛攻坚战","ozma_raid",raidLimits);
            Add(new(OzmaId,78),"奥兹玛攻坚战(单人)","ozma_raid_single",raidLimits);
        }
        var script=new StringBuilder();
        var categories=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in rowsList)
            if(categories.Add(row.Category))
                script.Append($"[dungeon]\n  `{row.Category}` `{row.Name}`\n[/dungeon]\n");
        script.Append("[server]\n0\n");
        foreach(var row in rowsList)
            script.Append(FormattableString.Invariant($"{row.Id} `{row.Name}` {row.Type} `{row.Category}`{row.Tail}\n"));
        script.Append("[/server]\n");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        return new(gbk.GetBytes(script.ToString()),rowsList.ToArray());

        void Add(LocalChannelCatalogEntry entry,string name,string category,string tail)
            =>rowsList.Add(new(entry.Id,name,entry.Type,"["+category+"]",tail));
    }

    private static LocalChannelCatalog ParseAll(string text)
    {
        var sections=Regex.Matches(text,@"(?im)^\s*\[server\]");
        if(sections.Count!=1)throw new InvalidDataException("Channel script must have one local server section");
        int bodyStart=sections[0].Index+sections[0].Length;
        int end=text.IndexOf("[/server]",bodyStart,StringComparison.OrdinalIgnoreCase);
        if(end<0)throw new InvalidDataException("Channel script has an unterminated server section");
        string body=text[bodyStart..end];
        var rows=new List<(ushort Id,string Name,byte Type,string Category,string Tail)>();
        var ids=new HashSet<ushort>();
        foreach(Match line in Regex.Matches(body,@"(?m)^[\t ]*(\d+)[\t ]+`([^`\r\n]*)`[\t ]+(\d+)[\t ]+`([^`\r\n]*)`(?<tail>[^\r\n]*)$"))
        {
            if(!ushort.TryParse(line.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort id)
                ||id is 0 or >Byte.MaxValue||!ids.Add(id))throw new InvalidDataException("Invalid or duplicate local channel identity");
            if(!byte.TryParse(line.Groups[3].Value,NumberStyles.None,CultureInfo.InvariantCulture,out byte type)||type==0)
                throw new InvalidDataException("Invalid channel type");
            string name=line.Groups[2].Value,category=line.Groups[4].Value,tail=line.Groups["tail"].Value;
            if(name.Length==0||category.Length==0||!Regex.IsMatch(tail,@"^(?:\s+-?\d+(?:\.\d+)?){11}\s+``\s*$"))
                throw new InvalidDataException("Malformed local channel row "+id);
            rows.Add((id,name,type,category,tail.TrimEnd()));
        }
        if(RoadChannels)
        {
            const string limits=" 0 0 0 0 0 100 100 0 0 0 0 ``";
            if(ids.Add(LocalRoad.NormalChannel))rows.Add((LocalRoad.NormalChannel,"强者之路",55,"[dpl_pve]",limits));
            if(ids.Add(LocalRoad.TrialChannel))rows.Add((LocalRoad.TrialChannel,"强者之路试炼",77,"[dpl_pve_control]",limits));
        }
        if(rows.Count is <1 or >64)throw new InvalidDataException("Invalid local channel count");
        foreach(var required in Required)
        {
            var row=rows.SingleOrDefault(x=>x.Id==required.Id);
            if(row.Id!=required.Id)throw new InvalidDataException("Required channel is absent from the matching external script: "+required.Id);
            bool typeMatches=required.Id==TownId?row.Type is 1 or 22:row.Type==required.Type;
            if(!typeMatches)throw new InvalidDataException("Unexpected type for local channel "+required.Id);
        }
        var script=new StringBuilder();
        var categories=new HashSet<(string Category,string Name)>();
        foreach(var row in rows)
            if(categories.Add((row.Category,row.Name)))
                script.Append($"[dungeon]\n  `{row.Category}` `{row.Name}`\n[/dungeon]\n");
        script.Append("[server]\n0\n");
        foreach(var row in rows)
            script.Append(FormattableString.Invariant($"{row.Id} `{row.Name}` {row.Type} `{row.Category}`{row.Tail}\n"));
        script.Append("[/server]\n");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gbk=Encoding.GetEncoding(936,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        return new(gbk.GetBytes(script.ToString()),rows.Select(row=>new LocalChannelCatalogRow(row.Id,row.Name,row.Type,row.Category,row.Tail)).ToArray());
    }

    private static string WithLimits(string tail,int minimum,int maximum)
    {
        // Native auto-selection uses numeric fields six and seven after the category.
        var limits=Regex.Match(tail,@"^((?:\s+-?\d+){5}\s+)-?\d+(\s+)-?\d+(?=\s|$)(.*)$");
        if(!limits.Success)throw new InvalidDataException("Channel level limits are missing or malformed");
        return limits.Groups[1].Value+minimum.ToString(CultureInfo.InvariantCulture)
            +limits.Groups[2].Value+maximum.ToString(CultureInfo.InvariantCulture)+limits.Groups[3].Value;
    }

    public byte[] Directory(Func<ushort,int> actualPort,bool localStartup=false,Func<ushort,bool>? allow=null)
    {
        ArgumentNullException.ThrowIfNull(actualPort);
        // MiniLauncher waits for the primary game endpoint at startup.
        if(localStartup)return ChannelDirectoryPackets.Directory([new(TownId,checked((uint)actualPort(TownId)))]);
        return DirectoryRows(Entries.Where(row=>allow?.Invoke(row.Id)??true),actualPort);
    }

    // Preserve ordinary alternatives for clients with older cached channel scripts.
    internal byte[] ReconnectDirectory(Func<ushort,int> actualPort,Func<ushort,bool>? allow=null)=>
        DirectoryRows(Entries.Where(row=>row.Type==22&&(allow?.Invoke(row.Id)??true)),actualPort);

    private static byte[] DirectoryRows(IEnumerable<LocalChannelCatalogEntry> rows,Func<ushort,int> actualPort)=>
        ChannelDirectoryPackets.Directory(rows.Select(row=>new ChannelDirectoryView(row.Id,checked((uint)actualPort(row.Id)))).ToArray());
}
