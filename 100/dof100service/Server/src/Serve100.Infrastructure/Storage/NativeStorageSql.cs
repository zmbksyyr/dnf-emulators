using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

/// <summary>Only static SQL from this store uses the extension namespace. Bound player values are never rewritten.</summary>
public static partial class NativeStorageSql
{
    [GeneratedRegex(@"\b(?:foundation_state|local_(?:entry_accounts|entry_characters|asset_sequences|shared_material_assets|cash_purchases|name_reservations|account_character_services|account_battle_pass|fate_exchange_purchases|weapon_assets|character_receipts|receipt_heads|receipt_entries|receipt_index|item_assets|account_premium|character_social|character_social_target|equipped_weapons)|next_(?:schema_metadata|schema_modules|weapon_account_cargo|item_account_cargo|item_common_inventory|item_fate_collection|character_receipts_insert|receipt_(?:insert|update|delete|replace|unindex|reinsert)|equipped_weapons_(?:delete|insert|update)|fate_exchange_no_(?:delete|update)|legacy_receipts_update))\b",RegexOptions.CultureInvariant)]
    private static partial Regex Names();

    // The same command literals are used for every combat transaction. Generated
    // SQL has no permanent owner here and leaves the cache with its source string.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string,string> Commands=new();
    public static string Rewrite(string sql)=>Commands.GetValue(sql,static text=>Names().Replace(text,"s9a1_$0"));

    internal sealed class PlayersConnection(string connectionString,SemaphoreSlim writeQueue):StoreConnection(connectionString,writeQueue)
    { }

    private sealed class PlayersCommand:SqliteCommand
    {
        [AllowNull]
        public override string CommandText
        {
            get=>base.CommandText;
            set=>base.CommandText=value is null?null:Rewrite(value);
        }
    }
    internal static SqliteCommand StoreCommand(this SqliteConnection db)
        =>db is PlayersConnection?new PlayersCommand{Connection=db}:db.CreateCommand();

}
