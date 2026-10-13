using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Minimal storage contract for the foundation; no migrated player schema.</summary>
public sealed partial class SqliteStateStore : IStateStore, ICounterStore, ILocalEntryStore
{
    private readonly string _connectionString;
    private readonly ILocalAssetCarryPolicy? _currentCarryPolicy;
    public SqliteStateStore(string path,ILocalAssetCarryPolicy? carryPolicy=null)
    {
        _currentCarryPolicy=carryPolicy;
        path = Path.GetFullPath(path);
        SqliteWindowsLoader.Register();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = SqliteWindowsLoader.DatabasePath(path), Pooling = false, ForeignKeys = true }.ToString();
    }
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        using var db = new SqliteConnection(_connectionString); await db.OpenAsync(cancellationToken);
        await SqliteSchemaMigrations.InitializeAsync(db, NextSchemaModule.Foundation, cancellationToken);
    }
    public async Task WriteBatchAsync(IReadOnlyList<StateValue> values, CancellationToken cancellationToken)
    {
        using var db = new SqliteConnection(_connectionString); await db.OpenAsync(cancellationToken);
        using var transaction = db.BeginTransaction();
        try
        {
            foreach (var value in values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var command = db.CreateCommand(); command.Transaction = transaction;
                command.CommandText = "INSERT INTO foundation_state(key,value) VALUES($key,$value) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
                command.Parameters.AddWithValue("$key", value.Key); command.Parameters.AddWithValue("$value", value.Value);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested(); await transaction.CommitAsync(cancellationToken);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None); throw; }
    }
    public async Task<string?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        using var db = new SqliteConnection(_connectionString); await db.OpenAsync(cancellationToken);
        using var command = db.CreateCommand(); command.CommandText = "SELECT value FROM foundation_state WHERE key=$key";
        command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }
}
