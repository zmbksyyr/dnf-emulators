using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen monster-local drop declarations; no PVF access during a death.</summary>
public sealed class LocalMonsterTemplateDropCatalog
{
    // Pair layout and last-section replacement are confirmed in Client100
    // RVA 056F5ADD/056F5A65/056F558E/056F59AC. Per-row /10000 sampling,
    // quantity one and adding the matching rank pool are inferred from PVF,
    // not a recovered original server random function.
    public const string Policy="MonsterMob/inferred-independent-per10000;last-section-wins;rank-additive;quantity1/v1";
    public const uint Denominator=10_000;
    private sealed record Row(uint Item,uint Probability);
    private sealed record MonsterPools(ImmutableArray<Row> Ordinary,ImmutableArray<Row> Champion,
        ImmutableArray<Row> SuperChampion,ImmutableArray<Row> Boss,bool RestrictItems);
    private readonly ImmutableDictionary<uint,MonsterPools> _monsters;
    private readonly ImmutableDictionary<uint,LocalItemTemplate> _templates;
    public string Hash {get;}
    public int MonsterCount=>_monsters.Values.Count(p=>!p.Ordinary.IsEmpty||!p.Champion.IsEmpty||!p.SuperChampion.IsEmpty||!p.Boss.IsEmpty);
    public int RowCount=>_monsters.Values.Sum(p=>Rows(p).Count());
    public int TemplateCount=>_templates.Count;
    public int UnsupportedItemCount=>_monsters.Values.SelectMany(Rows).Where(r=>r.Probability>0)
        .Select(r=>r.Item).Distinct().Count(id=>!_templates.ContainsKey(id));

    private LocalMonsterTemplateDropCatalog(ImmutableDictionary<uint,MonsterPools> monsters,
        ImmutableDictionary<uint,LocalItemTemplate> templates)
    {
        _monsters=monsters;_templates=templates;
        Hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Policy+"\n"
            +JsonSerializer.Serialize(monsters.OrderBy(p=>p.Key))+"\n"
            +JsonSerializer.Serialize(templates.OrderBy(p=>p.Key)))));
    }
    private static IEnumerable<Row> Rows(MonsterPools p)=>p.Ordinary.Concat(p.Champion).Concat(p.SuperChampion).Concat(p.Boss);

    public static LocalMonsterTemplateDropCatalog Prepare(PvfResourceProvider resources,LocalPvfItemTemplates items)
    {
        ResourceIndex sourceIndex;
        try{sourceIndex=resources.ReadIndex("monster",1024*1024);}
        catch(FileNotFoundException){return new(ImmutableDictionary<uint,MonsterPools>.Empty,ImmutableDictionary<uint,LocalItemTemplate>.Empty);}
        var index=sourceIndex.Entries;
        var monsters=Read(index.OrderBy(p=>p.Key).Select(p=>(checked((uint)p.Key),resources.ReadText(p.Value,1024*1024))));
        var stackable=resources.ReadCommerceIndex("stackable").Entries;
        var equipment=resources.ReadCommerceIndex("equipment").Entries;
        var ids=monsters.Values.SelectMany(Rows).Where(r=>r.Probability>0).Select(r=>r.Item).Distinct().Order().ToArray();
        var existing=ids.Where(id=>stackable.ContainsKey(id)||equipment.ContainsKey(id)).ToArray();
        items.Prepare(existing);
        foreach(uint id in existing)
        {
            if(items.Get(id) is not null||equipment.ContainsKey(id))continue;
            string path=stackable[id],text=resources.ReadText(path,1024*1024);
            LocalItemTemplate template;
            try{template=LocalPvfGiftItemTemplates.Parse(id,false,text,resources.Probe(path).Sha256,monsterTemplateSource:true);}
            catch(InvalidDataException){continue;} // Keep this row's failed selection; never reroll another item.
            items.RegisterGiftTemplates([template]);
        }
        var templates=existing.Where(id=>items.Get(id) is {} t&&Supported(t))
            .ToImmutableDictionary(id=>id,id=>items.Get(id)!);
        return new(monsters,templates);
    }

    public static LocalMonsterTemplateDropCatalog Parse(IEnumerable<(uint Monster,string Text)> sources,
        IEnumerable<LocalItemTemplate> templates)
    {
        var monsters=Read(sources);
        var catalog=templates.ToImmutableDictionary(t=>t.TemplateId);
        if(catalog.Values.Any(t=>!Supported(t)))
            throw new InvalidDataException("Monster-local drop template is unsupported");
        return new(monsters,catalog);
    }

    private static bool Supported(LocalItemTemplate t)=>LocalItemRules.ValidTemplate(t)
        &&t.Kind is LocalItemKind.Stackable or LocalItemKind.Equipment or LocalItemKind.Weapon
        &&t.ResourceExpiration is null&&t.RelativeLifetimeSeconds==0&&!t.DailyDeletion
        &&t.WeeklyDeletionDay is null&&!t.FatigueTimeMonthlyDeletion&&!t.AccountCommonInventory
        &&!t.CashPackage&&!t.CashPackageReward&&!t.FateCollection&&!t.PetConsumable
        &&!t.AccountAfterFirstTrade&&t.MythologyHash is null;

    private static ImmutableDictionary<uint,MonsterPools> Read(IEnumerable<(uint Monster,string Text)> sources)
    {
        var result=ImmutableDictionary.CreateBuilder<uint,MonsterPools>();var seen=new HashSet<uint>();
        foreach(var (monster,text) in sources)
        {
            if(monster==0||!seen.Add(monster)||text.Length>1024*1024)
                throw new InvalidDataException("Monster-local drop source identity or size is invalid");
            var pools=new MonsterPools(Pool(text,"item"),Pool(text,"common champion drop item"),
                Pool(text,"super champion drop item"),Pool(text,"boss drop item"),Restricted(text));
            if(Rows(pools).Any()||pools.RestrictItems)result.Add(monster,pools);
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<Row> Pool(string text,string tag)
    {
        string name=Regex.Escape(tag);
        var starts=Regex.Matches(text,@"(?m)^\["+name+@"\][ \t]*\r?$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(starts.Count==0)return [];
        var sections=Regex.Matches(text,@"(?ms)^\["+name+@"\][ \t]*\r?\n(.*?)^\[/"+name+@"\][ \t]*\r?$",
            RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        if(sections.Count!=starts.Count)throw new InvalidDataException("Monster-local pool has an unclosed section: "+tag);
        ImmutableArray<Row> result=[];
        foreach(Match section in sections)
        {
            string[] values=section.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if(values.Length%2!=0||values.Length>8192)throw new InvalidDataException("Monster-local pool requires bounded item/probability pairs: "+tag);
            var rows=ImmutableArray.CreateBuilder<Row>(values.Length/2);
            for(int i=0;i<values.Length;i+=2)
            {
                if(!uint.TryParse(values[i],NumberStyles.None,CultureInfo.InvariantCulture,out uint item)||item==0
                    ||!uint.TryParse(values[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out uint probability)||probability>Denominator)
                    throw new InvalidDataException("Monster-local item/probability is invalid: "+tag);
                rows.Add(new(item,probability));
            }
            result=rows.ToImmutable(); // Native parser clears this vector before each repeated section.
        }
        return result;
    }
    private static bool Restricted(string text)
        =>Regex.IsMatch(LocalGameplayResourceText.Section(text,"drop restriction"),@"\bitem\b",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));

    public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
    {
        if(run.RunId==Guid.Empty||run.Definition is not {} definition)throw new InvalidDataException("Monster-local drop requires a generated run");
        var room=run.Room??definition.Start;int index=actor-LocalDungeonNavigation.ActorBase(run);
        if(index<0||index>=room.Monsters.Length||room.Monsters[index]!=monster)
            throw new InvalidDataException("Monster-local drop actor does not match this room");
        if(!definition.AllowsOrdinaryMonsterDrops||!monster.BlocksRoom||monster.Dummy||monster.AiScriptIndex is not null
            ||!_monsters.TryGetValue(monster.Code,out var pools)||pools.RestrictItems)return [];
        var rank=monster.Type switch {1=>pools.Champion,2=>pools.SuperChampion,3=>pools.Boss,_=>ImmutableArray<Row>.Empty};
        var random=new LocalDungeonDropCatalog.StableDraw(run.Seed,run.RunId,actor,monster,Hash);
        var result=ImmutableArray.CreateBuilder<LocalDungeonDropReward>();
        foreach(var row in pools.Ordinary.Concat(rank))
        {
            if(random.Next(Denominator)>=row.Probability||!_templates.TryGetValue(row.Item,out var template))continue;
            result.Add(template.Kind!=LocalItemKind.Stackable
                ?new(0,template,checked((uint)random.Next(999999998)+1),template.MaximumDurability)
                :new(0,template){StackCount=1,PvfDungeonReward=template.PvfGiftItem});
        }
        return result.ToImmutable();
    }
}
