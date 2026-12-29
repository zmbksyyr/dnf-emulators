namespace DNFOrigin.Consumable;

public static partial class ConsumableTypeTable
{
    private static readonly Lazy<Dictionary<string, ConsumableTypeRow>> Index = new(Build);

    /// <summary>Rows for all 79 stackable types observed in the archive's item census.</summary>
    public static IReadOnlyList<ConsumableTypeRow> Rows => All;

    



    private static readonly HashSet<string> Unlimited = new(StringComparer.Ordinal)
    {
        "[unlimited waste]",
        "[unlimited town and dungeon]",
        "[unlimited etc]",
    };

    public static bool TryGet(string? type, out ConsumableTypeRow row)
    {
        row = null!;
        if (string.IsNullOrEmpty(type))
        {
            return false;
        }
        return Index.Value.TryGetValue(type, out row!);
    }

    public static bool IsUnlimitedType(string type) => Unlimited.Contains(type);

    private static Dictionary<string, ConsumableTypeRow> Build()
    {
        var map = new Dictionary<string, ConsumableTypeRow>(All.Length, StringComparer.Ordinal);
        foreach (var row in All)
        {
            // Duplicate keys would silently hide a type; fail loudly instead.
            if (!map.TryAdd(row.Type, row))
            {
                throw new InvalidOperationException($"Duplicate stackable type in matrix: {row.Type}");
            }
        }
        return map;
    }
}
