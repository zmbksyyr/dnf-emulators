using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteConnectionFactory
{
	private readonly string _connectionString;

    internal System.Action<SqliteConnection,SqliteTransaction,SpecialDungeonCheckpoint>? MissionSettlement { get; set; }
    internal System.Action<SqliteConnection,SqliteTransaction,SpecialDungeonCheckpoint>? IndependentWeeklySettlement { get; set; }

	public string DatabasePath { get; }

	private readonly bool _pooled;
	private readonly object _walGate = new();
	private volatile bool _walReady;

	public SqliteConnectionFactory(string databasePath) : this(databasePath, false) { }

	public SqliteConnectionFactory(string databasePath, bool pooled)
	{
		_pooled = pooled;
		DatabasePath = Path.GetFullPath(databasePath);
		string directoryName = Path.GetDirectoryName(DatabasePath);
		if (!string.IsNullOrEmpty(directoryName))
		{
			Directory.CreateDirectory(directoryName);
		}
		_connectionString = new SqliteConnectionStringBuilder
		{
			DataSource = DatabasePath,
			Mode = SqliteOpenMode.ReadWriteCreate,
			// Shared 缓存在同进程内会产生表级锁（SQLITE_LOCKED=6），busy_timeout 无法重试；
			// 选角等写路径会被它打断，这里改回独立缓存，并发交给 WAL + busy_timeout。
			Cache = SqliteCacheMode.Default,
			Pooling = pooled
		}.ToString();
	}

	public SqliteConnection Open()
	{
		SqliteConnection sqliteConnection = new SqliteConnection(_connectionString);
		try
		{
			sqliteConnection.Open();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			sqliteCommand.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 5000;";
			sqliteCommand.ExecuteNonQuery();
			// WAL is persistent for the file. Foreign keys and timeout are connection-local.
			if (!_pooled || !_walReady)
			{
				lock (_walGate)
				{
					if (!_pooled || !_walReady)
					{
						sqliteCommand.CommandText = "PRAGMA journal_mode = WAL;";
						_walReady = string.Equals(sqliteCommand.ExecuteScalar() as string, "wal", System.StringComparison.OrdinalIgnoreCase);
					}
				}
			}
			return sqliteConnection;
		}
		catch
		{
			sqliteConnection.Dispose();
			throw;
		}
	}
}
