using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    // Geometry is prepared alongside the route snapshot. A gate category in
    // the .twn alone has no location and cannot stand in for a map rectangle.
    public LocalTownLayout Layout(ushort town, ushort area, LocalCharacter? character = null)
    {
        var snapshot = Current();
        var key = new AreaKey(town, area);
        if (!snapshot.Areas.TryGetValue(key, out var scene))
            return snapshot.ExtraLayouts.GetValueOrDefault(key, LocalTownLayout.Empty);
        string path = scene.Path;
        if (!scene.Phases.IsEmpty && !PhaseExempt(key)
            && CompletedPhase(snapshot.Phases[town], character) is int selected)
        {
            if ((uint)selected >= scene.Phases.Length) return LocalTownLayout.Empty;
            path = scene.Phases[selected];
        }
        return snapshot.Maps.TryGetValue(path, out var map) ? map.Layout : LocalTownLayout.Empty;
    }

    private static ImmutableArray<LocalTownRect> ReadSeriaFloor(Func<string, string> readMap)
    {
        // Resolve the shared gate room once. Imports never contribute roads.
        foreach (string path in new[] { TownNpcPlacements.SeriaImport, TownNpcPlacements.SeriaResourceImport })
        {
            try { return ReadFloor(readMap(path)); }
            catch (FileNotFoundException) { }
        }
        return [];
    }

    private static void AddRectangle(List<LocalTownRect> result, int x, int y, int width, int height)
    {
        // Left-edge entry triggers can legitimately start outside the scene.
        if (x is >= short.MinValue and <= short.MaxValue && y is >= short.MinValue and <= short.MaxValue
            && width is > 0 and <= short.MaxValue && height is > 0 and <= short.MaxValue)
            result.Add(new(x, y, width, height));
    }

    private static ImmutableArray<LocalTownRect> ReadFloor(string text)
    {
        var floor = new List<LocalTownRect>();
        foreach (Match block in Blocks(text, "virtual movable area"))
        {
            var values = Tokens(block.Groups[1].Value);
            int i = 0;
            while (i + 4 <= values.Length)
            {
                if (!TryNumber(values[i], out int x) || !TryNumber(values[i + 1], out int y)
                    || !TryNumber(values[i + 2], out int w) || !TryNumber(values[i + 3], out int h)) break;
                i += 4;
                // Keep only unconditional floor. A quest ID after a rectangle
                // is metadata for that rectangle, never the next X coordinate.
                if (i < values.Length && values[i].StartsWith('['))
                {
                    if (!values[i].Equals("[quest condition]", StringComparison.OrdinalIgnoreCase)) break;
                    while (i < values.Length && !values[i].Equals("[/quest condition]", StringComparison.OrdinalIgnoreCase)) i++;
                    i++;
                    continue;
                }
                AddRectangle(floor, x, y, w, h);
            }
        }
        return floor.Distinct().ToImmutableArray();
    }

    private static LocalTownLayout ReadLayout(string text, List<LocalTownRect> entrances, ImmutableArray<LocalTownRect> importedFloor)
    {
        // Prey's wings use a standalone scalar. Some activities use a named
        // popup trigger. Other popup windows include docks and PvP transfers.
        foreach (Match start in Matches(text, @"^\s*\[dungeon start area\]\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s+(-?\d+)\s*(?=\[|\z)"))
            if (TryNumber(start.Groups[1].Value, out int x) && TryNumber(start.Groups[2].Value, out int y)
                && TryNumber(start.Groups[3].Value, out int w) && TryNumber(start.Groups[4].Value, out int h))
                AddRectangle(entrances, x, y, w, h);
        foreach (Match window in Blocks(text, "window area"))
        {
            var fields = Fields(window.Groups[1].Value);
            if (fields.GetValueOrDefault("popup window") is not ["`enter tagdungeon`" or "`enter training room`" or "`miang devil palace dungeon`"]
                || fields.GetValueOrDefault("area") is not [var left, var top, var width, var height]) continue;
            if (TryNumber(left, out int x) && TryNumber(top, out int y)
                && TryNumber(width, out int w) && TryNumber(height, out int h))
                AddRectangle(entrances, x, y, w, h);
        }
        var floor = ReadFloor(text);
        if (floor.IsEmpty) floor = importedFloor;
        return entrances.Count == 0 && floor.IsEmpty ? LocalTownLayout.Empty : new(entrances.Distinct().ToImmutableArray(), floor);
    }
}
