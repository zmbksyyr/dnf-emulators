using System;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteConnectionFactory
{
	private readonly string _connectionString;
	private int _walInitialized;

    public Cn110PlayTasksR28? PlayTasks { get; set; }

	public string DatabasePath { get; }

	public SqliteConnectionFactory(string databasePath)
	{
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
			Cache = SqliteCacheMode.Default,
			Pooling = true
		}.ToString();
	}

	public SqliteConnection Open()
	{
		SqliteConnection sqliteConnection = new SqliteConnection(_connectionString);
		try
		{
			sqliteConnection.Open();
			using SqliteCommand sqliteCommand = sqliteConnection.CreateCommand();
			if (System.Threading.Interlocked.Exchange(ref _walInitialized, 1) == 0)
			{
				sqliteCommand.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY; PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 10000;";
			}
			else
			{
				sqliteCommand.CommandText = "PRAGMA foreign_keys = ON; PRAGMA busy_timeout = 10000; PRAGMA synchronous = NORMAL; PRAGMA temp_store = MEMORY;";
			}
			sqliteCommand.ExecuteNonQuery();
			return sqliteConnection;
		}
		catch
		{
			sqliteConnection.Dispose();
			throw;
		}
	}

	public void ClearPool()
	{
		ClearPoolsForPath(DatabasePath);
	}

	/// <summary>
	/// Clears only the SQLite connection pools associated with <paramref name="databasePath"/>
	/// (covering both ReadWriteCreate and ReadOnly modes such as <see cref="PvfContentStore"/>)
	/// without disturbing active pools belonging to other databases running in parallel.
	/// </summary>
	public static void ClearPoolsForPath(string? databasePath)
	{
		if (string.IsNullOrWhiteSpace(databasePath))
		{
			return;
		}
		string fullPath = Path.GetFullPath(databasePath);
		string[] variants =
		[
			new SqliteConnectionStringBuilder { DataSource = fullPath, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Default, Pooling = true }.ToString(),
			new SqliteConnectionStringBuilder { DataSource = fullPath, Mode = SqliteOpenMode.ReadOnly, Pooling = true }.ToString(),
			new SqliteConnectionStringBuilder { DataSource = fullPath, Mode = SqliteOpenMode.ReadOnly, Cache = SqliteCacheMode.Default, Pooling = true }.ToString(),
			new SqliteConnectionStringBuilder { DataSource = fullPath, Mode = SqliteOpenMode.ReadWrite, Pooling = true }.ToString(),
			new SqliteConnectionStringBuilder { DataSource = fullPath }.ToString(),
		];
		foreach (string cs in variants.Distinct(StringComparer.Ordinal))
		{
			using SqliteConnection connection = new SqliteConnection(cs);
			SqliteConnection.ClearPool(connection);
		}
	}

	public static void ClearPoolsInDirectory(string? directoryPath)
	{
		if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
		{
			return;
		}
		foreach (string file in Directory.EnumerateFiles(directoryPath, "*.db", SearchOption.AllDirectories))
		{
			ClearPoolsForPath(file);
		}
	}
}
