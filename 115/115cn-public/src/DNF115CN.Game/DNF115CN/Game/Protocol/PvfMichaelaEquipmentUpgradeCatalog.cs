using System;
using System.Collections.Generic;
using System.Collections.Frozen;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfMichaelaEquipmentUpgradeCatalog
{
    public const string Path = "contents/system/michaelaequipmentupgrade/michaelaequipmentupgrade.ctp";

    public sealed record Group(
        uint Type,
        string Name,
        uint Gold,
        IReadOnlyDictionary<uint, uint> Upgrades,
        IReadOnlyDictionary<uint, uint> Materials,
        IReadOnlyDictionary<uint, uint> Substitutes);

    public IReadOnlyDictionary<uint, Group> Groups { get; }

    public PvfMichaelaEquipmentUpgradeCatalog(Func<string, byte[]> raw)
    {
        PvfCtpTable table = new PvfCtpTable(raw(Path));
        PvfCtpTable.Record root = table.Single("[upgrade groups]");
        IReadOnlyList<PvfCtpTable.Record> groups = table.Children(root, "[group]");
        if (groups == null || groups.Count != 4)
        {
            throw new InvalidDataException("Invalid Michaela upgrade groups");
        }
        Dictionary<uint, Group> dictionary = new Dictionary<uint, Group>();
        foreach (PvfCtpTable.Record group in groups)
        {
            PvfCtpTable.Record required = table.Child(group, "[required item]");
            PvfCtpTable.Record typeRecord = table.Child(group, "[upgrade type]");
            string name = typeRecord.Values.Length == 1 ? (typeRecord.Values[0].Text ?? "") : "";
            uint type = name switch
            {
                "protective equipment" => 1u,
                "delezie protective equipment" => 2u,
                "mileage protective equipment" => 3u,
                "mileage delezie protective equipment" => 4u,
                _ => throw new InvalidDataException("Unknown Michaela upgrade type")
            };
            uint gold = 0;
            PvfCtpTable.Record? goldRecord = table.OptionalChild(required, "[gold]");
            if (goldRecord != null)
            {
                if (goldRecord.Values.Length != 1 || goldRecord.Values[0].Integer < 0)
                {
                    throw new InvalidDataException("Invalid Michaela required gold");
                }
                gold = (uint)goldRecord.Values[0].Integer;
            }
            IReadOnlyDictionary<uint, uint> upgrades = Pairs(table.OptionalChild(group, "[upgrade items]"), "upgrade items", allowSelf: false);
            IReadOnlyDictionary<uint, uint> materials = Pairs(table.OptionalChild(required, "[materials]"), "materials", allowSelf: true);
            IReadOnlyDictionary<uint, uint> substitutes = Pairs((goldRecord != null) ? table.OptionalChild(goldRecord, "[substitute materials]") : null, "substitute materials", allowSelf: true);
            if (!dictionary.TryAdd(type, new Group(type, name, gold, upgrades, materials, substitutes)))
            {
                throw new InvalidDataException("Duplicate Michaela upgrade type");
            }
        }
        Groups = dictionary.ToFrozenDictionary();
    }

    private static IReadOnlyDictionary<uint, uint> Pairs(PvfCtpTable.Record? record, string name, bool allowSelf)
    {
        Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
        if (record == null)
        {
            return dictionary.ToFrozenDictionary();
        }
        if (record.Values.Length == 0 || record.Values.Length % 2 != 0)
        {
            throw new InvalidDataException($"Malformed Michaela {name}");
        }
        for (int i = 0; i < record.Values.Length; i += 2)
        {
            int first = record.Values[i].Integer;
            int second = record.Values[i + 1].Integer;
            if (first <= 0 || second <= 0 || (!allowSelf && first == second))
            {
                throw new InvalidDataException($"Invalid Michaela {name} entry");
            }
            if (!dictionary.TryAdd((uint)first, (uint)second))
            {
                throw new InvalidDataException($"Repeated Michaela {name} entry {first}");
            }
        }
        return dictionary.ToFrozenDictionary();
    }
}
