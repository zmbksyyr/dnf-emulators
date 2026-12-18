using Serve100.Game;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private static async Task ProgressRead()
    {
        var s=await Create("progress-read");
        var f=s.Fixture;
        var account=f.Account;
        var actor=account.Selected!;
        f.Run=new(account.OwnerGuid,account.Epoch,actor.Id,LocalDungeonPhase.Ready,1,[]){RunId=Guid.NewGuid()};
        // An unrelated unreadable expedition document must not suppress an in-room reward update.
        Sql(s,"""
            UPDATE native_adventure_account SET experience=1591800381;
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload)
                SELECT native_id,'adventure_expedition','[]' FROM s9a1_accounts;
            """);
        var request=new LocalAdventureProgressCommand(account.Epoch,actor.Id,actor.Revision,0);
        async Task<LocalAdventureOutcome> Read(LocalAdventureProgressCommand command)
        {
            var effect=await s.Executor.ExecuteAsync(command,f.Context,default);
            var outcome=(LocalAdventureOutcome)effect.Outcome!;
            Check.True(effect.Prepared is null&&outcome.StateChanges.IsEmpty&&outcome.Profile is null&&outcome.Assets is null);
            return outcome;
        }
        Check.True(await Read(request) is {Accepted:true,Progress:{Experience:1591800381,CapsuleExperience:0}});
        Check.True(await Read(request with {Selection=1}) is {Accepted:false,Progress:null});
        foreach(var stale in new[]{account with {OwnerGuid=Guid.NewGuid()},account with {Epoch=account.Epoch+1},
            account with {Phase=LocalEntryPhase.TownLoading},account with {Selected=actor with {Id=0}},
            account with {Selected=actor with {Revision=actor.Revision+1}},account with {AssetRevision=account.AssetRevision+1}})
            Check.True(await f.Store.ReadAdventureProgressAsync(stale,default) is null);
        Sql(s,"DELETE FROM native_adventure_account");
        Check.True(await Read(request) is {Accepted:false,Progress:null});
    }
}
