using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalCharacterOrderStore
{
    // 只重排账号现有的 storage_slot 集合：第 i 个角色拿到第 i 小的原槽号。
    // UNIQUE(account,storage_slot) 下逐个移动，环形互换借一个空槽中转。
    public async ValueTask<IPreparedLocalEntryWrite> PrepareCharacterOrderAsync(LocalAccountSnapshot expected,
        LocalCharacterOrderPlan plan,CancellationToken token)
    {
        var order=plan.Order;
        SqliteConnection? db=null;SqliteTransaction? transaction=null;
        try
        {
            db=await OpenLocal(token);transaction=await db.BeginWriteAsync(token);BeginPlayersWrite(db,transaction);
            var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(!LocalEntryRules.CanManageRoster(current)||current.Selected is not null)throw new LocalEntryLeaseException();
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            if(order.Length!=current.Characters.Length||!order.Order().SequenceEqual(current.Characters.Select(c=>c.Id).Order()))
                throw new InvalidDataException("Character order does not match the account roster");
            var slots=current.Characters.Select(c=>(int)c.StorageSlot).Order().ToArray();
            var desired=order.Zip(slots).ToDictionary(pair=>(long)pair.First,pair=>pair.Second);
            var position=current.Characters.ToDictionary(c=>(long)c.Id,c=>(int)c.StorageSlot);
            foreach(var (id,from,slot,final) in CharacterSlotMoves.Plan(position,desired,LocalCharacterSlots.MaximumCapacity))
            {
                using var update=db.StoreCommand();update.Transaction=transaction;
                update.CommandText=$"""
                    UPDATE local_entry_characters SET storage_slot=$slot{(final?",revision=revision+1":"")}
                    WHERE account=$account AND id=$id AND storage_slot=$from
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch AND phase=$phase AND selected_id IS NULL);
                    """;
                BindAccount(update);LocalExpected(update,current);
                update.Parameters.AddWithValue("$from",from);
                update.Parameters.AddWithValue("$slot",slot);update.Parameters.AddWithValue("$id",id);
                if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            }
            WriteFavorites(db,transaction,current,plan.Favorites,id=>desired[id]);
            var next=await ReadLocalSnapshot(db,transaction,token);
            var planned=current.Characters.OrderBy(c=>desired[c.Id]).Select(c=>(c.StorageSlot==desired[c.Id]?c:
                c with {StorageSlot=checked((byte)desired[c.Id]),Revision=c.Revision+1})
                with {FavoriteSlot=plan.Favorites.GetValueOrDefault(c.Id)}).ToImmutableArray();
            if(!LocalAssetsRules.SameAccountFacts(current with {Characters=planned},next))
                throw new InvalidDataException("Character order durable readback differs from its exact plan");
            token.ThrowIfCancellationRequested();FlushPlayers(db,transaction,token);return new LocalWrite(db,transaction,next);
        }
        catch(Exception ex)
        {
            try{transaction?.Dispose();}finally{db?.Dispose();}
            if(ex is SqliteException)throw new LocalEntryPersistenceException("Prepare",ex);
            throw;
        }
    }
    // 只有偏好角色在 native_character_order 占一行；没有偏好时整账号无行。
    private static void WriteFavorites(SqliteConnection db,SqliteTransaction tx,LocalAccountSnapshot current,
        ImmutableDictionary<ushort,byte> favorites,Func<ushort,int> slot)
    {
        if(current.Characters.All(c=>c.FavoriteSlot==0)&&favorites.IsEmpty)return;
        if(db is not NativeStorageSql.PlayersConnection)throw new InvalidDataException("Favorite slots require the players database");
        var sql=new NativeSaveExport.Database(db,tx);
        foreach(var c in current.Characters)
            sql.Execute("DELETE FROM native_character_order WHERE character_id=(SELECT native_id FROM s9a1_roster WHERE local_id=@p0)",(long)c.Id);
        foreach(var (id,favorite) in favorites)
            sql.Execute("""
                INSERT INTO native_character_order(character_id,display_order,fixed_slot)
                SELECT native_id,@p1,@p2 FROM s9a1_roster WHERE local_id=@p0
                """,(long)id,(long)slot(id),(long)favorite);
    }
}

// 两张表的唯一约束均即时生效，每个置换环只借用一个该账号未占用的合法槽位。
internal static class CharacterSlotMoves
{
    internal static IEnumerable<(long Id,int From,int To,bool Final)> Plan(Dictionary<long,int> position,
        Dictionary<long,int> desired,int limit)
    {
        if(!desired.Keys.Select(id=>position[id]).Order().SequenceEqual(desired.Values.Order()))
            throw new InvalidDataException("Character order must permute existing slots");
        var pending=desired.Keys.Where(id=>position[id]!=desired[id]).ToList();
        var occupied=position.Values.ToHashSet();
        while(pending.Count!=0)
        {
            int ready=pending.FindIndex(id=>!occupied.Contains(desired[id]));
            long id=pending[Math.Max(0,ready)];
            int slot=ready>=0?desired[id]:Enumerable.Range(0,limit).FirstOrDefault(s=>!occupied.Contains(s),-1);
            if(slot<0)throw new InvalidDataException("No free storage slot is available for reordering");
            yield return(id,position[id],slot,ready>=0);
            occupied.Remove(position[id]);occupied.Add(slot);position[id]=slot;
            if(ready>=0)pending.RemoveAt(ready);
        }
    }
}
