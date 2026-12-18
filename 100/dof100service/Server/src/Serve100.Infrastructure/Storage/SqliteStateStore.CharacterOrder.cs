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
            db=await OpenLocal(token);transaction=db.BeginTransaction();BeginPlayersWrite(db,transaction);
            var current=await ReadLocalSnapshot(db,transaction,token);Fence(current,expected);
            if(current.Selected is not null)throw new LocalEntryLeaseException();
            if(!LocalAssetsRules.SameAccountFacts(current with {EmptyRosterProbe=expected.EmptyRosterProbe,LastSceneTransition=expected.LastSceneTransition},expected))
                throw new LocalEntryLeaseException();
            if(order.Length!=current.Characters.Length||!order.Order().SequenceEqual(current.Characters.Select(c=>c.Id).Order()))
                throw new InvalidDataException("Character order does not match the account roster");
            var slots=current.Characters.Select(c=>(int)c.StorageSlot).Order().ToArray();
            var desired=new Dictionary<ushort,int>();for(int i=0;i<order.Length;i++)desired[order[i]]=slots[i];
            var position=current.Characters.ToDictionary(c=>c.Id,c=>(int)c.StorageSlot);
            var pending=position.Where(p=>p.Value!=desired[p.Key]).Select(p=>p.Key).ToList();
            var occupied=position.Values.ToHashSet();
            int spare=Enumerable.Range(0,LocalCharacterSlots.MaximumCapacity).FirstOrDefault(s=>!occupied.Contains(s),-1);
            if(pending.Count!=0&&spare<0)throw new InvalidDataException("No free storage slot is available for reordering");
            async Task Move(ushort id,int slot,bool final)
            {
                using var update=db.StoreCommand();update.Transaction=transaction;
                update.CommandText=$"""
                    UPDATE local_entry_characters SET storage_slot=$slot{(final?",revision=revision+1":"")}
                    WHERE account=$account AND id=$id
                    AND EXISTS(SELECT 1 FROM local_entry_accounts WHERE account=$account AND owner=$owner AND epoch=$epoch AND phase=$phase AND selected_id IS NULL);
                    """;
                BindAccount(update);LocalExpected(update,current);
                update.Parameters.AddWithValue("$slot",slot);update.Parameters.AddWithValue("$id",id);
                if(await update.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
                occupied.Remove(position[id]);occupied.Add(slot);position[id]=slot;
            }
            while(pending.Count!=0)
            {
                int ready=pending.FindIndex(id=>!occupied.Contains(desired[id]));
                if(ready>=0){ushort id=pending[ready];await Move(id,desired[id],true);pending.RemoveAt(ready);continue;}
                // 剩下的都在环里：把第一个挪到空槽，下一轮就能解开。
                int free=Enumerable.Range(0,LocalCharacterSlots.MaximumCapacity).First(s=>!occupied.Contains(s));
                await Move(pending[0],free,false);
            }
            var next=await ReadLocalSnapshot(db,transaction,token);
            if(!next.Characters.Select(c=>c.Id).SequenceEqual(order))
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
