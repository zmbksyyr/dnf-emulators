using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Freezes the entire native lucky-box pool. No reward is dropped and no weight is normalized.</summary>
public sealed class LocalPvfAncientHeroLuckyBoxCatalog:ILocalAncientHeroLuckyBoxCatalog
{
    public const string ConfigurationPath="etc/chn_luckyboxsystem.etc";
    private readonly CommerceResourceTexts _resources;
    private readonly object _gate=new();
    private ImmutableDictionary<uint,LocalAncientHeroLuckyBoxDefinition> _definitions=ImmutableDictionary<uint,LocalAncientHeroLuckyBoxDefinition>.Empty;
    private ImmutableDictionary<uint,LocalItemTemplate> _templates=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    private ImmutableDictionary<uint,string> _unavailable=ImmutableDictionary<uint,string>.Empty;
    private readonly HashSet<uint> _prepared=[];
    public LocalPvfAncientHeroLuckyBoxCatalog(PvfResourceProvider provider):this(new CommerceResourceTexts(provider)){}
    internal LocalPvfAncientHeroLuckyBoxCatalog(CommerceResourceTexts resources)=>_resources=resources;
    public IReadOnlyDictionary<uint,LocalAncientHeroLuckyBoxDefinition> Definitions=>_definitions;
    public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint template)
        =>_definitions.GetValueOrDefault(template);
    public LocalAncientHeroLuckyBoxDefinition? FindLuckyBox(uint template,ushort characterId)
        =>_definitions.TryGetValue(template,out var definition)?ApplyHotOverride(definition,characterId):null;
    public IEnumerable<LocalItemTemplate> Templates=>_templates.Values;
    public IReadOnlyDictionary<uint,string> Unavailable=>_unavailable;

    public int Prepare(IEnumerable<uint> roots)
    {
        lock(_gate)
        {
            var definitions=_definitions.ToBuilder();var templates=_templates.ToBuilder();var unavailable=_unavailable.ToBuilder();
            foreach(uint id in roots.Distinct())
            {
                if(_prepared.Contains(id))continue;
                string? path=_resources.TryResolve("stackable",id);if(path is null)continue;
                string text=_resources.Text(path);var sourceScript=new GiftResourceScript(text);
                if(!sourceScript.Fields.Any(field=>field.Name=="stackable type"&&field.Value=="`[lucky box]` 1"))continue;
                if(_prepared.Count>=4096)throw new InvalidDataException("Lucky-box source snapshot exceeds its bounded catalog");
                _prepared.Add(id);
                try
                {
                    if(sourceScript.Section("stackable type")!="`[lucky box]` 1"||sourceScript.Section("action type")!="`[ancient hero lucky box]`")continue;
                    if(sourceScript.Section("action usable place") is not ("`[seria room]` `[dont use assult]`" or "`[seria room]`"))
                        throw new InvalidDataException("Lucky-box source requires an unverified place policy");
                    var source=LocalPvfGiftItemTemplates.Parse(id,false,text,_resources.Hash(path));
                    var pending=new Dictionary<uint,LocalItemTemplate>{{id,source}};
                    LocalItemTemplate Reward(uint rewardId)
                    {
                        if(pending.TryGetValue(rewardId,out var existing))return existing;
                        string rewardPath=_resources.Resolve("stackable",rewardId);
                        try{return pending[rewardId]=LocalPvfGiftItemTemplates.Parse(rewardId,false,_resources.Text(rewardPath),_resources.Hash(rewardPath));}
                        catch(InvalidDataException ex){throw new InvalidDataException($"Lucky-box reward {rewardId} is incomplete: {ex.Message}",ex);}
                    }
                    var definition=Parse(source,_resources.Text(ConfigurationPath),_resources.Hash(ConfigurationPath),Reward);
                    definitions.Add(id,definition);foreach(var pair in pending)templates[pair.Key]=pair.Value;
                }
                catch(Exception ex) when(ex is InvalidDataException or OverflowException){unavailable[id]=ex.Message;}
            }
            _definitions=definitions.ToImmutable();_templates=templates.ToImmutable();_unavailable=unavailable.ToImmutable();return _definitions.Count;
        }
    }

    internal static LocalAncientHeroLuckyBoxDefinition Parse(LocalItemTemplate source,string text,string hash,Func<uint,LocalItemTemplate> resolve)
    {
        var script=new GiftResourceScript(text);var fields=script.Fields;
        var allowed=new HashSet<string>(StringComparer.Ordinal){"lucky box type random","lucky box result grade random","result item group","result grade","item list",
            "treasure gage info","treasure gage max","multi open bonus multiply count","limited item random","new limited item info","new limited item info end date",
            "new limited item URL","old limited item info","box ani path","box open ani path","mini box ani path","box item ani path","mini box item ani path","back shine ani path"};
        foreach(var field in fields)
            if(!allowed.Contains(field.Name.TrimStart('/')))throw new InvalidDataException("Lucky-box configuration has an unverified field: "+field.Name);
        string Block(string name)
        {
            var positions=fields.Select((field,i)=>(field,i)).Where(x=>x.field.Name==name).ToArray();
            if(positions.Length!=1)throw new InvalidDataException("Lucky-box requires one complete block: "+name);
            int at=positions[0].i;
            if(at+1>=fields.Count||fields[at+1].Name!="/"+name||fields[at+1].Value.Length!=0)
                throw new InvalidDataException("Lucky-box block is not closed: "+name);
            return fields[at].Value;
        }
        var types=Pairs(Block("lucky box type random"),Type);
        RequireFour(types.Select(x=>x.Value));RequirePositiveTotal(types.Select(x=>x.Weight));
        var grades=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalLuckyBoxWeight>>();
        var gradeTokens=Tokens(Block("lucky box result grade random"));
        if(gradeTokens.Length!=48)throw new InvalidDataException("Lucky-box requires every type/grade weight, including zero weights");
        var gradeRows=new Dictionary<byte,List<LocalLuckyBoxWeight>>();
        for(int i=0;i<gradeTokens.Length;i+=3)
        {
            byte type=Type(gradeTokens[i]);if(!gradeRows.TryGetValue(type,out var rows))gradeRows[type]=rows=[];
            rows.Add(new(Grade(gradeTokens[i+1]),Number(gradeTokens[i+2])));
        }
        RequireFour(gradeRows.Keys);
        foreach(var pair in gradeRows){RequireFour(pair.Value.Select(x=>x.Value));RequirePositiveTotal(pair.Value.Select(x=>x.Weight));grades[pair.Key]=pair.Value.ToImmutableArray();}
        var rewards=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalLuckyBoxReward>>();
        foreach(string marker in new[]{"result item group","result grade","item list","/item list","/result item group"})
            if(fields.Count(x=>x.Name==marker)!=4)throw new InvalidDataException("Lucky-box requires four complete reward groups without orphan fields");
        for(int at=0;at<fields.Count;at++)
        {
            if(fields[at].Name!="result item group")continue;
            if(at+4>=fields.Count||fields[at].Value.Length!=0||fields[at+1].Name!="result grade"||fields[at+2].Name!="item list"
                ||fields[at+3].Name!="/item list"||fields[at+3].Value.Length!=0||fields[at+4].Name!="/result item group"||fields[at+4].Value.Length!=0)
                throw new InvalidDataException("Lucky-box result group is incomplete");
            byte grade=Grade(fields[at+1].Value);
            if(rewards.ContainsKey(grade))throw new InvalidDataException("Lucky-box result grade is duplicated");
            rewards[grade]=RewardPool(fields[at+2].Value,resolve);at+=4;
        }
        RequireFour(rewards.Keys);
        var gauge=Pairs(Block("treasure gage info"),Grade);RequireFour(gauge.Select(x=>x.Value));
        uint maximum=Number(script.Section("treasure gage max")),multiplier=Number(script.Section("multi open bonus multiply count"));
        if(maximum is 0 or >int.MaxValue||multiplier is 0 or >int.MaxValue||gauge.Any(x=>x.Weight>maximum))
            throw new InvalidDataException("Lucky-box gauge or selected-box multiplier is invalid");
        return new(source,hash,types,grades.ToImmutable(),rewards.ToImmutable(),gauge.ToImmutableDictionary(x=>x.Value,x=>x.Weight),maximum,multiplier,
            RewardPool(Block("limited item random"),resolve));
    }

    private static ImmutableArray<LocalLuckyBoxReward> RewardPool(string value,Func<uint,LocalItemTemplate> resolve)
    {
        uint[] numbers=GiftResourceScript.Integers(value);
        if(numbers.Length%4!=0||numbers.Length>16384)throw new InvalidDataException("Lucky-box reward tuple is incomplete or exceeds its bound");
        var result=ImmutableArray.CreateBuilder<LocalLuckyBoxReward>();
        for(int i=0;i<numbers.Length;i+=4)
        {
            uint id=numbers[i],count=numbers[i+1],weight=numbers[i+2],flag=numbers[i+3];
            if(id is 0 or uint.MaxValue||count is 0 or >int.MaxValue||flag>1)throw new InvalidDataException("Lucky-box reward identity, quantity or flag is invalid");
            var template=resolve(id);
            if(template.TemplateId!=id||!LocalItemRules.ValidTemplate(template))throw new InvalidDataException("Lucky-box complete reward template is invalid");
            result.Add(new(template,count,weight,flag));
        }
        RequirePositiveTotal(result.Select(x=>x.Weight));return result.ToImmutable();
    }
    private static ImmutableArray<LocalLuckyBoxWeight> Pairs(string value,Func<string,byte> kind)
    {
        string[] tokens=Tokens(value);if(tokens.Length%2!=0)throw new InvalidDataException("Lucky-box weighted labels are incomplete");
        var result=ImmutableArray.CreateBuilder<LocalLuckyBoxWeight>();
        for(int i=0;i<tokens.Length;i+=2)result.Add(new(kind(tokens[i]),Number(tokens[i+1])));
        return result.ToImmutable();
    }
    private static string[] Tokens(string value)
    {
        var matches=Regex.Matches(value,@"`[^`]*`|\d+",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(Regex.Replace(value,@"`[^`]*`|\d+","",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Trim().Length!=0)
            throw new InvalidDataException("Lucky-box tokens contain unsupported syntax");
        return matches.Select(x=>x.Value).ToArray();
    }
    private static byte Type(string value)=>value switch {"`rare`"=>1,"`unique`"=>2,"`epic`"=>3,"`mythology`"=>4,_=>throw new InvalidDataException("Unknown lucky-box type: "+value)};
    private static byte Grade(string value)=>value switch {"`grade b`"=>1,"`grade a`"=>2,"`grade s`"=>3,"`grade ss`"=>4,_=>throw new InvalidDataException("Unknown lucky-box grade: "+value)};
    private static uint Number(string value)=>uint.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out uint number)?number:throw new InvalidDataException("Lucky-box integer is invalid");
    private static void RequireFour(IEnumerable<byte> values)
    {if(!values.Order().SequenceEqual(new byte[]{1,2,3,4}))throw new InvalidDataException("Lucky-box requires each of its four native types or grades exactly once");}
    private static void RequirePositiveTotal(IEnumerable<uint> weights)
    {ulong total=weights.Aggregate(0UL,(sum,weight)=>checked(sum+weight));if(total is 0 or >int.MaxValue)throw new InvalidDataException("Lucky-box weight total is invalid");}
    private readonly ConcurrentDictionary<uint,LocalItemTemplate> _lateTemplates=new();

    public LocalItemTemplate? FindRewardTemplate(uint id)
    {
        if(_templates.TryGetValue(id,out var ready))return ready;
        if(_lateTemplates.TryGetValue(id,out var late))return late;
        try
        {
            string? path=_resources.TryResolve("stackable",id);
            if(path is null)return null;
            var parsed=LocalPvfGiftItemTemplates.Parse(id,false,_resources.Text(path),_resources.Hash(path));
            if(parsed.TemplateId!=id||!LocalItemRules.ValidTemplate(parsed))return null;
            return _lateTemplates.GetOrAdd(id,parsed);
        }
        catch(Exception error) when(error is InvalidDataException or IOException){return null;}
    }

    private LocalAncientHeroLuckyBoxDefinition ApplyHotOverride(LocalAncientHeroLuckyBoxDefinition definition,ushort characterId)
    {
        var hot=LocalHotUpdateOverrides.LuckyBox(definition.Source.TemplateId,characterId);
        if(hot is null||hot.Pools.IsEmpty)return definition;
        var rewards=definition.Rewards.ToBuilder();
        var limited=definition.LimitedRewards;
        foreach(var pair in hot.Pools)
        {
            if(pair.Key is < 1 or > LocalHotUpdateRules.LuckyBoxPoolCount)continue;
            var entries=pair.Value;
            if(entries.IsDefaultOrEmpty)continue;
            ulong total=0;
            foreach(var entry in entries)
            {
                if(entry.Weight>100_000||entry.Count is 0 or >1_000_000)
                    throw new InvalidDataException($"圣者遗物箱奖励覆盖 #{entry.ItemId} 的权重或数量超出范围");
                total+=entry.Weight;
            }
            if(total!=100_000)
                throw new InvalidDataException("圣者遗物箱奖池内道具概率合计须为 100000（100%）。");
            uint[]? scaled=null;
            if(pair.Key==5)
            {
                uint limitedTotal=hot.LimitedWeight is >=1 and <=100_000?hot.LimitedWeight
                    :checked((uint)Math.Clamp(definition.LimitedRewards.Sum(x=>(long)x.Weight),1,100_000));
                scaled=LocalHotUpdateRules.ScaleWeights(entries.Select(entry=>(long)entry.Weight).ToArray(),limitedTotal);
            }
            var rows=ImmutableArray.CreateBuilder<LocalLuckyBoxReward>();
            for(int index=0;index<entries.Length;index++)
            {
                var entry=entries[index];
                var template=FindRewardTemplate(entry.ItemId)
                    ??throw new InvalidDataException($"圣者遗物箱奖励覆盖 #{entry.ItemId} 的物品模板不可用");
                if(entry.ItemId==definition.Source.TemplateId||template.Kind!=LocalItemKind.Stackable||!LocalItemRules.ValidTemplate(template))
                    throw new InvalidDataException($"圣者遗物箱奖励覆盖 #{entry.ItemId} 不能作为奖励道具");
                uint flag=0;
                if(pair.Key<=4&&definition.Rewards.TryGetValue((byte)pair.Key,out var original))
                {
                    var same=original.FirstOrDefault(x=>x.Template.TemplateId==entry.ItemId&&x.Count==entry.Count);
                    if(same is not null)flag=same.Flag;
                }
                else if(pair.Key==5)
                {
                    var same=definition.LimitedRewards.FirstOrDefault(x=>x.Template.TemplateId==entry.ItemId&&x.Count==entry.Count);
                    if(same is not null)flag=same.Flag;
                }
                rows.Add(new(template,entry.Count,scaled is null?entry.Weight:scaled[index],flag));
            }
            if(pair.Key<=4)rewards[(byte)pair.Key]=rows.ToImmutable();
            else limited=rows.ToImmutable();
        }
        var grades=definition.Grades;
        if(!hot.GradeWeights.IsDefaultOrEmpty)
        {
            if(hot.GradeWeights.Length!=4||hot.GradeWeights.Sum(x=>(long)x)!=100_000
                ||(long)hot.GradeWeights[1]+hot.GradeWeights[2]+hot.GradeWeights[3]<=0)
                throw new InvalidDataException("圣者遗物箱奖池概率配置无效（B/A/S/SS 须合计 100%，且 A/S/SS 合计须大于 0%）。");
            var built=ImmutableDictionary.CreateBuilder<byte,ImmutableArray<LocalLuckyBoxWeight>>();
            foreach(byte type in new byte[]{1,2,3,4})
                built[type]=ImmutableArray.Create(
                    new LocalLuckyBoxWeight(1,hot.GradeWeights[0]),
                    new LocalLuckyBoxWeight(2,hot.GradeWeights[1]),
                    new LocalLuckyBoxWeight(3,hot.GradeWeights[2]),
                    new LocalLuckyBoxWeight(4,hot.GradeWeights[3]));
            grades=built.ToImmutable();
        }
        return definition with {Rewards=rewards.ToImmutable(),LimitedRewards=limited,Grades=grades};
    }

}
