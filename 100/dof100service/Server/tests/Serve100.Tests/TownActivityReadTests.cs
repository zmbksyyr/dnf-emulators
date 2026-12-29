using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class TownActivityReadTests
{
    internal static async Task Measure()
    {
        await using var f=await ActivityFixture.New("town-activity",(_,inner,_)=>inner,reuseConnections:true);
        try
        {
            var actor=f.Account.Selected!;
            var cleared=Enumerable.Range(10000,2905).ToImmutableDictionary(i=>(ushort)i,_=>(byte)1);
            actor=actor with {Level=100,Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=cleared}}};
            var grants=Enumerable.Range(0,96).Select(i=>
            {
                ushort first=(ushort)(57+i/32*48);
                var template=new LocalItemTemplate((uint)(1070+i),LocalItemKind.Stackable,first,(ushort)(first+47),
                    ushort.MaxValue,9999,0,1,1,new string('A',64));
                return new LocalAssetGrant(template,1,new(0,0));
            }).ToImmutableArray();
            var next=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new(),nextCharacter:actor);
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,actor,next,default))
            {
                write.Commit();
                await f.Reseed(write.ProposedAccount);
            }
            Check.Equal(96,f.Assets.Items.Length);
            Check.Equal(2905,f.Account.Selected!.Gameplay.Quests.Cleared.Count);
            await Compare(f);
        }
        finally{await f.Store.CheckpointPlayersAsync(default);}
    }

    // Same player, clock, connection pool and database. Each round starts with a new
    // snapshot. The control supplies equal but distinct instances to each read.
    private static async Task Compare(ActivityFixture f)
    {
        const int warmup=3,rounds=20;
        var store=f.Store;
        async Task<object?[]> Read(LocalAccountSnapshot[] owners)=>
        [
            await store.ReadFissureWatcherAsync(owners[0],default),
            await store.ReadProperDungeonAsync(owners[1],default),
            await store.ReadPeriodConnectionAsync(owners[2],default),
            await store.ReadDailyAttendanceAsync(owners[3],default),
            await store.ReadWeeklyMissionAsync(owners[4],default),
            await store.ReadPcRoomAsync(owners[5],default),
            await store.ReadFestivalAttendanceAsync(owners[6],default)
        ];

        // First attendance access creates the start date. Keep this write and all
        // serialization outside the measured interval.
        var initial=await Read(Enumerable.Repeat(f.Account,7).ToArray());
        Check.True(initial.All(state=>state!=null));
        byte[] expected=JsonSerializer.SerializeToUtf8Bytes(initial);
        var timings=new[]{new double[rounds],new double[rounds]};
        long[] bytes=[0,0];
        for(int i=-warmup;i<rounds;i++)
        for(int pass=0;pass<2;pass++)
        {
            int mode=(i+pass)&1;
            var account=f.Account with {};
            var owners=Enumerable.Range(0,7).Select(_=>mode==0?account with {}:account).ToArray();
            long startBytes=GC.GetTotalAllocatedBytes(true);
            long start=Stopwatch.GetTimestamp();
            var result=await Read(owners);
            double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long allocated=GC.GetTotalAllocatedBytes(true)-startBytes;
            Check.Bytes(expected,JsonSerializer.SerializeToUtf8Bytes(result));
            if(i<0)continue;
            timings[mode][i]=elapsed;
            bytes[mode]+=allocated;
        }
        for(int mode=0;mode<2;mode++)
        {
            var times=timings[mode];
            Array.Sort(times);
            Console.WriteLine($"TOWN-ACTIVITY mode={(mode==0?"distinct":"shared")} reads=7 items=96 quests=2905 warmup={warmup} rounds={rounds} p50Ms={(times[9]+times[10])/2:F3} p95Ms={times[18]:F3} bytesPerRound={bytes[mode]/rounds}");
        }
    }
}
