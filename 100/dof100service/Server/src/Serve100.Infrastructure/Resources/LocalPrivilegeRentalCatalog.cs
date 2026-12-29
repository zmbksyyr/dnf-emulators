using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>本版 etc/chn_privilegeservice.etc 的租赁包目录：16 个 [group] 按名称映射到本服 job id，
/// 每组 [select type] 的序号是客户端 C1769 body[14]，[default package]/[buff package] 各 12 件。</summary>
public sealed class LocalPrivilegeRentalCatalog : ILocalPrivilegeRentalCatalog
{
    // 本服 job id（与 GmWebService.JobLabels 一致）；etcs 的 [group] 顺序与 job id 不同，必须按名称映射。
    private static readonly IReadOnlyDictionary<string,int> JobByGroup=new Dictionary<string,int>(StringComparer.Ordinal)
    {
        ["swordman"]=0,["fighter"]=1,["gunner"]=2,["mage"]=3,["priest"]=4,["at gunner"]=5,["thief"]=6,["at fighter"]=7,
        ["at mage"]=8,["demonic swordman"]=9,["creator mage"]=10,["at swordman"]=11,["knight"]=12,["demonic lancer"]=13,
        ["at priest"]=14,["gun blader"]=15
    };
    private readonly Dictionary<(int Job,int Index,bool Buff),ImmutableArray<LocalPrivilegeRentalPiece>> _packages;
    public int GroupCount {get;}
    public int SelectTypeCount {get;}
    public int PackageCount {get;}
    public IReadOnlyDictionary<int,string> Jobs {get;}
    // 供资源测试逐包核对；生产逻辑只通过 Find 取包。
    public IEnumerable<KeyValuePair<(int Job,int Index,bool Buff),ImmutableArray<LocalPrivilegeRentalPiece>>> Entries=>_packages;

    public LocalPrivilegeRentalCatalog(PvfResourceProvider resources)
    {
        string text=resources.ReadText("etc/chn_privilegeservice.etc",1024*1024);
        (_packages,GroupCount,SelectTypeCount,Jobs)=Parse(text);
        PackageCount=_packages.Count;
    }

    public ImmutableArray<LocalPrivilegeRentalPiece> Find(int job,int index,bool buff)
        =>_packages.TryGetValue((job,index,buff),out var pieces)?pieces:[];

    private sealed class Select
    {
        public required int Job {get;init;}
        public required int Index {get;init;}
        public required string Name {get;init;}
        public ImmutableArray<LocalPrivilegeRentalPiece> Main {get;set;}
        public ImmutableArray<LocalPrivilegeRentalPiece> Buff {get;set;}
    }

    private static (Dictionary<(int Job,int Index,bool Buff),ImmutableArray<LocalPrivilegeRentalPiece>> Packages,
        int Groups,int SelectTypes,IReadOnlyDictionary<int,string> Jobs) Parse(string text)
    {
        var lines=text.Replace("\r\n","\n").Replace('\r','\n').Split('\n');
        var groups=new List<(string Name,int Job)>();
        var selects=new List<Select>();
        var names=new Dictionary<int,string>();
        Select? current=null;int? season=null,buffIndex=null,teleport=null;
        string? groupName=null;int groupJob=-1;
        static string NextValue(string[] lines,ref int index,string tag)
        {
            while(++index<lines.Length)
            {
                string value=lines[index].Trim();
                if(value.Length==0||value.StartsWith("//",StringComparison.Ordinal)||value.StartsWith("#",StringComparison.Ordinal))continue;
                return value;
            }
            throw new InvalidDataException("Privilege rental resource is missing the value of "+tag);
        }
        static long[] Numbers(string[] lines,ref int index,string closing)
        {
            var numbers=new List<long>();
            while(++index<lines.Length)
            {
                string value=lines[index].Trim();
                if(value==closing)return numbers.ToArray();
                if(value.Length==0||value.StartsWith("//",StringComparison.Ordinal))continue;
                if(value.StartsWith('['))throw new InvalidDataException("Privilege rental package section is truncated before "+closing);
                foreach(Match match in Regex.Matches(value,@"-?\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
                    numbers.Add(long.Parse(match.Value,CultureInfo.InvariantCulture));
            }
            throw new InvalidDataException("Privilege rental package section is missing "+closing);
        }
        void Finish()
        {
            if(current is null)return;
            if(current.Main.IsDefault)throw new InvalidDataException("Privilege rental option has no default package: "+current.Name);
            selects.Add(current);current=null;
        }
        for(int index=0;index<lines.Length;index++)
        {
            string line=lines[index].Trim();
            if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal)||line.StartsWith("#",StringComparison.Ordinal)||line.StartsWith(";",StringComparison.Ordinal))continue;
            switch(line)
            {
                case "[now season]":
                    season=int.Parse(NextValue(lines,ref index,line),CultureInfo.InvariantCulture);break;
                case "[various buff index]":
                    buffIndex=int.Parse(NextValue(lines,ref index,line),CultureInfo.InvariantCulture);break;
                case "[teleport cooltime]":
                    teleport=int.Parse(NextValue(lines,ref index,line),CultureInfo.InvariantCulture);break;
                case "[group]":
                    Finish();
                    {
                        string value=NextValue(lines,ref index,line);
                        Match match=Regex.Match(value,@"^`\[([^\]]+)\]`$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                        if(!match.Success)throw new InvalidDataException("Privilege rental group marker is malformed: "+value);
                        groupName=match.Groups[1].Value.Trim();
                        if(!JobByGroup.TryGetValue(groupName,out groupJob))throw new InvalidDataException("Privilege rental group has no job mapping: "+groupName);
                        if(groups.Any(g=>g.Job==groupJob))throw new InvalidDataException("Privilege rental group is duplicated: "+groupName);
                        groups.Add((groupName,groupJob));
                    }
                    break;
                case "[select type]":
                    Finish();
                    {
                        string value=NextValue(lines,ref index,line);
                        Match match=Regex.Match(value,@"^`([^`]+)`\s+(\d+)\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                        if(!match.Success)throw new InvalidDataException("Privilege rental select type is malformed: "+value);
                        if(groupJob<0)throw new InvalidDataException("Privilege rental select type appears before its group");
                        current=new Select{Job=groupJob,Index=int.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture),Name=match.Groups[1].Value.Trim()};
                        if(selects.Any(s=>s.Job==current.Job&&s.Index==current.Index)||current.Index>255)
                            throw new InvalidDataException("Privilege rental select type index is duplicated or outside the native byte: "+current.Name);
                    }
                    break;
                case "[default package]":
                    if(current is null)throw new InvalidDataException("Privilege rental default package appears before its select type");
                    current.Main=Pieces(Numbers(lines,ref index,"[/default package]"),current.Name);
                    break;
                case "[buff package]":
                    if(current is null)throw new InvalidDataException("Privilege rental buff package appears before its select type");
                    // 本版三个辅助转职只定义常规包，空的换装段不提供租赁选项。
                    var buffs=Numbers(lines,ref index,"[/buff package]");
                    if(buffs.Length!=0)current.Buff=Pieces(buffs,current.Name);
                    break;
            }
        }
        Finish();
        if(season!=LocalPrivilegeRules.Season||buffIndex!=LocalPrivilegeRules.DungeonBuff||teleport!=LocalPrivilegeRules.TeleportCooldownSeconds)
            throw new InvalidDataException("Privilege service etc season, dungeon buff or teleport cooldown differs from the server rules");
        if(groups.Count!=JobByGroup.Count)throw new InvalidDataException("Privilege rental etc does not contain all sixteen job groups");
        foreach(int job in JobByGroup.Values)names[job]=groups.Single(g=>g.Job==job).Name;
        var packages=new Dictionary<(int Job,int Index,bool Buff),ImmutableArray<LocalPrivilegeRentalPiece>>();
        foreach(var select in selects)
        {
            packages[(select.Job,select.Index,false)]=select.Main;
            if(!select.Buff.IsDefault)packages[(select.Job,select.Index,true)]=select.Buff;
        }
        if(packages.Count!=selects.Count+(selects.Count(s=>!s.Buff.IsDefault)))
            throw new InvalidDataException("Privilege rental packages are duplicated");
        return (packages,groups.Count,selects.Count,names);
    }

    private static ImmutableArray<LocalPrivilegeRentalPiece> Pieces(long[] numbers,string name)
    {
        if(numbers.Length!=48)throw new InvalidDataException("Privilege rental package must contain twelve quadruples: "+name);
        var pieces=ImmutableArray.CreateBuilder<LocalPrivilegeRentalPiece>(12);
        for(int i=0;i<12;i++)
        {
            long item=numbers[i*4],upgrade=numbers[i*4+1],forge=numbers[i*4+2],card=numbers[i*4+3];
            if(item<=0||item>uint.MaxValue||upgrade<0||upgrade>31||forge<0||forge>8||card<0||card>uint.MaxValue)
                throw new InvalidDataException("Privilege rental package piece is outside the native range: "+name);
            pieces.Add(new((uint)item,(int)upgrade,(byte)forge,(uint)card));
        }
        var result=pieces.MoveToImmutable();
        if(result.Select(p=>p.Item).Distinct().Count()!=12)
            throw new InvalidDataException("Privilege rental package items must be distinct: "+name);
        return result;
    }
}
