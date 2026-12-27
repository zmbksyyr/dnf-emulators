using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

public sealed partial class SqliteStateStore
{
    public Task<ImmutableArray<LocalAbaddonHistory>> ReadAbaddonHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>ReadAccountHistoryAsync(expected,token,valleyView:false);

    public Task<ImmutableArray<LocalAbaddonHistory>> ReadValleyViewHistoryAsync(LocalAccountSnapshot expected,CancellationToken token)
        =>ReadAccountHistoryAsync(expected,token,valleyView:true);

    private async Task<ImmutableArray<LocalAbaddonHistory>> ReadAccountHistoryAsync(LocalAccountSnapshot expected,CancellationToken token,bool valleyView)
    {
        try
        {
            using var db=await OpenLocal(token,readOnly:true);using var transaction=db.BeginTransaction(deferred:true);
            var current=await ReadLocalSnapshot(db,transaction,token);FenceAssets(current,expected);
            var result=ImmutableArray.CreateBuilder<LocalAbaddonHistory>(current.Characters.Length);
            using var query=db.StoreCommand();query.Transaction=transaction;
            // Each branch is a bounded primary-key range. Do not inflate unrelated
            // claims, equipment or pickup histories of every character on this account.
            string[] prefixes=valleyView?["valley-","grief-"]:["abaddon-","dungeon-death:","grief-",LocalDarkDimension.Prefix,
                "grave-","valley-","siroco-attempt:","dungeon-settlement:",LocalCountedDungeon.Prefix];
            query.CommandText=string.Join(" UNION ALL ",prefixes.Select((_,i)=>
                $"SELECT receipt_key,CAST(receipt_json AS BLOB) FROM local_receipt_entries WHERE character_id=$id AND receipt_key GLOB $p{i}"));
            for(int i=0;i<prefixes.Length;i++)query.Parameters.AddWithValue("$p"+i,prefixes[i]+"*");
            var id=query.Parameters.Add("$id",SqliteType.Integer);
            foreach(var character in current.Characters)
            {
                id.Value=character.Id;
                var history=new LocalAbaddonHistory(character.Id,character.Name,ReadEntries(query,token));
                if(valleyView&&character.Id==current.Selected!.Id)
                {
                    var keys=LocalValleyView.DeathKeys(history).Distinct(StringComparer.Ordinal).ToArray();
                    if(keys.Length>0)
                    {
                        // Read only the referenced proofs, on the same account snapshot.
                        using var proofs=db.StoreCommand();proofs.Transaction=transaction;
                        proofs.CommandText="""
                            SELECT receipt_key,CAST(receipt_json AS BLOB) FROM local_receipt_entries
                            WHERE character_id=$id AND receipt_key IN (SELECT value FROM json_each($keys))
                            """;
                        proofs.Parameters.AddWithValue("$id",character.Id);
                        proofs.Parameters.AddWithValue("$keys",JsonSerializer.Serialize(keys));
                        history=history with {Receipts=history.Receipts.AddRange(ReadEntries(proofs,token))};
                    }
                }
                result.Add(history);
            }
            token.ThrowIfCancellationRequested();transaction.CommitWrite();return result.MoveToImmutable();
        }
        catch(SqliteException error){throw new LocalEntryPersistenceException("AbaddonHistory",error);}
    }
}
