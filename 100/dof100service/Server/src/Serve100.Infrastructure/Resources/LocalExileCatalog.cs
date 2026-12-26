using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 读取流放者山脉各模式的五张节点图（资源顺序，类别 0/0/0/1/2）。
/// 只接受 [dungeon type] 为 `Mt range of exile` 的地图。时限、疲劳和日/周次数来自 mtrangeofexile.cos。
/// </summary>
public static class LocalExileCatalog
{
    private const string RulesPath="etc/semiraid/mtrangeofexile/mtrangeofexile.cos";
    // 模式号与 C12 的 semiRaidMode 一致：0 普通（4 人）、2 引导、6 单人。普通第二张图是 100000490，不连号。
    private static readonly (ushort Mode,byte Capacity,uint Count,uint[] Nodes)[] Groups=
    [
        (0,4,100000381,[100000377,100000490,100000379,100000380,100000381]),
        (2,1,100000386,[100000382,100000383,100000384,100000385,100000386]),
        (6,1,100000381,[100002664,100002665,100002666,100002667,100002668]),
    ];

    public static LocalExileRules? Load(PvfResourceProvider resources,LocalPvfItemTemplates? items=null)
    {
        const int budget=1048576;
        try
        {
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            string rules=resources.ReadText(RulesPath,budget);
            // A missing optional retry ticket must not disable the dungeon.
            try{items?.Prepare([LocalSemiRaidRetryCommand.ExileTicket]);}
            catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or FileNotFoundException){}
            var modes=ImmutableDictionary.CreateBuilder<ushort,LocalExileMode>();
            foreach(var group in Groups)
            {
                var nodes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(5);
                // 单个模式资源缺失只跳过该模式，不拖垮其它模式。
                LocalExileEntryRule entry;
                try
                {
                entry=ParseEntry(rules,group.Mode);
                foreach(uint id in group.Nodes)
                {
                    if(!dungeons.Entries.TryGetValue(id,out string? path))break;
                    string text=resources.ReadText(path,budget);
                    if(!Regex.IsMatch(text,@"(?m)^`Mt range of exile`"))break;
                    var definition=LocalDungeonCatalog.ParseDefinition(id,text,
                        map=>resources.ReadDungeonMapText(maps.Entries[map],budget),code=>monsters.Entries.ContainsKey(code),mainline:true);
                    if(definition is null||definition.Rooms.IsDefaultOrEmpty)break;
                    // 节点图声明 [no fatigue]/[enter without fatigue]；整场的疲劳在开始时一次扣除。
                    nodes.Add(definition with {EntryFatigueCost=0,RoomFatigueCost=0,DedicatedDropsOnly=true,SelectableDifficulties=[definition.Difficulty]});
                }
                }
                catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or OverflowException){continue;}
                if(nodes.Count!=5)continue;
                modes[group.Mode]=new(group.Mode,group.Capacity,100,group.Count,nodes.MoveToImmutable(),entry)
                    {Rewards=LoadRewards(resources,rules,group.Mode,group.Nodes[4],items)};
            }
            return modes.Count==0?null:new LocalExileRules(modes.ToImmutable()){Tickets=LoadTickets(resources)};
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }

    // 三张次数追加券，加上积分商城的“追加入场券”490709258（名字写入场，资源动作是恢复通关奖励）。
    private static readonly uint[] TicketItems=[10318001,10318002,10318003,490709258];
    private static ImmutableDictionary<uint,LocalExileTicketKind> LoadTickets(PvfResourceProvider resources)
    {
        var tickets=ImmutableDictionary.CreateBuilder<uint,LocalExileTicketKind>();
        try
        {
            var stackables=resources.ReadCommerceIndex("stackable").Entries;
            foreach(uint id in TicketItems)
                if(stackables.TryGetValue(id,out string? path)&&ParseTicket(resources.ReadText(path,1048576)) is {} kind)tickets[id]=kind;
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException){}
        return tickets.ToImmutable();
    }
    /// <summary>按 [action type] 判断券的用途，不看名字；不是流放次数券返回 null。</summary>
    public static LocalExileTicketKind? ParseTicket(string text)
        =>Regex.Matches(text,@"\[action type\]\s*`\[([^\]]+)\]`\s*([\d ]*)") is [{} action]
            ?(action.Groups[1].Value,action.Groups[2].Value.Trim()) switch
            {
                ("mt range of exile retry","0")=>LocalExileTicketKind.Entry,
                ("mt range of exile drop count","0")=>LocalExileTicketKind.Boss,
                ("add dungeon special reward count","100000381 1")=>LocalExileTicketKind.Card,
                _=>null
            }:null;

    // 奖励读不出来只影响发奖（结算照走空牌），不关掉整个玩法。
    private static LocalExileRewards? LoadRewards(PvfResourceProvider resources,string rules,ushort mode,uint final,LocalPvfItemTemplates? items)
    {
        const int budget=1048576;
        try
        {
            var stackables=resources.ReadCommerceIndex("stackable").Entries;
            var rewards=ParseRewards(resources.ReadText("etc/dungeonspecialreward.etc",budget),final,
                Value(Block(rules,mode),"limit weekly boss reward count"),id=>resources.ReadText(stackables[id],budget));
            if(items is not null)
            {
                items.Prepare(rewards.Items);
                foreach(uint id in rewards.Items.Where(id=>items.Get(id) is null))
                {
                    try{items.PrepareGm(id);}
                    catch(Exception e) when(e is InvalidDataException or KeyNotFoundException){}
                }
            }
            // Keep item weights and rounds from PVF. Both weekly entries can earn rewards.
            return rewards with {CardLimit=LocalExileRewardRules.WeeklyRewards,BossLimit=LocalExileRewardRules.WeeklyRewards};
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }

    // GameServer.EvildomBossDrops.Exile: 10318062 是补偿礼盒，不是实战掉落表。
    // 普通 16，引导/单人 9 或 10，独立 50% 黑夜符文原石×5。
    private static ImmutableArray<LocalExileCard> Ground(uint final)
    {
        uint[] counts=final switch
        {
            100000381=>[16],
            100000386 or 100002668=>[9,10],
            _=>throw new InvalidDataException("Unknown Exile final dungeon")
        };
        var result=ImmutableArray.CreateBuilder<LocalExileCard>();
        foreach(bool extra in new[]{false,true})
        foreach(uint count in counts)
        {
            var runes=new LocalExileGroup(1,[new(10317433,1,count)]);
            result.Add(new(5000u/(uint)counts.Length,extra?[runes,new(1,[new(10317422,1,5)])]:[runes]));
        }
        return result.ToImmutable();
    }
    public static LocalExileRewards ParseRewards(string special,uint final,int bossLimit,Func<uint,string> item)
    {
        int[] Numbers(string text)=>LocalGameplayResourceText.Integers(text).ToArray();
        var row=LocalGameplayResourceText.Blocks(LocalGameplayResourceText.Section(special,"dungeon special reward add"),"dungeon")
            .Single(b=>Regex.IsMatch(b,@"^\s*"+final+@"\s"));
        int[] values=Numbers(row);
        // 图号、别名数、上限、周期（1=每周），然后每行 物品 牌类 难度 权重 提示 数量，牌类 1 多一列队伍选择。
        if(values.Length<4||values[1]!=0||values[2] is <1 or >32||values[3]!=1||bossLimit is <1 or >32)
            throw new InvalidDataException("Exile reward limits changed");
        var cards=ImmutableArray.CreateBuilder<LocalExileCard>();
        var talismans=ImmutableArray.CreateBuilder<LocalExileChoice>();
        for(int at=4;at<values.Length;)
        {
            if(values.Length-at<6||values[at]<=0||values[at+3]<0||values[at+5]<=0)throw new InvalidDataException("Exile reward row is truncated");
            int id=values[at],kind=values[at+1],weight=values[at+3],count=values[at+5];
            at+=kind==1?7:6;
            // 牌类 0 基础牌、5 护石；1 网吧/队伍牌和 4 活动牌本服不发。
            if(kind==0)cards.Add(new((uint)weight,Open((uint)id)));
            else if(kind==5)talismans.Add(new((uint)id,(uint)weight,(uint)count));
        }
        if(cards.Sum(c=>(long)c.Weight)<=0||talismans.Count>0&&talismans.Sum(c=>(long)c.Weight)<=0)
            throw new InvalidDataException("Exile reward pool is empty");
        bool doubled=LocalGameplayResourceText.Blocks(special,"double reward dungeon list").SelectMany(Numbers).Contains(checked((int)final));
        var boss=Ground(final);
        string hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(
            "exile-reward/v2\n"+row+"\n"+System.Text.Json.JsonSerializer.Serialize(new{doubled,cards,talismans,boss}))));
        return new(doubled?(byte)2:(byte)1,(byte)values[2],(byte)bossLimit,cards.ToImmutable(),talismans.ToImmutable(),boss,hash);

        ImmutableArray<LocalExileGroup> Open(uint box)
        {
            var groups=LocalGameplayResourceText.Blocks(LocalGameplayResourceText.Section(item(box),"booster info"),"etc").Select(g=>
            {
                int[] n=Numbers(g);
                if(n.Length<4||(n.Length-1)%3!=0||n[0] is <1 or >32)throw new InvalidDataException("Exile reward box is unsupported: "+box);
                var choices=n.Skip(1).Chunk(3).Select(c=>c[0]>0&&c[1]>=0&&c[2]>0?new LocalExileChoice((uint)c[0],(uint)c[1],(uint)c[2])
                    :throw new InvalidDataException("Exile reward box is unsupported: "+box)).ToImmutableArray();
                if(choices.Sum(c=>(long)c.Weight)<=0)throw new InvalidDataException("Exile reward box is empty: "+box);
                return new LocalExileGroup((byte)n[0],choices);
            }).ToImmutableArray();
            return groups.IsEmpty?throw new InvalidDataException("Exile reward box is empty: "+box):groups;
        }
    }

    // [dungeon table] 里每个 [dungeon] 块以 [type] 模式号开头。
    private static string Block(string text,ushort mode)
        =>text.Split("[dungeon]",StringSplitOptions.None).Skip(1).SingleOrDefault(b=>Value(b,"type")==mode)
            ??throw new InvalidDataException("Exile mode rules are missing");
    private static int Value(string block,string tag)=>Regex.Match(block,@"\["+Regex.Escape(tag)+@"\]\s*(\d+)") is {Success:true} m
        ?int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):throw new InvalidDataException("Exile rule is missing: "+tag);

    public static LocalExileEntryRule ParseEntry(string text,ushort mode)
    {
        string block=Block(text,mode);
        int seconds=Value(block,"play time"),fatigue=Value(block,"need fatigue"),
            daily=Value(block,"limit daily enter count"),weekly=Value(block,"limit weekly enter count");
        if(seconds<=0||fatigue is <0 or >ushort.MaxValue||daily is <1 or >127||weekly is <1 or >127)
            throw new InvalidDataException("Exile mode rules are out of range");
        LocalExileBuffRule? buff=null;
        if(text.Contains("[active buff]",StringComparison.Ordinal))
        {
            var active=Regex.Match(text,@"(?s)\[active buff\](.*?)\[/active buff\]").Groups[1].Value;
            buff=new(Value(text,"sub dungeon passive buff rate"),Value(text,"sub dungeon active buff rate"),
                Value(active,"max count"),Value(active,"cooltime"));
            if(buff is not {PassivePercent:>0,ActivePercent:>0,MaxUses:>0,CooldownMs:>0})
                throw new InvalidDataException("Invalid Exile buff rates");
        }
        return new(seconds,(ushort)fatigue,(byte)daily,(byte)weekly){Buff=buff};
    }
}
