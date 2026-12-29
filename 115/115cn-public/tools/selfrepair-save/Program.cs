using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

// Installed beside the signed server DLLs. Never accept a live save as the migration target.
try
{
    if (args.Length != 1) return 2;
    var file = new FileInfo(args[0]);
    if (file.Name != "candidate.db" || !file.Exists || file.Directory is not { } dir ||
        !dir.Name.StartsWith(".selfrepair-", StringComparison.Ordinal) ||
        !Guid.TryParseExact(dir.Name[".selfrepair-".Length..], "N", out _) ||
        ((dir.Attributes | file.Attributes) & FileAttributes.ReparsePoint) != 0) return 2;
    var factory = new SqliteConnectionFactory(file.FullName);
    using (var db = factory.Open())
    using (var cmd = db.CreateCommand())
    {
        cmd.CommandText = "SELECT max(version) FROM schema_version";
        if (Convert.ToInt32(cmd.ExecuteScalar()) is < 72 or >= 83) return 3;
    }
    if (new SqliteBootstrapStore(factory).Migrate() != 83) return 4;
    factory.ClearPool();
    // Derive the expected columns from this exact build, never from a player database.
    var fresh = new SqliteConnectionFactory(Path.Combine(dir.FullName, "reference.db"));
    if (new SqliteBootstrapStore(fresh).Migrate() != 83) return 5;
    fresh.ClearPool();
    return 0;
}
catch
{
    // No exception text, SQL, paths or player data in reports.
    return 1;
}
