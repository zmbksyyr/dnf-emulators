using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class OculusGuideBindingTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Oculus four guide characters bind account-wide across relog deletion and weekly reset while normal single stays unbound",AccountLimit);
        yield return("Oculus first guide binding and entry roll back together on account SQL failure then retry exactly once",Rollback);
        yield return("Oculus v13 migration preserves account revision and backfills existing guide admissions without rewarding",Migration);
    }
    private static async Task<LocalAssetsSnapshot> Cold(OculusPartyTests.Fixture f)
    {
        var store=new SqliteStateStore(f.Database);var account=await store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,f.Token);
        return await store.ReadAssetsAsync(account,f.Token);
    }
    private static async Task Release(OculusPartyTests.Fixture f)
    {var old=f.Owner;await old.DisposeAsync();await f.Store.ReleaseOwnerAsync(old.Id,f.Token);}
    private static void Sql(string path,string sql)
    {using var db=OculusPartyTests.Database(path);using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private static async Task Arm(OculusPartyTests.Fixture f,ushort mode=2,bool rejected=false)
    {
        Check.Equal(LocalOculusStatus.Created,((LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusCreateCommand(mode,8,[65],7,true),f.Token)).Outcome!).Result);
        await f.Owner.SubmitAsync(new LocalTownChangeCommand(81,2,700,260,5,81,1),f.Token);
        var result=(LocalOculusOutcome)(await f.Owner.SubmitAsync(new LocalOculusStartCommand(),f.Token)).Outcome!;
        Check.Equal(rejected?LocalOculusStatus.Rejected:LocalOculusStatus.StartArmed,result.Result);
        if(rejected){Check.Equal("The account already bound four Oculus guide characters this week",result.Reason);return;}
        await f.Owner.SubmitAsync(new LocalDungeonSelectCommand(mode==2?400000389U:100002669U),f.Token);
    }
    private static async Task<LocalDungeonOutcome> Enter(OculusPartyTests.Fixture f,ushort mode=2)
        =>(LocalDungeonOutcome)(await f.Owner.SubmitAsync(new LocalDungeonEnterCommand(mode==2?400000389U:100002669U,true,0){Difficulty=4},f.Token)).Outcome!;
    private static async Task Seed(OculusPartyTests.Fixture f)
    {
        using var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),f.Token);login.Commit();var account=login.Proposed;
        using(var list=await f.Store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,f.Token))
        {list.Commit();account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with {Gameplay=account.Characters[0].Gameplay};
        for(int i=1;i<5;i++)
        {using var create=await f.Store.PrepareCreateAsync(account,"OculusExtra"+i,template,1,f.Token);create.Commit();account=create.Proposed;}
        await f.Store.ReleaseOwnerAsync(account.OwnerGuid,f.Token);
        Sql(f.Database,"UPDATE local_entry_characters SET level=100,revision=12");
    }
    private static async Task AccountLimit()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true);await Seed(f);
        for(byte slot=0;slot<4;slot++)
        {
            await f.EnterOwner(slot:slot);await Arm(f);Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
            var saved=await Cold(f);Check.Equal(slot+1,saved.OculusGuideBindings.Length);Check.Equal((long)slot+1,saved.AccountRevision);
            await Release(f);
        }
        // Deletion is independently seeded offline: the persistent account
        // binding must not depend on whether that character still exists.
        Sql(f.Database,"UPDATE local_entry_accounts SET selected_id=NULL,phase=2; DELETE FROM local_entry_characters WHERE id=1");
        await f.EnterOwner(slot:3);var before=await Cold(f);await Arm(f,rejected:true);
        Check.Equal(4,(await Cold(f)).OculusGuideBindings.Length);Check.Equal(before.AccountRevision,(await Cold(f)).AccountRevision);
        await Release(f);await f.EnterOwner(slot:3);await Arm(f,6);Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f,6)).Result);
        Check.Equal(4,(await Cold(f)).OculusGuideBindings.Length);await Release(f);
        f.Clock=new(2026,10,22,0,0,0,TimeSpan.Zero);await f.EnterOwner(slot:3);await Arm(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);var next=await Cold(f);
        Check.Equal(5,next.OculusGuideBindings.Length);Check.Equal(1,next.OculusGuideBindings.Count(row=>row.Week==20261022));
        Check.Equal(5L,next.AccountRevision);
    }
    private static async Task Rollback()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true);await f.EnterOwner();await Arm(f);
        var before=await Cold(f);var account=f.Account;
        Sql(f.Database,"CREATE TRIGGER abort_guide_binding BEFORE UPDATE OF oculus_guide_bindings_json ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'guide binding rollback'); END");
        Check.Equal(LocalDungeonStatus.Rejected,(await Enter(f)).Result);Check.Equal(account,f.Account);
        Check.True(LocalItemRules.SameAssets(before,await Cold(f)));Check.True((await Cold(f)).OculusGuideBindings.IsEmpty);
        Sql(f.Database,"DROP TRIGGER abort_guide_binding");Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);
        var saved=await Cold(f);Check.Equal(1,saved.OculusGuideBindings.Length);Check.Equal(before.AccountRevision+1,saved.AccountRevision);
        Check.Equal(LocalDungeonStatus.EntryReplay,(await Enter(f)).Result);Check.Equal(saved.AccountRevision,(await Cold(f)).AccountRevision);
        Check.Throws<InvalidDataException>(()=>LocalOculusGuideBindingRules.ValidateTransition(saved,saved with {OculusGuideBindings=[]}));
    }
    private static async Task Migration()
    {
        await using var f=await OculusPartyTests.Fixture.Create(admission:true);await f.EnterOwner();await Arm(f);
        Check.Equal(LocalDungeonStatus.EntryStarted,(await Enter(f)).Result);var saved=await Cold(f);long revision=f.Account.Selected!.Revision;
        await Release(f);
        Sql(f.Database,"ALTER TABLE local_entry_accounts DROP COLUMN oculus_guide_bindings_json; UPDATE next_schema_modules SET version=13 WHERE module='local-entry'");
        var migrated=new SqliteStateStore(f.Database);await migrated.InitializeLocalEntryAsync(f.Token);await f.EnterOwner();
        var actual=await Cold(f);Check.Equal(saved.AccountRevision,actual.AccountRevision);Check.Equal(revision,f.Account.Selected!.Revision);
        Check.Equal(1,actual.OculusGuideBindings.Length);Check.True(actual.OculusGuideBindings[0].Legacy);
        Check.Equal(saved.OculusGuideBindings[0].EntryInput,actual.OculusGuideBindings[0].EntryInput);
        Check.Equal(saved.Receipts.Count,actual.Receipts.Count);Check.Equal(saved.Gold,actual.Gold);Check.Equal(saved.Coin,actual.Coin);
    }
}
