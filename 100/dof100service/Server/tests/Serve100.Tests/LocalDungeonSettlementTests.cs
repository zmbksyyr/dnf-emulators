using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalDungeonSettlementTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Dungeon settlement independent native39B/53B requests and full261B empty reward consumer",Wire);
        yield return("Dungeon EXP strict native table and inherited local level/type rounding without fallback",Experience);
        yield return("Dungeon settlement actual SQLite kill totals handshake exact duplicate and changed-body rejection",Storage);
        yield return("Dungeon settlement actual SQL rollback CAS unknown commit cold receipt and inactive-run refusal",Failures);
        yield return("Dungeon settlement72 shares prepared town return rollback duplicate35 barrier and stale-run refusal",Exit);
    }
    private static Task Wire()
    {
        var confirmation=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(confirmation.AsSpan(2),403);confirmation[38]=77;
        var boss=LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation);Check.Equal((ushort)403,boss.Actor);Check.Bytes(confirmation,boss.CompleteBody.ToArray());
        foreach(int bad in new[]{0,38,40})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(new byte[bad]));
        confirmation[4]=1;Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation));confirmation[4]=0;
        confirmation[12]=1;Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadBossConfirmation(confirmation));
        foreach(int size in new[]{42,46,49,53,60})
        {var body=new byte[size];body[10]=23;var play=LocalDungeonSettlementPackets.ReadPlayResult(body);Check.Equal((byte)23,play.RankPoint);Check.Bytes(body,play.CompleteBody.ToArray());}
        foreach(int size in new[]{0,41,43,44,45,47,48,46+7*256})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadPlayResult(new byte[size]));
        Check.Bytes([1,1,147,1],LocalDungeonSettlementPackets.BossConfirmed(403));Check.Bytes([0],LocalDungeonSettlementPackets.Entry());
        Check.Bytes(Convert.FromHexString("00443322110017010134124433221100"),LocalDungeonSettlementPackets.PlayResult(0x1234,0x11223344,23));
        var expectedProfile=new byte[87];Convert.FromHexString("0264000000000000000700070003000300").CopyTo(expectedProfile,0);
        Check.Bytes(expectedProfile,LocalDungeonSettlementPackets.CharacterState(2,100,7,3));
        // Independent fixed offsets documented by the native consumer, not another builder.
        var expectedReward=new byte[261];expectedReward[4]=1;expectedReward[139]=1;expectedReward[195]=1;
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(143),20);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(147),30);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(151),40);
        BinaryPrimitives.WriteUInt32LittleEndian(expectedReward.AsSpan(197),100);
        var reward=LocalDungeonSettlementPackets.ClearReward(10,20,30,40);Check.Bytes(expectedReward,reward);
        Check.Throws<OverflowException>(()=>LocalDungeonSettlementPackets.ClearReward(uint.MaxValue,1,0,0));
        Check.Bytes(Convert.FromHexString("019000FFFFFFFFFFFFFFFFFFFFFFFFFFFF"),LocalDungeonSettlementPackets.CardLayout(144));
        var card=new byte[33];card[0]=1;for(int i=0;i<8;i++){card[1+i*4]=(byte)(i==0?0:255);card[2+i*4]=255;}
        Check.Bytes(card,LocalDungeonSettlementPackets.EmptyFreeCard());
        LocalDungeonSettlementPackets.ReadEmptyFreeCard([0]);LocalDungeonSettlementPackets.ReadEmptyFreeCard([0,0]);
        foreach(byte[] invalid in new byte[][]{[],[1],[0,1],[1,0],[0,0,0]})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadEmptyFreeCard(invalid));
        foreach(byte option in new byte[]{0,1,2,3}){var exit=LocalDungeonSettlementPackets.ReadExit([1,option,99]);Check.Equal(option,exit.Option);Check.Bytes([1,1,option],LocalDungeonSettlementPackets.Exit(1,option));}
        foreach(byte[] invalid in new byte[][]{[],[1],[0,0],[1,4],[1,0,0,0]})Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadExit(invalid));
        Check.Throws<ProtocolException>(()=>LocalDungeonSettlementPackets.ReadEmpty([0]));return Task.CompletedTask;
    }
    private static Task Experience()
    {
        var levels=LocalDungeonExperienceCatalog.Parse("#PVF_File\n1 229\n2 200\n3 300\n10 1000\n");
        Check.Equal(229U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1));
        Check.Equal(458U,LocalDungeonExperienceCatalog.Reward(levels,1,1,1,1));
        Check.Equal(687U,LocalDungeonExperienceCatalog.Reward(levels,1,1,2,1));
        Check.Equal(916U,LocalDungeonExperienceCatalog.Reward(levels,1,1,3,1));
        Check.Equal(336U,LocalDungeonExperienceCatalog.Reward(levels,3,1,0,1));
        Check.Equal(114U,LocalDungeonExperienceCatalog.Reward(levels,1,6,0,1));
        Check.Equal(11U,LocalDungeonExperienceCatalog.Reward(levels,1,8,0,1));
        Check.Equal(50U,LocalDungeonExperienceCatalog.Reward(levels,10,1,0,0.1m));
        Check.Equal(1U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,0.001m));
        Check.Equal(457U,LocalDungeonExperienceCatalog.Reward(levels,1,1,0,1.999m));
        Check.Equal(64906U,LocalDungeonExperienceCatalog.Parse("255 48846 256 49182 300 64906")[300]);
        foreach(string malformed in new[]{"","1","1 0","1 229 1 230","65536 2","1 -2","1 2.5","[unexpected]\n1 2","0 0"})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.Parse(malformed));
        foreach(var input in new (uint Monster,uint Player,uint Type,decimal Rate)[]{(4,1,0,1),(0,1,0,1),(1,0,0,1),(1,1,4,1),(1,1,0,0),(1,1,0,-1)})
            Check.Throws<InvalidDataException>(()=>LocalDungeonExperienceCatalog.Reward(levels,input.Monster,input.Player,input.Type,input.Rate));
        return Task.CompletedTask;
    }
    private sealed class Exp : ILocalDungeonExperienceCatalog
    {public string Hash=>new('B',64);public uint Reward(uint monster,uint player,uint type,decimal multiplier)=>20*(type+1);}
    private sealed class Fixture
    {
        public required string Path;
        public required SqliteStateStore Store;
        public required LocalAccountSnapshot Account;
        public required LocalAssetsSnapshot Assets;
        public required LocalDungeonState Run;
        public LocalDungeonSettlementState? Settlement;
        public LocalTownRecovery? Recovery;
        public CommandContext Context=>new(Account.OwnerGuid,new(true,0,null,
            ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets)
                .Add(typeof(LocalDungeonState),Run).SetItem(typeof(LocalDungeonSettlementState),Settlement??LocalDungeonSettlementState.Empty)
                .SetItem(typeof(LocalTownRecovery),Recovery??LocalTownRecovery.Empty)));
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;
            var actual=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in actual.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot a:Account=a;break;case LocalAssetsSnapshot a:Assets=a;break;case LocalDungeonState r:Run=r;break;case LocalDungeonSettlementState s:Settlement=s;break;case LocalTownRecovery r:Recovery=r;break;}
            return actual;
        }
    }
    private static async Task<Fixture> Seed(string name)
    {
        string path=System.IO.Path.Combine(Program.Work,"settlement-"+name+"-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new CommerceIntegrationTests.Characters().Get(0)! with {Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=new(0,7,3,0,144,156,20261011,100,80)}};
        using(var write=await store.PrepareCreateAsync(account,"结算夹具",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3)]);
        var definition=new LocalDungeonDefinition(3,1,0,0,0,room){ResourceHash=new('A',64),ExperienceMultiplier=1};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],definition,123)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        return new(){Path=path,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,default),Run=run};
    }
    private static async Task Kill(Fixture f,ushort actor)
    {
        var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected!.Id);
        var command=new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray());
        var executor=new LocalDungeonCombatExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),new LocalGameplayRulesTests.ProgressionCatalog(),new Exp(),new FoundationExecutor(),enabled:true);
        var effect=await executor.ExecuteAsync(command,f.Context,default);Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Expected combat preparation");f.Apply(effect);
    }
    private static LocalDungeonBossConfirmationCommand Boss(byte opaque=0)
    {var body=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),403);body[38]=opaque;return new(403,body.ToImmutableArray());}
    private static LocalDungeonPlayResultCommand Play(byte opaque=0)
    {var body=new byte[53];body[10]=23;body[^1]=opaque;return new(23,body.ToImmutableArray());}
    private static async Task<LocalDungeonSettlementOutcome> Execute(Fixture f,SessionCommand command,ILocalAssetsStore? store=null)
    {
        var executor=new LocalDungeonSettlementExecutor(f.Store,store??f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        var effect=await executor.ExecuteAsync(command,f.Context,default);
        return (LocalDungeonSettlementOutcome)f.Apply(effect).Outcome!;
    }
    private static async Task Storage()
    {
        var f=await Seed("exact");
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        await Kill(f,403);Check.True(!f.Run.DungeonCleared);Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        await Kill(f,402);Check.True(f.Run.DungeonCleared);Check.Equal(100U,f.Account.Selected!.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        long enteredRevision=f.Account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.EntryReplay,(await Execute(f,Boss())).Result);Check.Equal(enteredRevision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss(1))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Completed,(await Execute(f,Play())).Result);
        long completedRevision=f.Account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ResultReplay,(await Execute(f,Play())).Result);Check.Equal(completedRevision,f.Account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Play(1))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Scroll,(await Execute(f,new LocalDungeonCardScrollCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,new LocalDungeonEmptyFreeCardCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.Layout,(await Execute(f,new LocalDungeonCardLayoutCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.EmptyCard,(await Execute(f,new LocalDungeonEmptyFreeCardCommand())).Result);
        Check.Equal(LocalDungeonSettlementStatus.EmptyCard,(await Execute(f,new LocalDungeonEmptyFreeCardCommand())).Result);
        Check.Equal(completedRevision,f.Account.Selected.Revision);Check.Equal(100U,f.Account.Selected.Gameplay.Progression.Experience);Check.Equal((byte)2,f.Account.Selected.Level);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(0,LocalItemRules.All(f.Assets).Length);
        var durable=await new SqliteStateStore(f.Path).ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await new SqliteStateStore(f.Path).ReadAssetsAsync(durable,default);
        Check.Equal(4,assets.Receipts.Count);Check.Equal(completedRevision,durable.Selected!.Revision);Check.Equal(100U,durable.Selected.Gameplay.Progression.Experience);
        var entry=assets.Receipts[LocalDungeonSettlementRules.EntryKey(f.Run)];var result=assets.Receipts[LocalDungeonSettlementRules.ResultKey(f.Run)];
        Check.True(entry.Revision>0 && result.Revision>entry.Revision);Check.True(entry.Grants.IsEmpty && result.Grants.IsEmpty);
        Check.Equal(0U,JsonSerializer.Deserialize<LocalDungeonSettlementReceiptResult>(result.Result)!.ClearExperienceAward);
        var original=f.Run;f.Run=f.Run with {Phase=LocalDungeonPhase.Loading};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {InitializedRooms=ImmutableHashSet<(byte,byte)>.Empty};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {RunId=Guid.NewGuid()};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
        f.Run=original with {MonsterExperienceTotals=[0,0,0,80]};Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,Boss())).Result);
    }
    private static void Sql(string path,string sql)
    {using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();}
    private sealed class UnknownStore(ILocalAssetsStore inner,IOException cause) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)=>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>new UnknownWrite(await inner.PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token),cause);
        private sealed class UnknownWrite(IPreparedLocalAssetsWrite inner,IOException cause) : IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;public void Commit(){inner.Commit();throw cause;}public void Dispose()=>inner.Dispose();}
    }
    private static async Task Failures()
    {
        var f=await Seed("failure");await Kill(f,402);await Kill(f,403);long revision=f.Account.Selected!.Revision;
        Sql(f.Path,"CREATE TRIGGER settlement_fail BEFORE UPDATE ON local_entry_characters WHEN NEW.receipts_json LIKE '%dungeon-settlement%' BEGIN SELECT RAISE(ABORT,'settlement rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,Boss())).Result);Check.Equal(revision,f.Account.Selected.Revision);
        var failed=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(!failed.Receipts.ContainsKey(LocalDungeonSettlementRules.EntryKey(f.Run)));Check.True(!failed.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Sql(f.Path,"DROP TRIGGER settlement_fail");Check.Equal(LocalDungeonSettlementStatus.Entered,(await Execute(f,Boss())).Result);
        var stale=f.Context;var account=f.Account;
        var changed=account.Selected! with {X=123,Revision=account.Selected!.Revision+1};
        using(var writer=await f.Store.PrepareSaveAsync(account,account with {Selected=changed,Characters=[changed]},false,default)){writer.Commit();f.Account=writer.Proposed;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);}
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor());
        var conflict=await executor.ExecuteAsync(Play(),stale,default);Check.True(conflict.Prepared is null);Check.Equal(LocalDungeonSettlementStatus.LeaseLost,((LocalDungeonSettlementOutcome)conflict.Outcome!).Result);
        var exception=new IOException("Synthetic post-COMMIT result lost");
        executor=new(f.Store,new UnknownStore(f.Store,exception),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(Play(),f.Context,default);Check.True(effect.Prepared is not null);
        using(var prepared=effect.Prepared!)
        {try{prepared.Commit();throw new InvalidDataException("Unknown commit was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(exception,actual));}}
        // A new store has no online state. It reads the actual receipt after unknown COMMIT.
        var coldStore=new SqliteStateStore(f.Path);var recovered=await coldStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var coldAssets=await coldStore.ReadAssetsAsync(recovered,default);Check.True(coldAssets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(f.Run)));
        Check.Equal(100U,recovered.Selected!.Gameplay.Progression.Experience);Check.Equal(f.Account.Selected!.Revision+1,recovered.Selected.Revision);
        f.Account=recovered;f.Assets=coldAssets;f.Run=LocalDungeonState.Empty;
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Play())).Result);
        await coldStore.ReleaseOwnerAsync(recovered.OwnerGuid,default);
        using(var login=await coldStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.Equal(100U,f.Account.Characters[0].Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.LeaseLost,(await Execute(f,Boss())).Result);
    }
    private static LocalDungeonSettlementExitCommand ExitCommand(byte option,byte trailer=0)=>new(1,option,ImmutableArray.Create((byte)1,option,trailer));
    private static async Task Exit()
    {
        var f=await Seed("exit");await Kill(f,402);await Kill(f,403);await Execute(f,Boss());await Execute(f,Play());
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(1))).Result);
        await Execute(f,new LocalDungeonCardLayoutCommand());await Execute(f,new LocalDungeonEmptyFreeCardCommand());
        long revision=f.Account.Selected!.Revision;
        Sql(f.Path,"CREATE TRIGGER settlement_return_fail BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'settlement return rollback'); END");
        Check.Equal(LocalDungeonSettlementStatus.PersistenceFailure,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(revision,f.Account.Selected.Revision);Check.True(f.Settlement!.Current(f.Account,f.Run));Check.True(f.Recovery is null);
        Sql(f.Path,"DROP TRIGGER settlement_return_fail");
        Check.Equal(LocalDungeonSettlementStatus.Exited,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);Check.True(f.Recovery!.Current(f.Account));Check.Equal((byte?)2,f.Settlement!.ExitOption);
        long returnedRevision=f.Account.Selected.Revision;uint experience=f.Account.Selected.Gameplay.Progression.Experience;
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(f,ExitCommand(2))).Result);
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(f,ExitCommand(3))).Result);
        Check.Equal(returnedRevision,f.Account.Selected.Revision);Check.Equal(experience,f.Account.Selected.Gameplay.Progression.Experience);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(0))).Result);
        // Real35's confirmation command is the only recovery release. No72 synthesizes it.
        var executor=new LocalDungeonSettlementExecutor(f.Store,f.Store,new LocalRevivalExecutor(f.Store,new FoundationExecutor()));
        var confirmed=f.Apply(await executor.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),f.Context,default));
        Check.True(confirmed.Outcome is LocalTownRecoveryOutcome {Restored:true});Check.True(!f.Recovery!.Current(f.Account));
        Check.Equal(returnedRevision,f.Account.Selected.Revision);
        var later=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected.Id,LocalDungeonPhase.Loading,2,[3],f.Run.Definition)
            {RunId=Guid.NewGuid()};f.Run=later;
        Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,ExitCommand(3))).Result);
        Check.Equal(later.RunId,f.Run.RunId);Check.Equal(returnedRevision,f.Account.Selected.Revision);
        // Native0/1 issue real15/16 immediately; no town35 precedes selection.
        foreach(byte option in new byte[]{0,1})
        {
            var other=await Seed("exit-option"+option);await Kill(other,402);await Kill(other,403);await Execute(other,Boss());await Execute(other,Play());
            var definition=other.Run.Definition!;var completedRun=other.Run.RunId;
            await Execute(other,new LocalDungeonCardLayoutCommand());
            var exit=await Execute(other,ExitCommand(option));
            Check.Equal(LocalDungeonSettlementStatus.Exited,exit.Result);
            Check.True(exit.Return!.Recovery is null);Check.Equal(LocalTownRecovery.Empty,other.Recovery!);
            Check.True(!other.Recovery!.Current(other.Account));Check.Equal(LocalDungeonPhase.Idle,other.Run.Phase);
            Check.Equal((byte?)option,other.Settlement!.ExitOption);Check.Equal(3U,other.Settlement.ExitDungeon);
            long exitRevision=other.Account.Selected!.Revision;
            Check.Equal(LocalDungeonSettlementStatus.ExitReplay,(await Execute(other,ExitCommand(option))).Result);
            Check.Equal(exitRevision,other.Account.Selected.Revision);Check.Equal(LocalTownRecovery.Empty,other.Recovery!);
            var quests=new LocalGameplayRulesTests.QuestCatalog();
            var next=new LocalDungeonSettlementExecutor(other.Store,other.Store,new LocalRevivalExecutor(other.Store,
                new LocalDungeonExecutor(other.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),other.Store,quests,true)));
            if(option==0)
            {
                var refused=await next.ExecuteAsync(new LocalDungeonEnterCommand(99,true,0),other.Context,default);
                Check.True(refused.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            }
            var selector=other.Apply(await next.ExecuteAsync(new LocalDungeonSelectCommand(0),other.Context,default));
            Check.True(selector.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.SelectorOpened});
            var previousSettlement=other.Settlement;long beforeEntryRevision=other.Account.Selected.Revision;
            var rollbackNext=new LocalDungeonSettlementExecutor(other.Store,other.Store,new LocalRevivalExecutor(other.Store,
                new LocalDungeonExecutor(other.Store,new ExitTowns(),new ExitCatalog(definition),new FoundationExecutor(),new RollbackStore(other.Store),quests,true)));
            var rollbackEntry=await rollbackNext.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default);
            Check.True(rollbackEntry.Prepared is not null);Check.Equal(previousSettlement!,other.Settlement!);
            var rolledBack=other.Apply(rollbackEntry);
            Check.True(rolledBack.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.Rejected});
            Check.Equal(previousSettlement!,other.Settlement!);Check.Equal(LocalDungeonPhase.Selecting,other.Run.Phase);
            Check.Equal(beforeEntryRevision,other.Account.Selected.Revision);
            Check.Equal(beforeEntryRevision,(await other.Store.ReadLocalEntryAsync(other.Account.OwnerGuid,other.Account.Epoch,default)).Selected!.Revision);
            var entering=await next.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default);
            Check.True(entering.Prepared is not null);Check.Equal(previousSettlement!,other.Settlement!);
            var entered=other.Apply(entering);
            Check.True(entered.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
            Check.True(other.Run.RunId!=completedRun);Check.Equal(LocalDungeonSettlementState.Empty,other.Settlement!);
            var replay=other.Apply(await next.ExecuteAsync(new LocalDungeonEnterCommand(3,true,0),other.Context,default));
            Check.True(replay.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryReplay});
            Check.True(replay.Outcome!.StateChanges.IsEmpty);Check.Equal(LocalDungeonSettlementState.Empty,other.Settlement!);
            other.Apply(await next.ExecuteAsync(new LocalDungeonLoadedCommand(),other.Context,default));
            other.Apply(await next.ExecuteAsync(new LocalDungeonReturnCommand(),other.Context,default));
            Check.True(other.Recovery!.Current(other.Account));
            other.Apply(await next.ExecuteAsync(new LocalTownRecoveryConfirmedCommand(),other.Context,default));
            other.Apply(await next.ExecuteAsync(new LocalDungeonSelectCommand(0),other.Context,default));
            var different=other.Apply(await next.ExecuteAsync(new LocalDungeonEnterCommand(99,true,0),other.Context,default));
            Check.True(different.Outcome is LocalDungeonOutcome {Result:LocalDungeonStatus.EntryStarted});
            Check.Equal(99U,other.Run.Definition!.Id);

            // The same native branch must preserve an unknown return COMMIT:
            // no callback publishes the transient exit or revives the old run.
            var unknown=await Seed("exit-unknown"+option);await Kill(unknown,402);await Kill(unknown,403);await Execute(unknown,Boss());await Execute(unknown,Play());
            await Execute(unknown,new LocalDungeonCardLayoutCommand());
            var cause=new IOException("Synthetic native option return COMMIT result lost");
            var store=new UnknownStore(unknown.Store,cause);
            var faulting=new LocalDungeonSettlementExecutor(unknown.Store,unknown.Store,new LocalRevivalExecutor(store,new FoundationExecutor()));
            var pending=await faulting.ExecuteAsync(ExitCommand(option),unknown.Context,default);
            Check.True(pending.Prepared is not null);Check.True(unknown.Settlement!.ExitOption is null);
            using(var prepared=pending.Prepared!)
            {try{prepared.Commit();throw new InvalidDataException("Unknown exit COMMIT was swallowed");}catch(IOException actual){Check.True(ReferenceEquals(cause,actual));}}
            Check.True(unknown.Settlement!.ExitOption is null);Check.True(unknown.Recovery is null);
            var cold=new SqliteStateStore(unknown.Path);var saved=await cold.ReadLocalEntryAsync(unknown.Account.OwnerGuid,unknown.Account.Epoch,default);
            var savedAssets=await cold.ReadAssetsAsync(saved,default);
            Check.Equal(100U,saved.Selected!.Gameplay.Progression.Experience);Check.Equal(unknown.Account.Selected!.Revision+1,saved.Selected.Revision);
            Check.Equal(unknown.Assets.Receipts.Count,savedAssets.Receipts.Count);
            unknown.Account=saved;unknown.Assets=savedAssets;unknown.Run=LocalDungeonState.Empty;unknown.Settlement=null;
            Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(unknown,ExitCommand(option))).Result);
            Check.Equal(100U,unknown.Account.Selected.Gameplay.Progression.Experience);
        }
    }
    private sealed class ExitCatalog(LocalDungeonDefinition definition) : ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==2?[3,99]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==2&&id is 3 or 99?definition with {Id=id}:null;
    }
    private sealed class ExitTowns : ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
        public int? DungeonGate(ushort town,ushort area)=>2;
    }
    private sealed class RollbackStore(ILocalAssetsStore inner) : ILocalAssetsStore
    {
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>inner.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>inner.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot next,CancellationToken token)
            =>new RollbackWrite(await inner.PrepareGameplayChangeAsync(expected,before,nextCharacter,next,token));
        private sealed class RollbackWrite(IPreparedLocalAssetsWrite inner) : IPreparedLocalAssetsWrite
        {
            public LocalAccountSnapshot ProposedAccount=>inner.ProposedAccount;
            public LocalAssetsSnapshot ProposedAssets=>inner.ProposedAssets;
            public void Commit(){inner.Dispose();throw new LocalEntryPersistenceException("SyntheticEntryCommitRolledBack",new IOException("The actual SQLite entry transaction was disposed before commit"));}
            public void Dispose()=>inner.Dispose();
        }
    }
}
