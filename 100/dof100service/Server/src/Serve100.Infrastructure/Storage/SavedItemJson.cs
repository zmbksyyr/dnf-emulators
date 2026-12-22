using System.Collections.Concurrent;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

/// <summary>Every save reads the whole inventory several times, almost always the same text. The decoded
/// records are immutable, so equal text can share one. Text is the only key: an edited row is another entry.</summary>
internal static class SavedItemJson
{
    private const int Capacity=8192;
    internal static LocalItemTemplate? Template(string json)=>Memo<LocalItemTemplate>.Read(json);
    internal static LocalItemAttributes? Attributes(string json)=>Memo<LocalItemAttributes>.Read(json);

    private static class Memo<T> where T:class
    {
        private static readonly ConcurrentDictionary<string,T> Values=new(StringComparer.Ordinal);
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
