using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 读取魔界大战各模式的节点地图。每组 6 张连号：首张最终图螺旋王座，
/// 接着四个常规节点，最后是隐藏图吉赛尔实验室。只接受带 [evildom war dungeon] 的地图。
/// </summary>
public static class LocalEvildomWarCatalog
{
    // 模式号与 C12 的 semiRaidMode 一致：0 普通、1 困难、2 引导、4 挑战、6 单人。
    private static readonly (ushort Mode,uint First,byte Capacity,byte Level)[] Groups=
        [(0,5416,4,95),(1,5422,4,95),(2,5436,1,95),(4,100000225,1,100),(6,100002670,1,95)];

    private const string RulesPath="etc/semiraid/evildomwar/evildomwar.etc";
    // 本地 PVF 的 5424 仅缺开头标记，保留它自己的地图、怪物、坐标和连通性，仍走完整 ParseDefinition 校验。
    internal static string NormalizeMaze(uint id,string text)
    {
        if(id!=5424||text.Contains("[maze info]",StringComparison.Ordinal)||text.Contains("[quest",StringComparison.Ordinal)
            ||Regex.Matches(text,@"(?m)^\[size\]").Count!=1
            ||!new[]{"[greed]","[map specification]","[/map specification]","[start map]","[boss map]"}.All(text.Contains))return text;
        return text.Insert(text.IndexOf("[size]",StringComparison.Ordinal),"[maze info]\n");
    }
    internal static int HiddenRate(string text,ushort mode,uint dungeon)
    {
        var list=Regex.Match(text,@"\[hidden dungeon\]\s*([\d\s]+)\[/hidden dungeon\]").Groups[1].Value
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(uint.Parse).ToArray();
        if(list.Length%3!=0)throw new InvalidDataException("Truncated evildom hidden dungeon table");
        foreach(var row in list.Chunk(3))
            if(row[0]==mode&&row[1]==dungeon&&row[2]<=10000)return (int)row[2];
        return 0;
    }
    private static int BuffRate(string text,ushort mode,string role)
    {
        string tag=(mode==4?"challenge ":"")+role+" dungeon buff rate";
        var match=Regex.Match(text,@"\["+tag+@"\]\s*(\d+)");
        return int.TryParse(match.Groups[1].Value,out int rate)&&rate<=100?rate:throw new InvalidDataException("Invalid evildom "+tag);
    }
    // 10310788 怪物卡片罐和 10311604 未鉴定护石礼盒均是单个 [etc]，选一条，权重按本池总和。
    internal static ImmutableArray<LocalEvildomWarBooster> Booster(string text)
    {
        var fields=Regex.Match(text,@"\[etc\]\s*([\d\s]+)\[/etc\]").Groups[1].Value
            .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        if(fields.Length<4||fields[0]!=1||(fields.Length-1)%3!=0||fields.Any(x=>x<=0))
            throw new InvalidDataException("Invalid evildom booster table");
        return fields.Skip(1).Chunk(3).Select(x=>new LocalEvildomWarBooster((uint)x[0],x[1],(uint)x[2])).ToImmutableArray();
    }
    // [reward group items]：组号后每 5 列一行；[reward data list]：模式号后跟要抽的组号。
    internal static ImmutableDictionary<ushort,ImmutableArray<ImmutableArray<LocalEvildomWarRewardRow>>> Rewards(string text)
    {
        static int[][] Lists(string value,string tag)=>Regex.Matches(value,@"\["+tag+@"\]\s*([-\d\s]+)\[/"+tag+@"\]")
            .Select(m=>m.Groups[1].Value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray()).ToArray();
        var groups=Lists(text,"reward group items").ToDictionary(v=>v[0],v=>
        {
            if((v.Length-1)%5!=0)throw new InvalidDataException("Evildom reward group row is truncated");
            return v.Skip(1).Chunk(5).Select(r=>new LocalEvildomWarRewardRow(checked((byte)r[0]),checked((byte)r[1]),
                r[2]<0?0:(uint)r[2],checked((uint)r[3]),r[4]>=0?r[4]:throw new InvalidDataException("Evildom reward weight is negative"))).ToImmutableArray();
        });
        return Lists(text,"reward data list").ToImmutableDictionary(v=>checked((ushort)v[0]),v=>v.Skip(1).Select(g=>groups[g]).ToImmutableArray());
    }

    public static LocalEvildomWarRules? Load(PvfResourceProvider resources,LocalPvfItemTemplates? items=null)
    {
        const int budget=1048576;
        try
        {
            var dungeons=resources.ReadIndex("dungeon",budget);
            var maps=resources.ReadIndex("map",budget);
            var monsters=resources.ReadIndex("monster",budget);
            string data=resources.ReadText(RulesPath,budget);
            // 日/周入场次数取 evildomwar.etc 的 [limit daily/weekly enter count]，改表即可生效。
            static int EntryLimit(string text,string tag)
            {
                var match=Regex.Match(text,@"\["+tag+@"\]\s*(\d+)");
                if(!match.Success||!int.TryParse(match.Groups[1].Value,out int value)||value is <=0 or >255)
                    throw new InvalidDataException("Invalid evildom "+tag);
                return value;
            }
            LocalEvildomWarAdmission.SetEntryLimits(EntryLimit(data,"limit daily enter count"),
                EntryLimit(data,"limit weekly enter count"));
            var modes=ImmutableDictionary.CreateBuilder<ushort,LocalEvildomWarMode>();
            foreach(var group in Groups)
            {
                var nodes=ImmutableArray.CreateBuilder<LocalDungeonDefinition>(6);
                // 单个模式资源缺失（如挑战模式引用的地图不在 PVF 中）只跳过该模式，不拖垮其它模式。
                try
                {
                for(uint id=group.First;id<group.First+6;id++)
                {
                    if(!dungeons.Entries.TryGetValue(id,out string? path))break;
                    string text=resources.ReadText(path,budget);
                    if(!Regex.IsMatch(text,@"(?m)^\[evildom war dungeon\]"))break;
                    var definition=LocalDungeonCatalog.ParseDefinition(id,NormalizeMaze(id,text),
                        map=>resources.ReadDungeonMapText(maps.Entries[map],budget),code=>monsters.Entries.ContainsKey(code),mainline:true);
                    if(definition is null||definition.Rooms.IsDefaultOrEmpty)break;
                    // PVF 声明 [no fatigue]/[enter without fatigue]：节点入场和过图都不扣疲劳。
                    nodes.Add(definition with {EntryFatigueCost=0,RoomFatigueCost=0,DedicatedDropsOnly=true,SelectableDifficulties=[definition.Difficulty]});
                }
                }
                catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or OverflowException){continue;}
                if(nodes.Count!=6)continue;
                var all=nodes.MoveToImmutable();
                modes[group.Mode]=new(group.Mode,group.Capacity,group.Level,all[..5],all[5])
                {
                    HiddenRate=HiddenRate(data,group.Mode,all[5].Id),
                    SwordRate=BuffRate(data,group.Mode,"sword"),ShieldRate=BuffRate(data,group.Mode,"shield")
                };
            }
            if(modes.Count==0)return null;
            var rewards=Rewards(data);
            // 物品模板按需加载，不提前准备的话 Get 永远返回空，奖励发不出去。
            if(items is not null)
                foreach(uint id in rewards.Where(r=>modes.ContainsKey(r.Key)).SelectMany(r=>r.Value).SelectMany(g=>g)
                    .Select(r=>r.Item).Append(LocalEvildomWarAdmission.Ticket).Append(LocalEvildomWarRewards.BossMaterial).Where(id=>id!=0).Distinct())
                {
                    // 单件解析不了只影响发奖（结算时会提示），不关掉整个玩法。
                    try{items.Prepare([id]);if(items.Get(id) is null)items.PrepareGm(id);}
                    catch(Exception e) when(e is InvalidDataException or KeyNotFoundException){}
                }
            var boosters=ImmutableDictionary.CreateBuilder<uint,ImmutableArray<LocalEvildomWarBooster>>();
            foreach(uint id in new uint[]{10310788,10311604})
            {
                try{boosters[id]=Booster(resources.ReadText(resources.ReadIndex("stackable",budget).Entries[id],budget));}
                catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or FileNotFoundException or OverflowException){}
            }
            // 未鉴定护石有 310 个职业技能条目，只加载中奖项。不可解析时保留原盒，不吞掉整组奖励。
            LocalItemTemplate? PrepareBooster(uint id)
            {
                if(items is null)return null;
                try{items.Prepare([id]);if(items.Get(id) is null)items.PrepareGm(id);return items.Get(id);}
                catch(Exception e) when(e is InvalidDataException or KeyNotFoundException or FileNotFoundException){return null;}
            }
            return new LocalEvildomWarRules(modes.ToImmutable())
                {Rewards=rewards,Talismans=items?.Talismans,Boosters=boosters.ToImmutable(),PrepareBooster=PrepareBooster};
        }
        catch(Exception e) when(e is InvalidDataException or FileNotFoundException or KeyNotFoundException or OverflowException)
        {return null;}
    }
}
