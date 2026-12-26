using System;
using System.Data.Common;
using System.IO;
using System.Text.Json;
using Npgsql;

namespace FreshRoot;

// 掉落收益配置的数据库存取，整份快照存 fresh_drops 单行。
public sealed partial class CharStore
{
	private readonly object _dropsGate = new object();

	private bool _dropsTableReady;

	private void EnsureDropsTable(NpgsqlConnection conn)
	{
		lock (_dropsGate)
		{
			if (_dropsTableReady)
			{
				return;
			}
			using NpgsqlCommand cmd = new NpgsqlCommand("CREATE TABLE IF NOT EXISTS fresh_drops (id INTEGER PRIMARY KEY CHECK (id = 1), revision BIGINT NOT NULL, body TEXT NOT NULL)", conn);
			cmd.ExecuteNonQuery();
			_dropsTableReady = true;
		}
	}

	// 返回 null 表示数据库里还没有掉落设置（首次运行），调用方使用内置默认值。
	public DropControl.Snapshot? LoadDropsSnapshot()
	{
		try
		{
			using NpgsqlConnection conn = new NpgsqlConnection(_cfg.ConnectionString);
			conn.Open();
			EnsureDropsTable(conn);
			using NpgsqlCommand cmd = new NpgsqlCommand("SELECT revision, body FROM fresh_drops WHERE id=1", conn);
			using DbDataReader reader = cmd.ExecuteReader();
			if (!reader.Read())
			{
				return null;
			}
			long revision = reader.GetInt64(0);
			string body = reader.GetString(1);
			DropControl.Snapshot snapshot = JsonSerializer.Deserialize<DropControl.Snapshot>(body) ?? throw new InvalidDataException("掉落设置为空");
			return snapshot with { Revision = revision };
		}
		catch (Exception ex)
		{
			_log.Write("postgres load-drops failed: " + ex.Message);
			throw;
		}
	}

	// 乐观锁写入：仅当数据库当前 revision 等于 expectedRevision 时更新；返回 false 表示被其他操作改过。
	public bool TrySaveDropsSnapshot(DropControl.Snapshot next, long expectedRevision)
	{
		string body = JsonSerializer.Serialize(next);
		try
		{
			using NpgsqlConnection conn = new NpgsqlConnection(_cfg.ConnectionString);
			conn.Open();
			EnsureDropsTable(conn);
			using NpgsqlTransaction tx = conn.BeginTransaction();
			int rows;
			if (expectedRevision == 0)
			{
				using NpgsqlCommand insert = new NpgsqlCommand("INSERT INTO fresh_drops(id,revision,body) VALUES(1,@r,@b) ON CONFLICT (id) DO NOTHING", conn, tx);
				insert.Parameters.AddWithValue("r", next.Revision);
				insert.Parameters.AddWithValue("b", body);
				rows = insert.ExecuteNonQuery();
			}
			else
			{
				using NpgsqlCommand update = new NpgsqlCommand("UPDATE fresh_drops SET revision=@r, body=@b WHERE id=1 AND revision=@expected", conn, tx);
				update.Parameters.AddWithValue("r", next.Revision);
				update.Parameters.AddWithValue("b", body);
				update.Parameters.AddWithValue("expected", expectedRevision);
				rows = update.ExecuteNonQuery();
			}
			tx.Commit();
			return rows == 1;
		}
		catch (Exception ex)
		{
			_log.Write("postgres save-drops failed: " + ex.Message);
			throw;
		}
	}
}