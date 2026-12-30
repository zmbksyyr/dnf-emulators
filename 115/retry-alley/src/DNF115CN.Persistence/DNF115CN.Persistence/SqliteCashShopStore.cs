using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteCashShopStore(SqliteConnectionFactory factory)
{
	public sealed record PurchaseLimitRow(long ScopeCharacter, uint Item, string Window, uint Quantity);

	public IReadOnlyList<PurchaseLimitRow> NpcPurchaseLimits(long account, long character)
	{
		if (account <= 0 || character <= 0)
			throw new ArgumentOutOfRangeException(nameof(character));
		using SqliteConnection connection = factory.Open();
		using SqliteCommand command = connection.CreateCommand();
		command.CommandText = """
			SELECT p.scope_character,p.commodity,p.window_key,p.quantity
			FROM shop_purchase_limit p
			JOIN character c ON c.character_id=$character AND c.account_id=p.account_id
			WHERE p.account_id=$account AND p.scope_character IN (0,$character)
			  AND p.window_key LIKE 'npc:%'
			ORDER BY p.scope_character,p.commodity,p.window_key
			""";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$character", character);
		using SqliteDataReader reader = command.ExecuteReader();
		List<PurchaseLimitRow> rows = new();
		while (reader.Read())
			rows.Add(new PurchaseLimitRow(reader.GetInt64(0), checked((uint)reader.GetInt64(1)),
				reader.GetString(2), checked((uint)reader.GetInt64(3))));
		return rows;
	}

	public long? Balance(long account)
	{
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT COALESCE(c.balance,0) FROM account a LEFT JOIN account_cash c USING(account_id) WHERE a.account_id=$account";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		return (sqliteCommand.ExecuteScalar() is long value) ? new long?(value) : ((long?)null);
	}

	public CashShopResult CreditOnce(long account, string key, int amount)
	{
		ValidateKey(key);
		if (amount <= 0)
		{
			throw new ArgumentOutOfRangeException("amount");
		}
		string fingerprint = Fingerprint(new
		{
			Kind = "credit",
			Amount = amount
		});
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction transaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand command = Command(sqliteConnection, transaction, account, key, fingerprint);
		long? num = ReadBalance(command);
		if (!num.HasValue)
		{
			return new CashShopResult(CashShopStatus.AccountMissing, 0L);
		}
		CashShopResult cashShopResult = Replay(command, fingerprint, num.Value);
		if ((object)cashShopResult != null)
		{
			return cashShopResult;
		}
		if (num > int.MaxValue - amount)
		{
			return new CashShopResult(CashShopStatus.BalanceOverflow, num.Value);
		}
		long balance = num.Value + amount;
		Commit(command, transaction, amount, balance);
		return new CashShopResult(CashShopStatus.Applied, balance);
	}

	/// <summary>Debit cash once without creating an inventory delivery. Existing receipt keys protect replay.</summary>
	public CashShopResult DebitOnce(long account, long character, string key, int amount)
	{
		ValidateKey(key);
		if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
		string fingerprint = Fingerprint(new { Kind = "debit", Character = character, Amount = amount });
		using SqliteConnection connection = factory.Open();
		using SqliteTransaction transaction = connection.BeginTransaction(deferred: false);
		using SqliteCommand command = Command(connection, transaction, account, key, fingerprint);
		command.Parameters.AddWithValue("$character", character);
		command.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
		if (Convert.ToInt64(command.ExecuteScalar()) != 1) return new CashShopResult(CashShopStatus.NotOwned, 0L);
		long? balance = ReadBalance(command);
		if (!balance.HasValue) return new CashShopResult(CashShopStatus.AccountMissing, 0L);
		CashShopResult? replay = Replay(command, fingerprint, balance.Value);
		if (replay is not null) return replay;
		if (balance.Value < amount) return new CashShopResult(CashShopStatus.InsufficientCash, balance.Value);
		long after = balance.Value - amount;
		Commit(command, transaction, -amount, after);
		return new CashShopResult(CashShopStatus.Applied, after);
	}

	// The write lock is already held. Derive the bank from committed monthly purchases;
	// do not create empty rows, rewrite old receipts or project fictitious purchase counts.
	private static int CarriedAllowance(SqliteConnection db, SqliteTransaction tx, long account, uint item, CashPurchaseLimit limit)
	{
		if (limit.Carry is not { } rule) return 0;
		const string prefix = "npc:monthly:";
		if (!limit.AccountWide || limit.LimitCommodity != item || rule.Ceiling <= 0 || rule.Ceiling != limit.Maximum ||
			rule.FirstMonth.Day != 1 || !limit.Window.StartsWith(prefix, StringComparison.Ordinal) ||
			!DateOnly.TryParseExact(limit.Window[prefix.Length..] + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
			throw new InvalidDataException("Invalid account monthly allowance");
		if (month <= rule.FirstMonth) return 0;
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$account", account);
		cmd.CommandText = "SELECT created_at FROM account WHERE account_id=$account";
		if (cmd.ExecuteScalar() is not string date || !DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture,
			DateTimeStyles.AssumeUniversal, out var created)) throw new InvalidDataException("Missing account creation time");
		var openingDay = created.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
		var first = new DateOnly(openingDay.Year, openingDay.Month, 1);
		if (first < rule.FirstMonth) first = rule.FirstMonth;
		if (first >= month) return 0;
		cmd.Parameters.AddWithValue("$item", item);
		cmd.Parameters.AddWithValue("$begin", prefix + first.ToString("yyyy-MM", CultureInfo.InvariantCulture));
		cmd.Parameters.AddWithValue("$end", limit.Window);
		cmd.CommandText = """
			SELECT window_key, quantity FROM shop_purchase_limit
			WHERE account_id=$account AND scope_character=0 AND commodity=$item AND window_key >= $begin AND window_key < $end
			ORDER BY window_key
			""";
		int bank = 0;
		using var rows = cmd.ExecuteReader();
		while (rows.Read())
		{
			string key = rows.GetString(0);
			if (!key.StartsWith(prefix, StringComparison.Ordinal) || !DateOnly.TryParseExact(key[prefix.Length..] + "-01", "yyyy-MM-dd",
				CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) || at < first || at >= month)
				throw new InvalidDataException("Invalid account month ledger");
			// A missing month means no purchases. One full base month saturates this PVF cap.
			if (at > first) bank = rule.Ceiling;
			long used = rows.GetInt64(1);
			if (used < 0) throw new InvalidDataException("Invalid historical purchase quantity");
			bank = (int)Math.Clamp((long)limit.Maximum + bank - used, 0L, (long)rule.Ceiling);
			first = at.AddMonths(1);
		}
		return first < month ? rule.Ceiling : bank;
	}

	public CashShopResult Purchase(long account, long character, string key, uint commodity, int price, IReadOnlyList<CashShopDelivery> delivery, long goldPrice = 0L, IReadOnlyList<InventoryStackUpdate>? stackUpdates = null, byte[]? requestIdentity = null, CashPurchaseLimit? limit = null, IReadOnlyList<PremiumGrant>? premiums = null, long nowSeconds = 0L, InventoryExpansionGrant? expansion = null, CashPurchaseGift? purchaseGift = null, StorageExpansionGrant? storageExpansion = null, PurchaseMaterials? materials = null, CashEquipmentActivation? equipmentActivation = null, IReadOnlyList<DevilContractGrant>? devilContracts = null, ActivityStateGrant? activityState = null, IReadOnlyList<ActivityStateGrant>? activityStates = null, Action? ensureCurrentSelection = null)
	{
		if (stackUpdates == null)
		{
			stackUpdates = Array.Empty<InventoryStackUpdate>();
		}
		if (premiums == null)
		{
			premiums = Array.Empty<PremiumGrant>();
		}
		if (devilContracts == null)
		{
			devilContracts = Array.Empty<DevilContractGrant>();
		}
		if (activityStates == null)
		{
			activityStates = Array.Empty<ActivityStateGrant>();
		}
		SqliteDevilContractStore.Validate(devilContracts, nowSeconds);
		if (devilContracts.Count != 0 && requestIdentity == null)
		{
			throw new ArgumentException("Devil contracts require request identity");
		}
		SqlitePremiumStore.Validate(premiums, nowSeconds);
		ValidateGift(purchaseGift, nowSeconds);
		if ((object)purchaseGift != null && requestIdentity == null)
		{
			throw new ArgumentException("Purchase-count gifts require request identity");
		}
		bool flag = (object)expansion != null;
		if (flag)
		{
			bool flag2 = requestIdentity == null;
			if (!flag2)
			{
				ushort expected = expansion.Expected;
				bool flag3 = ((expected == 0 || expected == 8 || expected == 16) ? true : false);
				flag2 = !flag3;
			}
			flag = flag2 || expansion.Target != expansion.Expected + 8;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid inventory expansion");
		}
		if (premiums.Count != 0 && requestIdentity == null)
		{
			throw new ArgumentException("Premium purchases require request identity");
		}
		if (((object)activityState != null || activityStates.Count != 0) && requestIdentity == null)
		{
			throw new ArgumentException("Activity services require request identity");
		}
		if (activityStates.Any(grant => grant == null || grant.Event < 1 || grant.Event > 65535 || string.IsNullOrWhiteSpace(grant.Edition) || grant.Edition.Length > 128 || grant.Update == null)
			|| activityStates.Select(grant => grant.Event).Distinct().Count() != activityStates.Count
			|| activityState != null && activityStates.Any(grant => grant.Event == activityState.Event))
		{
			throw new ArgumentException("Invalid or duplicate activity state grants");
		}
		flag = (object)storageExpansion != null;
		if (flag)
		{
			bool flag2 = requestIdentity == null;
			if (!flag2)
			{
				byte space = storageExpansion.Space;
				bool flag3 = ((space == 2 || space == 12 || space == 49) ? true : false);
				flag2 = !flag3;
			}
			flag = flag2 || storageExpansion.Target <= storageExpansion.Expected || storageExpansion.Target > 32767;
		}
		if (flag)
		{
			throw new ArgumentException("Invalid storage expansion");
		}
		InventoryStackUpdates.Validate(stackUpdates);
		ValidateMaterials(materials, requestIdentity, stackUpdates);
		ValidateActivation(equipmentActivation, requestIdentity);
		ValidateKey(key);
		flag = commodity == 0 || price < 0;
		if (!flag)
		{
			bool flag2 = ((goldPrice < 0 || goldPrice > uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (flag || delivery.Count > 1024 || (delivery.Count + stackUpdates.Count + premiums.Count + devilContracts.Count == 0 && (object)expansion == null && (object)storageExpansion == null && (object)equipmentActivation == null && (object)activityState == null && activityStates.Count == 0) || delivery.Any(delegate(CashShopDelivery i)
		{
			uint item = i.Item;
			bool flag4 = ((item == 0 || item == uint.MaxValue) ? true : false);
			return flag4 || i.Address.Slot < 0 || i.State.Length != 212 || i.Sockets.Length > 65536 || i.Auxiliary.Length > 65536;
		}) || delivery.Select((CashShopDelivery i) => i.Address).Distinct().Count() != delivery.Count)
		{
			throw new ArgumentException("Invalid resolved purchase");
		}
		if (requestIdentity != null)
		{
			int num = requestIdentity.Length;
			if (num > 65536 || num == 0)
			{
				flag = true;
				goto IL_0290;
			}
		}
		flag = false;
		goto IL_0290;
		IL_0290:
		if (flag)
		{
			throw new ArgumentException("Invalid checkout request identity");
		}
		if ((object)limit != null && (requestIdentity == null || limit.Maximum <= 0 || limit.Quantity == 0 || string.IsNullOrWhiteSpace(limit.Window) || limit.Window.Length > 128))
		{
			throw new ArgumentException("Invalid checkout limit");
		}
		string fingerprint = ((requestIdentity != null) ? RequestFingerprint(character, requestIdentity) : ((stackUpdates.Count == 0) ? Fingerprint(new
		{
			Kind = "purchase",
			Character = character,
			Commodity = commodity,
			Price = price,
			GoldPrice = goldPrice,
			Delivery = delivery
		}) : Fingerprint(new
		{
			Kind = "purchase",
			Character = character,
			Commodity = commodity,
			Price = price,
			GoldPrice = goldPrice,
			Delivery = delivery,
			StackUpdates = stackUpdates
		})));
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
        ensureCurrentSelection?.Invoke();
		using SqliteCommand sqliteCommand = Command(sqliteConnection, sqliteTransaction, account, key, fingerprint);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return new CashShopResult(CashShopStatus.NotOwned, 0L);
		}
		long value = ReadBalance(sqliteCommand).Value;
		CashShopResult cashShopResult = Replay(sqliteCommand, fingerprint, value);
		if ((object)cashShopResult != null)
		{
			return cashShopResult;
		}
		if (value < price)
		{
			return new CashShopResult(CashShopStatus.InsufficientCash, value);
		}
		if ((object)storageExpansion != null)
		{
			sqliteCommand.Parameters.AddWithValue("$cargoSpace", storageExpansion.Space);
			sqliteCommand.Parameters.AddWithValue("$cargoCapacity", storageExpansion.Target);
			sqliteCommand.CommandText = ((storageExpansion.Space == 12) ? "SELECT COALESCE((SELECT capacity FROM account_storage WHERE account_id=$account),0)" : "SELECT COALESCE((SELECT capacity FROM character_storage_capacity WHERE character_id=$character AND space=$cargoSpace),24)");
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != storageExpansion.Expected)
			{
				return new CashShopResult(CashShopStatus.InventoryConflict, value);
			}
			sqliteCommand.CommandText = ((storageExpansion.Space == 12) ? "INSERT INTO account_storage(account_id,capacity,gold) VALUES($account,$cargoCapacity,0) ON CONFLICT(account_id) DO UPDATE SET capacity=$cargoCapacity" : "INSERT INTO character_storage_capacity VALUES($character,$cargoSpace,$cargoCapacity) ON CONFLICT(character_id,space) DO UPDATE SET capacity=$cargoCapacity");
			sqliteCommand.ExecuteNonQuery();
		}
		if ((object)expansion != null)
		{
			sqliteCommand.CommandText = "SELECT COALESCE((SELECT expansion FROM character_inventory_capacity WHERE character_id=$character),0)";
			if (Convert.ToInt32(sqliteCommand.ExecuteScalar()) != expansion.Expected)
			{
				return new CashShopResult(CashShopStatus.InventoryConflict, value);
			}
			sqliteCommand.Parameters.AddWithValue("$expansion", expansion.Target);
			sqliteCommand.CommandText = "INSERT INTO character_inventory_capacity VALUES($character,$expansion) ON CONFLICT(character_id) DO UPDATE SET expansion=$expansion";
			sqliteCommand.ExecuteNonQuery();
		}
		if ((object)limit != null)
		{
			sqliteCommand.Parameters.AddWithValue("$scope", limit.AccountWide ? 0 : character);
			sqliteCommand.Parameters.AddWithValue("$commodity", limit.LimitCommodity ?? commodity);
			sqliteCommand.Parameters.AddWithValue("$window", limit.Window);
			sqliteCommand.Parameters.AddWithValue("$quantity", limit.Quantity);
			sqliteCommand.CommandText = "SELECT quantity FROM shop_purchase_limit WHERE account_id=$account AND scope_character=$scope AND commodity=$commodity AND window_key=$window";
			long maximum = (long)limit.Maximum + CarriedAllowance(sqliteConnection, sqliteTransaction, account, commodity, limit);
			if (((sqliteCommand.ExecuteScalar() is long num2) ? num2 : 0) > maximum - limit.Quantity)
			{
				return new CashShopResult(CashShopStatus.PurchaseLimit, value);
			}
			sqliteCommand.CommandText = "INSERT INTO shop_purchase_limit VALUES($account,$scope,$commodity,$window,$quantity) ON CONFLICT(account_id,scope_character,commodity,window_key) DO UPDATE SET quantity=quantity+$quantity";
			sqliteCommand.ExecuteNonQuery();
		}
		if (!ApplyMaterials(sqliteConnection, sqliteTransaction, account, character, materials) || !InventoryStackUpdates.Apply(sqliteConnection, sqliteTransaction, character, stackUpdates) || !ApplyActivation(sqliteConnection, sqliteTransaction, character, key, equipmentActivation))
		{
			return new CashShopResult(CashShopStatus.InventoryConflict, value);
		}
		if (goldPrice != 0L)
		{
			sqliteCommand.Parameters.AddWithValue("$gold", goldPrice);
			sqliteCommand.CommandText = "UPDATE character_wallet SET gold=gold-$gold WHERE character_id=$character AND gold>=$gold";
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return new CashShopResult(CashShopStatus.InsufficientGold, value);
			}
		}
		sqliteCommand.Parameters.AddWithValue("$space", 0);
		sqliteCommand.Parameters.AddWithValue("$slot", 0);
		sqliteCommand.Parameters.AddWithValue("$item", 0);
		sqliteCommand.Parameters.AddWithValue("$grant", "");
		sqliteCommand.Parameters.AddWithValue("$state", Array.Empty<byte>());
		sqliteCommand.Parameters.AddWithValue("$sockets", Array.Empty<byte>());
		sqliteCommand.Parameters.AddWithValue("$auxiliary", Array.Empty<byte>());
		List<long> list = new List<long>();
		for (int num3 = 0; num3 < delivery.Count; num3++)
		{
			CashShopDelivery cashShopDelivery = delivery[num3];
			sqliteCommand.Parameters["$space"].Value = cashShopDelivery.Address.Space;
			sqliteCommand.Parameters["$slot"].Value = cashShopDelivery.Address.Slot;
			sqliteCommand.CommandText = "SELECT COUNT(*) FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot";
			if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 0L)
			{
				return new CashShopResult(CashShopStatus.InventoryConflict, value);
			}
			sqliteCommand.Parameters["$item"].Value = cashShopDelivery.Item;
			sqliteCommand.Parameters["$grant"].Value = $"cash:{key}:{num3}";
			sqliteCommand.Parameters["$state"].Value = cashShopDelivery.State;
			sqliteCommand.Parameters["$sockets"].Value = cashShopDelivery.Sockets;
			sqliteCommand.Parameters["$auxiliary"].Value = cashShopDelivery.Auxiliary;
			sqliteCommand.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)\r\nVALUES($character,$grant,$item,$space,$slot,$state,$sockets,$auxiliary);";
			sqliteCommand.ExecuteNonQuery();
			if (SqliteAccountCommonItemStore.IsAccountSpace(cashShopDelivery.Address.Space))
			{
				sqliteCommand.CommandText = "SELECT last_insert_rowid()";
				list.Add(Convert.ToInt64(sqliteCommand.ExecuteScalar()));
			}
		}
		SqlitePremiumStore.Apply(sqliteConnection, sqliteTransaction, account, premiums, nowSeconds);
		SqliteDevilContractStore.Apply(sqliteConnection, sqliteTransaction, account, devilContracts, nowSeconds);
		if ((object)activityState != null && !SqliteActivityEventStore.Apply(sqliteConnection, sqliteTransaction, account, activityState, nowSeconds))
		{
			return new CashShopResult(CashShopStatus.ServiceRefused, value);
		}
		foreach (ActivityStateGrant grant in activityStates)
		{
			if (!SqliteActivityEventStore.Apply(sqliteConnection, sqliteTransaction, account, grant, nowSeconds))
			{
				return new CashShopResult(CashShopStatus.ServiceRefused, value);
			}
		}
		if ((object)purchaseGift != null && !ApplyGift(sqliteConnection, sqliteTransaction, account, character, key, commodity, purchaseGift, nowSeconds))
		{
			return new CashShopResult(CashShopStatus.InventoryConflict, value);
		}
		long balance = value - price;
		IReadOnlyList<InventoryItemRecord> commonDeliveries = Array.Empty<InventoryItemRecord>();
		if (list.Count != 0)
		{
			Dictionary<long, InventoryItemRecord> destinations = new Dictionary<long, InventoryItemRecord>();
			SqliteAccountCommonItemStore.NormalizeAll(sqliteConnection, sqliteTransaction, account, destinations);
			commonDeliveries = list.Select((long i) => destinations[i]).DistinctBy((InventoryItemRecord i) => i.Instance).ToArray();
		}
		Commit(sqliteCommand, sqliteTransaction, -price, balance, ensureCurrentSelection);
		return new CashShopResult(CashShopStatus.Applied, balance)
		{
			CommonDeliveries = commonDeliveries
		};
	}

	// The immutable receipt stream distinguishes two purchases even when a stack is
	// replenished to the same instance, slot, quantity and serialized item state.
	public long ReceiptCount(long account, string prefix)
	{
		if (account <= 0 || string.IsNullOrWhiteSpace(prefix) || prefix.Length > 96)
			throw new ArgumentException("Invalid purchase receipt prefix");
		using var connection = factory.Open();
		using var command = connection.CreateCommand();
		command.CommandText = "SELECT COUNT(*) FROM account_cash_receipt WHERE account_id=$account AND substr(operation_key,1,length($prefix))=$prefix";
		command.Parameters.AddWithValue("$account", account);
		command.Parameters.AddWithValue("$prefix", prefix);
		return Convert.ToInt64(command.ExecuteScalar());
	}

	public CashShopResult? FindPurchase(long account, long character, string key, byte[] requestIdentity)
	{
		ValidateKey(key);
		int num = requestIdentity.Length;
		if ((num > 65536 || num == 0) ? true : false)
		{
			throw new ArgumentException("Invalid checkout request identity");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.CommandText = "SELECT r.fingerprint,COALESCE(b.balance,0) FROM account_cash_receipt r\r\nLEFT JOIN account_cash b ON b.account_id=r.account_id\r\nWHERE r.account_id=$account AND r.operation_key=$key AND EXISTS\r\n    (SELECT 1 FROM character WHERE account_id=$account AND character_id=$character)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		using SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader();
		if (!sqliteDataReader.Read())
		{
			return null;
		}
		return new CashShopResult((sqliteDataReader.GetString(0) == RequestFingerprint(character, requestIdentity)) ? CashShopStatus.Replayed : CashShopStatus.KeyConflict, sqliteDataReader.GetInt64(1));
	}

	private static string RequestFingerprint(long character, byte[] identity)
	{
		return Fingerprint(new
		{
			Kind = "checkout-v2",
			Character = character,
			Request = identity
		});
	}

	private static void ValidateKey(string key)
	{
		if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
		{
			throw new ArgumentException("Invalid operation key");
		}
	}

	private static string Fingerprint<T>(T value)
	{
		return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
	}

	private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, long account, string key, string fingerprint)
	{
		SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.Parameters.AddWithValue("$fingerprint", fingerprint);
		return sqliteCommand;
	}

	private static long? ReadBalance(SqliteCommand command)
	{
		command.CommandText = "SELECT COALESCE(c.balance,0) FROM account a LEFT JOIN account_cash c USING(account_id) WHERE a.account_id=$account";
		object obj = command.ExecuteScalar();
		if (!(obj is long))
		{
			return null;
		}
		return (long)obj;
	}

	private static CashShopResult? Replay(SqliteCommand command, string fingerprint, long balance)
	{
		command.CommandText = "SELECT fingerprint FROM account_cash_receipt WHERE account_id=$account AND operation_key=$key";
		if (!(command.ExecuteScalar() is string text))
		{
			return null;
		}
		return new CashShopResult((text == fingerprint) ? CashShopStatus.Replayed : CashShopStatus.KeyConflict, balance);
	}

	private static void Commit(SqliteCommand command, SqliteTransaction transaction, long delta, long balance, Action? ensureCurrentSelection = null)
	{
		command.Parameters.AddWithValue("$balance", balance);
		command.Parameters.AddWithValue("$delta", delta);
		command.Parameters.AddWithValue("$time", DateTimeOffset.UtcNow.ToString("O"));
		command.CommandText = "INSERT INTO account_cash(account_id,balance) VALUES($account,$balance)\r\nON CONFLICT(account_id) DO UPDATE SET balance=excluded.balance;\r\nINSERT INTO account_cash_receipt(account_id,operation_key,fingerprint,delta,balance_after,created_at)\r\nVALUES($account,$key,$fingerprint,$delta,$balance,$time);";
		command.ExecuteNonQuery();
		SqliteAccountMaterialStore.Normalize(command.Connection, transaction, Convert.ToInt64(command.Parameters["$account"].Value));
        ensureCurrentSelection?.Invoke();
		transaction.Commit();
	}

	private static void ValidateActivation(CashEquipmentActivation? activation, byte[]? identity)
	{
		if ((object)activation == null)
		{
			return;
		}
		CashShopDelivery target = activation.Target;
		bool flag = identity == null || target.Address.Space != 3 || target.Address.Slot < 0;
		if (activation.NameTagTerm is { } term && (target.Address.Slot != 30 || term.Clock == null || term.DurationSeconds <= 0))
		{
			throw new ArgumentException("Invalid timed name tag activation");
		}
		if (!flag)
		{
			uint item = target.Item;
			bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
			flag = flag2;
		}
		if (!flag && target.State.Length == 212 && target.Sockets.Length == 0 && target.Auxiliary.Length == 0)
		{
			byte[] fusion = target.Fusion;
			if ((fusion == null || fusion.Length <= 0) && BinaryPrimitives.ReadUInt32LittleEndian(target.State.AsSpan(2)) == target.Item && BinaryPrimitives.ReadInt16LittleEndian(target.State) == target.Address.Slot)
			{
				InventoryItemRecord expected = activation.Expected;
				if ((object)expected == null)
				{
					return;
				}
				if (!(expected.Address != target.Address) && expected.State.Length == 212 && expected.Sockets.Length == 0 && expected.Auxiliary.Length == 0)
				{
					fusion = expected.Fusion;
					if (fusion == null || fusion.Length <= 0)
					{
						return;
					}
				}
			}
		}
		throw new ArgumentException("Invalid equipment activation");
	}

	private static bool ApplyActivation(SqliteConnection connection, SqliteTransaction transaction, long character, string key, CashEquipmentActivation? activation)
	{
		if ((object)activation == null)
		{
			return true;
		}
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		CashShopDelivery target = activation.Target;
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$space", target.Address.Space);
		sqliteCommand.Parameters.AddWithValue("$slot", target.Address.Slot);
		sqliteCommand.Parameters.AddWithValue("$newItem", target.Item);
		InventoryItemRecord? expected = activation.Expected;
		byte[] state = target.State;
		if (activation.NameTagTerm is { } term)
		{
			// The writer lock and receipt check already succeeded. Extend an active same-style tag or start a new term now.
			uint priorExpiry = expected?.Item == target.Item
				? BinaryPrimitives.ReadUInt32LittleEndian(expected.State.AsSpan(56))
				: 0;
			long expiry = checked(Math.Max(term.Clock.GetUtcNow().ToUnixTimeSeconds(), priorExpiry) + term.DurationSeconds);
			if (expiry >= int.MaxValue)
			{
				throw new ArgumentException("Name tag duration exceeds client timestamp range");
			}
			state = (byte[])state.Clone();
			BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(56), checked((uint)expiry));
		}
		sqliteCommand.Parameters.AddWithValue("$newState", state);
		if ((object)expected != null)
		{
			sqliteCommand.CommandText = "UPDATE character_item SET item_id=$newItem,state=$newState\nWHERE character_id=$character AND instance_id=$instance AND item_id=$oldItem\nAND space=$space AND slot=$slot AND state=$oldState AND sockets=$sockets\nAND auxiliary=$auxiliary AND COALESCE(fusion,X'')=$fusion";
			sqliteCommand.Parameters.AddWithValue("$instance", expected.Instance);
			sqliteCommand.Parameters.AddWithValue("$oldItem", expected.Item);
			sqliteCommand.Parameters.AddWithValue("$oldState", expected.State);
			sqliteCommand.Parameters.AddWithValue("$sockets", expected.Sockets);
			sqliteCommand.Parameters.AddWithValue("$auxiliary", expected.Auxiliary);
			sqliteCommand.Parameters.AddWithValue("$fusion", expected.Fusion ?? Array.Empty<byte>());
		}
		else
		{
			sqliteCommand.CommandText = "INSERT INTO character_item(character_id,grant_key,item_id,space,slot,state,sockets,auxiliary)\nSELECT $character,$grant,$newItem,$space,$slot,$newState,X'',X''\nWHERE NOT EXISTS(SELECT 1 FROM character_item WHERE character_id=$character AND space=$space AND slot=$slot)";
			sqliteCommand.Parameters.AddWithValue("$grant", "cash:" + key + ":equipment");
		}
		return sqliteCommand.ExecuteNonQuery() == 1;
	}

	public long PurchaseGiftCount(long account, string eventKey)
	{
		using SqliteConnection connection = factory.Open();
		return GiftCount(connection, null, account, eventKey);
	}

	private static long GiftCount(SqliteConnection connection, SqliteTransaction? transaction, long account, string eventKey)
	{
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "SELECT COALESCE(SUM(quantity),0) FROM shop_purchase_gift WHERE account_id=$account AND event_key=$event";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$event", eventKey);
		return Convert.ToInt64(sqliteCommand.ExecuteScalar());
	}

	private static void ValidateGift(CashPurchaseGift? gift, long now)
	{
		checked
		{
			if ((object)gift != null)
			{
				if (string.IsNullOrWhiteSpace(gift.EventKey) || gift.EventKey.Length > 256 || gift.ExpectedCount < 0 || gift.Quantity == 0 || now <= 0)
				{
					throw new ArgumentException("Invalid purchase-count gift");
				}
				_ = gift.ExpectedCount + gift.Quantity;
			}
		}
	}

	private static bool ApplyGift(SqliteConnection connection, SqliteTransaction transaction, long account, long character, string key, uint commodity, CashPurchaseGift gift, long now, string evidence = "live checkout")
	{
		if (GiftCount(connection, transaction, account, gift.EventKey) != gift.ExpectedCount)
		{
			return false;
		}
		PurchaseGiftMail mail = gift.Mail;
		if ((object)mail != null && !SqliteInventoryStore.QueueMail(connection, transaction, account, character, mail.Request, mail.Sender, mail.Attachments, now, mail.ExpiresAt))
		{
			return false;
		}
		using SqliteCommand sqliteCommand = connection.CreateCommand();
		sqliteCommand.Transaction = transaction;
		sqliteCommand.CommandText = "INSERT INTO shop_purchase_gift(account_id,event_key,operation_key,character_id,commodity,quantity,count_before,count_after,created_at,evidence)\nVALUES($account,$event,$key,$character,$commodity,$quantity,$before,$after,$now,$evidence)";
		sqliteCommand.Parameters.AddWithValue("$account", account);
		sqliteCommand.Parameters.AddWithValue("$event", gift.EventKey);
		sqliteCommand.Parameters.AddWithValue("$key", key);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.Parameters.AddWithValue("$commodity", commodity);
		sqliteCommand.Parameters.AddWithValue("$quantity", gift.Quantity);
		sqliteCommand.Parameters.AddWithValue("$before", gift.ExpectedCount);
		sqliteCommand.Parameters.AddWithValue("$after", checked(gift.ExpectedCount + gift.Quantity));
		sqliteCommand.Parameters.AddWithValue("$now", now);
		sqliteCommand.Parameters.AddWithValue("$evidence", evidence);
		sqliteCommand.ExecuteNonQuery();
		return true;
	}

	public CashShopResult RecoverPurchaseGift(PaidPurchaseProof proof, CashPurchaseGift gift, long now)
	{
		ValidateKey(proof.OperationKey);
		ValidateGift(gift, now);
		if (proof.Quantity != gift.Quantity || proof.Price <= 0 || proof.Commodity == 0 || string.IsNullOrWhiteSpace(proof.Evidence))
		{
			throw new ArgumentException("Invalid historical purchase proof");
		}
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
		sqliteCommand.Transaction = sqliteTransaction;
		sqliteCommand.Parameters.AddWithValue("$account", proof.Account);
		sqliteCommand.Parameters.AddWithValue("$character", proof.Character);
		sqliteCommand.Parameters.AddWithValue("$key", proof.OperationKey);
		sqliteCommand.Parameters.AddWithValue("$event", gift.EventKey);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE account_id=$account AND character_id=$character";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return new CashShopResult(CashShopStatus.NotOwned, 0L);
		}
		long value = ReadBalance(sqliteCommand).Value;
		sqliteCommand.CommandText = "SELECT fingerprint,delta,created_at FROM account_cash_receipt WHERE account_id=$account AND operation_key=$key";
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (!sqliteDataReader.Read() || sqliteDataReader.GetString(0) != proof.Fingerprint || sqliteDataReader.GetInt64(1) != -proof.Price || sqliteDataReader.GetString(2) != proof.CreatedAt)
			{
				return new CashShopResult(CashShopStatus.KeyConflict, value);
			}
		}
		sqliteCommand.CommandText = "SELECT character_id,commodity,quantity FROM shop_purchase_gift WHERE account_id=$account AND operation_key=$key AND event_key=$event";
		using (SqliteDataReader sqliteDataReader2 = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader2.Read())
			{
				return new CashShopResult((sqliteDataReader2.GetInt64(0) == proof.Character && sqliteDataReader2.GetInt64(1) == proof.Commodity && sqliteDataReader2.GetInt64(2) == proof.Quantity) ? CashShopStatus.Replayed : CashShopStatus.KeyConflict, value);
			}
		}
		if (!ApplyGift(sqliteConnection, sqliteTransaction, proof.Account, proof.Character, proof.OperationKey, proof.Commodity, gift, now, proof.Evidence))
		{
			return new CashShopResult(CashShopStatus.InventoryConflict, value);
		}
		sqliteTransaction.Commit();
		return new CashShopResult(CashShopStatus.Applied, value);
	}

	private static void ValidateMaterials(PurchaseMaterials? costs, byte[]? identity, IReadOnlyList<InventoryStackUpdate> updates)
	{
		if ((object)costs == null)
		{
			return;
		}
		bool flag = identity == null;
		if (!flag)
		{
			int num = costs.Items.Count + costs.Shared.Count;
			bool flag2 = ((num > 1024 || num == 0) ? true : false);
			flag = flag2;
		}
		if (flag || costs.Items.Select((InventoryConsumption m) => m.Before.Instance).Distinct().Count() != costs.Items.Count || costs.Shared.Select((EquipmentSharedConsumption m) => m.Item).Distinct().Count() != costs.Shared.Count || costs.Shared.Any((EquipmentSharedConsumption m) => !SqliteAccountMaterialStore.Contains(m.Item) || m.Count == 0 || m.Expected > int.MaxValue || m.Count > m.Expected))
		{
			throw new ArgumentException("Invalid purchase materials");
		}
		foreach (InventoryConsumption item2 in costs.Items)
		{
			InventoryItemRecord before = item2.Before;
			byte[] remaining = item2.Remaining;
			int num2;
			if (((before.Address.Space == 0 && before.Address.Slot >= 2) || (SqliteAccountCommonItemStore.IsAccountSpace(before.Address.Space) && before.Address.Slot >= 0 && before.Address.Slot <= SqliteAccountCommonItemStore.MaximumSlot(before.Address.Space))) && before.State.Length == 212 && before.Sockets.Length == 0 && before.Auxiliary.Length == 0)
			{
				byte[] fusion = before.Fusion;
				num2 = ((fusion != null && fusion.Length > 0) ? 1 : 0);
			}
			else
			{
				num2 = 1;
			}
			flag = (byte)num2 != 0;
			if (!flag)
			{
				uint item = before.Item;
				bool flag2 = ((item == 0 || item == uint.MaxValue) ? true : false);
				flag = flag2;
			}
			if (flag || SqliteAccountMaterialStore.Contains(before.Item) || BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(2)) != before.Item || BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(6)) == 0 || updates.Any((InventoryStackUpdate u) => u.Before.Instance == before.Instance) || (remaining != null && (remaining.Length != 212 || !((ReadOnlySpan<byte>)remaining.AsSpan(0, 6)).SequenceEqual((ReadOnlySpan<byte>)before.State.AsSpan(0, 6)) || !((ReadOnlySpan<byte>)remaining.AsSpan(10)).SequenceEqual((ReadOnlySpan<byte>)before.State.AsSpan(10)) || BinaryPrimitives.ReadUInt32LittleEndian(remaining.AsSpan(6)) == 0 || BinaryPrimitives.ReadUInt32LittleEndian(remaining.AsSpan(6)) >= BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(6)))))
			{
				throw new ArgumentException("Purchase may only consume the same owned material instance");
			}
		}
	}

	private static bool ApplyMaterials(SqliteConnection connection, SqliteTransaction transaction, long account, long character, PurchaseMaterials? costs)
	{
		if ((object)costs == null)
		{
			return true;
		}
		SqliteAccountMaterialStore.Normalize(connection, transaction, account);
		foreach (EquipmentSharedConsumption item in costs.Shared)
		{
			using SqliteCommand sqliteCommand = connection.CreateCommand();
			sqliteCommand.Transaction = transaction;
			sqliteCommand.CommandText = "UPDATE account_material SET count=count-$count WHERE account_id=$account AND item_id=$item AND count=$expected";
			sqliteCommand.Parameters.AddWithValue("$account", account);
			sqliteCommand.Parameters.AddWithValue("$item", item.Item);
			sqliteCommand.Parameters.AddWithValue("$count", item.Count);
			sqliteCommand.Parameters.AddWithValue("$expected", item.Expected);
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		foreach (InventoryConsumption item2 in costs.Items)
		{
			if (SqliteAccountCommonItemStore.IsAccountSpace(item2.Before.Address.Space))
			{
				if (!SqliteAccountCommonItemStore.Replace(connection, transaction, account, item2.Before, item2.Remaining))
				{
					return false;
				}
				continue;
			}
			using SqliteCommand sqliteCommand2 = connection.CreateCommand();
			sqliteCommand2.Transaction = transaction;
			InventoryItemRecord before = item2.Before;
			sqliteCommand2.CommandText = ((item2.Remaining == null) ? "DELETE FROM character_item" : "UPDATE character_item SET state=$after") + " WHERE character_id=$character AND instance_id=$instance AND item_id=$item AND space=$space AND slot=$slot AND state=$before AND sockets=$sockets AND auxiliary=$auxiliary";
			sqliteCommand2.Parameters.AddWithValue("$character", character);
			sqliteCommand2.Parameters.AddWithValue("$instance", before.Instance);
			sqliteCommand2.Parameters.AddWithValue("$item", before.Item);
			sqliteCommand2.Parameters.AddWithValue("$space", before.Address.Space);
			sqliteCommand2.Parameters.AddWithValue("$slot", before.Address.Slot);
			sqliteCommand2.Parameters.AddWithValue("$before", before.State);
			sqliteCommand2.Parameters.AddWithValue("$sockets", before.Sockets);
			sqliteCommand2.Parameters.AddWithValue("$auxiliary", before.Auxiliary);
			if (item2.Remaining != null)
			{
				sqliteCommand2.Parameters.AddWithValue("$after", item2.Remaining);
			}
			if (sqliteCommand2.ExecuteNonQuery() != 1)
			{
				return false;
			}
		}
		return true;
	}

	public CashShopResult Revive(long account, long character, string key, InventoryItemRecord? expected, uint commodity, int cashPrice, AdventureCheckpoint? adventure = null, SpecialDungeonCheckpoint? specialDungeon = null, DungeonUsageDebit? dungeonUsage = null)
	{
		ValidateKey(key);
		SqliteAdventureStore.Validate(adventure);
		SqliteSpecialDungeonStore.ValidateUpdate(specialDungeon);
		if ((object)dungeonUsage != null)
		{
			SqliteDungeonUsageStore.Validate(dungeonUsage);
		}
		if ((object)adventure != null && (object)specialDungeon != null)
		{
			throw new ArgumentException("Revive cannot belong to two adventures");
		}
		if (commodity == 0 || cashPrice <= 0 || ((object)expected != null && (expected.Item != 1 || expected.Address != new ItemAddress(0, 1) || expected.State.Length != 212 || BinaryPrimitives.ReadUInt32LittleEndian(expected.State.AsSpan(2)) != 1 || expected.Sockets.Length != 0 || expected.Auxiliary.Length != 0)))
		{
			throw new ArgumentException("Invalid resolved revive payment");
		}
		string fingerprint = Fingerprint(new
		{
			Kind = "revive-v1",
			Character = character,
			Commodity = commodity,
			Price = cashPrice
		});
		using SqliteConnection sqliteConnection = factory.Open();
		using SqliteTransaction sqliteTransaction = sqliteConnection.BeginTransaction(deferred: false);
		using SqliteCommand sqliteCommand = Command(sqliteConnection, sqliteTransaction, account, key, fingerprint);
		sqliteCommand.Parameters.AddWithValue("$character", character);
		sqliteCommand.CommandText = "SELECT COUNT(*) FROM character WHERE character_id=$character AND account_id=$account";
		if (Convert.ToInt64(sqliteCommand.ExecuteScalar()) != 1)
		{
			return new CashShopResult(CashShopStatus.NotOwned, 0L);
		}
		long value = ReadBalance(sqliteCommand).Value;
		CashShopResult cashShopResult = Replay(sqliteCommand, fingerprint, value);
		if ((object)cashShopResult != null)
		{
			return cashShopResult;
		}
		sqliteCommand.CommandText = "SELECT instance_id,item_id,state,sockets,auxiliary FROM character_item WHERE character_id=$character AND space=0 AND slot=1";
		byte[] array = null;
		long num = 0L;
		using (SqliteDataReader sqliteDataReader = sqliteCommand.ExecuteReader())
		{
			if (sqliteDataReader.Read())
			{
				num = sqliteDataReader.GetInt64(0);
				array = (byte[])sqliteDataReader[2];
				if ((object)expected == null || num != expected.Instance || sqliteDataReader.GetInt64(1) != 1 || !((ReadOnlySpan<byte>)array.AsSpan()).SequenceEqual((ReadOnlySpan<byte>)expected.State) || !((ReadOnlySpan<byte>)((byte[])sqliteDataReader[3]).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)expected.Sockets) || !((ReadOnlySpan<byte>)((byte[])sqliteDataReader[4]).AsSpan()).SequenceEqual((ReadOnlySpan<byte>)expected.Auxiliary))
				{
					return new CashShopResult(CashShopStatus.InventoryConflict, value);
				}
			}
			else if ((object)expected != null)
			{
				return new CashShopResult(CashShopStatus.InventoryConflict, value);
			}
		}
		uint num2 = ((array != null) ? BinaryPrimitives.ReadUInt32LittleEndian(array.AsSpan(6)) : 0u);
		int num3 = ((num2 == 0) ? cashPrice : 0);
		if (value < num3)
		{
			return new CashShopResult(CashShopStatus.InsufficientCash, value);
		}
		if (num2 != 0)
		{
			sqliteCommand.Parameters.AddWithValue("$instance", num);
			if (num2 == 1)
			{
				sqliteCommand.CommandText = "DELETE FROM character_item WHERE character_id=$character AND instance_id=$instance";
			}
			else
			{
				byte[] array2 = array.ToArray();
				BinaryPrimitives.WriteUInt32LittleEndian(array2.AsSpan(6), num2 - 1);
				sqliteCommand.Parameters.AddWithValue("$state", array2);
				sqliteCommand.CommandText = "UPDATE character_item SET state=$state WHERE character_id=$character AND instance_id=$instance";
			}
			if (sqliteCommand.ExecuteNonQuery() != 1)
			{
				return new CashShopResult(CashShopStatus.InventoryConflict, value);
			}
		}
		if ((object)adventure != null && !SqliteAdventureStore.Apply(sqliteConnection, sqliteTransaction, character, adventure))
		{
			return new CashShopResult(CashShopStatus.InventoryConflict, value);
		}
		if ((object)specialDungeon != null && !SqliteSpecialDungeonStore.ApplyUpdate(sqliteConnection, sqliteTransaction, account, character, specialDungeon))
		{
			return new CashShopResult(CashShopStatus.InventoryConflict, value);
		}
		if ((object)dungeonUsage != null && !SqliteDungeonUsageStore.Apply(sqliteConnection, sqliteTransaction, account, character, dungeonUsage))
		{
			return new CashShopResult(CashShopStatus.InventoryConflict, value);
		}
		Commit(sqliteCommand, sqliteTransaction, -num3, value - num3);
		return new CashShopResult(CashShopStatus.Applied, value - num3);
	}
}
