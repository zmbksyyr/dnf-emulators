using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Tests;
internal static partial class MainlineQuestDropTests
{
    private sealed class QuestAndGround : ILocalDungeonDropCatalog,ILocalDungeonObjectDropCatalog
    {
        private static readonly LocalItemTemplate Gear=new(120,LocalItemKind.Weapon,9,64,12,1,45,1,1,new('A',64));
        public string Hash=>new('D',64);
        public bool SupportsObject(LocalDungeonState run,LocalDungeonRoom room,uint code)=>code==Code;
        private static ImmutableArray<LocalDungeonDropReward> Rewards=>[new(0,Gear,23207,45){Reinforcement=7}];
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>Rewards;
        public ImmutableArray<LocalDungeonDropReward> RollObject(LocalDungeonState run,LocalDungeonRoom room,uint code)=>Rewards;
    }
    private static async Task QuestAndGroundPickup(byte kind,bool legacy=false)
    {
        var f=await Fixture.Create(kind);var catalog=new QuestAndGround();
        f.Combat=new(f.Store,f.Quests,new LocalGameplayRulesTests.ProgressionCatalog(),new Experience(),new FoundationExecutor(),true,
            drops:catalog,questItems:id=>id==Item?Template():null,objectDrops:catalog);
        var death=await f.Kill();Check.Equal(1,death.Drops.Length);Check.Equal(1,f.Assets.Receipts[f.Key].Grants.Length);
        Check.Equal(2U,f.Assets.Items.Single().Count);var drop=death.Drops.Single();
        if(legacy)
        {
            var original=f.Assets.Receipts[f.Key];
            var legacyInput=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptInput>(original.Input)! with
                {Version=LocalDungeonCombatRules.PassiveVersion};
            var legacyDrop=drop with {DeathKey=LocalDungeonCombatRules.DeathKey(f.Run,f.Run.Room!,drop.MonsterActor)};
            var legacyResult=JsonSerializer.Deserialize<LocalDungeonPassiveDeathReceiptResult>(original.Result)! with {Drops=[legacyDrop]};
            var old=original with {Input=JsonSerializer.Serialize(legacyInput),Result=JsonSerializer.Serialize(legacyResult)};
            var legacyAssets=f.Assets with {Receipts=f.Assets.Receipts.SetItem(f.Key,old)};
            var run=f.Run with {GroundDrops=f.Run.GroundDrops.SetItem(drop.ObjectKey,legacyDrop)};
            Check.Equal(legacyDrop,LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,legacyAssets,run,run.Room!,Code)!.Drops.Single());
            // A mixed version/key shape is not a legacy receipt and must fail.
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,
                legacyAssets with {Receipts=legacyAssets.Receipts.SetItem(f.Key,old with {Input=original.Input})},run,run.Room!,Code));
            Check.Throws<InvalidDataException>(()=>LocalDungeonCombatRules.ReadCommittedPassiveDeath(f.Account,
                legacyAssets with {Receipts=legacyAssets.Receipts.SetItem(f.Key,old with {Result=original.Result})},run,run.Room!,Code));
            // Materialize a pre-fix frozen snapshot only in this isolated DB.
            using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.File,Pooling=false}.ToString()))
            {
                db.Open();using var sql=db.CreateCommand();sql.CommandText="UPDATE local_entry_characters SET receipts_json=$receipts";
                sql.Parameters.AddWithValue("$receipts",JsonSerializer.Serialize(legacyAssets.Receipts));Check.Equal(1,sql.ExecuteNonQuery());
            }
            f.Assets=legacyAssets;f.Run=run;drop=legacyDrop;
        }
        var executor=new LocalDungeonPickupExecutor(f.Store,new FoundationExecutor());byte[] body=new byte[20];
        BinaryPrimitives.WriteUInt32LittleEndian(body,drop.ObjectKey);var command=new LocalDungeonPickupCommand(drop.ObjectKey,body.ToImmutableArray());
        var effect=await executor.ExecuteAsync(command,f.Context(),default);
        Check.True(effect.Prepared is not null,(effect.Outcome as LocalDungeonPickupOutcome)?.Reason??"Expected pickup despite an independently validated quest grant");
        using(effect.Prepared!)
        {
            Check.True(effect.Prepared!.Commit() is null);var result=(LocalDungeonPickupOutcome)effect.Prepared.Success.Outcome!;
            f.Account=result.Account;f.Assets=result.Assets!;f.Run=result.Run;
        }
        var weapon=f.Assets.Weapons.Single();Check.Equal((byte)7,weapon.Attributes!.Reinforcement);
        Check.Equal(2U,f.Assets.Items.Single().Count);Check.Equal(2,f.Assets.Receipts.Count);Check.True(f.Run.GroundDrops.IsEmpty);
        long revision=f.Assets.Revision;var replay=(LocalDungeonPickupOutcome)(await executor.ExecuteAsync(command,f.Context(),default)).Outcome!;
        Check.Equal(LocalDungeonPickupStatus.Replay,replay.Result);Check.Equal(revision,f.Assets.Revision);
        Check.Equal(weapon.Weapon.InstanceId,replay.Assets!.Weapons.Single().Weapon.InstanceId);
        var reopened=new Serve100.Infrastructure.Storage.SqliteStateStore(f.File);
        var account=await reopened.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default);
        var assets=await reopened.ReadAssetsAsync(account,default);Check.Equal(2U,assets.Items.Single().Count);
        Check.Equal(weapon.Weapon.InstanceId,assets.Weapons.Single().Weapon.InstanceId);Check.Equal((byte)7,assets.Weapons.Single().Attributes!.Reinforcement);
    }
}
