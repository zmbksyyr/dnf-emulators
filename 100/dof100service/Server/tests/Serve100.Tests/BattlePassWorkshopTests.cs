using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class BattlePassWorkshopTests
{
    public static async Task Enable(QuestCinematicTests.Fixture f)
        =>(f.Account,f.Assets)=await Enable(f.Store,f.Account,f.Assets);

    public static async Task<(LocalAccountSnapshot,LocalAssetsSnapshot)> Enable(
        SqliteStateStore store,LocalAccountSnapshot account,LocalAssetsSnapshot assets)
    {
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var pass=BattlePassMissionTests.Definition();
        pass=pass with
        {
            DailyMissionRows=[ImmutableArray.Create(1,2,3,4,8,20)],
            WeeklyMissionRows=[ImmutableArray.Create(23,24,25,26,38,40)],
            Missions=pass.Missions.SetItem(8,new(8,3,200,17,"disassemble",-1))
                .SetItem(38,new(38,9,4500,17,"disassemble",-1))
                .SetItem(20,new(20,1,200,19,"emblems",-1)).SetItem(40,new(40,3,4500,19,"emblems",-1))
                .SetItem(61,new(61,8,2000,41,"compound avatars",-1))
                .SetItem(62,new(62,8,2000,42,"disassemble avatar",-1))
                .SetItem(63,new(63,2,800,20,"higher-grade emblem",2))
        };
        store.BindBattlePassDefinition(pass,()=>now);
        var plan=LocalBattlePassMissionRules.PlanRefresh(account,assets,pass,now);
        using var write=await store.PrepareBattlePassMissionAsync(account,assets,plan,default);
        write.Commit();return(write.ProposedAccount,write.ProposedAssets);
    }
    public static void Verify(LocalAccountSnapshot account,LocalAssetsSnapshot assets,
        int gear=0,int emblems=0,int compound=0,int disjoint=0)
    {
        var state=account.Premium.BattlePass.MissionState;
        Check.Equal(state,assets.Premium.BattlePass.MissionState);
        Check.Equal(gear,state.Daily.Single(r=>r.Id==8).Progress);
        Check.Equal(gear,state.Weekly.Single(r=>r.Id==38).Progress);
        Check.Equal(emblems,state.Daily.Single(r=>r.Id==20).Progress);
        Check.Equal(emblems,state.Weekly.Single(r=>r.Id==40).Progress);
        Check.Equal(compound,state.Season.Single(r=>r.Id==61).Progress);
        Check.Equal(disjoint,state.Season.Single(r=>r.Id==62).Progress);
        Check.Equal(0,state.Season.Single(r=>r.Id==63).Progress);
    }
}
