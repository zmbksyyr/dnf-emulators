using System.Collections.Immutable;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore : ILocalCharacterOrderStore
{
    // 只重排账号现有的 storage_slot 集合：第 i 个角色拿到第 i 小的原槽号。
    // UNIQUE(account,storage_slot) 下逐个移动，环形互换借一个空槽中转。
    public async ValueTask<IPreparedLocalEntryWrite> PrepareCharacterOrderAsync(LocalAccountSnapshot expected,
        ImmutableArray<ushort> order,CancellationToken token)
    {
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
            var next=await ReadLocalSnapshot(db,transaction,token);
            var planned=current.Characters.OrderBy(c=>desired[c.Id]).Select(c=>c.StorageSlot==desired[c.Id]?c:
                c with {StorageSlot=checked((byte)desired[c.Id]),Revision=c.Revision+1}).ToImmutableArray();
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
