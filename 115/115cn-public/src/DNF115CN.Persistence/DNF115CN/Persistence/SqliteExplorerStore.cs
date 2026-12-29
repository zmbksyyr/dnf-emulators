using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
namespace DNF115CN.Persistence;
public sealed class SqliteExplorerStore(SqliteConnectionFactory factory)
{
	public IReadOnlyList<long> RegisteredCharacters(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.character_id FROM account_explorer_character r JOIN character c USING(character_id)\nWHERE r.account_id=$a AND c.account_id=$a AND c.job=r.job AND c.growth=r.growth\nORDER BY r.job,r.growth";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		List<long> list = new List<long>();
		while (sqliteDataReader.Read())
		{
			list.Add(sqliteDataReader.GetInt64(0));
		}
		return list;
	}
	public bool RegisterCharacter(long account, long character, byte job, byte growth, byte minimumAwakening)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$j", job);
		sqliteCommand.Parameters.AddWithValue("$g", growth);
		sqliteCommand.Parameters.AddWithValue("$w", minimumAwakening);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c AND job=$j AND growth=$g AND awakening>=$w";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return false;
		}
		sqliteCommand.CommandText = "DELETE FROM account_explorer_character WHERE account_id=$a AND character_id=$c AND (job<>$j OR growth<>$g)";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "INSERT INTO account_explorer_character(account_id,job,growth,character_id)\nSELECT account_id,job,growth,character_id FROM character\nWHERE account_id=$a AND character_id=$c AND job=$j AND growth=$g AND awakening>=$w\nON CONFLICT(account_id,job,growth) DO UPDATE SET character_id=excluded.character_id";
		if (sqliteCommand.ExecuteNonQuery() != 1)
		{
			return false;
		}
		sqliteTransaction.Commit();
		return true;
	}
	public bool RemoveCharacter(long account, byte job, byte growth)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "DELETE FROM account_explorer_character WHERE account_id=$a AND job=$j AND growth=$g";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$j", job);
		sqliteCommand.Parameters.AddWithValue("$g", growth);
		sqliteCommand.ExecuteNonQuery();
		return true;
	}
	public ExplorerCollectionReceipt? FindBookRegistration(long account, string operation)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction tx = sqliteConnection.BeginTransaction();
		return ReadBookReceipt(sqliteConnection, tx, account, operation);
	}
	private static ExplorerCollectionReceipt? ReadBookReceipt(SqliteConnection db, SqliteTransaction tx, long account, string operation)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "SELECT character_id,book,slot,item FROM account_explorer_collection_receipt WHERE account_id=$a AND operation=$o";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$o", operation);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		return sqliteDataReader.Read() ? checked(new ExplorerCollectionReceipt(sqliteDataReader.GetInt64(0), (uint)sqliteDataReader.GetInt64(1), (short)sqliteDataReader.GetInt32(2), (uint)sqliteDataReader.GetInt64(3))) : null;
	}
	private static void SaveBookReceipt(SqliteConnection db, SqliteTransaction tx, long account, long character, uint book, short slot, uint item, string? operation)
	{
		if (operation == null)
		{
			return;
		}
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.CommandText = "INSERT INTO account_explorer_collection_receipt(account_id,operation,character_id,book,slot,item) VALUES($a,$o,$c,$b,$s,$i)";
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$o", operation);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$b", book);
		sqliteCommand.Parameters.AddWithValue("$s", slot);
		sqliteCommand.Parameters.AddWithValue("$i", item);
		sqliteCommand.ExecuteNonQuery();
	}
	public ExplorerBookState Book(long account, uint book)
	{
		if (book > 1)
		{
			throw new ArgumentOutOfRangeException("book");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction tx = sqliteConnection.BeginTransaction();
		return ReadBook(sqliteConnection, tx, account, book);
	}
	private static ExplorerBookState ReadBook(SqliteConnection db, SqliteTransaction tx, long account, uint book)
	{
		checked
		{
			using SqliteCommand sqliteCommand = db.CreateCommand();
			sqliteCommand.Transaction = tx;
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$b", book);
			sqliteCommand.CommandText = "SELECT item FROM account_explorer_collection_item WHERE account_id=$a AND book=$b ORDER BY item";
			List<uint> list = new List<uint>();
			List<uint> list2 = new List<uint>();
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader.Read())
				{
					list.Add((uint)sqliteDataReader.GetInt64(0));
				}
			}
			sqliteCommand.CommandText = "SELECT group_id FROM account_explorer_collection_group WHERE account_id=$a AND book=$b ORDER BY group_id";
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					list2.Add((uint)sqliteDataReader2.GetInt64(0));
				}
			}
			return new ExplorerBookState(list, list2);
		}
	}
	public ExplorerRegistrationStatus RegisterBook(long account, long character, uint book, InventoryItemRecord expected, uint canonical, bool consume, uint count, IReadOnlyList<ExplorerCollectionPlan> plans, long now, string? operation = null)
	{
		if (book > 1 || canonical == 0 || count == 0 || expected.Address.Space != 0 || expected.State.Length != 212 || !plans.Any((ExplorerCollectionPlan p) => p.Items.Contains(canonical)))
		{
			return ExplorerRegistrationStatus.Invalid;
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return ExplorerRegistrationStatus.Invalid;
		}
		if (operation != null)
		{
			ExplorerCollectionReceipt explorerCollectionReceipt = ReadBookReceipt(sqliteConnection, sqliteTransaction, account, operation);
			if ((object)explorerCollectionReceipt != null)
			{
				return (explorerCollectionReceipt == new ExplorerCollectionReceipt(character, book, expected.Address.Slot, canonical)) ? ExplorerRegistrationStatus.AlreadyRegistered : ExplorerRegistrationStatus.Invalid;
			}
		}
		ExplorerBookState previous = ReadBook(sqliteConnection, sqliteTransaction, account, book);
		if (previous.Items.Contains(canonical))
		{
			SaveBookReceipt(sqliteConnection, sqliteTransaction, account, character, book, expected.Address.Slot, canonical, operation);
			sqliteTransaction.Commit();
			return ExplorerRegistrationStatus.AlreadyRegistered;
		}
		HashSet<uint> owned = previous.Items.Append(canonical).ToHashSet();
		ExplorerCollectionPlan[] array = plans.Where((ExplorerCollectionPlan p) => !previous.Groups.Contains(p.Group) && Enumerable.Count(p.Items, owned.Contains) >= p.Required).ToArray();
		if (array.Any((ExplorerCollectionPlan p) => !p.Supported))
		{
			return ExplorerRegistrationStatus.UnsupportedReward;
		}
		sqliteCommand.Parameters.AddWithValue("$id", expected.Instance);
		sqliteCommand.Parameters.AddWithValue("$i", expected.Item);
		sqliteCommand.Parameters.AddWithValue("$s", expected.Address.Space);
		sqliteCommand.Parameters.AddWithValue("$slot", expected.Address.Slot);
		sqliteCommand.Parameters.AddWithValue("$state", expected.State);
		sqliteCommand.Parameters.AddWithValue("$sock", expected.Sockets);
		sqliteCommand.Parameters.AddWithValue("$aux", expected.Auxiliary);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$c AND instance_id=$id AND item_id=$i AND space=$s AND slot=$slot AND state=$state AND sockets=$sock AND auxiliary=$aux";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return ExplorerRegistrationStatus.Invalid;
		}
		if (consume)
		{
			if (count == 1)
			{
				sqliteCommand.CommandText = "DELETE FROM character_item WHERE character_id=$c AND instance_id=$id AND item_id=$i AND space=$s AND slot=$slot AND state=$state AND sockets=$sock AND auxiliary=$aux";
			}
			else
			{
				if (BinaryPrimitives.ReadUInt32LittleEndian(expected.State.AsSpan(6)) != count)
				{
					return ExplorerRegistrationStatus.Invalid;
				}
				byte[] array2 = expected.State.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), count - 1);
				sqliteCommand.Parameters.AddWithValue("$after", array2);
				sqliteCommand.CommandText = "UPDATE character_item SET state=$after WHERE character_id=$c AND instance_id=$id AND item_id=$i AND space=$s AND slot=$slot AND state=$state AND sockets=$sock AND auxiliary=$aux";
			}
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return ExplorerRegistrationStatus.Invalid;
			}
		}
		sqliteCommand.Parameters.AddWithValue("$book", book);
		sqliteCommand.Parameters.AddWithValue("$canonical", canonical);
		sqliteCommand.CommandText = "INSERT INTO account_explorer_collection_item(account_id,book,item) VALUES($a,$book,$canonical)";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.Parameters.AddWithValue("$group", 0);
		ExplorerCollectionPlan[] array3 = array;
		foreach (ExplorerCollectionPlan explorerCollectionPlan in array3)
		{
			if (explorerCollectionPlan.Rewards.Count > 0)
			{
				byte[] array4 = SHA256.HashData(Encoding.UTF8.GetBytes($"115cn:explorer-book:{account}:{book}:{explorerCollectionPlan.Group}"));
				if (!SqliteInventoryStore.QueueMail(sqliteConnection, sqliteTransaction, account, character, new Guid(array4.AsSpan(0, 16)), "冒险团", explorerCollectionPlan.Rewards, now, checked(now + 2592000)))
				{
					return ExplorerRegistrationStatus.Invalid;
				}
			}
			sqliteCommand.Parameters["$group"].Value = explorerCollectionPlan.Group;
			sqliteCommand.CommandText = "INSERT INTO account_explorer_collection_group(account_id,book,group_id) VALUES($a,$book,$group)";
			sqliteCommand.ExecuteNonQuery();
		}
		SaveBookReceipt(sqliteConnection, sqliteTransaction, account, character, book, expected.Address.Slot, canonical, operation);
		sqliteTransaction.Commit();
		return ExplorerRegistrationStatus.Applied;
	}
    public (byte[] Name, long Experience, string CreatedAt)? VisibleOverview(long account, long character)
    {
        using var db = factory.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(e.name, X''), COALESCE((SELECT SUM(experience) FROM account_explorer_contribution WHERE account_id=a.account_id),0), a.created_at
            FROM account a
            JOIN character c USING(account_id)
            LEFT JOIN account_explorer e USING(account_id)
            WHERE a.account_id=$a AND c.character_id=$c
            """;
        command.Parameters.AddWithValue("$a", account);
        command.Parameters.AddWithValue("$c", character);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ((byte[])reader[0], reader.GetInt64(1), reader.GetString(2)) : null;
    }
	public long? ContributedExperience(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.CommandText = "SELECT (SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$a) FROM account WHERE account_id=$a";
		return (sqliteCommand.ExecuteScalar() is long value) ? new long?(value) : ((long?)null);
	}
	public ExplorerPurchaseStatus? FindPurchase(long account, long character, string operation, byte shop, uint item, uint quantity)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.Parameters.AddWithValue("$op", operation);
		sqliteCommand.CommandText = "SELECT r.character_id,r.shop,r.item,r.quantity FROM account_explorer_receipt r\nWHERE r.account_id=$a AND r.operation=$op AND EXISTS(SELECT 1 FROM character WHERE character_id=$c AND account_id=$a)";
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		return (sqliteDataReader.GetInt64(0) == character && sqliteDataReader.GetInt32(1) == shop && sqliteDataReader.GetInt64(2) == item && sqliteDataReader.GetInt64(3) == quantity) ? ExplorerPurchaseStatus.Replayed : ExplorerPurchaseStatus.Invalid;
	}
	public byte[]? ReadName(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.CommandText = "SELECT name FROM account_explorer WHERE account_id=$a";
		object? value = sqliteCommand.ExecuteScalar();
		return (value is byte[] bytes && bytes.Length != 0) ? bytes : null;
	}

	public ExplorerAccountState? Read(long account, IReadOnlyList<ExplorerCurrencyRule> rules, string period)
	{
		ValidateRules(rules, period);
		checked
		{
			using SqliteConnection sqliteConnection = factory.Open();
			using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
			if (!Exists(sqliteConnection, sqliteTransaction, account))
			{
				return null;
			}
			Sync(sqliteConnection, sqliteTransaction, account, rules, period);
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.Transaction = sqliteTransaction;
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.CommandText = "SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$a";
			long experience = Convert.ToInt64(sqliteCommand.ExecuteScalar());
			sqliteCommand.CommandText = "SELECT a.created_at,e.name FROM account a JOIN account_explorer e USING(account_id) WHERE account_id=$a";
			string createdAt;
			byte[] name;
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				sqliteDataReader.Read();
				createdAt = sqliteDataReader.GetString(0);
				name = (byte[])sqliteDataReader[1];
			}
			sqliteCommand.CommandText = "SELECT shop,points,remainder FROM account_explorer_wallet WHERE account_id=$a ORDER BY shop";
			List<ExplorerWallet> list = new List<ExplorerWallet>();
			using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader2.Read())
				{
					list.Add(new ExplorerWallet(unchecked((byte)sqliteDataReader2.GetInt32(0)), (uint)sqliteDataReader2.GetInt64(1), (uint)sqliteDataReader2.GetInt64(2)));
				}
			}
			sqliteCommand.Parameters.AddWithValue("$period", period);
			sqliteCommand.CommandText = "SELECT item,SUM(quantity) FROM account_explorer_purchase WHERE account_id=$a AND period=$period GROUP BY item";
			Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
			using (SqliteDataReader sqliteDataReader3 = sqliteCommand.ExecuteReader())
			{
				while (sqliteDataReader3.Read())
				{
					dictionary.Add((uint)sqliteDataReader3.GetInt64(0), (uint)sqliteDataReader3.GetInt64(1));
				}
			}
			sqliteTransaction.Commit();
			return new ExplorerAccountState(experience, createdAt, name, list, dictionary);
		}
	}
	public ExplorerPurchaseStatus Purchase(long account, long character, string operation, ExplorerPurchaseRule offer, uint quantity, IReadOnlyList<ExplorerCurrencyRule> rules, string period, IReadOnlyList<CashShopDelivery> deliveries, IReadOnlyList<InventoryStackUpdate> updates)
	{
		ValidateRules(rules, period);
		InventoryStackUpdates.Validate(updates);
		int length = operation.Length;
		bool flag = ((length < 1 || length > 160) ? true : false);
		if (flag || offer.Item == 0 || offer.Limit == 0 || quantity == 0 || offer.RequiredExperience < 0 || rules.All((ExplorerCurrencyRule r) => r.Shop != offer.Shop) || deliveries.Count > 1024 || deliveries.Count + updates.Count == 0 || deliveries.Select((CashShopDelivery d) => d.Address).Distinct().Count() != deliveries.Count || deliveries.Any((CashShopDelivery d) => d.Item == 0 || d.Address.Slot < 0 || d.State.Length != 212))
		{
			throw new ArgumentException("Invalid explorer purchase");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.Parameters.AddWithValue("$c", character);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$a AND character_id=$c";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return ExplorerPurchaseStatus.Invalid;
		}
		sqliteCommand.Parameters.AddWithValue("$op", operation);
		sqliteCommand.CommandText = "SELECT character_id,shop,item,quantity FROM account_explorer_receipt WHERE account_id=$a AND operation=$op";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				return (sqliteDataReader.GetInt64(0) == character && sqliteDataReader.GetInt32(1) == offer.Shop && sqliteDataReader.GetInt64(2) == offer.Item && sqliteDataReader.GetInt64(3) == quantity) ? ExplorerPurchaseStatus.Replayed : ExplorerPurchaseStatus.Invalid;
			}
		}
		Sync(sqliteConnection, sqliteTransaction, account, rules, period);
		sqliteCommand.CommandText = "SELECT COALESCE(SUM(experience),0) FROM account_explorer_contribution WHERE account_id=$a";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) < offer.RequiredExperience)
		{
			return ExplorerPurchaseStatus.Level;
		}
		sqliteCommand.Parameters.AddWithValue("$s", offer.Shop);
		sqliteCommand.Parameters.AddWithValue("$i", offer.Item);
		sqliteCommand.Parameters.AddWithValue("$p", period);
		sqliteCommand.Parameters.AddWithValue("$q", quantity);
		sqliteCommand.CommandText = "SELECT COALESCE(SUM(quantity),0) FROM account_explorer_purchase WHERE account_id=$a AND item=$i AND period=$p";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) + quantity > offer.Limit)
		{
			return ExplorerPurchaseStatus.Limit;
		}
		checked
		{
			long num = unchecked((long)offer.Price) * unchecked((long)quantity);
			sqliteCommand.Parameters.AddWithValue("$cost", num);
			sqliteCommand.CommandText = "UPDATE account_explorer_wallet SET points=points-$cost WHERE account_id=$a AND shop=$s AND points>=$cost";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return ExplorerPurchaseStatus.Funds;
			}
			if (!InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, updates))
			{
				return ExplorerPurchaseStatus.Inventory;
			}
		}
		for (int num2 = 0; num2 < deliveries.Count; num2++)
		{
			CashShopDelivery cashShopDelivery = deliveries[num2];
			using SqliteCommand sqliteCommand2 = sqliteConnection.CreateCommand();
			sqliteCommand2.Transaction = sqliteTransaction;
			sqliteCommand2.Parameters.AddWithValue("$c", character);
			sqliteCommand2.Parameters.AddWithValue("$space", cashShopDelivery.Address.Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", cashShopDelivery.Address.Slot);
			sqliteCommand2.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$c AND space=$space AND slot=$slot";
			if (Convert.ToInt64(sqliteCommand2.ExecuteScalar()) != 0L)
			{
				return ExplorerPurchaseStatus.Inventory;
			}
			sqliteCommand2.Parameters.AddWithValue("$key", $"explorer:{operation}:{num2}");
			sqliteCommand2.Parameters.AddWithValue("$item", cashShopDelivery.Item);
			sqliteCommand2.Parameters.AddWithValue("$state", cashShopDelivery.State);
			sqliteCommand2.Parameters.AddWithValue("$sockets", cashShopDelivery.Sockets);
			sqliteCommand2.Parameters.AddWithValue("$aux", cashShopDelivery.Auxiliary);
			sqliteCommand2.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary) VALUES($c,$key,$item,$space,$slot,$state,$sockets,$aux)";
			sqliteCommand2.ExecuteNonQuery();
		}
		sqliteCommand.CommandText = "INSERT INTO account_explorer_purchase(account_id,shop,item,period,quantity) VALUES($a,$s,$i,$p,$q)\n    ON CONFLICT(account_id,shop,item,period) DO UPDATE SET quantity=quantity+$q;\nINSERT INTO account_explorer_receipt(account_id,operation,character_id,shop,item,quantity,cost,period) VALUES($a,$op,$c,$s,$i,$q,$cost,$p);";
		sqliteCommand.ExecuteNonQuery();
		SqliteAccountMaterialStore.Normalize(sqliteConnection, sqliteTransaction, account);
		sqliteTransaction.Commit();
		return ExplorerPurchaseStatus.Applied;
	}
	private static bool Exists(SqliteConnection db, SqliteTransaction tx, long account)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.CommandText = "INSERT OR IGNORE INTO account_explorer(account_id) SELECT account_id FROM account WHERE account_id=$a";
		sqliteCommand.ExecuteNonQuery();
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM account_explorer WHERE account_id=$a";
		return Convert.ToInt64(sqliteCommand.ExecuteScalar()) == 1;
	}
	private static void ValidateRules(IReadOnlyList<ExplorerCurrencyRule> rules, string period)
	{
		if (period.Length != 6 || !period.All(char.IsAsciiDigit) || rules.Select((ExplorerCurrencyRule r) => r.Shop).Distinct().Count() != rules.Count || rules.Any((ExplorerCurrencyRule r) => r.Shop > 4 || (r.ExperiencePerPoint != 0 && r.PointsPerStep == 0)))
		{
			throw new ArgumentException("Invalid explorer currency rules/period");
		}
	}
	private static void Sync(SqliteConnection db, SqliteTransaction tx, long account, IReadOnlyList<ExplorerCurrencyRule> rules, string period)
	{
		using SqliteCommand sqliteCommand = db.CreateCommand();
		sqliteCommand.Transaction = tx;
		sqliteCommand.Parameters.AddWithValue("$a", account);
		sqliteCommand.CommandText = "SELECT earned_experience FROM account_explorer WHERE account_id=$a";
		long num = Convert.ToInt64(sqliteCommand.ExecuteScalar());
		foreach (ExplorerCurrencyRule rule in rules)
		{
			long num2 = 0L;
			long num3 = 0L;
			long num4 = 0L;
			string text = period;
			sqliteCommand.Parameters.Clear();
			sqliteCommand.Parameters.AddWithValue("$a", account);
			sqliteCommand.Parameters.AddWithValue("$s", rule.Shop);
			sqliteCommand.CommandText = "SELECT points,remainder,checkpoint,period FROM account_explorer_wallet WHERE account_id=$a AND shop=$s";
			using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
			{
				if (sqliteDataReader.Read())
				{
					num2 = sqliteDataReader.GetInt64(0);
					num3 = sqliteDataReader.GetInt64(1);
					num4 = sqliteDataReader.GetInt64(2);
					text = sqliteDataReader.GetString(3);
				}
			}
			if (text != period && rule.ResetPoints)
			{
				num2 = (num3 = 0L);
				num4 = num;
			}
			if (rule.ExperiencePerPoint != 0 && num > num4)
			{
				long num5;
				checked
				{
					num5 = num - num4 + num3;
					num2 = Math.Min(rule.Maximum, num2 + unchecked(num5 / rule.ExperiencePerPoint) * rule.PointsPerStep);
				}
				num3 = num5 % rule.ExperiencePerPoint;
			}
			sqliteCommand.Parameters.AddWithValue("$p", period);
			sqliteCommand.Parameters.AddWithValue("$points", num2);
			sqliteCommand.Parameters.AddWithValue("$r", num3);
			sqliteCommand.Parameters.AddWithValue("$e", num);
			sqliteCommand.CommandText = "INSERT INTO account_explorer_wallet(account_id,shop,period,points,remainder,checkpoint) VALUES($a,$s,$p,$points,$r,$e)\n    ON CONFLICT(account_id,shop) DO UPDATE SET period=$p,points=$points,remainder=$r,checkpoint=$e";
			sqliteCommand.ExecuteNonQuery();
		}
	}
}
