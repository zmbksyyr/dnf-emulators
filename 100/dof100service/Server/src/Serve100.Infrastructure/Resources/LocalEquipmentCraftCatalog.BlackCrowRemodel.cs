using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalEquipmentCraftCatalog : ILocalBlackCrowRemodelCatalog
{
    private readonly ConcurrentDictionary<uint,LocalBlackCrowRule> _blackCrow=[];
    public LocalBlackCrowRule? BlackCrow(uint target)=>_blackCrow.GetValueOrDefault(target);

    public void PrepareBlackCrow(IEnumerable<uint> worn,uint target)
    {
        Prepare(worn);
        _blackCrow.GetOrAdd(target,ReadBlackCrow);
    }

    private sealed record LightTable(Dictionary<uint,uint> Outputs,LocalBlackCrowFee Fee,string Hash);
    private LightTable? _lightTable;
    private readonly ConcurrentDictionary<uint,LocalBlackCrowLight> _lights=[];
    public LocalBlackCrowLight? Light(uint source)=>_lights.GetValueOrDefault(source);
    public void PrepareLight(uint source,uint output)
    {
        lock(_preparationGate)
        {
            var table=_lightTable??=ReadLightTable();
            if(output==0||table.Outputs.GetValueOrDefault(source)!=output||_textureItems==null)
                throw InvalidCrow();
            if(_lights.ContainsKey(source))return;
            PrepareCore([source,output]);
            var rule=_blackCrow.GetOrAdd(output,ReadBlackCrow);
            if(rule.Type!="remodel"||FindEquipment(source) is not {MinimumLevel:100,Rarity:4} from
                ||FindEquipment(output) is not {} to||from.TargetEquipmentSlot!=to.TargetEquipmentSlot
                ||from.EquipmentType!=to.EquipmentType||from.WeaponFamily!=to.WeaponFamily
                ||CrowRemodelGroup(CrowScript(from))!=CrowRemodelGroup(CrowScript(to)))
                throw InvalidCrow();
            _textureItems.Prepare([source,output]);
            if(_textureItems.Get(source) is not {} original||_textureItems.Get(output) is not {} upgraded
                ||original.ResourceHash!=from.ResourceHash||upgraded.ResourceHash!=to.ResourceHash)throw InvalidCrow();
            _lights[source]=new(original,upgraded,table.Fee,table.Hash);
        }
    }

    private LightTable ReadLightTable()
    {
        const string path="etc/equipmentupgradesystem.etc";
        string text=_resources.Text(path);
        string group=CrowUnique(CrowBlocks(text,"group").Where(g=>g.Contains("[use remodel item upgrade]",StringComparison.Ordinal)));
        if(CrowNumbers(CrowSection(group,"index")) is not [5]
            ||!group.Contains("[copy seal]",StringComparison.Ordinal)||!group.Contains("[inherit ability]",StringComparison.Ordinal)
            ||!group.Contains("[copy amalgamation]",StringComparison.Ordinal)
            ||CrowNumbers(CrowUnique(CrowBlocks(group,"need item"))) is not [>0 and var id,>0 and var count,0,>0 and var gold])
            throw InvalidCrow();
        int[] rows=CrowNumbers(CrowUnique(CrowBlocks(text,"upgrade item list")));
        var outputs=new Dictionary<uint,uint>();
        for(int i=0;i<rows.Length;)
        {
            if(i+3>rows.Length)throw InvalidCrow();
            int key=rows[i++],input=rows[i++],n=rows[i++];
            if(n<1||n>rows.Length-i)throw InvalidCrow();
            if(key==5&&(n!=1||input==0||rows[i]==0||input==rows[i]||!outputs.TryAdd((uint)input,(uint)rows[i])))throw InvalidCrow();
            i+=n;
        }
        return new(outputs,new((uint)id,(uint)count,gold),_resources.Hash(path));
    }

    private static InvalidDataException InvalidCrow()=>new("No matching Black Crow PVF option or fee");
    private static string[] CrowBlocks(string text,string tag)=>Regex.Matches(text,@"(?ms)^\["+Regex.Escape(tag)+@"\]\s*(.*?)^\[/"+Regex.Escape(tag)+@"\]")
        .Select(m=>m.Groups[1].Value.Trim()).ToArray();
    private static string CrowUnique(IEnumerable<string> rows)=>rows.ToArray() is [var only]?only:throw InvalidCrow();
    private static string CrowSection(string text,string tag)=>CommerceResourceTexts.Section(text,tag).Trim().Trim((char)96);
    private static int[] CrowNumbers(string text)=>text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)
        .Select(x=>int.TryParse(x,out int n)&&n>=0?n:throw InvalidCrow()).ToArray();
    private static int CrowRemodelGroup(string script)=>CrowNumbers(CrowSection(script,"remodel group")) is [1 or 2] numbers
        &&CrowNumbers(CrowSection(script,"remodel equip")) is [1]?numbers[0]:throw InvalidCrow();

    // 转甲后的 EQU 可省略词条。只接受同部位、同稀有度、由正式索引双向核对的一层引用。
    private string CrowScript(LocalEquipmentCraftEquipmentDefinition equ)
    {
        string source=_resources.Text(_resources.Resolve("equipment",equ.TemplateId));
        if(CrowSection(source,"change ability type")!=""||CrowSection(source,"import ability script")=="")return source;
        string import=CommerceResourceTexts.Section(source,"import ability script").Trim();
        var m=Regex.Match(import,"^([0-9]+)\\s+`([^`]+)`$");
        if(!m.Success||!uint.TryParse(m.Groups[1].Value,out uint id)||id==equ.TemplateId
            ||equ.TargetEquipmentSlot is <14 or >18||_resources.Resolve("equipment",id) is not {} path
            ||!path.Equals("equipment/"+m.Groups[2].Value.Replace('\\','/'),StringComparison.OrdinalIgnoreCase)
            ||ReadEquipment(id,path) is not {MinimumLevel:100,Rarity:4} original||original.EquipmentType!=equ.EquipmentType
            ||original.Tradable!=equ.Tradable)throw InvalidCrow();
        return _resources.Text(path);
    }

    private LocalBlackCrowRule ReadBlackCrow(uint target)
    {
        const string config="etc/changeability/changeability.etc",index="etc/changeability/changeability.lst";
        static IEnumerable<Match> Paths(string text)=>Regex.Matches(text,"([0-9]+)\\s+`([^`]+)`");
        if(FindEquipment(target) is not {MinimumLevel:100,Rarity:4} equ)throw InvalidCrow();
        string source=CrowScript(equ);
        string type=CrowSection(source,"change ability type");
        bool light=type=="remodel";
        if(light)_=CrowRemodelGroup(source);
        else if(type is not ("change epic" or "spring festival")||equ.Tradable||equ.TargetEquipmentSlot is not (12 or 16 or 21 or 22))
            throw InvalidCrow();
        var keys=CrowBlocks(source,"change ability info").Select(b=>CrowNumbers(CrowSection(b,"key"))).ToArray();
        if(keys.Length!=(light?3:1)||keys.Any(k=>k.Length!=2)||keys.Select(k=>k[0]).Distinct().Count()!=keys.Length)throw InvalidCrow();
        string data=CrowUnique(CrowBlocks(_resources.Text(config),"info").Where(b=>CrowSection(b,"change ability type")==type));
        string family=equ.TargetEquipmentSlot==12?"`weapon`":"`armor`";
        var paths=Paths(_resources.Text(index)).ToArray();
        ImmutableArray<LocalBlackCrowOption> Table(int i,string tag)
        {
            int[] key=keys[i];
            string table=CrowUnique(paths.Where(m=>m.Groups[1].Value==key[0].ToString())
                .Select(m=>"etc/changeability/"+m.Groups[2].Value.ToLowerInvariant().Replace('\\','/')));
            var ids=Paths(_resources.Text(table)).Select(m=>m.Groups[1].Value).ToHashSet();
            string group=CrowUnique(CrowBlocks(data,tag).Where(b=>b.StartsWith(family,StringComparison.Ordinal)));
            var values=CrowNumbers(group[family.Length..]);
            if(values.Length%4!=0||!ids.Contains(key[1].ToString()))throw InvalidCrow();
            var options=ImmutableArray.CreateBuilder<LocalBlackCrowOption>();
            foreach(var row in values.Chunk(4))
            {
                if(row[1]==0||light&&row[2]==100&&row[3]==0)continue;
                if(row[2] is <1 or >255||!ids.Contains(row[2].ToString()))throw InvalidCrow();
                options.Add(new(row[0],row[1],(byte)row[2],row[3]));
            }
            if(options.Sum(o=>o.Weight)!=1_000_000||options.DistinctBy(o=>o.Id).Count()!=options.Count)throw InvalidCrow();
            return options.ToImmutable();
        }
        LocalBlackCrowFee Fee(string tag)
        {
            var parts=CrowUnique(CrowBlocks(data,tag)).Split((char)96);
            string row=CrowUnique(Enumerable.Range(1,parts.Length-1).Where(i=>parts[i-1]==equ.EquipmentType).Select(i=>parts[i]));
            return CrowNumbers(row) is [2,>0 and var item,>0 and var count,0,>0 and var gold]
                ?new((uint)item,(uint)count,gold):throw InvalidCrow();
        }
        return new(Table(0,"option"),Fee("material item"),light?new(0,0,0):Fee("master material item"),_resources.Hash(config))
        {
            Type=type,Keys=[..keys.Select(k=>k[0])],
            Second=light?Table(1,"option_2"):[],Third=light?Table(2,"option_3"):[]
        };
    }
}
