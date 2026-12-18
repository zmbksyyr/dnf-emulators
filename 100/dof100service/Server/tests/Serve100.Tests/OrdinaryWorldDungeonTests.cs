using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class OrdinaryWorldDungeonTests
{
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual100 towers Anton Luke and Tybors ordinary world rows prepare reachable definitions and drops",Actual);}
    private static Task Actual()
    {
        using var p=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(p);var quests=new LocalQuestCatalog(p);quests.Prepare();
        var prepared=new LocalDungeonCatalog(p,quests,itemTemplates:items).PreparedDefinitions();
        // 冥灵之塔、极限的祭坛、安徒恩普通四张、卢克五张、泰波尔斯崩坏的乐园。
        uint[] expected=[100002473,11007,9595,9596,9597,9599,190,191,192,193,194,291100320,291100322];
        foreach(uint id in expected)
        {
            // 卢克另有主线任务变体，这里只看不挂任务的普通迷宫。
            var row=prepared.Single(d=>d.Id==id&&d.QuestConnections.IsEmpty);
            LocalMainlineDungeonCatalog.RequireReachable(row);
            Check.Equal(id is >=190 and <=194,row.AllowsOrdinaryMonsterDrops);
        }
        // 专门的塔格式仍不开放，避免用普通迷宫规则错误进入。
        foreach(uint id in new uint[]{5115,7601,337,11006})Check.True(prepared.All(d=>d.Id!=id));
        var drops=new LocalDungeonDropCatalog(p,new LocalPvfItemTemplates(p));
        Check.True(drops.Prepare(prepared.Where(d=>expected.Contains(d.Id)).ToImmutableArray())>0);
        return Task.CompletedTask;
    }
}
