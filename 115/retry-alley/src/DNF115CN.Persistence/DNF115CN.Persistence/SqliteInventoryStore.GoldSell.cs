using System;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;

public enum GoldSellDebitStatus { Applied, Replayed, InsufficientGold, InvalidOwner, Conflict }

public sealed partial class SqliteInventoryStore
{
	public void EnsureGoldSellSchema()
	{
		using var connection = factory.Open();
		using var command = connection.CreateCommand();
		command.CommandText = """
			CREATE TABLE IF NOT EXISTS gold_sell_receipt(
			operation_id TEXT PRIMARY KEY, account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,
			gold INTEGER NOT NULL,price INTEGER NOT NULL,status INTEGER NOT NULL CHECK(status IN (0,2,3)));
			""";
		command.ExecuteNonQuery();
	}

    // The receipt and conditional subtraction commit in the SAME main-database transaction.
    // Replays inspect the original receipt BEFORE current ownership, so a later ownership
    // change cannot turn a committed debit into a misleading unfunded rejection.
    public GoldSellDebitStatus DebitGoldSellOnce(long account,long character,string operation,long gold,long price)
    {
        if(account<=0||character<=0||string.IsNullOrWhiteSpace(operation)||operation.Length>128||gold<1||gold>uint.MaxValue||price<1||price>int.MaxValue)
            return GoldSellDebitStatus.Conflict;
        using var c=factory.Open();using var t=c.BeginTransaction(deferred:false);using var q=c.CreateCommand();q.Transaction=t;
        q.CommandText="""
          CREATE TABLE IF NOT EXISTS gold_sell_receipt(
          operation_id TEXT PRIMARY KEY, account_id INTEGER NOT NULL,character_id INTEGER NOT NULL,
          gold INTEGER NOT NULL,price INTEGER NOT NULL,status INTEGER NOT NULL CHECK(status IN (0,2,3)));
          """;
        q.ExecuteNonQuery();
        q.Parameters.AddWithValue("$op",operation);q.CommandText="SELECT account_id,character_id,gold,price,status FROM gold_sell_receipt WHERE operation_id=$op";
        using(var rd=q.ExecuteReader())
        {
            if(rd.Read())
            {
                if(rd.GetInt64(0)!=account||rd.GetInt64(1)!=character||rd.GetInt64(2)!=gold||rd.GetInt64(3)!=price)return GoldSellDebitStatus.Conflict;
                return rd.GetInt32(4)==0?GoldSellDebitStatus.Replayed:(GoldSellDebitStatus)rd.GetInt32(4);
            }
        }
        q.Parameters.AddWithValue("$account",account);q.Parameters.AddWithValue("$character",character);q.Parameters.AddWithValue("$gold",gold);q.Parameters.AddWithValue("$price",price);
        q.CommandText="SELECT EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
        var status=Convert.ToInt32(q.ExecuteScalar())==1?GoldSellDebitStatus.InsufficientGold:GoldSellDebitStatus.InvalidOwner;
        if(status!=GoldSellDebitStatus.InvalidOwner)
        {
            q.CommandText="UPDATE character_wallet SET gold=gold-$gold WHERE character_id=$character AND gold>=$gold AND EXISTS(SELECT 1 FROM character WHERE character_id=$character AND account_id=$account)";
            if(q.ExecuteNonQuery()==1)status=GoldSellDebitStatus.Applied;
        }
        q.CommandText="INSERT INTO gold_sell_receipt(operation_id,account_id,character_id,gold,price,status) VALUES($op,$account,$character,$gold,$price,$status)";
        q.Parameters.AddWithValue("$status",(int)status);q.ExecuteNonQuery();t.Commit();return status;
    }
}
