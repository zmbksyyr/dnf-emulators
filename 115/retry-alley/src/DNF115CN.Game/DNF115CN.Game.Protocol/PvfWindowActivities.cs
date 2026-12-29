#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed class PvfWindowActivities
{
    public sealed record Puzzle(int Level,int Id,int Hint,string Symbols,uint[] Materials);
    public sealed record Recipe(int Mode,uint Material,uint Result);
    public sealed record Reward(int Target,uint Item,uint Count);
    public sealed record EpicMission(int Index,int ResetType,string Type,uint[] Conditions,int Goal,uint Reward,uint Count);
    public sealed record RouletteReward(int Index,int Kind,uint Object,uint Count,int Weight);
    public IReadOnlyDictionary<int,EpicMission> EpicMissions { get; }
    public IReadOnlyList<RouletteReward> RouletteRewards { get; }
    public uint RouletteCostItem { get; }
    public uint RouletteCostCount { get; }
    public IReadOnlyDictionary<int,Recipe> Recipes { get; }
    public IReadOnlyDictionary<int,Puzzle[]> Quizzes { get; }
    public IReadOnlyList<int> ChangeCosts { get; }
    public IReadOnlyDictionary<int,Reward> Rewards { get; }
    public IReadOnlySet<uint> Targets { get; }

    public uint IllusionStone { get; }
    public const string StonePath="stackable/490003001/chn_490003573.stk";

    // The event still explicitly names this material. Resolve only its precise
    // secondary-list mapping; an old date is not a reason to drop a dependency.
    public PvfWindowActivities(PvfGameContent live,Cn115ShopInventory shop):this(live.Source)
    {
        if(live.Source.Fingerprint!=Cn115LocalActivityCalendar.Baseline || IllusionStone!=490003573)
            throw new InvalidDataException("Unexpected illusion material source");
        const uint choiceId=490003663;
        var stone=ReadSecondary(IllusionStone,StonePath);
        if(PvfStackableInventoryRules.Read(stone).Type!="[material]" || SqliteAccountMaterialStore.Contains(IllusionStone))
            throw new InvalidDataException("Unexpected illusion material kind");
        var choice=ReadSecondary(choiceId,"stackable/490003001/chn_490003663.stk");
        var selector=new PvfSelectionTable(choice);
        var allowed=Quizzes.Values.SelectMany(rows=>rows).SelectMany(p=>p.Materials).Distinct().Order().ToArray();
        var candidates=selector.Candidates(0,0);
        if(selector.SelectionCount!=1 || selector.Categories.Length!=1 || candidates.Any(c=>c.Count!=1)
            || allowed.Length!=5 || !candidates.Select(c=>c.Item).Order().SequenceEqual(allowed))
            throw new InvalidDataException("Illusion selection is not the five standard materials");
        foreach(var record in new[]{stone,choice})
        {
            uint id=checked((uint)record.Id);
            var registered=shop.Stackable(id) ?? shop.RegisterCurrentPvfStackable(id,record.Path);
            if(registered.Path!=record.Path)throw new InvalidDataException("Illusion material collision");
        }
        PvfContentRecord ReadSecondary(uint id,string expected)
        {
            if(!live.Documents.Index("stackable_expire").TryGetValue(checked((int)id),out var path)
                || live.Documents.Resolve("stackable",path)!=expected || !live.Source.Contains(expected)
                || (shop.Stackable(id) is {} current && current.Path!=expected))
                throw new InvalidDataException("Unexpected illusion dependency");
            var doc=live.Documents.Script(expected);var tokens=doc.GetProperty("tokens");
            return new PvfContentRecord(id,expected,doc.GetProperty("sha256").GetString()!,PvfDocuments.Sections(tokens),tokens);
        }
    }

    public PvfWindowActivities(PvfContentSource source)
    {
        PvfSectionNode Load(string path,params string[] containers) => PvfSectionTree.Build(
            PvfTokens.Sections(source.Read(path),false),new HashSet<string>(containers,StringComparer.OrdinalIgnoreCase));
        static PvfSectionNode Node(PvfSectionNode node,string field)=>node.All(field).Single();
        static int Int(PvfToken token) => token.IsInteger && token.Bits>=0 ? token.Bits : throw new InvalidDataException("Expected nonnegative PVF integer");
        static int Number(PvfSectionNode n) => Int(n.Tokens.Single());
        static uint Item(PvfToken t) => Int(t)>0 ? (uint)t.Bits : throw new InvalidDataException("Missing item");
        var skin=Load("skin/weaponskincontainer.etc","make enchanted skin","recipe","material");
        Recipes=Node(skin,"make enchanted skin").All("recipe").Select(n=>
        {
            var costs=Node(n,"material").Tokens;
            if(costs.Count!=3 || costs[1].Text!="fixed" || Int(costs[2])!=1) throw new InvalidDataException("Unsupported mold cost");
            return new Recipe(Number(n),Item(costs[0]),Item(Node(n,"enchanted result").Tokens.Single()));
        }).ToDictionary(r=>r.Mode);
        var illusion=Load("event/chn_event/chn_request_of_illusion.evt","quiz list","level","quiz");
        var materials=Node(illusion,"material index").Tokens.Chunk(2).ToDictionary(k=>k[1].Text!,k=>Item(k[0]));
        IllusionStone=Item(Node(illusion,"special item index").Tokens.Single());
        if(materials.ContainsValue(IllusionStone)) throw new InvalidDataException("Illusion material overlap");
        ChangeCosts=Node(illusion,"quiz change cost").Tokens.Select(Int).ToArray();
        Quizzes=Node(illusion,"quiz list").All("level").ToDictionary(Number,level=>
        {
            var tokens=Node(level,"quiz").Tokens;
            var rows=new List<Puzzle>();int tier=Number(level);
            for(int i=0;i<tokens.Count;)
            {
                if(i+3>tokens.Count) throw new InvalidDataException("Truncated quiz");
                int id=Int(tokens[i++]),hint=Int(tokens[i++]),count=Int(tokens[i++]);
                if(count!=tier+2 || count>tokens.Count-i) throw new InvalidDataException("Invalid answer size");
                var codes=tokens.Skip(i).Take(count).Select(t=>t.Text!).ToArray();i+=count;
                if(codes.Any(k=>k==null || k.Length!=1 || !materials.ContainsKey(k))) throw new InvalidDataException("Unknown material");
                rows.Add(new Puzzle(tier,id,hint,string.Concat(codes),codes.Select(k=>materials[k]).ToArray()));
            }
            if(rows.Count==0 || rows.Select(q=>q.Id).Distinct().Count()!=rows.Count)throw new InvalidDataException("Invalid quiz rows");
            return rows.ToArray();
        });
        var epic=Load("live/event/chn/2022/1124_epiccollect/epiccollect.etc","mission","epic collect list","epic collect reward");
        EpicMissions=epic.All("mission").Select(n=>
        {
            var reward=Node(n,"reward").Tokens;
            if(reward.Count!=2)throw new InvalidDataException("Epic mission reward arity");
            return new EpicMission(Number(Node(n,"index")),Number(Node(n,"reset type")),
                Node(n,"mission type").Tokens.Single().Text ?? throw new InvalidDataException("Epic mission type"),
                Node(n,"condition").Tokens.Select(t=>checked((uint)Int(t))).ToArray(),
                Number(Node(n,"goal count")),Item(reward[0]),Item(reward[1]));
        }).ToDictionary(m=>m.Index);
        RouletteRewards=Node(epic,"rullet info").Tokens.Chunk(4).Select((row,index)=>
        {
            if(row.Length!=4)throw new InvalidDataException("Epic roulette row arity");
            return new RouletteReward(index,Int(row[0]),checked((uint)Int(row[1])),Item(row[2]),Int(row[3]));
        }).ToArray();
        var rouletteCost=Node(epic,"rullet cost").Tokens;
        if(rouletteCost.Count!=2)throw new InvalidDataException("Epic roulette cost arity");
        RouletteCostItem=Item(rouletteCost[0]);RouletteCostCount=Item(rouletteCost[1]);
        if(!EpicMissions.Keys.Order().SequenceEqual(new[]{0,1,2,3}) || EpicMissions.Values.Any(m=>m.ResetType is not(0 or 1) || m.Goal<=0 || m.Conditions.Length==0 || m.Type is not("daily connect" or "acculate attendance" or "dungeon clear"))
            || RouletteRewards.Count==0 || RouletteRewards.Any(r=>r.Weight<=0 || r.Kind is not(0 or 1) || (r.Kind==1 && r.Object>5) || (r.Kind==0 && r.Object==0)))
            throw new InvalidDataException("Epic mission or roulette catalog mismatch");
        var targets=Node(epic,"epic collect list").Tokens.Select(Item).ToArray();Targets=targets.ToHashSet();
        Rewards=Node(epic,"epic collect reward").Tokens.Chunk(3).Select(r=>r.Length==3 ? new Reward(Int(r[0]),Item(r[1]),Item(r[2])) : throw new InvalidDataException("Reward arity")).ToDictionary(r=>r.Target);
        if(!Recipes.Keys.Order().SequenceEqual(new[]{1,2}) || !Quizzes.Keys.Order().SequenceEqual(new[]{1,2,3}) || ChangeCosts.Count!=3 || ChangeCosts.Any(c=>c<=0)
            || Targets.Count!=220 || targets.Length!=Targets.Count || !Rewards.Keys.Order().SequenceEqual(Enumerable.Range(1,10).Select(n=>n*22)))
            throw new InvalidDataException("Window activity catalog mismatch");
    }
}
