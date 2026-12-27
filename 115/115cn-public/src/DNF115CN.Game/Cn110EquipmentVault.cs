using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class Cn110EquipmentVault(SqliteDungeonGuideStore settings, Lazy<ushort> defaultFlags, Cn115Storage storage)
{
    public const string Path = "etc/unifiedoption/unifiedoption.ctp";
    const int Setting = 125;
    public Cn115Storage Storage => storage;

    public bool Enabled(CharacterRecord character)
    {
        var saved = settings.Read(character.AccountId, character.Id).SingleOrDefault(row => row.Key == Setting);
        if (saved != null) return (saved.Value & 4) != 0;
        try { return (defaultFlags.Value & 4) != 0; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or PvfFormatException) { return false; }
    }

    public static ushort ReadDefault(PvfCompiledTable table)
    {
        var matches = table.Named("[option]").Where(row => row.Parent == -1 &&
            OwnsTag(row, "[group type]", "system charac normal") && OwnsTag(row, "[save type]", "charac"))
            .SelectMany(row => Children(row, "[dbkey]")).Take(2).ToArray();
        const int at = Setting * 5;
        if (matches is not [var keys] || keys.Cells.Length < at + 5 || keys.Cells[at].Text != "UIIS" ||
            keys.Cells[at + 1].Number is not double value || !double.IsFinite(value) || value != Math.Truncate(value) ||
            value < short.MinValue || value > ushort.MaxValue)
            throw new InvalidDataException("Unknown character vault payment option");
        return unchecked((ushort)(int)value);

        IEnumerable<PvfCompiledRecord> Children(PvfCompiledRecord parent, string name) =>
            table.Records.Where(r => r.Parent == parent.Index && r.Name == name);
        bool OwnsTag(PvfCompiledRecord parent, string name, string token) =>
            Children(parent, name).Take(2).ToArray() is [var row] && row.Cells is [var cell] && cell.Text == token;
    }

    public static Cn110ArmoryCosts.Payment Quote(Cn115Inventory inventory, SqliteInventoryStore store,
        Cn115ShopInventory delivery, Cn115BootstrapOptions options, CharacterRecord character,
        IReadOnlyList<InventoryItemRecord> owned, IReadOnlyDictionary<uint, long> costs)
    {
        if (costs.Count > 0 && inventory.EquipmentVault is {} vault && vault.Enabled(character))
            return new Cn110ArmoryCosts(store, delivery, options, options.PermitSelectedVaultMaterials ? vault.Storage : null).Quote(character, owned, costs);
        return new(new Cn115EquipmentCosts(store, delivery, options).Quote(character, owned, costs), []);
    }
}

public sealed partial class Cn115Inventory
{
    public Cn110EquipmentVault? EquipmentVault { get; set; }
}
