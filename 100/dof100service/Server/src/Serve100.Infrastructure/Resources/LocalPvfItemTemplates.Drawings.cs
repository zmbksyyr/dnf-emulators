using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed record LocalDrawingCatalogRow(uint Paper,string Status,uint Product=0,string Detail="");

public sealed partial class LocalPvfItemTemplates
{
    private ImmutableDictionary<uint,LocalDrawingRecipe> _drawings=ImmutableDictionary<uint,LocalDrawingRecipe>.Empty;
    private ImmutableDictionary<uint,LocalDrawingNoticeRule> _drawingNotices=ImmutableDictionary<uint,LocalDrawingNoticeRule>.Empty;
    private ImmutableDictionary<uint,string> _rejections=ImmutableDictionary<uint,string>.Empty;
    public string? DrawingRejection(uint paper)=>_rejections.GetValueOrDefault(paper);
    public IReadOnlyList<LocalDrawingCatalogRow> DrawingCatalog {get;private set;}=[];
    public LocalDrawingRecipe? DrawingRecipe(uint paper)=>_drawings.GetValueOrDefault(paper);
    public LocalDrawingNoticeRule? DrawingNotice(uint paper)=>_drawingNotices.GetValueOrDefault(paper);

    internal static LocalDrawingNoticeRule? ParseDrawingNotice(GiftResourceScript source,GiftResourceScript parameters)
    {
        if(source.Section("stackable type")!="`[recipe]` 1"
            ||GiftResourceScript.Integers(source.Section("output item"),true) is not [var product,1u])return null;
        return Notice(source,parameters,product);
    }

    private static LocalDrawingNoticeRule Notice(GiftResourceScript source,GiftResourceScript parameters,uint product)
    {
        byte? threshold=byte.TryParse(parameters.Section("notice legacy with upgrade"),out byte level)?level:null;
        bool broadcast=int.TryParse(source.Section("broadcast type"),out int type)&&type!=0;
        return new(product,threshold,broadcast);
    }

    private static ImmutableArray<(uint Id,uint Count)> ItemPairs(uint[] numbers,bool gold=false,bool skipZero=false)
    {
        if(numbers.Length%2!=0)throw new InvalidDataException("Unpaired item/count");
        var pairs=ImmutableArray.CreateBuilder<(uint,uint)>(numbers.Length/2);
        for(int i=0;i<numbers.Length;i+=2)
        {
            if(skipZero&&numbers[i+1]==0)continue;
            if(numbers[i]==0&&!gold||numbers[i+1]==0)throw new InvalidDataException("Invalid item/count");
            pairs.Add((numbers[i],numbers[i+1]));
        }
        return pairs.ToImmutable();
    }

    internal static LocalDrawingSkillRules ReadDrawingSkill(GiftResourceScript table)
    {
        var limits=ItemPairs(GiftResourceScript.Integers(table.Section("itemmaking exp limit")),true)
            .Select(p=>(Experience:checked((int)p.Id),Level:checked((int)p.Count))).ToImmutableArray();
        if(limits[0].Experience!=0||limits.Zip(limits.Skip(1)).Any(p=>p.First.Experience>=p.Second.Experience||p.First.Level>p.Second.Level)
            ||GiftResourceScript.Integers(table.Section("itemmaking exp")) is not [>0 and var xp,..]
            ||GiftResourceScript.Integers(table.Section("itemmaking level limit")) is not [>0 and var gap])
            throw new InvalidDataException("Invalid item making skill progression");
        return new(limits,checked((int)xp),checked((int)gap));
    }

    // C25 消耗背包里的设计图。商店 [need material]、副职业学图和解放券各有独立的入口。
    internal static LocalDrawingRecipe ParseDrawing(uint paper,GiftResourceScript script,LocalDrawingSkillRules skill,
        ImmutableArray<(int Level,int Weight)> remodel)
    {
        uint[] inputs,outputs;
        if(script.Has("input item"))
        {
            inputs=GiftResourceScript.Integers(script.Section("input item"));
            outputs=GiftResourceScript.Integers(script.Section("output item"));
        }
        else
        {
            // 旧图纸的 [int data] 按材料、成品、技能三段编码，每段以对数开头。
            var data=GiftResourceScript.Integers(script.Section("int data"));
            if(data.Length<7||data[0]==0||data[0]*2L+5!=data.Length||data[^4]!=1||data[^1]!=0)
                throw new InvalidDataException("Invalid packed recipe or skill requirement");
            inputs=data[1..^4];outputs=data[^3..^1];
        }
        if(outputs is not [>0 and var product,>0 and var count])throw new InvalidDataException("Invalid product");
        var costs=ItemPairs(inputs,true,skipZero:true);
        if(costs.IsEmpty)throw new InvalidDataException("No payable ingredients");
        var failure=ItemPairs(GiftResourceScript.Integers(script.Section("fail output"),true));
        uint source=0;
        if(script.Has("maintain ability"))
        {
            if(script.Section("maintain ability")!="`normal`"||costs[0].Count!=1||costs[0].Id==0||count!=1)
                throw new InvalidDataException("Invalid inheritance source");
            source=costs[0].Id;
            costs=costs.RemoveAt(0);
        }
        if(paper==product||source==product||source==paper||costs.Any(c=>c.Id==paper||source!=0&&c.Id==source))
            throw new InvalidDataException("Conflicting paper, donor or product");
        byte minimum=script.Has("minimum level")?byte.Parse(script.Section("minimum level")):(byte)1;
        var jobs=script.JobMask("usable job");
        uint rate=script.Has("success rate")?uint.Parse(script.Section("success rate")):10000;
        if(jobs==0||minimum==0||rate>10000)throw new InvalidDataException("Invalid job, level or rate");
        string profession="";
        int level=0;
        if(script.Has("minimum itemmaking level"))
        {
            var field=script.Section("minimum itemmaking level");
            int end=field.LastIndexOf('`');
            if(end<=1||field[0]!='`'||!int.TryParse(field[(end+1)..],out level)||level<1||level>skill.Limits.Length)
                throw new InvalidDataException("Invalid skill requirement");
            profession=field[1..end];
        }
        bool random=script.Section("remodel random")=="1";
        return new(paper,source,product,costs)
        {
            ProductCount=count,SuccessRate=rate,Failure=failure,MinimumLevel=minimum,JobMask=jobs,
            Profession=profession,MakingLevel=level,SkillRules=level==0?null:skill,
            RetainSockets=script.Has("maintain socket stat"),RemodelRandom=random,RemodelWeights=random?remodel:[]
        };
    }

    private static IEnumerable<uint> DrawingDependencies(LocalDrawingRecipe recipe)
    {
        yield return recipe.Paper;
        yield return recipe.Product;
        if(recipe.Source!=0)yield return recipe.Source;
        foreach(var item in recipe.Materials)if(item.Id!=0)yield return item.Id;
        foreach(var item in recipe.Failure)yield return item.Id;
    }

    public void PrepareDrawings()
    {
        var skillTable=new GiftResourceScript(_resources.Text("etc/itemmakingskill.etc"));
        var skill=ReadDrawingSkill(skillTable);
        var remodel=ItemPairs(GiftResourceScript.Integers(skillTable.Section("upgrade with compound remodel")),true)
            .Select(p=>(checked((int)p.Id),checked((int)p.Count))).ToImmutableArray();
        var parameters=new GiftResourceScript(_resources.OptionalText("etc/(r)serverparameter.etc")??"");
        var candidates=new List<(LocalDrawingRecipe Recipe,LocalDrawingNoticeRule Notice)>();
        var report=new List<LocalDrawingCatalogRow>();
        var equipment=_resources.Index("equipment");
        var stackable=_resources.Index("stackable");
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var ((key,_),text) in _resources.NativeStackables().Where(row=>row.Key is >0 and <=uint.MaxValue)
            .Ahead(row=>_resources.OptionalText(row.Value) is {} found&&found.Contains("`[recipe]`",StringComparison.Ordinal)?found:null))
        {
            if(text is null)continue;
            uint paper=(uint)key;
            try
            {
                var script=new GiftResourceScript(text);
                string kind=script.Section("stackable type");
                if(!kind.StartsWith("`[recipe]` ",StringComparison.Ordinal))continue;
                if(script.Tags("impossible contents").Contains("enable")){report.Add(new(paper,"disabled"));continue;}
                if(script.Section("need skill").Length>0||script.Section("string data")=="`[enchant]`"||script.Has("expertjob only"))
                {
                    report.Add(new(paper,"profession",Detail:script.Section("need skill")));
                    continue;
                }
                if(script.Has("expiration date"))
                {
                    long deadline=Deadline(script.Section("expiration date"))??throw new InvalidDataException("Invalid expiry");
                    if(deadline<=now){report.Add(new(paper,"expired"));continue;}
                }
                if(kind is not ("`[recipe]` 0" or "`[recipe]` 1" or "`[recipe]` 2" or "`[recipe]` 5"))
                    throw new InvalidDataException("Unsupported recipe type");
                if(script.Has("maintain ability")&&GiftResourceScript.Integers(script.Section("input item"),true) is [var first,..]
                    &&!equipment.ContainsKey(first))
                {
                    report.Add(new(paper,"no-donor",Detail:first.ToString()));
                    continue;
                }
                var recipe=ParseDrawing(paper,script,skill,remodel);
                uint missing=DrawingDependencies(recipe).FirstOrDefault(id=>!equipment.ContainsKey(id)&&!stackable.ContainsKey(id));
                if(missing!=0){report.Add(new(paper,"missing",recipe.Product,missing.ToString()));continue;}
                candidates.Add((recipe,Notice(script,parameters,recipe.Product)));
            }
            catch(Exception e) when(e is InvalidDataException or FormatException or OverflowException)
            {report.Add(new(paper,"invalid",Detail:e.Message));}
        }

        // 批量预热真实实例，事务中不读 PVF。特殊装备缺少独立实例工厂时只隔离引用它的配方。
        var ids=candidates.SelectMany(row=>DrawingDependencies(row.Recipe)).Distinct().ToArray();
        Prepare(ids);
        var additional=new List<LocalItemTemplate>();
        foreach(uint id in ids)
        {
            if(Get(id) is not null)continue;
            try
            {
                bool gear=equipment.TryGetValue(id,out var path);
                path??=stackable[id];
                var text=_resources.Text(path);
                var tokens=HasQualificationField(text)?_resources.WeaponRequirementTokens(path):null;
                if(ParseGm(id,gear,text,_resources.Hash(path),tokens) is {} template&&LocalItemRules.ValidTemplate(template))
                    additional.Add(template);
            }
            catch(InvalidDataException){/* 依赖不可用的图纸在下方逐行登记。 */}
        }
        RegisterGiftTemplates(additional);
        var drawings=ImmutableDictionary.CreateBuilder<uint,LocalDrawingRecipe>();
        var notices=ImmutableDictionary.CreateBuilder<uint,LocalDrawingNoticeRule>();
        foreach(var (recipe,notice) in candidates)
        {
            uint missing=DrawingDependencies(recipe).FirstOrDefault(id=>Get(id) is null);
            var result=Get(recipe.Product);
            if(missing!=0||Get(recipe.Paper) is not {Kind:LocalItemKind.Stackable}||result is null||LocalItemRules.GrantLocation(result)!=0)
            {report.Add(new(recipe.Paper,"unavailable",recipe.Product,missing.ToString()));continue;}
            // 单件装备只有一个独立的品级和属性核心。不可将异常的堆叠数量解释成多份装备。
            if(result.Kind!=LocalItemKind.Stackable&&recipe.ProductCount!=1)
            {report.Add(new(recipe.Paper,"equipment-count",recipe.Product,recipe.ProductCount.ToString()));continue;}
            if(recipe.Source!=0&&(Get(recipe.Source) is not {} original||original.Kind==LocalItemKind.Stackable
                ||original.Kind!=result.Kind||original.WornSlot!=result.WornSlot||original.MaximumDurability!=result.MaximumDurability))
            {report.Add(new(recipe.Paper,"incompatible",recipe.Product,recipe.Source.ToString()));continue;}
            drawings.Add(recipe.Paper,recipe);
            if(recipe.ProductCount==1&&result.Kind!=LocalItemKind.Stackable)notices.Add(recipe.Paper,notice);
            report.Add(new(recipe.Paper,recipe.Source==0?"ordinary":"inherit",recipe.Product));
        }
        _drawings=drawings.ToImmutable();
        _drawingNotices=notices.ToImmutable();
        _rejections=report.Where(r=>!drawings.ContainsKey(r.Paper)).ToImmutableDictionary(r=>r.Paper,r=>r.Status switch
        {
            "disabled"=>"当前版本未开放这张设计图。",
            "expired"=>"这张活动设计图已过期。",
            "profession"=>"该配方有技能或副职业要求，不能在背包直接制作。",
            "no-donor"=>"设计图没有指定可继承的原装备。",
            "equipment-count"=>"设计图中的装备产出数量异常。",
            "missing"=>"本版缺少设计图依赖的物品 "+r.Detail+"。",
            "unavailable"=>"这张设计图需要特殊物品栏，普通制作无法处理。",
            "incompatible"=>"图纸的原装备与成品部位或类型不匹配。",
            _=>"本版无法读取这张设计图的配方。"
        });
        DrawingCatalog=report.OrderBy(r=>r.Paper).ToImmutableArray();
    }
}
