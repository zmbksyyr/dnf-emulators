using System.Collections.Immutable;
using Serve100.Game;
using static Serve100.Infrastructure.Resources.LocalGameplayResourceText;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalTitleBookCatalog(PvfResourceProvider provider)
{
    private readonly Lazy<ImmutableArray<LocalTitleRule>> _rules=new(()=>Load(provider));
    public ImmutableArray<LocalTitleRule> Rules=>_rules.Value;
    public LocalTitleInventory Inventory {get;}=new(provider);

    public static ImmutableArray<LocalTitleRule> Load(PvfResourceProvider resources)
    {
        var quests=resources.ReadIndex("quest",1024*1024).Entries;
        var book=resources.ReadText("etc/titlebook.etc",1024*1024);
        var rules=new List<LocalTitleRule>();
        foreach(string block in Blocks(book,"title collection info"))
        {
            int end=block.IndexOf('`',1);
            int category=Tag(block[..(end+1)]) switch
            {
                "general"=>0,"specific"=>1,"pvp"=>2,"despair"=>3,"event"=>4,
                _=>throw new InvalidDataException("Unknown title book category")
            };
            if(category==4)continue; // 活动栏没有对应的称号任务。
            var entries=Integers(block[(end+1)..]);
            // 容量之后，空格是 slot -1，有任务的格子是 slot 0 quest 1 item。
            for(int i=1;i<entries.Length;)
            {
                ushort slot=checked((ushort)entries[i++]);
                int kind=entries[i++];
                if(kind==-1)continue;
                int quest=entries[i++],count=entries[i++],item=entries[i++];
                if(kind!=0||count!=1||slot>=entries[0])throw new InvalidDataException($"Invalid title slot {category}/{slot}");
                string text=resources.ReadText(quests[quest],1024*1024);
                if(Tag(Section(text,"grade"))!="title"||Tag(Section(text,"reward type"))!="item"
                    ||!Integers(Section(text,"reward int data")).SequenceEqual([item,1]))
                    throw new InvalidDataException($"Title quest {quest} does not match the book reward");
                // 8907 有两处相同的 [level] 声明。
                int minimum=Integers(Blocks(text,"level").Distinct().Single())[0];
                ushort goal=checked((ushort)Scalar(text,"check count",1));
                string raw=Section(text,"int data");
                ImmutableArray<int> data=raw.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).All(s=>int.TryParse(s,out _))
                    ?Integers(raw):[];
                rules.Add(new((uint)quest,category,slot,(uint)item,goal,minimum,Tag(Section(text,"type")),data,
                    Blocks(text,"impossible achievement quest").Length!=0)
                {
                    SubType=Scalar(text,"sub type",-1),
                    // 多个 custom quest 共用 1 0 1。此项只有原脚本的条件说明区分本人用满异界限额。
                    RequiresDimensionCoins=Blocks(text,"condition message").Any(m=>m.Trim('`',' ')=="在异界地下城中， 独自使用完所有复活币限额。"),
                    DungeonLimits=Integers(Section(text,"limit dungeon index")),
                    Tags=[..Section(text,"string data").Split((char)96,StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)]
                });
            }
        }
        BindSections(resources,book,quests,rules);
        BindExplosions(resources,rules);
        return [..rules.OrderBy(r=>r.Quest)];
    }

    // 克利克 Rage.act 在创建爆炸物的同一行为中触发任务。死亡、自毁和吃掉哥布林没有这个事件。
    private static void BindExplosions(PvfResourceProvider resources,List<LocalTitleRule> rules)
    {
        var monsters=resources.ReadIndex("monster",1024*1024).Entries;
        foreach(var (code,path) in monsters.Where(p=>p.Value.EndsWith("/Glig/Glig/Body.mob",StringComparison.OrdinalIgnoreCase)))
        {
            var mob=resources.ReadText(path,1024*1024);
            foreach(var action in Section(mob,"etc action").Split('`').Where(a=>a.EndsWith(".act",StringComparison.OrdinalIgnoreCase)))
            {
                var script=resources.ReadText(path[..(path.LastIndexOf('/')+1)]+action,1024*1024);
                foreach(var behavior in Blocks(script,"BEHAVIOR"))
                {
                    if(!Blocks(behavior,"CREATE PASSIVEOBJECT").Any(p=>Scalar(p,"INDEX",0)==8067)
                        ||Integers(Section(behavior,"TRIGGER QUESTEVENT")) is not [var quest])continue;
                    int i=rules.FindIndex(r=>r.Quest==quest&&r is {Type:"custom quest",SubType:0,Disabled:false});
                    if(i>=0)rules[i]=rules[i] with {EventActors=rules[i].EventActors.Add(checked((uint)code))};
                }
            }
        }
    }

    // FreshRoot TitleBook.Postal。旧 seeking 的材料可能引用别的团本，成员必须按本版称号簿分组。
    private static void BindSections(PvfResourceProvider resources,string book,IReadOnlyDictionary<long,string> quests,
        List<LocalTitleRule> rules)
    {
        (int Category,int Page,ushort Legacy,uint Item)[] pages=[
            (0,16,6760,100331574),(0,17,8913,400330128),(1,13,7009,100331746),
            (1,14,8918,100331804),(1,16,8727,100331921),(1,18,7027,100332210)];
        var sections=Blocks(book,"section");
        var items=new LocalPvfItemTemplates(resources);
        items.Prepare(pages.Select(p=>p.Item));
        foreach(var (category,page,legacy,item) in pages)
        {
            var members=rules.Where(r=>r.Category==category&&r.Slot/10==page).OrderBy(r=>r.Slot).ToArray();
            string categoryName=category==0?"general":"specific";
            string? block=sections.FirstOrDefault(s=>s.StartsWith("`"+categoryName+"`",StringComparison.Ordinal));
            // 资源里没有这一章或奖励不同就不发章节邮件，称号簿其余部分照常使用。
            var postal=block is null?null:Blocks(block,"send postal").Select(s=>s.Split('`'))
                .FirstOrDefault(p=>p.Length==7&&Integers(p[0]) is [var id,1]&&id==item);
            if(postal is null||!quests.TryGetValue(legacy,out var quest))continue;
            string text=resources.ReadText(quest,1024*1024);
            if(members.Length!=6||members.Where((r,i)=>r.Slot!=page*10+i||r.Disabled).Any()
                ||Tag(Section(text,"grade"))!="title"||Tag(Section(text,"type"))!="seeking"
                ||Tag(Section(text,"reward type"))!="item"||Integers(Section(text,"reward int data")) is not [var reward,1]
                ||reward!=item||items.Get(item) is not {Kind:LocalItemKind.Equipment,WornSlot:13,StackLimit:1,InitialSealed:false} template)
                continue;
            var mail=new LocalTitleSection(legacy,[..members.Select(r=>r.Quest)],template,postal[1].Trim(),postal[3].Trim(),postal[5].Trim());
            foreach(var rule in members)
                rules[rules.IndexOf(rule)]=rule with {SectionMail=mail};
        }
        var monsters=resources.ReadIndex("monster",1024*1024).Entries;
        // 普通超时空沿用 180621_FiendWar，漩涡使用 Fiendwar_KR。以反击触发器实际调用的行为分流。
        foreach(uint boss in new uint[]{110709,110978,107013148,107013178})
        {
            if(!monsters.TryGetValue((int)boss,out var mob))continue;
            var scripts=resources.ReadText(mob,1024*1024).Split('`').Where(s=>s.EndsWith(".act",StringComparison.OrdinalIgnoreCase));
            var targets=new HashSet<int>();
            foreach(string path in scripts.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string act=resources.ReadText(mob[..(mob.LastIndexOf('/')+1)]+path,1024*1024);
                if(!act.Contains("[ON COUNTER HIT]",StringComparison.Ordinal))continue;
                var actions=Blocks(act,"BEHAVIOR");
                foreach(string trigger in Blocks(act,"TRIGGER"))
                {
                    if(!trigger.Contains("[ON COUNTER HIT]",StringComparison.Ordinal))continue;
                    foreach(string actor in Blocks(trigger,"LAST ACTIVE ATTACKER"))
                    {
                        if(Integers(actor) is not [var index]||(uint)index>=actions.Length)continue;
                        string action=actions[index];
                        foreach(string value in Blocks(action,"TRIGGER QUESTEVENT TO TARGET").Concat(Blocks(action,"TRIGGER QUESTEVENT")))
                            if(Integers(value) is [var target])targets.Add(target);
                    }
                }
            }
            for(int i=0;i<rules.Count;i++)
                if(rules[i] is {SectionMail:not null} rule&&targets.Contains((int)rule.Quest)
                    &&rule is ({Type:"custom quest",SubType:1} or {Type:"condition under clear",SubType:25}))
                    rules[i]=rule with {CounterBosses=rule.CounterBosses.Add(boss)};
        }
    }
}
