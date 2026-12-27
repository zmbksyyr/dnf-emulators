using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Reviewed native RVAs10d62c0 and10d78a0. Dungeon IDs/materials come from the pinned PVF.
public sealed class Cn110SubjugationCatalog
{
    public sealed record Admission(Dictionary<uint, uint> Materials, ushort Fatigue, ushort MinimumFatigue);
    public sealed record Route(string Content, string Name, uint[][] Stages);
    private readonly Func<uint, IReadOnlyList<PvfToken>> dungeon;
    private readonly Lazy<Route[]> routes;
    private readonly ConcurrentDictionary<uint, Admission?> admissions = new();
    private readonly ushort minimumFatigue;

    public Cn110SubjugationCatalog(Func<uint, IReadOnlyList<PvfToken>> dungeon, Func<string, IReadOnlyList<PvfToken>> read,
        IReadOnlySet<int> knownDungeons, IReadOnlySet<int> knownQuests, ushort minimumFatigue = 1)
    {
        this.dungeon = dungeon; this.minimumFatigue = minimumFatigue;
        routes = new(() => new[] {
            BuildRoute("subjugation:anton", "安徒恩", read("worldmap/antonnormal.wdm"), "anton dungeon", 6),
            BuildRoute("subjugation:luke", "卢克", read("worldmap/luke_normal.wdm"), "normal luke dungeon", 7)
        });
        Route BuildRoute(string content, string name, IReadOnlyList<PvfToken> map, string tag, int stages)
        {
            var rows = PvfGmWorldmap.Entries(map, knownDungeons, knownQuests).Where(e => e.Quest == null)
                .Select(e => (Id: checked((uint)e.Dungeon), Tokens: dungeon((uint)e.Dungeon)))
                .Where(e => Has(e.Tokens, tag) && Has(e.Tokens, "raid normal dungeon") && Has(e.Tokens, "required item"))
                .Select(e => (e.Id, Name: Name(e.Tokens))).DistinctBy(e => e.Id).ToArray();
            return GroupRoute(content, name, rows, stages);
        }
    }

    public Admission? Find(uint id) => admissions.GetOrAdd(id, key => ParseAdmission(dungeon(key), minimumFatigue));
    public Route? FindRoute(uint id) => Find(id) == null ? null : routes.Value.SingleOrDefault(r => r.Stages.Any(s => s.Contains(id)))
        ?? throw new InvalidDataException("该讨伐入口没有可用路线，请从讨伐选图界面进入。");
    private static bool Has(IReadOnlyList<PvfToken> tokens, string key) => tokens.Any(t => t.Kind == 3 && t.Label == key);
    private static string Name(IReadOnlyList<PvfToken> tokens) => PvfSpecialFields.Field(tokens, "name").FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Text))?.Text
        ?? throw new InvalidDataException("Missing subjugation stage name");

    public static Admission? ParseAdmission(IReadOnlyList<PvfToken> tokens, ushort minimumFatigue = 1)
    {
        if (!Has(tokens, "raid normal dungeon") || (!Has(tokens, "normal luke dungeon") &&
            !(Has(tokens, "anton dungeon") && Has(tokens, "designate dungeon difficulty"))) || !Has(tokens, "required item")) return null;
        int[] rows = PvfSpecialFields.Integers(tokens, "required item");
        if (rows.Length == 0 || rows.Length % 3 != 0) throw new InvalidDataException("Missing subjugation required-item rows");
        var materials = new Dictionary<uint, uint>();
        foreach (int[] row in rows.Chunk(3))
        {
            if (row[0] <= 0 || row[1] <= 0 || row[2] != 1) throw new InvalidDataException("Unsupported subjugation required-item row");
            uint item = checked((uint)row[0]); materials[item] = checked(materials.GetValueOrDefault(item) + (uint)row[1]);
        }
        int fatigue = PvfSpecialFields.Integer(tokens, "use fatigue only start dungeon");
        int minimum = PvfSpecialFields.OptionalInteger(tokens, "minimum enter fatigue") ?? minimumFatigue;
        if (PvfSpecialFields.OptionalInteger(tokens, "enter without fatigue") > 0) minimum = 0;
        if (fatigue < 1 || fatigue > ushort.MaxValue || minimum < 0 || minimum > ushort.MaxValue)
            throw new InvalidDataException("Invalid subjugation fatigue rule");
        return new(materials, (ushort)fatigue, (ushort)minimum);
    }

    public static Route GroupRoute(string content, string name, IReadOnlyList<(uint Id, string Name)> rows, int expectedStages)
    {
        if (rows.Count < 2 || rows.Any(r => r.Id == 0 || string.IsNullOrWhiteSpace(r.Name)) || rows.Select(r => r.Id).Distinct().Count() != rows.Count)
            throw new InvalidDataException("Missing or duplicated subjugation world-map route");
        // A repeated first name begins another difficulty branch; adjacent equal names are stage alternatives.
        var branches = new List<List<List<uint>>>();
        for (int i = 0; i < rows.Count; i++)
        {
            if (i == 0 || (rows[i].Name == rows[0].Name && rows[i - 1].Name != rows[i].Name)) branches.Add(new());
            if (i == 0 || rows[i - 1].Name != rows[i].Name) branches[^1].Add(new());
            branches[^1][^1].Add(rows[i].Id);
        }
        if (branches.Any(b => b.Count != expectedStages)) throw new InvalidDataException("Unequal or unexpected subjugation branch stage counts");
        return new(content, name, Enumerable.Range(0, expectedStages).Select(i => branches.SelectMany(b => b[i]).ToArray()).ToArray());
    }
}
