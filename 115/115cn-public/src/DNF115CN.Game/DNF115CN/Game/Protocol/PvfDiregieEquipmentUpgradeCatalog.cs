using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed class PvfDiregieEquipmentUpgradeCatalog
{
    public const string Path = "contents/system/diregieequipmentupgrade/diregieequipmentupgrade.ctp";

    public sealed record QualityWeight(int Increment, int Weight);

    public sealed record Group(
        uint Mode,
        string Name,
        uint Gold,
        IReadOnlyDictionary<uint, uint> Upgrades,
        IReadOnlyDictionary<uint, uint> Materials,
        IReadOnlyDictionary<uint, uint> Substitutes,
        IReadOnlyList<QualityWeight> QualityControl);

    public IReadOnlyDictionary<uint, Group> Groups { get; }
    public string RulesHash { get; }
    public int UnlockMaxQuality { get; }
    public int BigSuccessRate { get; }
    public long QualityTotalWeight { get; }

    public PvfDiregieEquipmentUpgradeCatalog(Func<string, byte[]> raw)
    {
        byte[] data = raw(Path);
        RulesHash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        PvfCtpTable table = new PvfCtpTable(data);
        PvfCtpTable.Record root = table.Single("[upgrade groups]");
        IReadOnlyList<PvfCtpTable.Record> groups = table.Children(root, "[group]");
        if (groups == null || groups.Count != 5)
        {
            throw new InvalidDataException("Invalid Diregie upgrade groups");
        }
        Dictionary<uint, Group> dictionary = new Dictionary<uint, Group>();
        int unlockLimit = 0;
        List<QualityWeight>? unlockControl = null;
        foreach (PvfCtpTable.Record group in groups)
        {
            PvfCtpTable.Record required = table.Child(group, "[required item]");
            PvfCtpTable.Record typeRecord = table.Child(group, "[upgrade type]");
            string name = typeRecord.Values.Length == 1 ? (typeRecord.Values[0].Text ?? "") : "";
            uint mode = name switch
            {
                "weapon" => 1u,
                "weapon unlock" => 2u,
                "protective equipment" => 3u,
                "mileage protective equipment" => 4u,
                "boost up character equipment free" => 5u,
                _ => throw new InvalidDataException("Unknown Diregie upgrade type")
            };
            uint gold = 0;
            PvfCtpTable.Record? goldRecord = table.OptionalChild(required, "[gold]");
            if (goldRecord != null)
            {
                if (goldRecord.Values.Length != 1 || goldRecord.Values[0].Integer < 0)
                {
                    throw new InvalidDataException("Invalid Diregie required gold");
                }
                gold = (uint)goldRecord.Values[0].Integer;
            }
            IReadOnlyDictionary<uint, uint> upgrades = Pairs(table.Child(group, "[upgrade items]"), "upgrade items", allowSelf: false, allowEmpty: false);
            IReadOnlyDictionary<uint, uint> materials = Pairs(table.OptionalChild(required, "[materials]"), "materials", allowSelf: true, allowEmpty: false);
            IReadOnlyDictionary<uint, uint> substitutes = Pairs((goldRecord != null) ? table.OptionalChild(goldRecord, "[substitute materials]") : null, "substitute materials", allowSelf: true, allowEmpty: true);
            List<QualityWeight> qualityControl = new List<QualityWeight>();
            if (mode == 2)
            {
                if (unlockControl != null)
                {
                    throw new InvalidDataException("Repeated Diregie unlock option");
                }
                PvfCtpTable.Record option = table.Child(group, "[unlock option]");
                PvfCtpTable.Record qualityGroup = table.Child(option, "[quality group]");
                if (qualityGroup.Values.Length != 2)
                {
                    throw new InvalidDataException("Invalid Diregie unlock range");
                }
                int minimum = qualityGroup.Values[0].Integer;
                int maximum = qualityGroup.Values[1].Integer;
                if (minimum != 0 || maximum < 1 || maximum > 10000)
                {
                    throw new InvalidDataException("Invalid Diregie unlock range");
                }
                unlockLimit = maximum;
                PvfCtpTable.Record controlRecord = table.Child(option, "[quality control]");
                IReadOnlyDictionary<uint, uint> control = Pairs(controlRecord, "quality control", allowSelf: true, allowEmpty: false);
                foreach (KeyValuePair<uint, uint> pair in control)
                {
                    qualityControl.Add(new QualityWeight(checked((int)pair.Key), checked((int)pair.Value)));
                }
                PvfCtpTable.Record ability = table.Child(option, "[quality ability]");
                if (ability.Values.Length != checked(maximum * 2 + 2))
                {
                    throw new InvalidDataException("Missing Diregie quality ability levels");
                }
                PvfCtpTable.Record color = table.Child(option, "[quality value color]");
                if (color.Values.Length != 1 || string.IsNullOrEmpty(color.Values[0].Text))
                {
                    throw new InvalidDataException("Missing Diregie quality color");
                }
                unlockControl = qualityControl;
            }
            if (!dictionary.TryAdd(mode, new Group(mode, name, gold, upgrades, materials, substitutes, qualityControl.ToArray())))
            {
                throw new InvalidDataException("Duplicate Diregie upgrade type");
            }
        }
        PvfCtpTable.Record etc = table.Single("[etc option]");
        int unlockMaxQuality = SingleInt(table.Child(etc, "[unlock max quality]"), "unlock max quality");
        int bigSuccessRate = SingleInt(table.Child(etc, "[big success rate]"), "big success rate");
        if (unlockControl == null || unlockControl.Count == 0 || unlockMaxQuality < 0 || unlockMaxQuality != unlockLimit || bigSuccessRate <= 0)
        {
            throw new InvalidDataException("Incomplete Diregie catalogue");
        }
        long total = 0;
        foreach (QualityWeight entry in unlockControl)
        {
            if (entry.Increment <= 0 || entry.Weight <= 0)
            {
                throw new InvalidDataException("Invalid Diregie quality weights");
            }
            total = checked(total + entry.Weight);
        }
        if (total <= 0 || total > int.MaxValue)
        {
            throw new InvalidDataException("Invalid Diregie quality weights");
        }
        Groups = dictionary.ToFrozenDictionary();
        UnlockMaxQuality = unlockMaxQuality;
        BigSuccessRate = bigSuccessRate;
        QualityTotalWeight = total;
    }

    private static int SingleInt(PvfCtpTable.Record record, string name)
    {
        if (record.Values.Length != 1)
        {
            throw new InvalidDataException($"Invalid Diregie {name}");
        }
        return record.Values[0].Integer;
    }

    private static IReadOnlyDictionary<uint, uint> Pairs(PvfCtpTable.Record? record, string name, bool allowSelf, bool allowEmpty)
    {
        Dictionary<uint, uint> dictionary = new Dictionary<uint, uint>();
        if (record == null)
        {
            if (!allowEmpty)
            {
                throw new InvalidDataException($"Missing Diregie {name}");
            }
            return dictionary.ToFrozenDictionary();
        }
        if (record.Values.Length == 0 || record.Values.Length % 2 != 0)
        {
            throw new InvalidDataException($"Malformed Diregie {name}");
        }
        for (int i = 0; i < record.Values.Length; i += 2)
        {
            int first = record.Values[i].Integer;
            int second = record.Values[i + 1].Integer;
            if (first <= 0 || second <= 0 || (!allowSelf && first == second))
            {
                throw new InvalidDataException($"Invalid Diregie {name} entry");
            }
            if (!dictionary.TryAdd((uint)first, (uint)second))
            {
                throw new InvalidDataException($"Repeated Diregie {name} entry {first}");
            }
        }
        return dictionary.ToFrozenDictionary();
    }
}
