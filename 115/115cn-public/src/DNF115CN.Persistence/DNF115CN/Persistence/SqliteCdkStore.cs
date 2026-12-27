using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteCdkStore(SqliteConnectionFactory factory)
{
	private static byte[] Digest(string code) => SHA256.HashData(Encoding.ASCII.GetBytes(code));

	public string[] Issue(uint item, uint count, int quantity)
	{
		if (item == 0 || item == uint.MaxValue || count == 0 || quantity is < 1 or > 500)
			throw new ArgumentException("Invalid CDK batch");

		using var db = factory.Open();
		using var tx = db.BeginTransaction(deferred: false);
		using var cmd = db.CreateCommand();
		cmd.Transaction = tx;
		// No schema change on startup or on saves that never use the feature.
		// Deleting a character must not reactivate a redeemed code.
		cmd.CommandText = """
			CREATE TABLE IF NOT EXISTS cdk_reward (
			    digest BLOB PRIMARY KEY NOT NULL,
			    item_id INTEGER NOT NULL,
			    quantity INTEGER NOT NULL,
			    created_at INTEGER NOT NULL,
			    redeemed_at INTEGER,
			    account_id INTEGER,
			    character_id INTEGER
			);
			""";
		cmd.ExecuteNonQuery();
		cmd.CommandText = """
			INSERT INTO cdk_reward(digest, item_id, quantity, created_at)
			VALUES($digest, $item, $count, $now)
			""";
		cmd.Parameters.AddWithValue("$item", item);
		cmd.Parameters.AddWithValue("$count", count);
		cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
		var digest = cmd.Parameters.Add("$digest", SqliteType.Blob);
		var codes = new string[quantity];
		for (int i = 0; i < codes.Length; i++)
		{
			string hex = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
			digest.Value = Digest(hex);
			cmd.ExecuteNonQuery();
			codes[i] = $"{hex[..8]}-{hex[8..16]}-{hex[16..24]}-{hex[24..]}";
		}
		tx.Commit();
		return codes;
	}

	public bool Redeem(long account, long character, string? code,
		Func<uint, uint, IReadOnlyList<MailAttachment>> plan, int lifetimeSeconds)
	{
		if (account <= 0 || character <= 0 || code is null || code.Length > 64)
			return false;
		string hex = code.Trim().Replace("-", "").ToUpperInvariant();
		if (hex.Length != 32 || hex.AsSpan().ContainsAnyExcept("0123456789ABCDEF"))
			return false;

		using var db = factory.Open();
		using var cmd = db.CreateCommand();
		cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='cdk_reward'";
		if (cmd.ExecuteScalar() == null)
			return false;

		cmd.Parameters.AddWithValue("$digest", Digest(hex));
		cmd.CommandText = "SELECT item_id, quantity FROM cdk_reward WHERE digest=$digest AND redeemed_at IS NULL";
		uint item, count;
		using (var reader = cmd.ExecuteReader())
		{
			if (!reader.Read())
				return false;
			item = checked((uint)reader.GetInt64(0));
			count = checked((uint)reader.GetInt64(1));
		}
		var attachments = plan(item, count);

		// Recheck both the reward and the target in the write transaction. A racing
		// request cannot consume this code twice, even across server processes.
		using var tx = db.BeginTransaction(deferred: false);
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		cmd.Transaction = tx;
		cmd.Parameters.AddWithValue("$account", account);
		cmd.Parameters.AddWithValue("$character", character);
		cmd.Parameters.AddWithValue("$item", item);
		cmd.Parameters.AddWithValue("$count", count);
		cmd.Parameters.AddWithValue("$now", now);
		cmd.CommandText = """
			UPDATE cdk_reward SET redeemed_at=$now, account_id=$account, character_id=$character
			WHERE digest=$digest AND redeemed_at IS NULL AND item_id=$item AND quantity=$count
			  AND EXISTS (SELECT 1 FROM character c JOIN account a USING(account_id)
			              WHERE c.character_id=$character AND c.account_id=$account AND a.disabled=0)
			""";
		if (cmd.ExecuteNonQuery() != 1 ||
			!SqliteInventoryStore.QueueMail(db, tx, account, character, Guid.NewGuid(), "CDK",
				attachments, now, now + lifetimeSeconds))
			return false;
		tx.Commit();
		return true;
	}
}
