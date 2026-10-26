using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private sealed class WisdomTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint a,LocalTownPoint b,byte l)=>true;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
        public int? DungeonGate(ushort t,ushort a)=>182;
    }
    private sealed class WisdomDungeon(LocalDungeonDefinition definition):ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>gate==182?[LocalWisdomRules.Dungeon]:[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>gate==182&&id==LocalWisdomRules.Dungeon?definition:null;
    }
    private sealed class WisdomExperience:ILocalDungeonExperienceCatalog
    {public string Hash=>new('E',64);public uint Reward(uint m,uint p,uint t,decimal f)=>1;}
    private sealed class WisdomDrops(LocalDungeonDropReward? stone=null):ILocalDungeonDropCatalog
    {
        public string Hash=>new('D',64);
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)
        {
            if(monster.HellPhase!=3)return [];
            ImmutableArray<LocalDungeonDropReward> rows=[new(0,new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('B',64)),123,45),
                new(0,new(490020105,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('F',64))
                    {PvfGiftItem=true,WeeklyDeletionDay=4}){StackCount=1,PvfDungeonReward=true}];
            return stone is null?rows:rows.Add(stone);
        }
    }
    private static Task Transactions()=>Transactions(false);
    private static async Task Transactions(bool withStones)
    {
        string file=Path.Combine(Program.Work,"wisdom-"+Guid.NewGuid().ToString("N")+".db");
        var store=new SqliteStateStore(file);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)! with
            {Gameplay=new([],new(0,13,0,0,156,156,0,100,80),LocalQuestState.Empty,true)};
        using(var write=await store.PrepareCreateAsync(account,"WISDOM",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {write.Commit();account=write.Proposed;}
        var assets=await store.ReadAssetsAsync(account,default);
        var stone=new LocalItemTemplate(LocalWisdomRules.Ticket,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('C',64));
        var funded=LocalAssetMutations.PlanChange(account,assets,[],[new(stone,36,new(0,0))],new());
        using(var write=await store.PrepareGameplayChangeAsync(account,assets,account.Selected!,funded,default))
        {write.Commit();account=write.ProposedAccount;assets=write.ProposedAssets;}
        Guid stoneUid=LocalItemRules.All(assets).Single().InstanceId;
        var pass=new LocalItemAsset(Guid.NewGuid(),new(490014522,LocalItemKind.Stackable,65,120,ushort.MaxValue,9999,0,1,ushort.MaxValue,new('F',64)),
            1,0,65,new(0,0),new byte[119].ToImmutableArray(),[]);
        var withPass=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Append(pass));
        Check.Equal(pass.InstanceId,LocalWisdomRules.EntryDebits(withPass,18,[new(490014522,1)]).Single().InstanceId);
        var lockedPass=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Append(pass with {Attributes=pass.Attributes with {Locked=true}}));
        Check.Equal(stoneUid,LocalWisdomRules.EntryDebits(lockedPass,18,[new(490014522,1)]).Single().InstanceId);
        var room=new LocalDungeonRoom(0,0,100,[new(1,5,0){HellPhase=1},new(2,5,3){HellPhase=3},new(109010702,5,0){HellPhase=8}]);
        var groundStone=new LocalDungeonDropReward(0,stone){StackCount=3,PvfDungeonReward=true};
        var definition=new LocalDungeonDefinition(LocalWisdomRules.Dungeon,1,0,0,0,room)
            {Rooms=[room],Difficulty=withStones?(byte)1:(byte)0,EntryTicketCount=18,EntryFatigueCost=8,RoomFatigueCost=0,ResourceHash=new('A',64),DisableClearReward=true,
                SelectableDifficulties=[0,1],WisdomReward=new(LocalWisdomRules.Policy,new('D',64),999999,0,null)
                    {AdventureMaterials=withStones?[groundStone]:[]}};
        var run=new LocalDungeonState(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Selecting,182,[LocalWisdomRules.Dungeon]);
        LocalDungeonSettlementState settlementState=LocalDungeonSettlementState.Empty;
        CommandContext Context()=>new(account.OwnerGuid,new(true,0,null,ImmutableDictionary<Type,IModuleState>.Empty
            .Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets).Add(typeof(LocalDungeonState),run)
            .Add(typeof(LocalDungeonSettlementState),settlementState)));
        void Apply(IModuleOutcome outcome)
        {
            foreach(var state in outcome.StateChanges)
                switch(state){case LocalAccountSnapshot next:account=next;break;case LocalAssetsSnapshot next:assets=next;break;case LocalDungeonState next:run=next;break;
                    case LocalDungeonSettlementState next:settlementState=next;break;}
        }
        async Task<IModuleOutcome> Commit(ICommandExecutor executor,SessionCommand command)
        {
            var effect=await executor.ExecuteAsync(command,Context(),default);
            if(effect.Prepared is null){Apply(effect.Outcome!);return effect.Outcome!;}
            using var prepared=effect.Prepared;var failure=prepared.Commit();var outcome=(failure??prepared.Success).Outcome!;
            if(failure is null)Apply(outcome);return outcome;
        }
        void Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=file,Pooling=false}.ToString());db.Open();
            using var command=db.CreateCommand();command.CommandText=sql;command.ExecuteNonQuery();
        }
        var entry=new LocalDungeonExecutor(store,new WisdomTowns(),new WisdomDungeon(definition),new FoundationExecutor(),store,clientDelegatedCombat:true);
        var enter=new LocalDungeonEnterCommand(LocalWisdomRules.Dungeon,true,0){Difficulty=definition.Difficulty};
        var nonpersistent=new LocalDungeonExecutor(store,new WisdomTowns(),new WisdomDungeon(definition),new FoundationExecutor(),clientDelegatedCombat:true);
        Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)await Commit(nonpersistent,enter)).Result);
        Sql("CREATE TRIGGER abort_wisdom BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'wisdom rollback'); END");
        try{Check.Equal(LocalDungeonStatus.Rejected,((LocalDungeonOutcome)await Commit(entry,enter)).Result);}
        catch(LocalEntryPersistenceException){}
        var cold=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        Check.Equal(account.Selected!.Revision,cold.Selected!.Revision);Check.Equal((uint)36,LocalItemRules.All(await store.ReadAssetsAsync(cold,default)).Single().Count);
        Check.Equal(LocalDungeonPhase.Selecting,run.Phase);Sql("DROP TRIGGER abort_wisdom");
        Check.Equal(LocalDungeonStatus.EntryStarted,((LocalDungeonOutcome)await Commit(entry,enter)).Result);
        Check.Equal((ushort)148,account.Selected!.Gameplay.Progression.Fatigue);Check.Equal((uint)18,LocalItemRules.All(assets).Single().Count);
        Check.Equal(stoneUid,LocalItemRules.All(assets).Single().InstanceId);Check.Equal(1,assets.Receipts.Count(pair=>pair.Key.StartsWith("wisdom-entry:")));
        long revision=account.Selected.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,((LocalDungeonOutcome)await Commit(entry,enter)).Result);Check.Equal(revision,account.Selected.Revision);
        Check.Equal(LocalDungeonStatus.Loaded,((LocalDungeonOutcome)await Commit(entry,new LocalDungeonLoadedCommand())).Result);
        Check.Equal(LocalDungeonPhase.Ready,run.Phase);
        var settlement=new LocalDungeonSettlementExecutor(store,store,new LocalRevivalExecutor(store,new FoundationExecutor()));
        var exit=new LocalDungeonSettlementExitCommand(1,2,ImmutableArray.Create((byte)1,(byte)2));
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,exit)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,
            new LocalDungeonPlayResultCommand(0,new byte[42].ToImmutableArray()))).Result);
        var combat=new LocalDungeonCombatExecutor(store,new LocalGameplayRulesTests.QuestCatalog([]),new LocalGameplayRulesTests.ProgressionCatalog(),
            new WisdomExperience(),new FoundationExecutor(),true,new WisdomDrops(withStones?groundStone:null),materialDrops:LocalAwakeningMaterialDropCatalog.Parse(
                AwakeningMaterialResourceTests.Source(),new uint[]{3051,3052}.Select(id=>new LocalItemTemplate(id,LocalItemKind.Stackable,121,176,
                    ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64))),[definition with {WisdomReward=null}]));
        ushort first=LocalDungeonNavigation.ActorBase(run);
        var objectBody=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(objectBody,account.Selected!.Id);
        BinaryPrimitives.WriteUInt16LittleEndian(objectBody.AsSpan(2),first);
        revision=account.Selected.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ObjectConfirmed,((LocalDungeonSettlementOutcome)await Commit(settlement,
            new LocalDungeonBossConfirmationCommand(first,account.Selected.Id,objectBody.ToImmutableArray()))).Result);
        Check.Equal(revision,account.Selected.Revision);
        Check.Equal(LocalDungeonSettlementStatus.ConfirmationSkipped,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonTryConfirmPendingCommand())).Result);
        LocalDungeonDeathCommand Death(ushort actor,ushort owner)
        {var body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),owner);return new(actor,owner,body.ToImmutableArray());}
        Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+1),account.Selected.Id))).Result);
        var firstDeath=(LocalDungeonCombatOutcome)await Commit(combat,Death(first,account.Selected.Id));
        Check.True(firstDeath.Result==LocalDungeonCombatStatus.Accepted,firstDeath.Reason??"First Wisdom phase was rejected");
        var boss=Death((ushort)(first+1),account.Selected.Id);
        Check.Equal(LocalDungeonCombatStatus.Deferred,((LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+2),ushort.MaxValue))).Result);
        Sql("CREATE TRIGGER abort_wisdom_death BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'wisdom death rollback'); END");
        try{Check.Equal(LocalDungeonCombatStatus.Rejected,((LocalDungeonCombatOutcome)await Commit(combat,boss)).Result);}
        catch(LocalEntryPersistenceException){}
        Check.True(!run.DeadActors.Contains((ushort)(first+1)));Check.True(run.GroundDrops.IsEmpty);Sql("DROP TRIGGER abort_wisdom_death");
        Check.Equal(LocalDungeonCombatStatus.Accepted,((LocalDungeonCombatOutcome)await Commit(combat,boss)).Result);
        if(withStones)
        {
            var receipt=assets.Receipts[LocalDungeonCombatRules.DeathKey(run,room,(ushort)(first+1))];
            var input=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(receipt.Input)!;
            var result=JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(receipt.Result)!;
            LocalWisdomRules.RequireTimeGuideStoneDrop(assets,run,room,input,result);
            Check.Equal(3U,result.Drops.Single(row=>row.Reward.Template?.TemplateId==LocalWisdomRules.Ticket).Reward.ItemCount);
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireTimeGuideStoneDrop(assets,run with {RunId=Guid.NewGuid()},room,input,result));
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireTimeGuideStoneDrop(assets,run,room,input with {Actor=first,Code=1},result));
            var wrong=result with {Drops=result.Drops.Select(row=>row.Reward.Template?.TemplateId==LocalWisdomRules.Ticket
                ?row with {Reward=row.Reward with {StackCount=4}}:row).ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireTimeGuideStoneDrop(assets,run,room,input,wrong));
            var duplicate=result with {Drops=result.Drops.Add(result.Drops.Single(row=>row.Reward.Template?.TemplateId==LocalWisdomRules.Ticket))};
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireTimeGuideStoneDrop(assets,run,room,input,duplicate));
        }
        var ground=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==120);
        var weekly=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==490020105);
        Check.True(weekly.Reward.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());revision=account.Selected.Revision;
        Check.Equal(LocalDungeonCombatStatus.Replay,((LocalDungeonCombatOutcome)await Commit(combat,boss)).Result);Check.Equal(revision,account.Selected.Revision);
        var clear=(LocalDungeonCombatOutcome)await Commit(combat,new LocalDungeonDrainCleanupCommand(run.RunId,(ushort)(first+2)));
        Check.Equal(LocalDungeonCombatStatus.Accepted,clear.Result);Check.True(clear.DungeonClearCommitted);
        Check.True(run.DungeonCleared);
        var clearReplay=(LocalDungeonCombatOutcome)await Commit(combat,Death((ushort)(first+2),ushort.MaxValue));
        Check.Equal(LocalDungeonCombatStatus.Replay,clearReplay.Result);Check.True(!clearReplay.DungeonClearCommitted);
        revision=account.Selected.Revision;
        Check.Equal(LocalRevivalStatus.Ignored,((LocalRevivalOutcome)await Commit(new LocalRevivalExecutor(store,new FoundationExecutor()),
            new LocalPlayerDeathCommand(10,20,account.Selected.Id))).Result);
        Check.True(run.Death is null);Check.Equal(revision,account.Selected.Revision);
        var resultBody=new byte[42].ToImmutableArray();
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonPlayResultCommand(1,resultBody))).Result);
        Check.Equal(LocalDungeonSettlementStatus.NoResult,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonPlayResultCommand(0,resultBody))).Result);
        Check.Equal(LocalDungeonSettlementStatus.NoResult,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonPlayResultCommand(0,resultBody))).Result);
        Check.Equal(revision,account.Selected.Revision);
        Check.True(!assets.Receipts.ContainsKey(LocalDungeonSettlementRules.ResultKey(run)));
        var pickupBody=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,ground.ObjectKey);
        var pickup=new LocalDungeonPickupCommand(ground.ObjectKey,pickupBody.ToImmutableArray());
        var pickups=new LocalDungeonPickupExecutor(store,new FoundationExecutor());
        Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,pickup)).Result);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,pickup)).Result);
        BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,weekly.ObjectKey);
        var weeklyPickup=new LocalDungeonPickupCommand(weekly.ObjectKey,pickupBody.ToImmutableArray());
        Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,weeklyPickup)).Result);
        Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,weeklyPickup)).Result);
        Check.Equal(LocalDungeonSettlementStatus.Rejected,((LocalDungeonSettlementOutcome)await Commit(settlement,new LocalDungeonFreeCardCommand())).Result);
        if(withStones)
        {
            var row=run.GroundDrops.Values.Single(drop=>drop.Reward.Template!.TemplateId==LocalWisdomRules.Ticket);
            BinaryPrimitives.WriteUInt32LittleEndian(pickupBody,row.ObjectKey);
            var take=new LocalDungeonPickupCommand(row.ObjectKey,pickupBody.ToImmutableArray());
            Check.Equal(LocalDungeonPickupStatus.Accepted,((LocalDungeonPickupOutcome)await Commit(pickups,take)).Result);
            Check.Equal(LocalDungeonPickupStatus.Replay,((LocalDungeonPickupOutcome)await Commit(pickups,take)).Result);
        }
        var clearedRun=run;
        Check.Equal(LocalDungeonSettlementStatus.ChoicePreview,((LocalDungeonSettlementOutcome)await Commit(settlement,
            new LocalDungeonSettlementExitCommand(2,2,ImmutableArray.Create((byte)2,(byte)2,(byte)1)))).Result);
        Check.Equal(LocalDungeonSettlementStatus.Exited,((LocalDungeonSettlementOutcome)await Commit(settlement,exit)).Result);
        Check.Equal(LocalDungeonPhase.Idle,run.Phase);Check.True(!settlementState.ResultSent);
        revision=account.Selected!.Revision;
        Check.Equal(LocalDungeonSettlementStatus.ExitReplay,((LocalDungeonSettlementOutcome)await Commit(settlement,exit)).Result);
        Check.Equal(revision,account.Selected.Revision);
        cold=await new SqliteStateStore(file).ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var saved=await store.ReadAssetsAsync(cold,default);Check.Equal(withStones?21U:18U,LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==LocalWisdomRules.Ticket).Count);
        Check.Equal(1,LocalItemRules.All(saved).Count(item=>item.Template.TemplateId==120&&item.InstanceId!=Guid.Empty));
        var savedWeekly=LocalItemRules.All(saved).Single(item=>item.Template.TemplateId==490020105);
        Check.Equal(weekly.Reward.ExpiresAt,savedWeekly.Attributes.ExpiresAt);
        Check.Equal(checked((int)weekly.Reward.ExpiresAt!.Value),BinaryPrimitives.ReadInt32LittleEndian(savedWeekly.Raw119.AsSpan(56,4)));
        Check.Equal(1,saved.Receipts.Count(pair=>pair.Key.StartsWith("wisdom-entry:")));
        LocalWisdomRules.RequireEntry(saved,clearedRun);
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.RequireEntry(saved,clearedRun with {Seed=clearedRun.Seed+1}));
    }
}
