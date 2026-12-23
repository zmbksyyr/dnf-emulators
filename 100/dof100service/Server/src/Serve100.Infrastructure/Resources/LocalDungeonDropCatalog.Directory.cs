using System.Collections.Immutable;

namespace Serve100.Infrastructure.Resources;

// 只读投影。复用结算的解析器、分母和单人取整规则，不掷骰、不改倍率、不重新准备物品。
public sealed record LocalDropTableBand(byte MinimumLevel,byte MaximumLevel,uint Basis,ulong[][] Probabilities);
public sealed record LocalDropTableWorld(byte Level,long Probability,int Rows);
public sealed record LocalDropTableWeight(uint Item,uint Weight);
public sealed record LocalDropTableEntry(
    bool Apc,uint Monster,uint Item,byte Mode,ImmutableArray<uint> Probabilities,uint Scale,
    ImmutableArray<uint> Counts,uint ResultLimit,byte MinimumLevel,byte MaximumLevel,sbyte Difficulty,
    LocalDropTableWeight[] Main,LocalDropTableWeight[] Replacement,uint[] DungeonConditions);
public sealed record LocalDropTables(LocalDropTableBand[] Bands,int[]? CandidateCounts,
    LocalDropTableWorld[] Levels,LocalDropTableEntry[] Independent);

public sealed partial class LocalDungeonDropCatalog
{
    public static LocalDropTables ReadTables(PvfResourceProvider resources,LocalDungeonDropCatalog? drops,
        LocalAwakeningMaterialDropCatalog? materials)
    {
        const string ground="etc/itemdropinfo_monseter.etc";
        const int channel=2; // 普通装备，不含额外掉落、宠物装备或怪物专属掉落。
        var snapshot=drops?._snapshot;
        var rules=snapshot?.Native??ParseNative(resources.ReadText(ground,Budget),resources.Probe(ground).Sha256);
        var bands=rules.Probabilities.Select(row=>new LocalDropTableBand(row.MinimumLevel,row.MaximumLevel,row.Per10000[channel],
            Enumerable.Range(0,4).Select(kind=>Enumerable.Range(0,5).Select(difficulty=>
                rules.Scale(row.Per10000[channel],rules.DifficultyBonus[channel*5+difficulty],
                    rules.PartyBonus[channel*4],rules.MonsterBonus[channel*4+kind])).ToArray()).ToArray())).ToArray();
        // 未开启战斗目录时仍可查原表；不要为显示候选数而在 GM 请求里全盘扫描模板。
        int[]? counts=null;
        if(snapshot!=null)
        {
            counts=new int[8];
            foreach(var row in snapshot.AllCandidates)
                if(row.Equipment&&row.CreationWeight>0)counts[row.Rarity]++;
        }
        return new(bands,counts,LocalAwakeningMaterialDropCatalog.ReadTable(resources,materials),
            LocalIndependentDropCatalog.ReadTable(resources,snapshot?.IndependentDrops));
    }
}

public sealed partial class LocalAwakeningMaterialDropCatalog
{
    internal static LocalDropTableWorld[] ReadTable(PvfResourceProvider resources,LocalAwakeningMaterialDropCatalog? catalog)
    {
        var world=catalog?._snapshot?.World??Parse(resources.ReadText("etc/worlddrop.etc",1024*1024));
        // 第一列是等级，第二列初值由后面的权重和覆盖。保留空权重，不替换成觉醒材料子集。
        return world.AllRows.Select(row=>
        {
            long total=0;
            for(int index=3;index<row.Columns.Length;index+=2)total+=row.Columns[index];
            return new LocalDropTableWorld(row.IndexKey,total,(row.Columns.Length-2)/2);
        }).ToArray();
    }
}

public sealed partial class LocalIndependentDropCatalog
{
    internal static LocalDropTableEntry[] ReadTable(PvfResourceProvider resources,LocalIndependentDropCatalog? catalog)
    {
        IEnumerable<Entry> entries=catalog is null
            ?Read(resources.ReadText("etc/independent_drop.etc",1024*1024),new ExternalListReader(resources).Resolve).Entries
            :catalog._entries.Values.SelectMany(group=>group);
        static LocalDropTableWeight[] Pool(ImmutableArray<Candidate> list)
            =>list.Select(row=>new LocalDropTableWeight(row.Item,row.Weight)).ToArray();
        return entries.OrderBy(row=>row.OwnerKind).ThenBy(row=>row.Monster)
            .Select(row=>new LocalDropTableEntry(row.OwnerKind==1,row.Monster,row.DirectItem,row.Flag,row.Probabilities,
                row.Flag==2?ExternalProbabilityDenominator:InlineProbabilityDenominator,
                row.AttemptsByPartySize,row.ResultLimit,row.LevelMin,row.LevelMax,row.Difficulty,
                Pool(row.Main),Pool(row.Replacement),row.DungeonConditions.Order().ToArray())).ToArray();
    }
}
