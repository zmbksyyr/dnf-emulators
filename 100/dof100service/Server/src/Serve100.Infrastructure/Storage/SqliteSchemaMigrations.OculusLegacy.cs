using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal static partial class SqliteSchemaMigrations
{
    private static bool IsLegacyOculusBranch(SqliteConnection db,SqliteTransaction tx,IReadOnlyDictionary<string,int> versions)
        =>versions.GetValueOrDefault("local-entry")==14
            &&Scalar(db,tx,"SELECT COUNT(*) FROM pragma_table_info('local_entry_accounts') WHERE name='oculus_guide_bindings_json'")==1;

    private static async Task<string?> NormalizeLegacyOculusBranchAsync(SqliteConnection db,SqliteTransaction tx,
        Dictionary<string,int> versions,CancellationToken token)
    {
        if(!IsLegacyOculusBranch(db,tx,versions))return null;
        ValidateCatalog(db,tx,versions,marked:true);
        string saved;
        using(var read=db.CreateCommand())
        {
            read.Transaction=tx;read.CommandText="SELECT oculus_guide_bindings_json FROM local_entry_accounts WHERE account='local'";
            saved=(string)(await read.ExecuteScalarAsync(token)??throw Invalid("Legacy Oculus account is absent"));
        }
        LocalOculusGuideBindingRules.Validate(JsonSerializer.Deserialize<ImmutableArray<LocalOculusGuideBinding>>(saved));
        // Reappend at canonical v23 so the reference schema and column ordering
        // match fresh and mainline databases. A dependent external object rejects
        // DROP COLUMN and rolls the entire migration back instead of being removed.
        await ExecuteAsync(db,tx,"ALTER TABLE local_entry_accounts DROP COLUMN oculus_guide_bindings_json;",token);
        await ExecuteAsync(db,tx,"UPDATE next_schema_modules SET version=13 WHERE module='local-entry' AND version=14;",token);
        versions["local-entry"]=13;return saved;
    }

    private static async Task RestoreLegacyOculusBindingsAsync(SqliteConnection db,SqliteTransaction tx,string saved,CancellationToken token)
    {
        var original=JsonSerializer.Deserialize<ImmutableArray<LocalOculusGuideBinding>>(saved);
        LocalOculusGuideBindingRules.Validate(original);
        using var update=db.CreateCommand();update.Transaction=tx;
        update.CommandText="UPDATE local_entry_accounts SET oculus_guide_bindings_json=$saved WHERE account='local'";
        update.Parameters.AddWithValue("$saved",saved);
        if(await update.ExecuteNonQueryAsync(token)!=1)throw Invalid("Legacy Oculus account changed during schema upgrade");
    }
}
