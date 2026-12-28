using System.Buffers.Binary;
using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AccountCargoGoldTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Account cargo gold native U32 request delta ACK absolute balance and range guards",WireAndRules);
        yield return ("Account cargo gold atomic two wallets rollback replay forged proof and cold cross-character restore",Storage);
        yield return ("Account cargo gold unknown COMMIT retires owner and recovers conserved actual balances",Unknown);
        yield return ("Account cargo gold schema30 upgrade defaults constraints DDL rollback and restart",Migration);
        yield return ("Account cargo gold307/308 real TCP ACK before absolute wallets rejection replay reconnect",CommerceIntegrationTests.AccountCargoGoldTcp);
    }
    private sealed class Policy:ILocalAssetCarryPolicy
    {public long GoldCarryLimit(byte level)=>100;public long ItemWeight(uint templateId)=>0;}
    private static async Task WireAndRules()
    {
        Check.Equal(2300792u,LocalAccountCargoPackets.ReadGold(Convert.FromHexString("781B2300")));
        Check.Bytes(Convert.FromHexString("01781B2300"),LocalAccountCargoPackets.GoldTransferred(2300792));
        Check.Bytes(Convert.FromHexString("0C0100781B23000000"),LocalAssetsPackets.Cargo(12,1,[],2300792));
        foreach(int size in new[]{0,1,3,5,8})Check.Throws<ProtocolException>(()=>LocalAccountCargoPackets.ReadGold(new byte[size]));
        // 2026-12-22 现场 C308 正文：12343315 金币 + 12 字节零。
        Check.Equal(12343315u,LocalAccountCargoPackets.ReadWithdrawGold(Convert.FromHexString("1358BC00000000000000000000000000")));
        Check.Equal(300000u,LocalAccountCargoPackets.ReadWithdrawGold(Convert.FromHexString("E0930400")));
        foreach(var bad in new[]{"","E09304","1358BC00010000000000000000000000","1358BC0000000000000000000000000000"})
            Check.Throws<ProtocolException>(()=>LocalAccountCargoPackets.ReadWithdrawGold(Convert.FromHexString(bad)));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.Cargo(2,8,[],1));
        Check.Throws<ProtocolException>(()=>LocalAssetsPackets.Cargo(12,8,[],uint.MaxValue));
        var f=await QuestCinematicTests.Fixture.Create("bank-rules");
        var definition=new CashAccountCargoTests.Catalog().AccountCargo;
        var before=f.Assets with {Gold=10_000_001,AccountCargoCapacity=1};
        LocalAssetsSnapshot Plan(bool deposit,uint amount)=>LocalAccountCargoGoldRules.Plan(f.Account,before,new(1,deposit,amount),definition);
        Check.Throws<InvalidDataException>(()=>Plan(true,0));Check.Throws<InvalidDataException>(()=>Plan(true,uint.MaxValue));
        Check.Throws<InvalidDataException>(()=>Plan(true,10_000_001));Check.Throws<InvalidDataException>(()=>Plan(false,1));
        var next=Plan(true,10_000_000);Check.Equal(1L,next.Gold);Check.Equal(10_000_000L,next.AccountCargoGold);
        Check.Equal(before.Gold+before.AccountCargoGold,next.Gold+next.AccountCargoGold);
        var account=f.Account with {AccountCargoGold=200};
        before=before with {Gold=100,AccountCargoGold=200,CarryLimits=new(new Policy(),1000)};
        Check.Throws<InvalidDataException>(()=>LocalAccountCargoGoldRules.Plan(account,before,new(2,false,1),definition));
        // An existing above-limit wallet can pay into the bank without being reset.
        before=before with {Gold=200};next=LocalAccountCargoGoldRules.Plan(account,before,new(3,true,1),definition);
        Check.Equal(199L,next.Gold);Check.Equal(201L,next.AccountCargoGold);
        before=before with {AccountCargoCapacity=0};Check.Throws<InvalidDataException>(()=>LocalAccountCargoGoldRules.Plan(account,before,new(4,true,1),definition));
    }
    private static async Task<QuestCinematicTests.Fixture> Create(string name)
    {
        var f=await QuestCinematicTests.Fixture.Create(name);
        f.Sql("UPDATE local_entry_accounts SET cargo_capacity=1;UPDATE local_entry_characters SET gold=3000000");
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);return f;
    }
    private static async Task Storage()
    {
        var f=await Create("bank-storage");var catalog=new CashAccountCargoTests.Catalog();
        var executor=new LocalCommerceExecutor(f.Store,catalog,new CashAccountCargoTests.NoPhysicalItems(),new FoundationExecutor());
        LocalCommerceReplay? replay=null;
        async Task<LocalCommerceOutcome> Apply(ushort seq,bool deposit,uint amount)
        {
            var context=f.Context();if(replay is not null)context=new(f.Account.OwnerGuid,context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalCommerceReplay),replay)});
            var effect=await executor.ExecuteAsync(new LocalAccountCargoGoldCommand(seq,deposit,amount),context,default);
            using var prepared=effect.Prepared;var result=prepared?.Success??effect;if(prepared?.Commit() is {} failure)result=failure;
            var outcome=(LocalCommerceOutcome)result.Outcome!;if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;replay=outcome.Replay;}return outcome;
        }
        long cr=f.Assets.Revision,ar=f.Assets.AccountRevision;
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred,(await Apply(10,true,2300792)).Result);
        Check.Equal(699208L,f.Assets.Gold);Check.Equal(2300792L,f.Assets.AccountCargoGold);Check.Equal(2300792L,f.Account.AccountCargoGold);
        Check.Equal(cr+1,f.Assets.Revision);Check.Equal(ar+1,f.Assets.AccountRevision);
        Check.Equal(LocalCommerceStatus.Replayed,(await Apply(10,true,2300792)).Result);Check.Equal(cr+1,f.Assets.Revision);
        f.Sql("CREATE TRIGGER reject_bank BEFORE UPDATE OF cargo_gold ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'synthetic bank rollback'); END");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Apply(11,false,300000)).Result);
        var restored=await f.Store.ReadAssetsAsync(f.Account,default);Check.True(LocalItemRules.SameAssets(f.Assets,restored));
        f.Sql("DROP TRIGGER reject_bank");
        var cmd=new LocalAccountCargoGoldCommand(12,false,300000);var planned=LocalAccountCargoGoldRules.Plan(f.Account,f.Assets,cmd,catalog.AccountCargo);
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,planned,default);});
        foreach(var forged in new[]{planned with {Gold=planned.Gold+1},planned with {AccountCargoGold=planned.AccountCargoGold+1},planned with {Cera=planned.Cera+1},planned with {AccountCargoCapacity=8}})
            await Check.ThrowsAsync<InvalidDataException>(async()=>{using var w=await f.Store.PrepareAccountCargoGoldAsync(f.Account,f.Assets,forged,cmd,catalog,default);});
        var staleAccount=f.Account;var staleAssets=f.Assets;
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred,(await Apply(12,false,300000)).Result);
        Check.Equal(999208L,f.Assets.Gold);Check.Equal(2000792L,f.Assets.AccountCargoGold);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await f.Store.PrepareAccountCargoGoldAsync(staleAccount,staleAssets,planned,cmd,catalog,default);});
        ushort first=f.Account.Selected!.Id;await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();f.Account=list.Proposed;}
        using(var create=await f.Store.PrepareCreateAsync(f.Account,"BankAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default)){create.Commit();f.Account=create.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id!=first)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await new SqliteStateStore(f.File).ReadAssetsAsync(f.Account,default);
        Check.Equal(0L,f.Assets.Gold);Check.Equal(2000792L,f.Assets.AccountCargoGold);
        Check.Equal(LocalCommerceStatus.AccountCargoGoldTransferred,(await Apply(13,false,2000792)).Result);
        Check.Equal(2000792L,f.Assets.Gold);Check.Equal(0L,f.Assets.AccountCargoGold);
        Check.Equal(LocalCommerceStatus.Rejected,(await Apply(14,false,1)).Result);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var w=await f.Store.PrepareAccountCargoGoldAsync(staleAccount,staleAssets,planned,cmd,catalog,default);});
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        using(var select=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.TownReady,Selected=f.Account.Characters.Single(c=>c.Id==first)},false,default)){select.Commit();f.Account=select.Proposed;}
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(999208L,f.Assets.Gold);
        Check.Equal(0L,f.Account.AccountCargoGold);Check.Equal(0L,f.Assets.AccountCargoGold);
    }
    private sealed record BootOutcome(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {public string Status=>"SyntheticBankBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        =>command is ObserveFrameCommand {Name:"BankBoot"}?ValueTask.FromResult(new CommandEffect("BankBoot",new BootOutcome(f))):inner.ExecuteAsync(command,context,token);}
    private sealed class FaultStore(ILocalAssetsStore inner,bool after):ILocalAssetsStore
    {
        public readonly IOException Cause=new("synthetic unknown bank COMMIT");public int Calls;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot a,CancellationToken t)=>inner.ReadAssetsAsync(a,t);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,CancellationToken t)=>throw new NotSupportedException();
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareAccountCargoGoldAsync(LocalAccountSnapshot a,LocalAssetsSnapshot b,LocalAssetsSnapshot n,LocalAccountCargoGoldCommand c,ILocalCommerceCatalog catalog,CancellationToken t)
            =>new FaultWrite(await inner.PrepareAccountCargoGoldAsync(a,b,n,c,catalog,t),this,after);
        private sealed class FaultWrite(IPreparedLocalAssetsWrite write,FaultStore store,bool after):IPreparedLocalAssetsWrite
        {public LocalAccountSnapshot ProposedAccount=>write.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>write.ProposedAssets;
            public void Commit(){store.Calls++;if(after)write.Commit();throw store.Cause;}public void Dispose()=>write.Dispose();}
    }
    private static async Task Unknown()
    {
        foreach(bool after in new[]{false,true})
        {
            var f=await Create("bank-unknown");var fault=new FaultStore(f.Store,after);
            await using var owner=new GameSession(8,new Bootstrap(f,new LocalCommerceExecutor(fault,new CashAccountCargoTests.Catalog(),new CashAccountCargoTests.NoPhysicalItems(),new FoundationExecutor())));
            await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("BankBoot"));
            Exception? error=null;try{await owner.SubmitAsync(new LocalAccountCargoGoldCommand(1,true,100));}catch(Exception ex){error=ex;}
            Check.True(ReferenceEquals(error,fault.Cause));await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));
            Check.True(!owner.Snapshot.Active&&ReferenceEquals(owner.UncertainCommit!.Cause,fault.Cause));Check.Equal(1,fault.Calls);
            Check.Equal(0L,owner.Snapshot.Get<LocalAccountSnapshot>()!.AccountCargoGold);
            await f.Reconnect(Guid.NewGuid());Check.Equal(after?100L:0L,f.Account.AccountCargoGold);Check.Equal(after?2999900L:3000000L,f.Assets.Gold);
        }
    }
    private static SqliteConnection Open(string path)
    {var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=path,Pooling=false}.ToString());db.Open();return db;}
    private static void Sql(SqliteConnection db,string sql,SqliteTransaction? tx=null)
    {using var c=db.CreateCommand();c.Transaction=tx;c.CommandText=sql;c.ExecuteNonQuery();}
    private static long Number(SqliteConnection db,string sql)
    {using var c=db.CreateCommand();c.CommandText=sql;return Convert.ToInt64(c.ExecuteScalar());}
    private static async Task Migration()
    {
        // Build the published v30 schema directly. A current database also has
        // later account columns, receipt storage, and different inventory rules.
        string path=DatabaseMigrationTests.HistoricalLocalDatabase(3);
        var store=new SqliteStateStore(path);
        await store.InitializeAsync(default);
        var steps=SqliteSchemaMigrations.Migrations(NextSchemaModule.LocalEntry).ToArray();
        using(var db=Open(path))using(var tx=db.BeginTransaction())
        {
            foreach(var step in steps.Where(step=>step.Version is >3 and <=30))
                await step.Apply(db,tx,default);
            Sql(db,"""
                UPDATE local_entry_accounts SET cargo_capacity=1;
                UPDATE local_entry_characters SET gold=3000000,
                    receipts_json='{"legacy:bank":{"Key":"legacy:bank","Input":"30","Result":"saved","Revision":7}}';
                UPDATE next_schema_modules SET version=30 WHERE module='local-entry';
                """,tx);
            tx.Commit();
        }
        string Facts(bool legacy=false)=>QuestCinematicTests.Fixture.ReadFacts(path,legacy);
        string before=Facts(true);
        int index=Array.FindIndex(steps,step=>step.Version==31);var published=steps[index];
        steps[index]=published with {Apply=async(db,tx,t)=>{await published.Apply(db,tx,t);throw new InvalidOperationException("synthetic bank migration failure");}};
        using(var db=Open(path))
        {
            await Check.ThrowsAsync<InvalidOperationException>(()=>SqliteSchemaMigrations.InitializeAsync(db,NextSchemaModule.LocalEntry,steps,default));
            Check.Equal(30L,Number(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            Check.Equal(0L,Number(db,"SELECT count(*) FROM pragma_table_info('local_entry_accounts') WHERE name='cargo_gold'"));
        }
        Check.Equal(before,Facts(true));await store.InitializeLocalEntryAsync(default);
        using(var db=Open(path))
        {
            Check.Equal(0L,Number(db,"SELECT cargo_gold FROM local_entry_accounts"));Check.Equal((long)steps.Length,Number(db,"SELECT version FROM next_schema_modules WHERE module='local-entry'"));
            foreach(string value in new[]{"-1","2147483648","1.5"})Check.Throws<SqliteException>(()=>Sql(db,$"UPDATE local_entry_accounts SET cargo_gold={value}"));
        }
        Check.Equal(before,Facts());await store.InitializeLocalEntryAsync(default);Check.Equal(before,Facts());
    }
}

internal static partial class CommerceIntegrationTests
{
    internal static async Task AccountCargoGoldTcp()
    {
        string folder=Path.Combine(Program.Work,"account-gold-tcp-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cargo_capacity=1;UPDATE local_entry_characters SET gold=3000000");
        await using(var f=await Fixture.Create(folder,commerce:new CashAccountCargoTests.Catalog(),items:new CashAccountCargoTests.NoPhysicalItems()))
        {
            using var socket=await f.Open();
            await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
            await Send(socket,143,Convert.FromHexString("002400000001"),11);await Until(socket,0,13);await Expected(socket,0,14,11);await Expected(socket,0,53,11);await Expected(socket,0,13,11);
            Check.Bytes(Convert.FromHexString("0C0100000000000000"),(await Expected(socket,0,13,11)).Body);
            await Send(socket,120,[],12);await Expected(socket,1,120,12);await Expected(socket,0,2,12);
            async Task Transferred(ushort opcode,ushort seq,byte[] amount,long gold,long bank,int tail=0)
            {
                await Send(socket,opcode,[..amount,..new byte[tail]],seq);
                var ack=await Expected(socket,1,opcode,seq);Check.Equal(5,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);Check.Bytes(amount,ack.Body.AsSpan(1).ToArray());
                var bag=await Expected(socket,0,13,seq);Check.Equal((byte)0,bag.Body[0]);
                var cargo=await Expected(socket,0,13,seq);Check.Equal((byte)12,cargo.Body[0]);Check.Equal(9,cargo.Body.Length);
                Check.Equal((uint)bank,BinaryPrimitives.ReadUInt32LittleEndian(cargo.Body.AsSpan(3)));
                var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(gold,saved.Gold);Check.Equal(bank,saved.AccountCargoGold);
                Check.Bytes(LocalAssetsModule.BagPacket(saved),bag.Body);
            }
            await Transferred(307,20,Convert.FromHexString("781B2300"),699208,2300792);
            await Transferred(307,20,Convert.FromHexString("781B2300"),699208,2300792);
            await Transferred(308,21,Convert.FromHexString("E0930400"),999208,2000792,tail:12);
            await Send(socket,308,Convert.FromHexString("FFFFFFFF"),22);Check.Bytes([0,10,0],(await Expected(socket,1,308,22)).Body);
            await Send(socket,307,[0,0],23);Check.Bytes([0,10,0],(await Expected(socket,1,307,23)).Body);
            Sql(path,"CREATE TRIGGER reject_gold_transfer BEFORE UPDATE OF cargo_gold ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'synthetic rollback'); END");
            await Send(socket,307,[1,0,0,0],24);Check.Bytes([0,10,0],(await Expected(socket,1,307,24)).Body);
            Sql(path,"DROP TRIGGER reject_gold_transfer");var saved=await f.Store.ReadAssetsAsync(f.Account,default);Check.Equal(999208L,saved.Gold);Check.Equal(2000792L,saved.AccountCargoGold);
        }
        await using(var f=await Fixture.Create(folder,commerce:new CashAccountCargoTests.Catalog(),items:new CashAccountCargoTests.NoPhysicalItems()))
        {
            using var socket=await f.Open();await Send(socket,8,[255,255,2],1);await Expected(socket,0,2,1);await Send(socket,4,[0,0],10);await Until(socket,0,1378);
            await Send(socket,143,Convert.FromHexString("002400000001"),11);await Until(socket,0,13);await Expected(socket,0,14,11);await Expected(socket,0,53,11);await Expected(socket,0,13,11);
            var cargo=await Expected(socket,0,13,11);Check.Equal((byte)12,cargo.Body[0]);Check.Equal(2000792u,BinaryPrimitives.ReadUInt32LittleEndian(cargo.Body.AsSpan(3)));
        }
    }
}
