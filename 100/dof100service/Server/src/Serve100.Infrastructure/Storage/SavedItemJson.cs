using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SQLitePCL;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Every save reads the whole inventory several times, almost always the same text. The decoded
/// records are immutable, so equal text can share one. Text is the only key: an edited row is another entry.</summary>
internal static class SavedItemJson
{
    private const int Capacity=8192;
    internal static LocalItemTemplate? Template(string json)=>Memo<LocalItemTemplate>.Read(json);
    internal static LocalItemAttributes? Attributes(string json)=>Memo<LocalItemAttributes>.Read(json);
    internal static LocalItemTemplate? Template(SqliteDataReader reader,int ordinal)=>Memo<LocalItemTemplate>.Read(reader,ordinal);
    internal static LocalItemAttributes? Attributes(SqliteDataReader reader,int ordinal)=>Memo<LocalItemAttributes>.Read(reader,ordinal);

    private static class Memo<T> where T:class
    {
        private static readonly ConcurrentDictionary<string,T> Values=new(StringComparer.Ordinal);
        // The SQLite span lives only until the next step or column conversion.
        // Match every byte before reusing a value, even at the same revision.
        private sealed record Entry(byte[] Text,T Value);
        private static readonly Entry?[] Recent=new Entry?[2048];
        internal static T? Read(SqliteDataReader reader,int ordinal)
        {
            var statement=reader.Handle!;
            if(raw.sqlite3_column_type(statement,ordinal)!=raw.SQLITE_TEXT)return Read(reader.GetString(ordinal));
            var text=raw.sqlite3_column_blob(statement,ordinal);
            if(text.Length>4096)return Read(reader.GetString(ordinal));
            var hash=new HashCode();
            hash.AddBytes(text);
            ref var slot=ref Recent[(uint)hash.ToHashCode()%(uint)Recent.Length];
            var hit=Volatile.Read(ref slot);
            if(hit!=null&&text.SequenceEqual(hit.Text))return hit.Value;
            // Populate from the decoded value. This also keeps the cache key UTF-8
            // even if the database itself stores text in another encoding.
            string json=reader.GetString(ordinal);
            var value=Read(json);
            if(value!=null)Volatile.Write(ref slot,new(System.Text.Encoding.UTF8.GetBytes(json),value));
            return value;
        }
        internal static T? Read(string json)
        {
            if(Values.TryGetValue(json,out var saved))return saved;
            var value=JsonSerializer.Deserialize<T>(json);
            if(value is null)return null;
            if(Values.Count>=Capacity)Values.Clear();
            return Values.GetOrAdd(json,value);
        }
    }
}
