using System;
using System.Collections.Generic;
using System.Linq;

namespace DNF115CN.Pvf;

/// <summary>
/// Materialized view of every top-level PVF prefix used by the V10 runtime.
/// The catalog is deliberately data-only: it does not claim that a prefix has
/// a complete opcode/DB/S2C path.  It prevents a prefix from being silently
/// skipped when the server boots and gives handlers a stable source of paths.
/// </summary>
public sealed class PvfSubsystemCatalog
{
    public sealed record Entry(string Prefix, int PathCount, string? FirstPath)
    {
        public bool Present => PathCount != 0;
    }

    // The list is pinned to the V10 PVF audit (42 prefixes).  Keep entries
    // even when the current PVF has no paths; an empty prefix is still an
    // explicit subsystem state and must not be confused with an omitted one.
    public static IReadOnlyList<string> V10Prefixes { get; } = new[]
    {
        "adventurerstory", "aicharacter", "APC", "appendage", "aura",
        "character", "chatemoticon", "cinematic", "clientonly", "common",
        "commonmap", "contents", "cos", "creature", "data", "decoration",
        "dmarket", "dungeon", "equipment", "etc", "event", "itemshop",
        "list", "live", "localization", "map", "monster", "n_quest", "npc",
        "passiveobject", "pet", "pvp_mission", "region", "skill", "skin",
        "stackable", "stagemap", "string", "town", "ui", "uniquebeast",
        "worldmap"
    };

    private PvfSubsystemCatalog(IReadOnlyList<Entry> entries)
    {
        Entries = entries;
        ByPrefix = entries.ToDictionary(x => x.Prefix, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<Entry> Entries { get; }

    public IReadOnlyDictionary<string, Entry> ByPrefix { get; }

    public int PresentCount => Entries.Count(x => x.Present);

    public int EmptyCount => Entries.Count - PresentCount;

    public static PvfSubsystemCatalog Build(PvfContentSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        // One archive enumeration is important here. Calling Paths once per
        // prefix would repeatedly walk the PVF and made boot time depend on
        // the number of prefixes.
        IReadOnlyList<string> paths = source.Paths("", "");
        Dictionary<string, List<string>> grouped = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            int slash = path.IndexOf('/');
            string prefix = slash < 0 ? path : path[..slash];
            if (!grouped.TryGetValue(prefix, out List<string>? list))
            {
                grouped[prefix] = list = new List<string>();
            }
            list.Add(path);
        }

        List<Entry> entries = new(V10Prefixes.Count);
        foreach (string prefix in V10Prefixes)
        {
            grouped.TryGetValue(prefix, out List<string>? list);
            list ??= new List<string>();
            list.Sort(StringComparer.Ordinal);
            entries.Add(new Entry(prefix, list.Count, list.FirstOrDefault()));
        }
        return new PvfSubsystemCatalog(entries);
    }
}
