using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task NativeBatch()
    {
        var drops=new RoomDrops();
        await using var f=await Fixture.Create(5,dropCatalog:drops,nativePlayers:true);
        using var socket=await f.Open();
        await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"BATCH",2);
        await SelectTown(f,socket,id,3);
        await Enter(f,socket,id,6);
        long revision=f.Character.Revision;
        LocalDungeonDeathCommand Hit(ushort actor)=>new(actor,id,Death(actor,id).ToImmutableArray());
        LocalDungeonPickupCommand Take(int index)
        {
            var request=LocalDungeonDropPackets.ReadPickup(BurstPickup(index));
            return new(request.ObjectKey,request.CompleteBody);
        }
        async Task<IModuleOutcome?> Submit(SessionCommand command)=>(await f.Owner.SubmitAsync(command,f.Token)).Outcome;

        long Rows()=>Scalar(f.Database,"SELECT count(*) FROM s9a1_local_receipt_entries");
        Sql(f.Database,"CREATE TABLE write_count(i INTEGER); CREATE TRIGGER count_updates AFTER UPDATE OF revision ON s9a1_local_entry_characters BEGIN INSERT INTO write_count VALUES(1); END;");
        // Keep an unrelated SQLite writer open. Neither an ordinary kill nor a pickup
        // may need it in order to reply. The timer must flush even without another frame.
        using(var blocker=Database(f.Database))
        using(var held=blocker.BeginTransaction())
        {
            Check.True(await Submit(Hit(402)) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
            Check.True(await Submit(Hit(403)) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
            Check.True(await Submit(Take(0)) is LocalDungeonPickupOutcome {Result:LocalDungeonPickupStatus.Accepted});
            Check.True(await Submit(Take(1)) is LocalDungeonPickupOutcome {Result:LocalDungeonPickupStatus.Accepted});
            Check.Equal(4,f.Assets.Receipts.Count);
            Check.Equal(0L,Rows());
            held.Rollback();
        }
        while(Rows()==0&&f.Owner.Snapshot.Active)await Task.Delay(10,f.Token);
        Check.Equal(4L,Rows());Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM write_count"));
        Check.Equal(20L,Scalar(f.Database,"SELECT experience FROM native_progress"));
        Check.Equal(17L,f.Assets.Gold);
        Check.Equal(revision+4,f.Character.Revision);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,f.Token)));
        Check.True(await Submit(Hit(402)) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Replay});
        Check.True(await Submit(Take(0)) is LocalDungeonPickupOutcome {Result:LocalDungeonPickupStatus.Replay});
        Check.Equal(4L,Rows());Check.Equal(2,drops.Calls);

        // Force a GM revision between publication and flush. The old owner is
        // retired rather than allowed to overwrite it or append any stale reward.
        Check.True(await Submit(Hit(404)) is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
        Sql(f.Database,"UPDATE s9a1_local_entry_characters SET gold=9876,revision=revision+1");
        var owner=f.Owner;
        await owner.Completion.WaitAsync(f.Token);
        Check.True(!owner.Snapshot.Active&&owner.UncertainCommit!=null);
        Check.Equal(9876L,Scalar(f.Database,"SELECT gold FROM s9a1_local_entry_characters"));
        Check.Equal(4L,Rows());
        await f.Logs!.DisposeAsync();
        Check.Equal(2L,Scalar(f.Database+".combat.db","SELECT count(*) FROM events WHERE kind='Death'"));
    }

    // 队友击杀和清房也只改内存，写锁被占时照常回复，之后一次落盘。
    private static async Task NativeBatchParty()
    {
        const int count=6;
        await using var f=await Fixture.Create(count,dropCatalog:new RoomDrops(),nativePlayers:true);
        using var socket=await f.Open();
        await LocalEntryTests.List(socket);
        ushort id=await LocalEntryTests.Create(socket,"SQUAD",2),mate=checked((ushort)(id+1));
        await SelectTown(f,socket,id,3);
        await Enter(f,socket,id,6);
        await f.Owner.SubmitAsync(new LocalDungeonPartyRosterCommand(f.Run.RunId,2,[id,mate]),f.Token);
        long revision=f.Character.Revision;
        long Rows()=>Scalar(f.Database,"SELECT count(*) FROM s9a1_local_receipt_entries");
        Sql(f.Database,"CREATE TABLE write_count(i INTEGER); CREATE TRIGGER count_updates AFTER UPDATE OF revision ON s9a1_local_entry_characters BEGIN INSERT INTO write_count VALUES(1); END;");
        using(var blocker=Database(f.Database))
        using(var held=blocker.BeginTransaction())
        {
            for(int i=0;i<count;i++)
            {
                ushort actor=(ushort)(402+i),killer=i%2==0?mate:id;
                Check.True((await f.Owner.SubmitAsync(new LocalDungeonDeathCommand(actor,killer,Death(actor,killer).ToImmutableArray()),f.Token))
                    .Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
            }
            Check.Equal(0L,Rows());
            held.Rollback();
        }
        while(Rows()==0&&f.Owner.Snapshot.Active)await Task.Delay(10,f.Token);
        Check.Equal((long)count,Rows());Check.Equal(1L,Scalar(f.Database,"SELECT count(*) FROM write_count"));
        Check.Equal(revision+count,f.Character.Revision);
        Check.Equal(count*10L,Scalar(f.Database,"SELECT experience FROM native_progress"));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,f.Token)));
    }

    private static async Task NativeBatchClose()
    {
        foreach(bool fail in new[]{false,true})
        {
            await using var f=await Fixture.Create(6,dropCatalog:new RoomDrops(),nativePlayers:true);
            using var socket=await f.Open();
            await LocalEntryTests.List(socket);
            ushort id=await LocalEntryTests.Create(socket,"DRAIN",2);
            await SelectTown(f,socket,id,3);
            await Enter(f,socket,id,6);
            if(fail)Sql(f.Database,"""
                CREATE TRIGGER fail_second_receipt BEFORE INSERT ON s9a1_local_receipt_entries
                WHEN (SELECT count(*) FROM s9a1_local_receipt_entries)=1
                BEGIN SELECT RAISE(ABORT,'second receipt'); END;
                """);
            var owner=f.Owner;
            foreach(ushort actor in new ushort[]{402,403})
                Check.True((await owner.SubmitAsync(new LocalDungeonDeathCommand(actor,id,Death(actor,id).ToImmutableArray()),f.Token))
                    .Outcome is LocalDungeonCombatOutcome {Result:LocalDungeonCombatStatus.Accepted});
            owner.Cancel();
            await owner.Completion.WaitAsync(f.Token);
            Check.Equal(fail,owner.UncertainCommit!=null);
            Check.Equal(fail?0L:2L,Scalar(f.Database,"SELECT count(*) FROM s9a1_local_receipt_entries"));
            Check.Equal(fail?0L:2L,Scalar(f.Database,"SELECT count(*) FROM s9a1_local_receipt_index"));
            Check.Equal(fail?0L:20L,Scalar(f.Database,"SELECT experience FROM native_progress"));
            Check.Equal(0L,Scalar(f.Database,"SELECT count(*) FROM s9a1_pending"));
        }
    }
}
