using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalCharacterOrderTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Character order295 padded native body swap move and reply bytes",Wire);
        yield return("Character order rules swap move before after and favorite slots",Rules);
        yield return("Character order durable storage slot reorder survives relogin and rolls back",Storage);
        yield return("Character order295 native players moves and swaps preserve identity and roll back both rosters",Players);
    }
    private static Task Wire()
    {
        // 本机抓到的移动样本，长度探针去掉了尾部 0。
        var move=LocalCharacterOrderPackets.Read(Convert.FromHexString("000100010000000003"));
        Check.True(!move.Swap);Check.True(move.Before);Check.True(!move.SourceFixed);Check.Equal(1u,move.Source);
        Check.True(!move.TargetFixed);Check.Equal(3u,move.Target);
        Check.Equal(move,LocalCharacterOrderPackets.Read(Convert.FromHexString("00010001000000000300000000000000")));
        var swap=LocalCharacterOrderPackets.Read(Convert.FromHexString("01000200000000050000000000000000"));
        Check.True(swap.Swap);Check.True(!swap.Before);Check.Equal(2u,swap.Source);Check.Equal(5u,swap.Target);
        foreach(string bad in new[]{"","02","00020001","0001000100000000030000000000000001","0001000100000000030000000000000100","0001020100000000"})
            Check.Throws<ProtocolException>(()=>LocalCharacterOrderPackets.Read(Convert.FromHexString(bad)));
        Check.Bytes([1,0,0,0,0,0,0,0],LocalCharacterOrderPackets.Reply(true));
        Check.Bytes([0,19,0,0,0,0,0,0],LocalCharacterOrderPackets.Reply(false));
        return Task.CompletedTask;
    }
    private static LocalAccountSnapshot Roster(LocalCharacter template,params ushort[] ids)
        =>LocalAccountSnapshot.Empty(Guid.NewGuid()) with
            {Characters=ids.Select((id,i)=>template with {Id=id,StorageSlot=(byte)i,Name="c"+id}).ToImmutableArray()};
    private static LocalCharacterOrderPlan Only(ImmutableArray<ushort> order)=>new(order,ImmutableDictionary<ushort,byte>.Empty);
    private static ImmutableArray<ushort>? Plan(LocalAccountSnapshot account,bool swap,bool before,uint source,uint target,bool fixedSlot=false)
        =>LocalCharacterOrderRules.Plan(account,new(1,swap,before,fixedSlot,source,false,target))?.Order;
    private static async Task Rules()
    {
        var f=await QuestCinematicTests.Fixture.Create("character-order-rules");
        var account=Roster(f.Account.Selected!,10,11,12,13,14);
        Check.Equal("10,13,12,11,14",string.Join(",",Plan(account,true,false,1,3)!.Value));
        Check.Equal("10,12,11,13,14",string.Join(",",Plan(account,false,true,1,3)!.Value));
        Check.Equal("10,12,13,11,14",string.Join(",",Plan(account,false,false,1,3)!.Value));
        Check.Equal("10,13,11,12,14",string.Join(",",Plan(account,false,true,3,1)!.Value));
        Check.Equal("10,11,13,12,14",string.Join(",",Plan(account,false,false,3,1)!.Value));
        Check.Equal("10,11,12,13,14",string.Join(",",Plan(account,false,true,2,2)!.Value));
        Check.True(Plan(account,false,true,5,0) is null);Check.True(Plan(account,true,false,0,5) is null);
        Check.True(Plan(account,false,true,0,1,true) is null);
        // 本机截图里的动作：普通 3 拖到偏好 2，再依次拖入、互换、移出。
        string Apply(string hex)
        {
            var wire=LocalCharacterOrderPackets.Read(Convert.FromHexString(hex));
            if(LocalCharacterOrderRules.Plan(account,new(1,wire.Swap,wire.Before,wire.SourceFixed,wire.Source,wire.TargetFixed,wire.Target)) is not {} plan)return "x";
            account=account with {Characters=plan.Order.Select(id=>account.Characters.First(c=>c.Id==id)
                with {FavoriteSlot=plan.Favorites.GetValueOrDefault(id)}).ToImmutableArray()};
            return string.Join(",",account.Characters.Select(c=>c.FavoriteSlot==0?$"{c.Id}":$"{c.Id}@{c.FavoriteSlot}"));
        }
        Check.Equal("10,11,12,13@2,14",Apply("000000030000000102"));
        Check.Equal("10,11,12,13@2,14@5",Apply("000000040000000105"));
        Check.Equal("13,11,12,10@2,14@5",Apply("0100000000000102000000"));
        Check.Equal("13,11,12,14@2,10@5",Apply("0101020000000105000000"));
        Check.Equal("13,11,12,14@3,10@5",Apply("0000010200000001030000"));
        Check.Equal("14,13,11,12,10@5",Apply("000101030000000000000000"));
        Check.Equal("x",Apply("000000000000000100"));Check.Equal("x",Apply("000000000000000106"));Check.Equal("x",Apply("000001010000000000000000"));
    }
    private static async Task Players()
    {
        string root=Path.Combine(Program.Work,"native-order"),path=Path.Combine(root,"players.sqlite3");
        var store=SqliteStateStore.OpenPlayers(path,root);
        await store.InitializeLocalEntryAsync(default);
        string Sql(string sql)
        {
            using var db=new SqliteConnection(new SqliteConnectionStringBuilder
                {DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true}.ToString());
            db.Open();using var command=db.CreateCommand();command.CommandText=sql;
            return command.ExecuteScalar()?.ToString()??"";
        }
        string Identity()=>Sql("""
            SELECT group_concat(k,'|') FROM (
                SELECT r.local_id||':'||c.id||':'||c.creation_id||':'||c.name||':'||c.job k
                FROM character c JOIN s9a1_roster r ON r.native_id=c.id AND r.creation_id=c.creation_id
                ORDER BY r.local_id)
            """);
        void CheckOrder(string expected)
        {
            Check.Equal(expected,Sql("SELECT group_concat(name) FROM (SELECT name FROM character ORDER BY slot)"));
            Check.Equal(expected,Sql("SELECT group_concat(name) FROM (SELECT name FROM s9a1_local_entry_characters ORDER BY storage_slot)"));
            Check.Equal("3",Sql("""
                SELECT count(*) FROM character c JOIN s9a1_roster r ON c.id=r.native_id AND c.creation_id=r.creation_id
                JOIN s9a1_local_entry_characters l ON l.id=r.local_id AND l.name=c.name AND l.storage_slot=c.slot
                """));
            Check.Equal("0",Sql("SELECT count(*) FROM s9a1_pending"));
        }
        await using var game=new GameSession(8,new LocalCharacterOrderExecutor(store,
            new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())));
        async Task<LocalEntryOutcome> Entry(SessionCommand command)=>(LocalEntryOutcome)(await game.SubmitAsync(command,default)).Outcome!;
        async Task<LocalCharacterOrderOutcome> Order(LocalCharacterOrderCommand command)
            =>(LocalCharacterOrderOutcome)(await game.SubmitAsync(command,default)).Outcome!;
        await Entry(new LocalLoginCommand());await Entry(new LocalListCommand());
        foreach(string name in new[]{"First","Second","Third"})
            Check.Equal(LocalEntryStatus.Created,(await Entry(new LocalCreateCommand(0,name))).Status);
        CheckOrder("First,Second,Third");
        string identity=Identity();
        // 本机失败的原始动作：第一个角色移到第三个角色之后。
        var move=new LocalCharacterOrderCommand(17,false,false,false,0,false,2);
        var changed=await Order(move);
        Check.Equal(LocalCharacterOrderStatus.Changed,changed.Result);
        Check.Equal(LocalCharacterOrderStatus.Unchanged,(await Order(move)).Result);
        CheckOrder("Second,Third,First");
        Check.Equal(identity,Identity());
        var swap=new LocalCharacterOrderCommand(18,true,false,false,0,false,1);
        Sql("""
            CREATE TRIGGER corrupt_order AFTER UPDATE OF slot ON character WHEN NEW.name='Third'
            BEGIN UPDATE character SET creation_id='changed' WHERE id=NEW.id; END;
            """);
        Check.Equal(LocalCharacterOrderStatus.Rejected,(await Order(swap)).Result);
        CheckOrder("Second,Third,First");
        Check.Equal(identity,Identity());
        Sql("DROP TRIGGER corrupt_order");
        Check.Equal(LocalCharacterOrderStatus.Changed,(await Order(swap with {Sequence=19})).Result);
        CheckOrder("Third,Second,First");
        Check.Equal(identity,Identity());
        // 偏好栏落库、可清除，写失败整笔回滚；重新登录后仍在。
        Sql("CREATE TRIGGER deny_favorite BEFORE INSERT ON native_character_order BEGIN SELECT RAISE(ABORT,'deny'); END;");
        var favorite=new LocalCharacterOrderCommand(20,false,false,false,1,true,2);
        Check.Equal(LocalCharacterOrderStatus.PersistenceFailure,(await Order(favorite)).Result);
        Check.Equal("0",Sql("SELECT count(*) FROM native_character_order"));
        Sql("DROP TRIGGER deny_favorite");
        Check.Equal(LocalCharacterOrderStatus.Changed,(await Order(favorite with {Sequence=21})).Result);
        Check.Equal(LocalCharacterOrderStatus.Changed,(await Order(new(22,false,false,false,2,true,4))).Result);
        Check.Equal("Second2,First4",Sql("SELECT group_concat(name||fixed_slot) FROM (SELECT c.name,o.fixed_slot FROM native_character_order o JOIN character c ON c.id=o.character_id ORDER BY o.fixed_slot)"));
        Check.Equal(LocalCharacterOrderStatus.Changed,(await Order(new(23,false,false,true,4,false,1))).Result);
        CheckOrder("Third,Second,First");
        Check.Equal("Second2",Sql("SELECT group_concat(c.name||o.fixed_slot) FROM native_character_order o JOIN character c ON c.id=o.character_id"));
        var selected=await Entry(new LocalSelectCommand(0));
        Check.Equal("Third",selected.State.Selected!.Name);
        Check.Equal(LocalCharacterOrderStatus.Rejected,(await Order(move)).Result);
        await store.ReleaseOwnerAsync(changed.Account.OwnerGuid,default);
        var reopened=SqliteStateStore.OpenPlayers(path,root);
        await reopened.InitializeLocalEntryAsync(default);
        using var login=await reopened.PrepareLoginAsync(Guid.NewGuid(),default);login.Commit();
        Check.Equal("Third,Second,First",string.Join(",",login.Proposed.Characters.Select(c=>c.Name)));
        Check.Equal("0,2,0",string.Join(",",login.Proposed.Characters.Select(c=>c.FavoriteSlot)));
        Check.Equal(identity,Identity());
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("character-order");
        using(var list=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Phase=LocalEntryPhase.CharacterList,Selected=null},false,default))
        {list.Commit();f.Account=list.Proposed;}
        foreach(string name in new[]{"Second","Third"})
            using(var create=await f.Store.PrepareCreateAsync(f.Account,name,new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
            {create.Commit();f.Account=create.Proposed;}
        var ids=f.Account.Characters.Select(c=>c.Id).ToArray();Check.Equal(3,ids.Length);
        var rotated=ImmutableArray.Create(ids[2],ids[0],ids[1]);
        using(var rollback=await f.Store.PrepareCharacterOrderAsync(f.Account,Only(rotated),default)){}
        Check.True((await f.Store.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Characters.Select(c=>c.Id).SequenceEqual(ids));
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var bad=await f.Store.PrepareCharacterOrderAsync(f.Account,Only([ids[0],ids[0],ids[1]]),default);});
        using(var writer=await f.Store.PrepareCharacterOrderAsync(f.Account,Only(rotated),default)){writer.Commit();f.Account=writer.Proposed;}
        Check.True(f.Account.Characters.Select(c=>c.Id).SequenceEqual(rotated));
        await f.Store.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
        using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();f.Account=login.Proposed;}
        Check.True(f.Account.Characters.Select(c=>c.Id).SequenceEqual(rotated));
        Check.True(f.Account.Characters.Select(c=>c.StorageSlot).SequenceEqual(f.Account.Characters.Select(c=>c.StorageSlot).Order()));
    }
}
