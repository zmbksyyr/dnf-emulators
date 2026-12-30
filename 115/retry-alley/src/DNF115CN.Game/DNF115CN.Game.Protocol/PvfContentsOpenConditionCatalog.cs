using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

/// <summary>Current compiled content-entry requirements for explicitly integrated consumers.</summary>
public sealed class PvfContentsOpenConditionCatalog
{
    public const string Path = "etc/contentsopencondition.ctp";
    public const string TrainingRoomName = "open_training_room";

    public sealed record TrainingRoomRule(int MinimumLevel, IReadOnlyList<uint> CompletedQuests)
    {
        public bool Allows(int level, IReadOnlySet<uint> completedQuests)
        {
            ArgumentNullException.ThrowIfNull(completedQuests);
            return level >= MinimumLevel && CompletedQuests.All(completedQuests.Contains);
        }
    }

    public sealed record DungeonEntryRule(int MinimumLevel, uint MinimumFame,
        IReadOnlyList<uint> CompletedQuests, IReadOnlyList<uint> AcceptedQuests)
    {
        public bool Allows(int level, uint fame, IReadOnlySet<uint> completedQuests,
            IReadOnlySet<uint> acceptedQuests)
        {
            ArgumentNullException.ThrowIfNull(completedQuests);
            ArgumentNullException.ThrowIfNull(acceptedQuests);
            return level >= MinimumLevel && fame >= MinimumFame &&
                CompletedQuests.All(completedQuests.Contains) && AcceptedQuests.All(acceptedQuests.Contains);
        }
    }

    public IReadOnlyDictionary<uint, DungeonEntryRule> Dungeons { get; }
    public TrainingRoomRule TrainingRoom { get; }
    public string Fingerprint { get; }

    public PvfContentsOpenConditionCatalog(Func<string, PvfCompiledTable> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        PvfCompiledTable table = read(Path);
        if (!string.Equals(table.Path, Path, StringComparison.OrdinalIgnoreCase))
            throw Bad("Unexpected source path");
        if (table.Records.Select(r => r.Index).Distinct().Count() != table.Records.Length)
            throw Bad("Duplicate record index");
        PvfCompiledRecord name = One(table.Records.Where(r => r.Name == "[name]" &&
            r.Cells.Length == 1 && r.Cells[0].Tag == 1 && r.Cells[0].Text == TrainingRoomName));
        PvfCompiledRecord root = One(table.Records.Where(r => r.Index == name.Parent));
        if (root.Parent != -1 || root.Name != "[contents]" || root.Cells.Length != 0)
            throw Bad("Invalid training-room root");
        PvfCompiledRecord[] members = table.Records.Where(r => r.Parent == root.Index).ToArray();
        if (members.Length != 2) throw Bad("Unexpected training-room members");
        PvfCompiledRecord condition = One(members.Where(r => r.Name == "[open condition]"));
        if (condition.Cells.Length != 0) throw Bad("Invalid training-room condition");
        PvfCompiledRecord[] requirements = table.Records.Where(r => r.Parent == condition.Index).ToArray();
        if (requirements.Length != 2) throw Bad("Unexpected training-room requirements");
        PvfCompiledRecord level = One(requirements.Where(r => r.Name == "[level]"));
        PvfCompiledRecord quests = One(requirements.Where(r => r.Name == "[quest clear]"));
        if (level.Cells.Length != 1 || quests.Cells.Length == 0 ||
            table.Records.Any(r => r.Parent == level.Index || r.Parent == quests.Index))
            throw Bad("Invalid training-room requirement shape");
        int minimum = PositiveInteger(level.Cells[0]);
        uint[] completed = quests.Cells.Select(c => checked((uint)PositiveInteger(c))).ToArray();
        if (completed.Distinct().Count() != completed.Length) throw Bad("Duplicate completed quest");
        TrainingRoom = new TrainingRoomRule(minimum, Array.AsReadOnly(completed));
        var dungeons = new Dictionary<uint, DungeonEntryRule>();
        foreach (PvfCompiledRecord dungeonName in table.Records.Where(r => r.Name == "[name]" &&
            r.Cells.Length == 1 && r.Cells[0].Tag == 1 && r.Cells[0].Text is string text &&
            text.Length > 0 && text.All(c => c >= '0' && c <= '9')))
        {
            string text = dungeonName.Cells[0].Text!;
            if (!uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint dungeon) ||
                dungeon == 0 || text != dungeon.ToString(CultureInfo.InvariantCulture))
                throw Bad("Invalid numeric dungeon name");
            PvfCompiledRecord dungeonRoot = One(table.Records.Where(r => r.Index == dungeonName.Parent));
            if (dungeonRoot.Parent != -1 || dungeonRoot.Name != "[contents]" || dungeonRoot.Cells.Length != 0)
                throw Bad("Invalid dungeon root");
            PvfCompiledRecord[] dungeonMembers = table.Records.Where(r => r.Parent == dungeonRoot.Index).ToArray();
            if (dungeonMembers.Length != 2 || dungeonMembers.Count(r => r.Name == "[name]") != 1)
                throw Bad("Unexpected dungeon members");
            PvfCompiledRecord open = One(dungeonMembers.Where(r => r.Name == "[open condition]"));
            if (open.Cells.Length != 0) throw Bad("Invalid dungeon open condition");
            PvfCompiledRecord[] fields = table.Records.Where(r => r.Parent == open.Index).ToArray();
            if (fields.Any(r => r.Name is not ("[level]" or "[fame]" or "[quest clear]" or "[quest accept]")) ||
                fields.GroupBy(r => r.Name).Any(g => g.Count() != 1) ||
                table.Records.Any(r => fields.Any(f => r.Parent == f.Index)))
                throw Bad("Unexpected dungeon requirement shape");
            PvfCompiledRecord levelField = One(fields.Where(r => r.Name == "[level]"));
            PvfCompiledRecord fameField = One(fields.Where(r => r.Name == "[fame]"));
            if (levelField.Cells.Length != 1 || fameField.Cells.Length != 1)
                throw Bad("Invalid dungeon threshold shape");
            uint[] cleared = QuestIds(fields.SingleOrDefault(r => r.Name == "[quest clear]"));
            uint[] accepted = QuestIds(fields.SingleOrDefault(r => r.Name == "[quest accept]"));
            var rule = new DungeonEntryRule(PositiveInteger(levelField.Cells[0]),
                checked((uint)NonNegativeInteger(fameField.Cells[0])), Array.AsReadOnly(cleared), Array.AsReadOnly(accepted));
            if (!dungeons.TryAdd(dungeon, rule)) throw Bad("Duplicate dungeon name");
        }
        Dungeons = new ReadOnlyDictionary<uint, DungeonEntryRule>(dungeons);
        Fingerprint = table.Sha256;
    }

    private static uint[] QuestIds(PvfCompiledRecord? record)
    {
        uint[] ids = record?.Cells.Select(c => checked((uint)PositiveInteger(c))).ToArray() ?? Array.Empty<uint>();
        if (ids.Distinct().Count() != ids.Length) throw Bad("Duplicate dungeon quest");
        return ids;
    }

    private static int NonNegativeInteger(PvfCompiledCell cell)
    {
        if (cell.Tag is not (4 or 5) || cell.Number is not double value ||
            !double.IsFinite(value) || value < 0 || value > int.MaxValue || value != Math.Truncate(value))
            throw Bad("Invalid non-negative integer");
        return checked((int)value);
    }

    private static PvfCompiledRecord One(IEnumerable<PvfCompiledRecord> records)
    {
        PvfCompiledRecord[] matches = records.ToArray();
        if (matches.Length != 1) throw Bad("Missing or duplicate contents-open node");
        return matches[0];
    }

    private static int PositiveInteger(PvfCompiledCell cell)
    {
        if (cell.Tag is not (4 or 5) || cell.Number is not double value ||
            !double.IsFinite(value) || value < 1 || value > int.MaxValue || value != Math.Truncate(value))
            throw Bad("Invalid positive integer");
        return checked((int)value);
    }

    private static InvalidDataException Bad(string message) => new("Content-entry requirements: " + message);
}
