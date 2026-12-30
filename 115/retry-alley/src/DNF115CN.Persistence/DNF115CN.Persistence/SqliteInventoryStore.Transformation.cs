#nullable enable
using System;
using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed partial class SqliteInventoryStore
{
    // [SERVER_POLICY V5-EV-CHOICE] At most one undecided paid draw per character.
    // A decision has the same immutable suffix, regardless of accept/keep.  Both
    // receipts are written by the ordinary enhancement transaction, not from UI.
    public sealed record SelectionReceipt(string Key,byte[] Result);
    private static SelectionReceipt? PendingTransformation(SqliteConnection db,SqliteTransaction tx,long account,long character)
    {
        using var query=db.CreateCommand();query.Transaction=tx;
        query.CommandText="""
            SELECT a.operation_key,a.response FROM character_item_use a
            WHERE a.character_id=$character AND a.operation_key GLOB 'ev-option:*'
              AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)
              AND NOT EXISTS(SELECT 1 FROM character_item_use d
                    WHERE d.character_id=a.character_id AND d.operation_key='ev-decide:'||substr(a.operation_key,11))
            ORDER BY a.operation_key LIMIT 2
            """;
        query.Parameters.AddWithValue("$character",character);query.Parameters.AddWithValue("$account",account);
        using var r=query.ExecuteReader();if(!r.Read())return null;
        var found=new SelectionReceipt(r.GetString(0),(byte[])r[1]);
        if(r.Read() || found.Result.Length is 0 or >65536)throw new InvalidDataException("Ambiguous pending equipment selection");
        return found;
    }
    public SelectionReceipt? PendingTransformation(long account,long character)
    {
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:true);
        var pending=PendingTransformation(db,tx,account,character);tx.Commit();return pending;
    }
    // Called inside the existing commitDomain after insertion but before COMMIT.
    // Any different unresolved draw or mismatched receipt rolls back the debit,
    // the craft revision and the inventory result as a single unit.
    public static bool CheckTransformation(SqliteConnection db,SqliteTransaction tx,long account,long character,
        SelectionReceipt wanted,bool deciding)
    {
        if(!wanted.Key.StartsWith("ev-option:",StringComparison.Ordinal) || wanted.Key.Length<=10 || wanted.Result.Length is 0 or >65536)return false;
        var current=PendingTransformation(db,tx,account,character);
        if(!deciding)return current!=null && current.Key==wanted.Key && current.Result.AsSpan().SequenceEqual(wanted.Result);
        if(current!=null)return false;
        using var query=db.CreateCommand();query.Transaction=tx;
        query.CommandText="""
            SELECT a.response FROM character_item_use a JOIN character_item_use d
            ON a.character_id=d.character_id AND d.operation_key=$key
            JOIN character c ON c.character_id=a.character_id AND c.account_id=$account
            WHERE a.character_id=$character AND a.operation_key=$offer
            """;
        query.Parameters.AddWithValue("$character",character);query.Parameters.AddWithValue("$account",account);
        query.Parameters.AddWithValue("$offer",wanted.Key);query.Parameters.AddWithValue("$key","ev-decide:"+wanted.Key[10..]);
        return query.ExecuteScalar() is byte[] saved && saved.AsSpan().SequenceEqual(wanted.Result);
    }
    // A paid item can be sold or changed before a reconnect. A no-bonus keep
    // then has no inventory mutation. Never fabricate a replacement item just
    // to satisfy the generic transaction's real-work precondition.
    public bool CloseTransformationWithoutGrant(long account,long character,SelectionReceipt offer,byte[] identity,byte[] response,Action current)
    {
        if(!offer.Key.StartsWith("ev-option:",StringComparison.Ordinal) || offer.Key.Length is <=10 or >128 ||
           identity.Length is 0 or >65536 || response.Length is 0 or >65536)return false;
        using var db=factory.Open();using var tx=db.BeginTransaction(deferred:false);current();
        var seen=PendingTransformation(db,tx,account,character);
        if(seen==null || seen.Key!=offer.Key || !seen.Result.AsSpan().SequenceEqual(offer.Result))return false;
        using var q=db.CreateCommand();q.Transaction=tx;
        q.CommandText="INSERT INTO character_item_use(character_id,operation_key,request_hash,response) VALUES($role,$key,$hash,$result)";
        q.Parameters.AddWithValue("$role",character);q.Parameters.AddWithValue("$key","ev-decide:"+offer.Key[10..]);
        q.Parameters.AddWithValue("$hash",System.Security.Cryptography.SHA256.HashData(identity));q.Parameters.AddWithValue("$result",response);
        if(q.ExecuteNonQuery()!=1 || !CheckTransformation(db,tx,account,character,offer,true))return false;
        current();tx.Commit();return true;
    }
}
