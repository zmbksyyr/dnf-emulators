using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class LocalGmWebOfflineTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Web GM offline Cera and level persist, reject conflicting intents and replay after login",OfflineValues);
        yield return("Web GM offline experience follows growth and a revision-bound reset refunds purchased skills only once",OfflineProgression);
        yield return("Web GM offline requests cannot take over a real login or reuse a stale roster",LoginFence);
        yield return("Web GM updates the roster and shared wallet without switching the current character",OtherCharacter);
    }

    private static LocalGmWalletGrantCommand Credit(ushort character=1)
    {
        var bytes=Guid.NewGuid().ToByteArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes,character);
        bytes[2]=0x57;bytes[3]=0x31;
        return new("local",character,1234,0,new Guid(bytes),"Web GM Cera test");
    }

    private static LocalGmLevelGrantCommand Level(ushort character=1)
        =>new("local",character,5,Guid.NewGuid(),"Web GM level test");

    private static async Task<LocalGmOutcome> Offline(GameSession session,SessionCommand intent)
    {
        var result=await session.SubmitAsync(new LocalGmWebValueCommand(intent));
        var outcome=(LocalGmWebValueOutcome)result.Outcome!;
        Check.True(outcome.StateChanges.IsEmpty);
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>() is null);
        Check.True(session.Snapshot.Get<LocalAssetsSnapshot>() is null);
        return outcome.Target;
    }

    private static async Task OfflineValues()
    {
        var f=await LocalGmGameTests.New("web-offline-values");
        var before=f.Assets;
        long epoch=f.Account.Epoch;
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        var credit=Credit();
        var level=Level();
        await using(var unauthorized=new GameSession(8,f.Executor(policy:new LocalGmPolicy([]))))
        {
            Check.Equal(LocalGmStatus.Forbidden,(await Offline(unauthorized,credit)).Result);
        }
        await using(var session=new GameSession(8,f.Executor()))
        {
            Check.Equal(LocalGmStatus.Rejected,(await Offline(session,credit with {GoldAmount=-1})).Result);
            var paid=await Offline(session,credit);
            Check.Equal(LocalGmStatus.Granted,paid.Result);
            Check.Equal(before.Cera+credit.CeraAmount,paid.Assets!.Cera);
            Check.Equal(LocalGmStatus.Replay,(await Offline(session,credit)).Result);
            Check.Equal(LocalGmStatus.Rejected,(await Offline(session,credit with {CeraAmount=999})).Result);
            Check.Equal(LocalGmStatus.Granted,(await Offline(session,level)).Result);
            Check.Equal(LocalGmStatus.Replay,(await Offline(session,level)).Result);
            Check.Equal(LocalGmStatus.Rejected,(await Offline(session,level with {Level=6})).Result);
        }

        using(var web=new LocalGmOperatorService(Program.Work,new(["local"]),
            NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor()))
        {
            var walletReply=await web.ChangeWalletAsync(credit,default);
            Check.Equal("Replay",walletReply.Status);
            Check.True(walletReply.ReadBack);
            Check.Equal(before.Cera+credit.CeraAmount,walletReply.CurrentCera);
            var levelReply=await web.ChangeProgressionAsync(level,default);
            Check.Equal("Replay",levelReply.Status);
            Check.True(levelReply.ReadBack);
            Check.Equal(level.Level,levelReply.Level);
            var gold=Credit() with {CeraAmount=0,GoldAmount=300,ExpectedBalance=before.Gold};
            Check.Equal(before.Gold+300,(await web.ChangeWalletAsync(gold,default)).CurrentGold);
            Check.Equal("Replay",(await web.ChangeWalletAsync(gold,default)).Status);
            Check.Equal("Rejected",(await web.ChangeWalletAsync(gold with {OperationId=Credit().OperationId},default)).Status);
            var debit=new LocalGmWalletDecreaseCommand("local",1,0,125,Credit().OperationId,"Offline debit");
            Check.Equal(before.Gold+175,(await web.ChangeWalletAsync(debit,default)).CurrentGold);
            Check.Equal("Replay",(await web.ChangeWalletAsync(debit,default)).Status);
            Check.True((await web.ChangeProgressionAsync(new LocalGmSetSpCommand("local",1,70,Guid.NewGuid(),"SP"),default)).ReadBack);
            Check.True((await web.ChangeProgressionAsync(new LocalGmSetTpCommand("local",1,12,Guid.NewGuid(),"TP"),default)).ReadBack);
            var fatigue=await web.ChangeProgressionAsync(new LocalGmResetFatigueCommand("local",1,Guid.NewGuid(),"fatigue"),default);
            Check.Equal((ushort)156,fatigue.CurrentFatigue);
        }

        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(epoch+1,f.Account.Epoch);
        var character=f.Account.Characters.Single();
        Check.Equal(level.Level,character.Level);
        Check.Equal(400UL,character.Gameplay.Progression.Experience);
        Check.Equal((ushort)70,character.Gameplay.Progression.Sp);
        Check.Equal((ushort)12,character.Gameplay.Progression.Tp);
        Check.Equal((ushort)156,character.Gameplay.Progression.Fatigue);
        Check.Equal(1005L,character.Stats.Values["hp_max"]);
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=character},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(before.Cera+credit.CeraAmount,f.Assets.Cera);
        Check.Equal(before.Gold+175,f.Assets.Gold);
        Check.Equal(before.Receipts.Count+7,f.Assets.Receipts.Count);
        // The regular selected-owner paths must see the same permanent receipts.
        foreach(SessionCommand intent in new SessionCommand[]{credit,level})
        {
            var replay=f.Apply(await f.Executor().ExecuteAsync(intent,f.Context,default));
            Check.Equal(LocalGmStatus.Replay,((LocalGmOutcome)replay.Outcome!).Result);
        }
        await f.ColdUnchanged(f.Assets);
    }

    private static async Task OfflineProgression()
    {
        var f=await LocalGmGameTests.New("web-offline-progress");
        var initial=f.Account.Selected!;
        var skills=new LocalSkillsExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        var buy=new LocalSkillTrainCommand(new(0,0,[new(10,1,false)]));
        var learned=(LocalGameplayOutcome)f.Apply(await skills.ExecuteAsync(buy,f.Context,default)).Outcome!;
        Check.Equal(LocalGameplayStatus.Learned,learned.Result);
        var trained=f.Account.Selected!;
        Check.True(trained.Gameplay.Progression.Sp<initial.Gameplay.Progression.Sp);
        using var web=new LocalGmOperatorService(Program.Work,new(["local"]),
            NullLogger<LocalGmOperatorService>.Instance,webExecutor:()=>f.Executor());
        var reset=new LocalGmResetSkillsCommand("local",trained.Id,trained.Revision);
        var exp=new LocalGmExperienceGrantCommand("local",trained.Id,450,Guid.NewGuid(),"Offline experience");
        // The database still belongs to a live session absent from this operator's registry.
        Check.Equal("LeaseLost",(await web.ResetSkillsAsync(reset.Account,reset.Character,reset.Revision,default)).Status);
        Check.Equal("LeaseLost",(await web.ChangeProgressionAsync(exp,default)).Status);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        Check.Equal("Rejected",(await web.ResetSkillsAsync(reset.Account,reset.Character,initial.Revision,default)).Status);
        Check.Equal("SkillsReset",(await web.ResetSkillsAsync(reset.Account,reset.Character,reset.Revision,default)).Status);
        Check.Equal("Rejected",(await web.ResetSkillsAsync(reset.Account,reset.Character,reset.Revision,default)).Status);
        var result=await web.ChangeProgressionAsync(exp,default);
        Check.True(result.ReadBack);
        Check.Equal("Granted",result.Status);
        Check.Equal((byte)5,result.Level);
        Check.Equal((ushort)41,result.Sp);
        Check.Equal("Replay",(await web.ChangeProgressionAsync(exp,default)).Status);
        Check.Equal("Rejected",(await web.ChangeProgressionAsync(exp with {Experience=455},default)).Status);
        Check.Equal("Rejected",(await web.ChangeProgressionAsync(exp with {Experience=399,OperationId=Guid.NewGuid()},default)).Status);
        Check.Equal("Unchanged",(await web.ResetSkillsAsync(reset.Account,reset.Character,result.CharacterRevision,default)).Status);
        using var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default);
        login.Commit();
        var saved=login.Proposed.Characters.Single();
        Check.Equal(450UL,saved.Gameplay.Progression.Experience);
        Check.Equal(result.CharacterRevision,saved.Revision);
        Check.Equal(result.Sp,saved.Gameplay.Progression.Sp);
        Check.True(saved.Gameplay.Skills.All(skill=>skill.Id!=10));
    }

    private static CommandContext Roster(LocalAccountSnapshot account)=>new(account.OwnerGuid,
        new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account)));

    private static async Task ReturnToList(LocalGmGameTests.Fixture f)
    {
        using var write=await f.Store.PrepareSaveAsync(f.Account,
            f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default);
        write.Commit();f.Account=write.Proposed;
    }

    private static async Task LoginFence()
    {
        var f=await LocalGmGameTests.New("web-offline-fence");
        await ReturnToList(f);
        var stale=Roster(f.Account);
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        await using var session=new GameSession(8,f.Executor());
        LocalAccountSnapshot owner;
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();owner=login.Proposed;}
        var denied=await Offline(session,Credit());
        Check.True(denied.Result is LocalGmStatus.LeaseLost or LocalGmStatus.Rejected);
        var effect=await f.Executor().ExecuteAsync(new LocalGmWebValueCommand(Level()),stale,default);
        using var prepared=effect.Prepared;
        Check.True(prepared is null);
        var result=(LocalGmWebValueOutcome)effect.Outcome!;
        Check.True(result.Target.Result is LocalGmStatus.LeaseLost or LocalGmStatus.Rejected);
        Check.True(result.StateChanges.IsEmpty);
        var current=await f.Store.ReadLocalEntryAsync(owner.OwnerGuid,owner.Epoch,default);
        Check.Equal(owner.Phase,current.Phase);
        Check.True(current.Selected is null);
        Check.Equal(owner.Cera,current.Cera);
        Check.Equal(owner.Characters.Single().Level,current.Characters.Single().Level);
    }

    private static async Task OtherCharacter()
    {
        var f=await LocalGmGameTests.New("web-offline-roster");
        await ReturnToList(f);
        var original=f.Account.Characters.Single();
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"GmOther",
            template with {Stats=original.Stats,Gameplay=original.Gameplay},2,default))
        {create.Commit();f.Account=create.Proposed;}
        var other=f.Account.Characters.Single(c=>c.Id!=original.Id);
        var level=Level(other.Id);
        var roster=f.Apply(await f.Executor().ExecuteAsync(new LocalGmWebValueCommand(level),Roster(f.Account),default));
        Check.Equal(LocalGmStatus.Granted,((LocalGmWebValueOutcome)roster.Outcome!).Target.Result);
        Check.True(roster.Outcome!.StateChanges.All(state=>state is not LocalAssetsSnapshot));
        Check.Equal(LocalEntryPhase.CharacterList,f.Account.Phase);
        Check.True(f.Account.Selected is null);
        Check.Equal(level.Level,f.Account.Characters.Single(c=>c.Id==other.Id).Level);

        using(var select=await f.Store.PrepareSaveAsync(f.Account,
            f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==original.Id)},false,default))
        {select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var active=f.Assets;
        var credit=Credit(other.Id);
        var granted=f.Apply(await f.Executor().ExecuteAsync(new LocalGmWebValueCommand(credit),f.Context,default));
        Check.Equal(LocalGmStatus.Granted,((LocalGmWebValueOutcome)granted.Outcome!).Target.Result);
        Check.Equal(original.Id,f.Account.Selected!.Id);
        Check.Equal(original.Level,f.Account.Selected!.Level);
        Check.Equal(original.Id,f.Assets.CharacterId);
        Check.Equal(active.Cera+credit.CeraAmount,f.Account.Cera);
        Check.Equal(f.Account.Cera,f.Assets.Cera);
        Check.Equal(f.Account.AssetRevision,f.Assets.AccountRevision);
        Check.Equal(active.Receipts.Count,f.Assets.Receipts.Count);
        await f.ColdUnchanged(f.Assets);
    }
}
