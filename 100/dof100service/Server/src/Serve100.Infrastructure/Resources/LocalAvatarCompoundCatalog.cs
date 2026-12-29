using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalAvatarCompoundCatalog:ILocalAvatarCompoundCatalog
{
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private readonly Dictionary<uint,LocalItemTemplate> _sources=[];
    private readonly Dictionary<uint,LocalAvatarCompoundInput> _inputs=[];
    private readonly Dictionary<(byte,ushort),LocalAvatarCompoundPool> _pools=[];
    private readonly Dictionary<(byte,ushort),LocalAvatarCompoundPool> _memoryPools=[];
    private readonly Dictionary<(byte,uint),byte> _kinds=[];
    private const uint MemoryCube=2683630; // CN C99 0x144bd6100 选择 chn_compound 的分支。
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? _abilities;
    private static readonly (string Section,ushort Part)[] Parts=[("hat",0),("hair",1),("face",2),("coat",3),("pants",4),("shoes",5),("neck",6),("belt",7)];
    public LocalAvatarCompoundCatalog(PvfResourceProvider resources)=>_resources=new(resources);
    internal LocalAvatarCompoundCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public static LocalAvatarCompoundCatalog Parse(IReadOnlyDictionary<string,string> texts,IReadOnlyDictionary<string,IReadOnlyDictionary<long,string>> indices)
        =>new(new CommerceResourceTexts(texts,indices));
    public LocalItemTemplate? Source(uint id){lock(_gate)return _sources.GetValueOrDefault(id);}
    public byte? SourceKind(byte job,uint id){lock(_gate)return _kinds.TryGetValue((job,id),out byte kind)?kind:null;}
    public LocalAvatarCompoundInput? Input(uint id){lock(_gate)return _inputs.GetValueOrDefault(id);}
    public LocalAvatarCompoundPool? Pool(byte job,ushort part){lock(_gate)return _pools.GetValueOrDefault((job,part));}
    public LocalAvatarCompoundPool? Pool(byte job,ushort part,uint source)
    {
        lock(_gate)return _kinds.ContainsKey((job,source))
            ?(source==MemoryCube?_memoryPools:_pools).GetValueOrDefault((job,part)):null;
    }

    // 绝版、神器合成只读材料，不依赖普通合成器的职业款式表。
    internal void PrepareInputs(IEnumerable<uint> inputs)
    {
        lock(_gate)foreach(uint id in inputs.Distinct())PrepareInput(id);
    }
    public void PrepareMemory(byte job)=>PrepareSource(job,MemoryCube);
    public void Prepare(byte job,IEnumerable<uint> inputs)
    {
        PrepareInputs(inputs);
        PreparePools(job,false);
    }
    public void Prepare(byte job,uint source,IEnumerable<uint> inputs)
    {
        PrepareSource(job,source);
        PrepareInputs(inputs);
    }
    public void PrepareSource(byte job,uint source)
    {
        PreparePools(job,source==MemoryCube);
        lock(_gate)
        {
            if(_kinds.ContainsKey((job,source)))return;
            // 未出现在职业表中的同类活动道具，必须由自身 STK 的动作声明确定类型。
            var item=ReadSource(source,5,true);
            _sources[source]=item;
            _kinds.Add((job,source),5);
        }
    }
    private LocalItemTemplate ReadSource(uint id,byte kind,bool requireAction)
    {
        string path=_resources.Resolve("stackable",id),text=_resources.Text(path);
        var script=new GiftResourceScript(text);
        string action=script.Section("action type");
        if(script.Section("stackable type")!="`[etc]` 0"||(requireAction||action.Length!=0)&&action!=$"`[bind cube]` {kind}")
            throw new InvalidDataException("Compound source differs from the matched native family");
        return LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
    }
    // 在 owner 和事务之外按职业准备，整套校验通过后一起发布。
    private void PreparePools(byte job,bool memory)
    {
        lock(_gate)
        {
            if(job>15)throw new InvalidDataException("Compound job is invalid");
            var pools=memory?_memoryPools:_pools;
            if(pools.ContainsKey((job,0)))return;
            _abilities??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
            string dir=memory?"etc/chn_compound/":"etc/";
            string root=_resources.Text(dir+"compoundavatar.etc");
            var paths=Regex.Matches(root,@"(\d+)\s+`([^`]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            var row=paths.Cast<Match>().SingleOrDefault(x=>uint.Parse(x.Groups[1].Value,CultureInfo.InvariantCulture)==job+1)
                ??throw new InvalidDataException("Compound job resource is absent");
            string definition=_resources.Text(dir+row.Groups[2].Value.ToLowerInvariant());
            var script=new GiftResourceScript(definition);
            var sources=new Dictionary<uint,(byte Kind,LocalItemTemplate Template)>();
            void Material(string section,byte kind)
            {
                // [common bind cube] 内的同名字段不是本职业默认合成器，取最后一次声明。
                if(GiftResourceScript.Numbers(script.Last(section)) is not [1,>0 and <=uint.MaxValue and var value,1]
                    ||memory&&value!=MemoryCube)
                    throw new InvalidDataException("Compound source material table differs");
                uint id=(uint)value;
                if(!sources.TryAdd(id,(kind,ReadSource(id,kind,false))))throw new InvalidDataException("Compound source repeats");
            }
            Material("material",0);
            if(!memory){Material("material_upper",1);Material("material_master",5);}
            var result=new Dictionary<(byte,ushort),LocalAvatarCompoundPool>();
            foreach(var part in Parts)
            {
                uint[] values=GiftResourceScript.Integers(CommerceResourceTexts.Block(definition,part.Section+" avatar").Trim());
                if(values.Length<5||values.Length>2049||(values.Length-1)%2!=0||values[0]>=(values.Length-1)/2
                    ||(memory?values[0] is <1 or >16:values[0]!=3))
                    throw new InvalidDataException("Compound output table requires rare categories and complete bounded pairs");
                var rare=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();var ordinary=ImmutableArray.CreateBuilder<LocalAvatarBoxProduct>();
                var weights=ImmutableArray.CreateBuilder<uint>();var ids=new HashSet<uint>();
                for(int i=1;i<values.Length;i+=2)
                {
                    uint id=values[i];if(!ids.Add(id)||values[i+1]==0)throw new InvalidDataException("Compound output table repeats an identity or has zero weight");
                    string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
                    var product=LocalPvfGiftSpecialResources.Parse(id,text,_resources.Hash(path),3,cases:_abilities);
                    if(product.Template.Kind!=LocalSpecialItemKind.Avatar||product.Template.WornSlot!=part.Part
                        ||(product.Template.UsableJobs&(1<<job))==0||product.ResourcePeriod!=0||product.Template.ResourceExpiration is not null)
                        throw new InvalidDataException("Compound output has unsupported part, job or lifetime");
                    var box=new LocalAvatarBoxProduct(product.Template,product.Abilities){Model=3,AttachType=product.AttachType};
                    if(i<=values[0]*2){rare.Add(box);weights.Add(values[i+1]);}else
                    {
                        if(values[i+1]!=1000)throw new InvalidDataException("Compound random style weights differ from the verified equal-choice table");
                        ordinary.Add(box);
                    }
                }
                uint Rate(string section)
                {
                    string block=CommerceResourceTexts.Block(definition,section);
                    var row=Regex.Match(block,"`"+part.Section+@"`\s+(\d+)",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                    if(!row.Success)throw new InvalidDataException("Compound part probability is absent");
                    return uint.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                }
                var pool=new LocalAvatarCompoundPool(Rate("rare rate"),Rate("upper rare rate"),rare.ToImmutable(),weights.ToImmutable(),ordinary.ToImmutable()){Memory=memory};
                _=LocalAvatarCompoundRules.Rates(pool,0,0);result.Add((job,part.Part),pool);
            }
            foreach(var entry in result)pools.Add(entry.Key,entry.Value);
            foreach(var (id,source) in sources)
            {
                _sources[id]=source.Template;
                _kinds.Add((job,id),source.Kind);
            }
        }
    }
    private void PrepareInput(uint id)
    {
        if(_inputs.ContainsKey(id))return;
        string path=_resources.Resolve("equipment",id),text=_resources.Text(path);
        _inputs[id]=ParseInput(id,text,_resources.Hash(path));
    }
    internal static LocalAvatarCompoundInput ParseInput(uint id,string text,string hash)
    {
        var script=new GiftResourceScript(text);var template=LocalPvfSpecialTemplates.Parse(id,text,hash);
        // A numeric usable period describes a duration. The saved instance owns its actual deadline.
        string period=script.Last("usable period");
        // 绑定、可交易与能否合成分别判断，不按交易属性排除活动/不可交易款。
        byte.TryParse(script.Section("grade"),NumberStyles.None,CultureInfo.InvariantCulture,out byte grade);
        bool allowed=template.Kind==LocalSpecialItemKind.Avatar&&template.WornSlot<8&&grade is >=1 and <=3
            &&(period.Length==0||uint.TryParse(period,NumberStyles.None,CultureInfo.InvariantCulture,out _))
            &&!script.Fields.Any(x=>x.Name is "expiration date" or "weekly delete item"
                ||x.Name=="daily delete item"&&x.Value!="0"
                ||x.Name=="impossible contents"&&x.Value.Contains("bind cube",StringComparison.OrdinalIgnoreCase)
                ||x.Name!="impossible contents"&&Regex.IsMatch(x.Name,"compound|combin|synth|impossible",RegexOptions.IgnoreCase));
        bool clone=script.Section("item category").Contains("`clear avatar`",StringComparison.Ordinal);
        return new(template,grade,allowed,clone);
    }
}
