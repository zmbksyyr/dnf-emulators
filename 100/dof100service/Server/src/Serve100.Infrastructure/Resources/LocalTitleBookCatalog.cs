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
                    DungeonLimits=Integers(Section(text,"limit dungeon index")),
                    Tags=[..Section(text,"string data").Split((char)96,StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)]
                });
            }
        }
        return [..rules.OrderBy(r=>r.Quest)];
    }
}
