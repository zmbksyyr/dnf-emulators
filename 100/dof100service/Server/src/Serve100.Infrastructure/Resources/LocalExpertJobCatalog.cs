using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>list/expertjob.lst、character/expertjob/*.exj 与配方、提取器、卡片道具脚本。规则表首次使用时读取，道具按需读取。</summary>
public sealed class LocalExpertJobCatalog:ILocalExpertJobCatalog
{
    private static readonly string[] Professions=["enchanter","alchemist","disjointer","doll_controller"];
    // 副职业对应的技能即 [need skill] 的首个数字。
    private static readonly ImmutableDictionary<int,byte> SkillJobs=LocalExpertJobRules.Routes.ToImmutableDictionary(x=>(int)x.Skill,x=>x.Job);
    private readonly CommerceResourceTexts _resources;
    private readonly Lazy<ImmutableArray<LocalExpertJobTable>> _tables;
    private readonly ConcurrentDictionary<uint,LocalExpertFormula?> _formulas=new();
    private readonly ConcurrentDictionary<uint,LocalExpertTool?> _tools=new();
    private readonly ConcurrentDictionary<uint,int?> _cards=new();
    private readonly ConcurrentDictionary<uint,LocalExpertEquipment> _equipment=new();

    public LocalExpertJobCatalog(PvfResourceProvider resources)
    {
        _resources=new(resources);
        _tables=new(()=>Enumerable.Range(1,4).Select(id=>Parse((byte)id)).ToImmutableArray());
    }
    public LocalExpertJobTable Table(byte job)=>_tables.Value[job-1];

    private string? Item(uint id)
    {
        lock(_resources)return _resources.TryResolve("stackable",id) is {} path?_resources.OptionalText(path):null;
    }
    private static int[] Ints(string text)
    {
        var values=CommerceResourceTexts.Numbers(text);
        if(values.Any(x=>x!=Math.Truncate(x)||x is <int.MinValue or >int.MaxValue))throw new InvalidDataException("Expert job table requires integers");
        return values.Select(x=>(int)x).ToArray();
    }
    private static T[][] Rows<T>(T[] values,int width,string name)
        =>values.Length%width==0?values.Chunk(width).ToArray():throw new InvalidDataException("Unexpected expert job table shape: "+name);

    private LocalExpertJobTable Parse(byte job)
    {
        string text;
        lock(_resources)text=_resources.Text("character/expertjob/"+Professions[job-1]+".exj");
        // 附魔师脚本把同一张维修表写了两遍，内容必须一致。
        string Block(string name)
        {
            var found=Regex.Matches(text,@"(?ms)^\["+Regex.Escape(name)+@"\][ \t]*\n(.*?)^\[/"+Regex.Escape(name)+@"\]").Select(x=>x.Groups[1].Value.Trim()).Distinct().ToArray();
            return found.Length<=1?found.FirstOrDefault(""):throw new InvalidDataException("Ambiguous expert job table: "+name);
        }
        double[][] Table(string name,int width)=>Rows(CommerceResourceTexts.Numbers(Block(name)),width,name);
        int[][] Whole(string name,int width)=>Rows(Ints(Block(name)),width,name);
        var quests=Ints(Block("connect quest list"));
        if(!quests.Select(x=>(ushort)x).SequenceEqual(LocalExpertJobRules.Routes[job-1].Quests))throw new InvalidDataException("Expert job quest route differs from PVF");
        var titles=Regex.Matches(Block("expertness exp"),@"(\d+)\s+\d+\s+`[^`]*`").Select(x=>int.Parse(x.Groups[1].Value,CultureInfo.InvariantCulture)).ToImmutableArray();
        if(titles.Length!=LocalExpertJobRules.MaximumRank)throw new InvalidDataException("Expert job experience table is incomplete");
        ImmutableArray<LocalExpertBonus> Bonus(string name)=>Table(name,6).Select(x=>new LocalExpertBonus((int)x[0],(int)x[1],(int)x[2],(uint)x[3],(int)x[4],x[5])).ToImmutableArray();
        var table=new LocalExpertJobTable(job)
        {
            Thresholds=titles,GiveUpCosts=Ints(Block("giveup cost")).Select(x=>(uint)x).ToImmutableArray(),
            AutoRecipes=Whole("auto learn recipe",2).Select(x=>(x[0],(uint)x[1])).ToImmutableArray(),
            Machines=Whole("endurance repair cost",2).Select(x=>((uint)x[0],x[1])).ToImmutableArray(),
            UpgradeCosts=Whole("upgrade cost",2).Select(x=>(uint)x[1]).ToImmutableArray(),
            InitialEndurance=(int)CommerceResourceTexts.Number(text,"endurance initial value",0),
            BaseConstant=(int)CommerceResourceTexts.Number(text,"base const",150),
            BonusDivisor=(int)CommerceResourceTexts.Number(text,"additional const",0),
            ToolExperience=Whole("extract exp",3).ToImmutableDictionary(x=>(uint)x[0],x=>(x[1],x[2])),
            ProductExperience=Whole("product exp",3).ToImmutableDictionary(x=>(uint)x[0],x=>(x[1],x[2])),
            CompoundRates=Whole("compound rate",4).ToImmutableDictionary(x=>x[0],x=>(x[1],x[2],x[3])),
            // 提取器：道具 品级 分类 产物 系数 附加组 大成功组 大成功率；分解机首列为机器等级-1。分类 0 是普通装备。
            Extraction=Table("extraction result",8).Where(x=>x[2]==0).ToImmutableDictionary(x=>((uint)x[0],(int)x[1]),x=>new LocalExpertExtract((uint)x[3],x[4],(int)x[5],(int)x[6],x[7])),
            Disassembly=Table("disjoint result",8).Where(x=>x[2]==0).ToImmutableDictionary(x=>((int)x[0],(int)x[1]),x=>new LocalExpertExtract((uint)x[3],x[4],(int)x[5],(int)x[6],x[7])),
            GiveUpItems=Ints(Block("giveup delete item")).Select(x=>(uint)x).ToImmutableArray(),
            StallCharge=(uint)CommerceResourceTexts.Number(text,"limit store charge",10000),
            Bonuses=Bonus("additional result"),BigWins=Bonus("big win result"),
            CardRates=Whole("monstercard exp",10).ToImmutableDictionary(x=>x[0],x=>(x[1..8].ToImmutableArray(),x[8],x[9]))
        };
        if(Ints(CommerceResourceTexts.Section(text,"gain exp")) is [var low,var high])table=table with {DisassemblyExperience=(low,high)};
        if(CommerceResourceTexts.Numbers(CommerceResourceTexts.Section(text,"disjoint self service")) is [var rate,var item,var count])
            table=table with {SelfServicePart=(rate,(uint)item,(uint)count)};
        if(job!=1)return table;
        if(Ints(Block("enchanter extraction result item")) is not [>0 and var material,>0 and var divisor]
            ||table.Extraction.Values.Any(x=>x.Product!=material))
            throw new InvalidDataException("Invalid enchanter extraction product or divisor");
        table=table with {BaseConstant=divisor};
        // 每段：品级、卷轴、所需等级、卡片与宝珠对照；段落顺序即成功率列顺序。
        var cards=ImmutableArray.CreateBuilder<(uint,int,int)>();
        var beads=ImmutableDictionary.CreateBuilder<uint,uint>();
        foreach(Match row in Regex.Matches(Block("rarity recipe"),
            @"\[rarity\]\s*(\d+)\s*\[recipe\]\s*(\d+)\s*\[expert job level\]\s*(\d+)\s*\[base result\]([\d\s]*)\[/base result\]"))
        {
            cards.Add((uint.Parse(row.Groups[2].Value,CultureInfo.InvariantCulture),int.Parse(row.Groups[3].Value,CultureInfo.InvariantCulture),
                int.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture)));
            foreach(var pair in Rows(Ints(row.Groups[4].Value),2,"base result"))beads.TryAdd((uint)pair[0],(uint)pair[1]);
        }
        if(cards.Count==0||cards.Count>table.CardRates[1].Rates.Length)throw new InvalidDataException("Enchanter card recipe table is incomplete");
        return table with {CardRecipes=cards.ToImmutable(),CardBeads=beads.ToImmutable()};
    }

    public LocalExpertFormula? Formula(uint recipe)=>_formulas.GetOrAdd(recipe,id=>
    {
        if(Item(id) is not {} text||!CommerceResourceTexts.Section(text,"stackable type").Contains("[recipe]",StringComparison.Ordinal)
            ||CommerceResourceTexts.Block(text,"impossible contents").Length>0)return null;
        bool enchant=CommerceResourceTexts.Block(text,"string data").Contains("[enchant]",StringComparison.Ordinal);
        var skill=Ints(CommerceResourceTexts.Block(text,"need skill"));
        var inputs=Ints(CommerceResourceTexts.Block(text,"input item"));
        var outputs=Ints(CommerceResourceTexts.Block(text,"output item"));
        if(skill.Length==0)
        {
            // 旧活动卷轴把同样内容压进 [int data]：材料数、材料对、产物数、产物对、技能数、技能与等级。
            var packed=Ints(CommerceResourceTexts.Block(text,"int data"));
            int at=0;
            int[]? Pairs()
            {
                if(at>=packed.Length||packed[at] is <1 or >32||at+1+packed[at]*2>packed.Length)return null;
                var pairs=packed[(at+1)..(at+1+packed[at]*2)];at+=1+pairs.Length;return pairs;
            }
            if(Pairs() is not {} materials||Pairs() is not {} products||Pairs() is not {} needs)return null;
            (inputs,outputs,skill)=(materials,products,needs);
        }
        if(skill.Length<2||!SkillJobs.TryGetValue(skill[0],out byte job)||inputs.Length%2!=0||inputs.Length==0||outputs.Length is not (0 or 2)
            ||inputs.Concat(outputs).Any(x=>x<=0))return null;
        var crystal=Ints(CommerceResourceTexts.Block(text,"bead item"));
        if(crystal.Length is not (0 or 2))return null;
        return new(id,job,skill[1],enchant,inputs.Chunk(2).Select(x=>new LocalQuestItemRequirement((uint)x[0],(uint)x[1])).ToImmutableArray(),
            outputs.Length==0?0:(uint)outputs[0],outputs.Length==0?0:(uint)outputs[1],crystal.Length==0?0:(uint)crystal[0],crystal.Length==0?0:(uint)crystal[1]);
    });

    public LocalExpertTool? Tool(uint item)=>_tools.GetOrAdd(item,id=>
    {
        var table=_tables.Value.SingleOrDefault(x=>x.ToolExperience.ContainsKey(id));
        if(table is null||Item(id) is not {} text)return null;
        var script=new GiftResourceScript(text);
        string job=Professions[table.Job-1];
        if(script.Section("stackable type")!="`[unlimited town and dungeon]` 0"||script.Section("stack limit")!="1"
            ||script.Tags("expertjob only") is not [var profession]||profession!=job
            ||GiftResourceScript.Numbers(script.Section("expertjob only")) is not [>=1 and <=11 and var rank]
            ||!int.TryParse(script.Section(job+" extraction"),out int grade)||grade is <0 or >5
            ||!int.TryParse(script.Section("minimum level"),out int level)||level<=0)return null;
        return new(table.Job,level,(int)rank);
    });

    public int? CardRarity(uint item)=>_cards.GetOrAdd(item,id=>Item(id) is {} text
        &&CommerceResourceTexts.Section(text,"stackable type").Trim()=="`[material expert job]` 1"
        ?(int)CommerceResourceTexts.Number(text,"rarity",0):null);

    public LocalExpertEquipment Equipment(uint template)=>_equipment.GetOrAdd(template,id=>
    {
        string text,prices,disjoint;
        lock(_resources){text=_resources.Text(_resources.Resolve("equipment",id));prices=_resources.Text("equipment/pricetable.tbl");disjoint=_resources.Text("etc/disjoint.etc");}
        LocalDisassemblyRecipe.RequireDisassemblable(text);
        double value=CommerceResourceTexts.ItemValue(text);
        if(value<=0)throw new InvalidDataException("Expert disassembly item has no value");
        int level=Math.Max(1,(int)CommerceResourceTexts.Number(text,"minimum level",1)),grade=(int)CommerceResourceTexts.Number(text,"grade",0);
        uint rate=CommerceResourceTexts.EquipmentSaleRate(prices);
        return new((int)CommerceResourceTexts.Number(text,"rarity",0),level,CommerceResourceTexts.EquipmentDisassemblyValue(value,rate))
            {Grade=grade>0?grade:level,Souls=LocalDisassemblyRecipe.Souls(id,text,disjoint),Independent=_resources.IndependentReward(id)};
    });
}
