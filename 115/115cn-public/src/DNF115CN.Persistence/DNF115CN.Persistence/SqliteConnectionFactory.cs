using System.IO;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Persistence;

public sealed class SqliteConnectionFactory
{
	private readonly string _connectionString;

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
			Cache = SqliteCacheMode.Shared,
			Pooling = false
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
			return sqliteConnection;
		}
		catch
		{
			sqliteConnection.Dispose();
			throw;
		}
	}
}
