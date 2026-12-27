using System.IO;
using System.Text.Json;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public static class Cn110MarketMaterialsR30
{
    public static string? Name(PvfContentRecord? record,System.Func<string?,string> expand)
    {
        if(record==null || !record.Sections.TryGetProperty("[name]",out var values) ||
            values.ValueKind!=JsonValueKind.Array || values.GetArrayLength()!=1 ||
            values[0].ValueKind!=JsonValueKind.Array || values[0].GetArrayLength()!=1 ||
            values[0][0].ValueKind!=JsonValueKind.String) return null;
        string name=expand(values[0][0].GetString()).Trim();
        if(name.Length is <1 or >64 || name.Contains("::",System.StringComparison.Ordinal)) return null;
        foreach(char c in name) if(char.IsControl(c)) return null;
        return name;
    }
    public static uint Limit(PvfContentRecord? record,uint fallback)
    {
        if (record==null || record.Id is <2 or >uint.MaxValue || !SqliteAccountMaterialStore.Contains((uint)record.Id)) return 0;
        try
        {
            var rule=PvfStackableInventoryRules.Read(record);
            var attach=PvfUpgradeTicket.Values(record,"[attach type]");
            if (rule.Type!="[material]" || rule.ExpirationLocal.HasValue || rule.MonthlyDeletion ||
                record.Sections.TryGetProperty("[trade limit]",out _) || attach.Length!=1 ||
                attach[0].ValueKind!=JsonValueKind.String || attach[0].GetString()!="[trade]") return 0;
            return rule.StackLimit ?? fallback;
        }
        catch (System.Exception ex) when(ex is InvalidDataException or System.InvalidOperationException or System.FormatException or System.OverflowException)
        { return 0; }
    }
}
