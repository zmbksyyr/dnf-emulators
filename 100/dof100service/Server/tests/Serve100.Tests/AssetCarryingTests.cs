using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Synthetic policy inputs and isolated real SQLite. Limits are tested at actual producers and again at the shared writer.
internal static class AssetCarryingTests
{
    private static readonly string Hash=new('A',64);
    private static LocalItemTemplate Stack=>new CommerceIntegrationTests.Items().Get(10)!;
    private static LocalItemTemplate Weapon=>new CommerceIntegrationTests.Items().Get(20)!;
    private sealed class Policy : ILocalAssetCarryPolicy
    {
        public long Gold=100,UnitWeight=2;
        public long GoldCarryLimit(byte level)=>Gold;
        public long ItemWeight(uint id)=>UnitWeight;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Asset carrying purchase mail claim cargo and writer reject stripped policy plans atomically",ProducersAndWriter);
        yield return("Asset carrying actual ground pickup and free card reward retain entitlement when capped",DungeonProducers);
        yield return("Asset carrying legacy excess balances and bag weight remain readable and reducible",LegacyLimits);
        yield return("Asset capacity32 plus0/8/16/24 rejects new closed targets and retains historical closed sources",Capacity);
        yield return("Asset capacity actual SQLite writer refuses forged closed destination and closed stack growth",CapacityWriter);
        yield return("Asset duel lobby equips and stores items but arcade rooms and unready lobbies still reject",DuelLobbyMoves);
    }
    private static async Task DuelLobbyMoves()
    {
        var f=await New("duel",new Policy{UnitWeight=1});
        using(var write=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.Selected,Selected=f.Account.Selected},false,default))
        {write.Commit();f.Account=write.Proposed;}
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="UPDATE local_entry_characters SET level=50";sql.ExecuteNonQuery();}
        f.Account=await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        await f.Save(LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Weapon with {WeaponQualification=LocalWeaponQualification.None},1,new(77,45))));
        var weapon=LocalItemRules.All(f.Assets).Single(i=>i.Location==0&&i.Template.TemplateId==Weapon.TemplateId);
        var lobby=new LocalChannelState(LocalChannelKind.FreeDuel,true,new(10,0,474,234,5));
        async Task<LocalAssetsOutcome> Run(LocalAssetMove move,LocalChannelState channel,LocalArcadeState? arcade=null)
        {
            var modules=f.Context.Snapshot.Modules!.SetItem(typeof(LocalChannelState),channel);
            if(arcade!=null)modules=modules.SetItem(typeof(LocalArcadeState),arcade);
            var context=f.Context with {Snapshot=f.Context.Snapshot with {Modules=modules}};
            return (LocalAssetsOutcome)f.Apply(await new LocalAssetsExecutor(f.Store,new FoundationExecutor()).ExecuteAsync(new LocalAssetsMoveCommand(move),context,default)).Outcome!;
        }
        var wear=Move(weapon,3,12,1);
        Check.Equal(LocalAssetsStatus.Rejected,(await Run(wear,lobby with {Ready=false})).Result);
        Check.Equal(LocalAssetsStatus.Rejected,(await Run(wear,lobby with {Kind=LocalChannelKind.Town})).Result);
        Check.Equal(LocalAssetsStatus.Rejected,(await Run(wear,lobby,LocalArcadeState.Empty with {Closed=false})).Result);
        var equipped=await Run(wear,lobby);
        Check.True(equipped.Result==LocalAssetsStatus.Moved,equipped.Reason??"Duel lobby equip rejected");
        Check.Equal(weapon.InstanceId,f.Assets.Equipped!.InstanceId);Check.Equal(LocalEntryPhase.Selected,f.Account.Phase);
        Check.Equal(weapon.InstanceId,(await f.Store.ReadAssetsAsync(f.Account,default)).Equipped!.InstanceId);
        weapon=LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==weapon.InstanceId);
        Check.Equal(LocalAssetsStatus.Moved,(await Run(Move(weapon,2,0,1),lobby with {Kind=LocalChannelKind.RankedDuel})).Result);
        Check.True(LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==weapon.InstanceId) is {Location:2,Slot:0});
    }
    private sealed class Fixture
    {
        public required string Path;public required SqliteStateStore Store;public required Policy Policy;
        public required LocalAccountSnapshot Account;public required LocalAssetsSnapshot Assets;
        public LocalDungeonState? Run;public LocalDungeonSettlementState? Settlement;
        public CommandContext Context
        {
            get
            {
                var modules=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),Account).Add(typeof(LocalAssetsSnapshot),Assets);
                if(Run is not null)modules=modules.Add(typeof(LocalDungeonState),Run);
                if(Settlement is not null)modules=modules.Add(typeof(LocalDungeonSettlementState),Settlement);
                return new(Account.OwnerGuid,new(true,0,null,modules));
            }
        }
        public async Task Save(LocalAssetsSnapshot next)
        {using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,Account.Selected!,next,default);write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;}
        public CommandEffect Apply(CommandEffect effect)
        {
            using var prepared=effect.Prepared;var result=prepared is null?effect:prepared.Commit()??prepared.Success;
            foreach(var state in result.Outcome!.StateChanges)
                switch(state){case LocalAccountSnapshot a:Account=a;break;case LocalAssetsSnapshot a:Assets=a;break;case LocalDungeonState r:Run=r;break;case LocalDungeonSettlementState s:Settlement=s;break;}
            return result;
        }
        public async Task Unchanged(LocalAssetsSnapshot expected)
        {
            var actual=await Store.ReadAssetsAsync(Account,default);Check.True(LocalItemRules.SameAssets(expected,actual));Check.Equal(expected.Revision,actual.Revision);
        }
    }
    private static async Task<Fixture> New(string name,Policy? policy=null)
    {
        policy??=new();string path=System.IO.Path.Combine(Program.Work,"carry-"+name+"-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path,policy);await store.InitializeLocalEntryAsync(default);LocalAccountSnapshot account;
        using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default)){write.Commit();account=write.Proposed;}
        var template=new CommerceIntegrationTests.Characters().Get(0)!;
        template=template with {Stats=new(template.Stats.Values.SetItem("inventory_limit",10)),Gameplay=LocalGameplayProfile.Empty with
            {Initialized=true,Progression=new(0,7,0,0,144,156,20261013,100,80)}};
        using(var write=await store.PrepareCreateAsync(account,"CarryTest",template,1,default)){write.Commit();account=write.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default)){write.Commit();account=write.Proposed;}
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="UPDATE local_entry_characters SET town=38,area=0";sql.ExecuteNonQuery();}
        account=await store.ReadLocalEntryAsync(account.OwnerGuid,account.Epoch,default);
        var fixture=new Fixture{Path=path,Store=store,Policy=policy,Account=account,Assets=await store.ReadAssetsAsync(account,default)};
        await fixture.Save(LocalAssetMutations.PlanChange(account,fixture.Assets,[],[],new(Gold:policy.Gold,Cera:50)));return fixture;
    }
    private static LocalItemAsset Item(LocalItemTemplate template,uint count,byte list,ushort slot,Guid? uid=null)
        =>new(uid??Guid.NewGuid(),template,count,list,slot,new(template.Kind==LocalItemKind.Stackable?0u:77u,template.MaximumDurability),new byte[119].ToImmutableArray(),[]);
    private static LocalAssetMove Move(LocalItemAsset source,byte list,ushort slot,uint count=0)
        =>new(1,source.Location,source.Slot,source.Template.TemplateId,count,list,slot,0,0,uint.MaxValue,0,0);
    private static async Task<LocalCommerceOutcome> Commerce(Fixture f,LocalCommerceCommand command)
        =>(LocalCommerceOutcome)f.Apply(await new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(equipment:true),new CommerceIntegrationTests.Items(),new FoundationExecutor()).ExecuteAsync(command,f.Context,default)).Outcome!;
    private static async Task ProducersAndWriter()
    {
        var f=await New("producers");var accepted=await Commerce(f,new LocalNpcBuyCommand(1,10,3,1,2));Check.True(accepted.Result==LocalCommerceStatus.Bought,accepted.Reason??"Purchase rejected");
        Check.Equal(85L,f.Assets.Gold);Check.Equal(6L,LocalAssetCarryingRules.Weight(f.Assets));var before=f.Assets;
        var buy=await Commerce(f,new LocalNpcBuyCommand(2,10,3,1,2));Check.Equal(LocalCommerceStatus.Rejected,buy.Result);Check.True(buy.Reason!.Contains("weight",StringComparison.OrdinalIgnoreCase));await f.Unchanged(before);
        var cash=await Commerce(f,new LocalCashBuyCommand(3,99));Check.Equal(LocalCommerceStatus.Rejected,cash.Result);Check.True(cash.Reason!.Contains("weight",StringComparison.OrdinalIgnoreCase));await f.Unchanged(before);
        var delivered=await Commerce(f,new LocalSystemMailCommand("carry-mail",new("System","","body",0,[new LocalAssetGrant(Stack,3,new(0,0))]),1));Check.Equal(LocalCommerceStatus.MailDelivered,delivered.Result);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();before=f.Assets;
        var claim=await Commerce(f,new LocalMailClaimCommand(4,[mail.Attachments[0].ClaimId]));Check.Equal(LocalCommerceStatus.Rejected,claim.Result);Check.True(claim.Reason!.Contains("weight",StringComparison.OrdinalIgnoreCase));
        Check.True(!f.Account.Selected.Gameplay.Mailbox.Mails.Single().Attachments[0].Claimed);await f.Unchanged(before);
        var cargo=Item(Stack,3,2,0,Guid.Empty);await f.Save(LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Append(cargo)));
        cargo=LocalItemRules.All(f.Assets).Single(i=>i.Location==2);before=f.Assets;
        var moveEffect=await new LocalAssetsExecutor(f.Store,new FoundationExecutor()).ExecuteAsync(new LocalAssetsMoveCommand(Move(cargo,0,66,3)),f.Context,default);
        Check.True(moveEffect.Prepared is null);Check.Equal(LocalAssetsStatus.Rejected,((LocalAssetsOutcome)moveEffect.Outcome!).Result);await f.Unchanged(before);
        // Remove policy from both caller snapshots. Only the writer's durable policy may authorize the plan.
        var fake=before with {CarryLimits=null,Gold=101};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before with {CarryLimits=null},f.Account.Selected!,fake,default);});await f.Unchanged(before);
        var fakeRows=LocalItemRules.All(before).Select(i=>i.InstanceId==cargo.InstanceId?i with {Location=0,Slot=66}:i);
        fake=LocalItemRules.WithItems(before,fakeRows) with {CarryLimits=null};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareAssetsAsync(f.Account,before with {CarryLimits=null},fake,default);});await f.Unchanged(before);
        await Commerce(f,new LocalSystemMailCommand("carry-gold",new("System","","body",16,[]),2));
        mail=f.Account.Selected.Gameplay.Mailbox.Mails.Single(m=>m.Gold==16);before=f.Assets;
        claim=await Commerce(f,new LocalMailClaimCommand(5,[mail.MailId]));Check.Equal(LocalCommerceStatus.Rejected,claim.Result);Check.True(claim.Reason!.Contains("gold",StringComparison.OrdinalIgnoreCase));await f.Unchanged(before);
        var upgraded=f.Account.Selected with {Stats=new(f.Account.Selected.Stats.Values.SetItem("inventory_limit",15))};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,upgraded,f.Assets,default))
        {
            Check.Equal(15L,write.ProposedAssets.CarryLimits!.MaximumWeight);Check.True(ReferenceEquals(f.Policy,write.ProposedAssets.CarryLimits.Policy));
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        Check.Equal(15L,(await f.Store.ReadAssetsAsync(f.Account,default)).CarryLimits!.MaximumWeight);
        await f.Save(LocalAssetsRules.Plan(f.Account,f.Assets,Move(cargo,0,66,3)).Next);Check.Equal(12L,LocalAssetCarryingRules.Weight(f.Assets));
    }
    private sealed class Experience : ILocalDungeonExperienceCatalog
    {public string Hash=>AssetCarryingTests.Hash;public uint Reward(uint monster,uint player,uint type,decimal rate)=>0;}
    private sealed class Drops : ILocalDungeonDropCatalog
    {public string Hash=>AssetCarryingTests.Hash;public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>actor==402?[new(1),new(0,Weapon,77,45)]:[];}
    private sealed class Cards : ILocalDungeonCardRewardCatalog
    {public string Hash=>AssetCarryingTests.Hash;public LocalDungeonCardRewardPlan Plan(LocalDungeonState run,uint weight)=>new("SyntheticLimit",Hash,1);}
    private static async Task DungeonProducers()
    {
        var f=await New("dungeon");await f.Save(LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Stack,5,new(0,0))));
        var room=new LocalDungeonRoom(0,0,901,[new(11,1,0),new(12,1,3)]);var definition=new LocalDungeonDefinition(3,1,0,0,0,room){ResourceHash=Hash,ExperienceMultiplier=1};
        f.Run=new(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,2,[3],definition,123)
            {RunId=Guid.NewGuid(),Room=room,RewardLevel=1,StartedAtTimestamp=Stopwatch.GetTimestamp(),Visited=ImmutableHashSet.Create(((byte)0,(byte)0)),InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
        var quests=new LocalGameplayRulesTests.QuestCatalog();
        foreach(ushort actor in new ushort[]{402,403})
        {
            byte[] body=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Account.Selected.Id);
            var effect=await new LocalDungeonCombatExecutor(f.Store,quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,new Drops())
                .ExecuteAsync(new LocalDungeonDeathCommand(actor,f.Account.Selected.Id,body.ToImmutableArray()),f.Context,default);
            Check.True(effect.Prepared is not null,((LocalDungeonCombatOutcome?)effect.Outcome)?.Reason??"Missing combat preparation");f.Apply(effect);
        }
        var pickup=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());var before=f.Assets;
        foreach(var drop in f.Run!.GroundDrops.Values)
        {
            byte[] body=new byte[20];BinaryPrimitives.WriteUInt32LittleEndian(body,drop.ObjectKey);
            var effect=await pickup.ExecuteAsync(new LocalDungeonPickupCommand(drop.ObjectKey,body.ToImmutableArray()),f.Context,default);
            Check.True(effect.Prepared is null);var result=(LocalDungeonPickupOutcome)effect.Outcome!;Check.Equal(LocalDungeonPickupStatus.Rejected,result.Result);
            Check.True(result.Reason!.Contains(drop.Reward.Template is null?"gold":"weight",StringComparison.OrdinalIgnoreCase));await f.Unchanged(before);
            Check.True(f.Run.GroundDrops.ContainsKey(drop.ObjectKey));
        }
        var settlement=new LocalDungeonSettlementExecutor(f.Store,f.Store,new FoundationExecutor(),new Cards());
        byte[] bossBody=new byte[39];BinaryPrimitives.WriteUInt16LittleEndian(bossBody,f.Account.Selected!.Id);BinaryPrimitives.WriteUInt16LittleEndian(bossBody.AsSpan(2),403);byte[] playBody=new byte[53];playBody[10]=23;
        foreach(var command in new SessionCommand[]{new LocalDungeonBossConfirmationCommand(403,f.Account.Selected.Id,bossBody.ToImmutableArray()),new LocalDungeonPlayResultCommand(23,playBody.ToImmutableArray()),new LocalDungeonCardLayoutCommand()})
        {var outcome=(LocalDungeonSettlementOutcome)f.Apply(await settlement.ExecuteAsync(command,f.Context,default)).Outcome!;Check.True(outcome.Result is LocalDungeonSettlementStatus.Entered or LocalDungeonSettlementStatus.Completed or LocalDungeonSettlementStatus.Layout,outcome.Reason??"Settlement qualification rejected");}
        before=f.Assets;var card=await settlement.ExecuteAsync(new LocalDungeonFreeCardCommand(0,false,[0,0]),f.Context,default);
        Check.True(card.Prepared is null);var rejected=(LocalDungeonSettlementOutcome)card.Outcome!;Check.Equal(LocalDungeonSettlementStatus.Rejected,rejected.Result);Check.True(rejected.Reason!.Contains("gold",StringComparison.OrdinalIgnoreCase));await f.Unchanged(before);
        Check.True(!f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));Check.True(!f.Settlement!.EmptyCardRevealed);
        await f.Save(LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:-1)));
        var accepted=(LocalDungeonSettlementOutcome)f.Apply(await settlement.ExecuteAsync(new LocalDungeonFreeCardCommand(0,false,[0,0]),f.Context,default)).Outcome!;
        Check.Equal(LocalDungeonSettlementStatus.FreeCard,accepted.Result);Check.Equal(100L,f.Assets.Gold);Check.True(f.Assets.Receipts.ContainsKey(LocalDungeonSettlementRules.FreeCardKey(f.Run)));
    }
    private static async Task LegacyLimits()
    {
        var policy=new Policy{Gold=150,UnitWeight=0};var f=await New("legacy",policy);await f.Save(LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Stack,8,new(0,0))));
        policy.Gold=100;policy.UnitWeight=2;f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        Check.Equal(150L,f.Assets.Gold);Check.Equal(16L,LocalAssetCarryingRules.Weight(f.Assets));
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:1)));
        Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(f.Account,f.Assets,new LocalAssetGrant(Stack,1,new(0,0))));
        await f.Save(LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[],new(Gold:-1)));Check.Equal(149L,f.Assets.Gold);
        var row=LocalItemRules.All(f.Assets).First();await f.Save(LocalAssetMutations.Consume(f.Account,f.Assets,new LocalAssetDebit(row.InstanceId,1,row)));Check.Equal(14L,LocalAssetCarryingRules.Weight(f.Assets));
        row=LocalItemRules.All(f.Assets).First();var moved=LocalAssetsRules.Plan(f.Account,f.Assets,Move(row,2,0,row.Count));await f.Save(moved.Next);Check.True(LocalAssetCarryingRules.Weight(f.Assets)<14);
        // Ordinary worn instances do not contribute to bag carrying weight.
        var worn=Item(Weapon,1,3,12);var wearer=f.Account.Selected! with {Weapon=LocalItemRules.ToWeapon(worn).Weapon,Worn=[worn]};
        var account=f.Account with {Selected=wearer,Characters=f.Account.Characters.Select(c=>c.Id==wearer.Id?wearer:c).ToImmutableArray()};
        var assets=LocalItemRules.WithItems(f.Assets,[worn]) with {CarryLimits=new(policy,1)};
        LocalAssetsRules.Validate(assets,account);Check.Equal(0L,LocalAssetCarryingRules.Weight(assets));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,Move(worn,0,9,1)));
        var unequipped=LocalAssetsRules.Plan(account,assets with {CarryLimits=new(policy,2)},Move(worn,0,9,1));Check.Equal(2L,LocalAssetCarryingRules.Weight(unequipped.Next));
    }
    private static Task Capacity()
    {
        var character=new LocalCharacter(1,0,"Capacity",0,1,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,Hash);
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var unit=Stack with {StackLimit=1};var cargo=Item(unit,1,2,0);
        foreach(ushort expansion in new ushort[]{0,8,16,24})
        {
            int size=32+expansion;ushort last=checked((ushort)(unit.FirstBagSlot+size-1));var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[cargo],BagExpansion=expansion};
            Check.Equal(last,LocalAssetsRules.Plan(account,empty,Move(cargo,0,last,1)).Result.DestinationSlot);
            if(last<unit.LastBagSlot)Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,empty,Move(cargo,0,checked((ushort)(last+1)),1)));
            var filled=empty with {Items=Enumerable.Range(unit.FirstBagSlot,size).Select(slot=>Item(unit,1,0,checked((ushort)slot))).ToImmutableArray()};
            Check.Throws<InvalidDataException>(()=>LocalAssetMutations.PlanGrant(account,filled,new LocalAssetGrant(unit,1,new(0,0))));
            var spare=filled with {Items=filled.Items.RemoveAt(size-1)};var granted=LocalAssetMutations.PlanGrant(account,spare,new LocalAssetGrant(unit,1,new(0,0)));Check.Equal(last,granted.Items.Single(i=>i.InstanceId==Guid.Empty).Slot);
        }
        var legacy=Item(Stack,1,0,120);var historical=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[legacy],BagExpansion=0};LocalAssetsRules.Validate(historical,account);
        Check.Equal((byte)2,LocalAssetsRules.Plan(account,historical,Move(legacy,2,0,1)).Next.Items.Single().Location);
        var addition=LocalAssetMutations.PlanGrant(account,historical,new LocalAssetGrant(Stack,1,new(0,0)));Check.Equal(1u,addition.Items.Single(i=>i.InstanceId==legacy.InstanceId).Count);Check.Equal((ushort)65,addition.Items.Single(i=>i.InstanceId==Guid.Empty).Slot);
        return Task.CompletedTask;
    }
    private static async Task CapacityWriter()
    {
        var f=await New("capacity-writer");var cargo=Item(Stack,1,2,0,Guid.Empty);await f.Save(LocalItemRules.WithItems(f.Assets,[cargo]));cargo=f.Assets.Items.Single();var before=f.Assets;
        var fake=LocalItemRules.WithItems(before,[cargo with {Location=0,Slot=120}]);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareAssetsAsync(f.Account,before,fake,default);});await f.Unchanged(before);
        // Offline historical placement has the same UID and no current owner publication.
        using(var db=new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder{DataSource=f.Path,Pooling=false}.ToString()))
        {db.Open();using var sql=db.CreateCommand();sql.CommandText="UPDATE local_item_assets SET location=0,slot=120";sql.ExecuteNonQuery();}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);before=f.Assets;var old=before.Items.Single();fake=LocalItemRules.WithItems(before,[old with {Count=2}]);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,fake,default);});await f.Unchanged(before);
        await f.Save(LocalAssetsRules.Plan(f.Account,before,Move(old,2,0,1)).Next);Check.Equal(cargo.InstanceId,f.Assets.Items.Single().InstanceId);Check.Equal((byte)2,f.Assets.Items.Single().Location);
    }
}
