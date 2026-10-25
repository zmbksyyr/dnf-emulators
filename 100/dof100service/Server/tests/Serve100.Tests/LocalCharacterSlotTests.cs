using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCharacterSlotTests
{
    private sealed class Catalog:ILocalCommerceCatalog
    {
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>commodity==103660
            ?new(103660,2660239,1,2900){CharacterSlot=new("DD3677EEACE37E8ED32811E868B008F05B656B8F521E6834BF56B91378E2B963")}
            :throw new InvalidDataException();
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint n,uint s,uint t)=>throw new InvalidDataException();
        public uint SalePrice(uint t)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint t,Random? r=null)=>throw new InvalidDataException();
        public void RequireNpc(LocalCharacter c,uint n)=>throw new InvalidDataException();
    }
    private sealed class NoItems:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private static LocalCashBuyCommand BuyCommand(ushort seq)=>new(seq,103660){Selections=[new(103660,0,255,255)]};
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character slots native N66 and N2 independent capacity vectors",Wire);
        yield return("Character slots checkout rollback replay cold login owner and capacity fences",Purchase);
        yield return("Character slots migration preserves child assets views triggers sequences and rollback",Migration);
    }
    private static Task Wire()
    {
        Check.Bytes(Convert.FromHexString("080021"),LocalPremiumPackets.CharacterSlots(33));
        Check.Bytes(Convert.FromHexString("080064"),LocalPremiumPackets.CharacterSlots(100));
        Check.Throws<ProtocolException>(()=>LocalPremiumPackets.CharacterSlots(101));
        Check.Bytes(Convert.FromHexString("02000521002100000000000000000001000000000000000000"),LocalEntryPackets.Roster([],33));
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Roster([],31));
        return Task.CompletedTask;
    }
    private static async Task Purchase()
    {
        var f=await QuestCinematicTests.Fixture.Create("character-slots");
        f.Sql("UPDATE local_entry_accounts SET cera=100000");await f.Reconnect(Guid.NewGuid());
        var catalog=new Catalog();var items=new NoItems();var now=DateTimeOffset.UtcNow;
        var executor=new LocalCommerceExecutor(f.Store,catalog,items,new FoundationExecutor(),clock:()=>now);
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Buy(ushort seq)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(BuyCommand(seq),context,default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;replay=result.Replay;}return result;
        }
        var original=f.Assets;string facts=f.Facts();
        f.Sql("CREATE TRIGGER fail_slot BEFORE UPDATE OF character_slot_expansion ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'slot rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Buy(910)).Result);
        Check.Equal(facts,f.Facts());Check.Equal(100000L,(await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Cera);
        f.Sql("DROP TRIGGER fail_slot");
        var bought=await Buy(911);Check.Equal(LocalCommerceStatus.CashBought,bought.Result);Check.True(bought.RefreshCharacterSlots);
        Check.Equal((byte)1,f.Account.Premium.CharacterSlotExpansion);Check.Equal(97100L,f.Assets.Cera);
        Check.True(bought.Grants.IsEmpty);Check.True(LocalItemRules.All(original).SequenceEqual(LocalItemRules.All(f.Assets)));
        Check.Equal(LocalCommerceStatus.Replayed,(await Buy(911)).Result);Check.Equal(97100L,f.Assets.Cera);
        Check.Equal((byte)1,f.Account.Premium.CharacterSlotExpansion);
        var oldAccount=f.Account;var oldAssets=f.Assets;
        await f.Reconnect(Guid.NewGuid());replay=null;
        Check.Equal((byte)1,f.Account.Premium.CharacterSlotExpansion);Check.Equal(f.Account.Premium,f.Assets.Premium);
        var proof=new LocalPremiumPurchase(BuyCommand(912).Lines,now);
        try {using var old=await f.Store.PreparePremiumAsync(oldAccount,oldAssets,LocalPremiumRules.Plan(oldAccount,oldAssets,proof,catalog),proof,catalog,default);
            throw new InvalidOperationException("Old owner accepted");}catch(LocalEntryLeaseException){}
        try {using var forged=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            f.Assets with {Premium=f.Assets.Premium with {CharacterSlotExpansion=2}},default);throw new InvalidOperationException("Forged character capacity accepted");}
        catch(InvalidDataException){}
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(f.Account,f.Assets,[..BuyCommand(913).Lines,..BuyCommand(914).Lines],now,catalog,items,null));
        var insufficient=f.Assets with {Cera=2899};
        Check.Throws<InvalidDataException>(()=>LocalCashCartRules.Plan(f.Account with {Cera=2899},insufficient,BuyCommand(915).Lines,now,catalog,items,null));
        f.Sql("UPDATE local_entry_accounts SET character_slot_expansion=67");await f.Reconnect(Guid.NewGuid());
        Check.Equal(LocalCommerceStatus.CashBought,(await Buy(916)).Result);Check.Equal((byte)100,LocalCharacterSlots.Capacity(f.Account.Premium));
        long paid=f.Assets.Cera;Check.Equal(LocalCommerceStatus.Rejected,(await Buy(917)).Result);Check.Equal(paid,f.Assets.Cera);
        // Actual roster writes cross the old SQLite slot31 boundary and stop at the account's capacity.
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        for(int i=1;i<100;i++)
        {using var create=await f.Store.PrepareCreateAsync(f.Account,"Slot"+i,template,1,default);create.Commit();f.Account=create.Proposed;}
        Check.Equal(100,f.Account.Characters.Length);Check.Equal((byte)99,f.Account.Characters.Max(c=>c.StorageSlot));
        try {using var overflow=await f.Store.PrepareCreateAsync(f.Account,"Overflow",template,1,default);throw new InvalidOperationException("Roster overflow accepted");}
        catch(LocalEntryCapacityException){}
    }
    private static async Task Migration()
    {
        var source=await QuestCinematicTests.Fixture.Create("slot-migration-source");
        string path=Path.Combine(Program.Work,"slot-migration-"+Guid.NewGuid().ToString("N")+".db");
        _=new SqliteStateStore(path);using var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false,ForeignKeys=true}.ToString());db.Open();
        using(var tx=db.BeginTransaction())
        {
            foreach(var step in SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).Take(28))await step.Apply(db,tx,default);
            tx.Commit();
        }
        void Sql(string text){using var c=db.CreateCommand();c.CommandText=text;c.ExecuteNonQuery();}
        using(var attach=db.CreateCommand())
        {attach.CommandText="ATTACH DATABASE $path AS fixture";attach.Parameters.AddWithValue("$path",source.File);attach.ExecuteNonQuery();}
        Sql("INSERT INTO local_entry_characters SELECT * FROM fixture.local_entry_characters; DETACH DATABASE fixture;");
        Sql("""
            CREATE TABLE slot_child(id INTEGER REFERENCES local_entry_characters(id),value TEXT);
            INSERT INTO slot_child SELECT id,'preserved-child' FROM local_entry_characters;
            CREATE VIEW slot_view AS SELECT id,name FROM local_entry_characters;
            CREATE TRIGGER slot_guard BEFORE DELETE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'ordinary delete forbidden'); END;
            INSERT INTO sqlite_sequence(name,seq) SELECT 'local_entry_characters',123 WHERE NOT EXISTS(SELECT 1 FROM sqlite_sequence WHERE name='local_entry_characters');
            UPDATE sqlite_sequence SET seq=123 WHERE name='local_entry_characters';
            """);
        var migration=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry)[28];
        using(var tx=db.BeginTransaction()) {await migration.Apply(db,tx,default);tx.Rollback();}
        using(var q=db.CreateCommand()){q.CommandText="SELECT sql FROM sqlite_schema WHERE name='local_entry_characters'";Check.True(((string)q.ExecuteScalar()!).Contains("BETWEEN 0 AND 31",StringComparison.Ordinal));}
        using(var tx=db.BeginTransaction()){await migration.Apply(db,tx,default);tx.Commit();}
        using(var q=db.CreateCommand())
        {
            q.CommandText="SELECT seq FROM sqlite_sequence WHERE name='local_entry_characters'";Check.Equal(123L,(long)q.ExecuteScalar()!);
            q.CommandText="SELECT COUNT(*) FROM sqlite_schema WHERE name IN ('slot_view','slot_guard','slot_child')";Check.Equal(3L,(long)q.ExecuteScalar()!);
            q.CommandText="SELECT COUNT(*) FROM slot_view JOIN slot_child USING(id) WHERE name='Cinema' AND value='preserved-child'";Check.Equal(1L,(long)q.ExecuteScalar()!);
            q.CommandText="SELECT gameplay_json FROM local_entry_characters";Check.Equal(System.Text.Json.JsonSerializer.Serialize(source.Account.Selected!.Gameplay),(string)q.ExecuteScalar()!);
            q.CommandText="PRAGMA foreign_key_check";using var rows=q.ExecuteReader();Check.True(!rows.Read());
        }
    }
}
