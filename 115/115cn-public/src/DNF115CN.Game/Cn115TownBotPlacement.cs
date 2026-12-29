#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

// Read the same PVF standing rectangles as PvfPreyTravel. Called under town delivery's
// semaphore. Cache the geometry, not the people: a second viewer gets an independent crowd.
internal sealed class TownBotPlacement
{
    private readonly record struct Rect(int X, int Y, int Width, int Height)
    {
        public bool Contains(int x, int y) => x >= X && y >= Y && x < X + Width && y < Y + Height;
    }
    private sealed record Layout(Rect[] Floor, Rect[] Avoid);
    private readonly Dictionary<(uint, uint), Layout[]> layouts = new();
    private ILookup<(uint, uint), JsonElement>? maps;

    private static Layout Read(PvfGameContent game, JsonElement map)
    {
        var floor = new List<Rect>();
        var avoid = new List<Rect>();
        foreach (var npc in map.GetProperty("npcs").EnumerateArray())
            avoid.Add(new(npc.GetProperty("x").GetInt32() - 45, npc.GetProperty("y").GetInt32() - 26, 91, 53));
        var tokens = game.Source.Read(map.GetProperty("map").GetString()!);
        foreach (var field in PvfTokens.Sections(tokens, quotedLabels: false))
        {
            if (field.Name is not ("virtual movable area" or "town movable area" or "dungeon start area")) continue;
            int stride = field.Name == "town movable area" ? 6 : 4;
            var values = field.Integers;
            for (int i = 0; i + stride <= values.Length; i += stride)
            {
                var r = new Rect(values[i], values[i + 1], values[i + 2], values[i + 3]);
                if (r.Width > 0 && r.Height > 0 && r.Width <= 65535 && r.Height <= 65535)
                    (field.Name == "virtual movable area" ? floor : avoid).Add(r);
            }
        }
        return new(floor.ToArray(), avoid.ToArray());
    }

    internal (ushort X, ushort Y)[] Points(PvfGameContent game, uint town, uint area, ushort x, ushort y, int count)
    {
        if (count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(count));
        if (!layouts.TryGetValue((town, area), out var choices))
        {
            maps ??= game.TownQuestContext.GetProperty("areas").EnumerateArray()
                .ToLookup(m => (m.GetProperty("town").GetUInt32(), m.GetProperty("area").GetUInt32()));
            var list = new List<Layout>();
            foreach (var map in maps[(town, area)])
            {
                try
                {
                    var layout = Read(game, map);
                    if (layout.Floor.Length > 0) list.Add(layout);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or PvfFormatException)
                {
                    // Some quest variants have no usable map. Try the next one.
                }
            }
            choices = layouts[(town, area)] = list.ToArray();
        }
        var layoutChoice = Choose(choices, x, y);
        var fallback = new Rect(Math.Clamp(x - 400, 40, 64600), Math.Clamp(y - 45, 40, 65400), 800, 90);
        var floor = layoutChoice?.Floor ?? [fallback];
        var avoid = layoutChoice?.Avoid ?? [];
        var random = Random.Shared;
        var points = new HashSet<(ushort X, ushort Y)>();
        // Use sparse cells first. Denser passes are only for narrow alleys and full 100-person streets.
        foreach (var (dx, dy) in new[] { (74, 30), (48, 20), (32, 14), (18, 8), (9, 4) })
        {
            points.Clear();
            foreach (Rect rect in floor)
            {
                int nx = Math.Max(1, rect.Width / dx), ny = Math.Max(1, rect.Height / dy);
                for (int i = 0; i < nx && points.Count < 4096; i++)
                    for (int j = 0; j < ny && points.Count < 4096; j++)
                    {
                        int px = rect.X + (int)((i + .25 + random.NextDouble() * .5) * rect.Width / nx);
                        int py = rect.Y + (int)((j + .25 + random.NextDouble() * .5) * rect.Height / ny);
                        if (px is < 1 or > 65534 || py is < 1 or > 65534 ||
                            Math.Abs(px - x) < 70 && Math.Abs(py - y) < 48 || avoid.Any(r => r.Contains(px, py))) continue;
                        points.Add(((ushort)px, (ushort)py));
                    }
            }
            if (points.Count >= count) break;
        }
        // An incomplete map must not leave a public street empty.
        for (int i = 0; points.Count < count; i++)
            points.Add(((ushort)(fallback.X + 10 + i % 25 * 31), (ushort)(fallback.Y + 7 + i / 25 * 10)));
        var shuffled = points.ToArray();
        random.Shuffle(shuffled);
        // Keep a few choices near the entrance even in very large towns.
        var nearby = shuffled.Where(p => Math.Abs(p.X - x) <= 360 && Math.Abs(p.Y - y) <= 120).Take(3);
        return nearby.Concat(shuffled).Distinct().Take(count).ToArray();
    }

    private static Layout? Choose(Layout[] choices, ushort x, ushort y) =>
        choices.FirstOrDefault(l => l.Floor.Any(r => r.Contains(x, y))) ?? choices.FirstOrDefault();

    // Pick the same map variant as Points, not a new one based on the moving viewer.
    // A spawn fallback is not evidence of walkable ground. Require the whole horizontal
    // segment to fit a single known floor rectangle and not intersect any NPC or exit.
    internal bool CanWalk(uint town, uint area, ushort anchorX, ushort anchorY, ushort x, ushort y, int toX)
    {
        if (toX is < 1 or > 65534 || !layouts.TryGetValue((town, area), out var choices)
            || Choose(choices, anchorX, anchorY) is not { } layout) return false;
        int left = Math.Min(x, toX), right = Math.Max(x, toX);
        foreach (var r in layout.Avoid)
            if (r.Y <= y && y < r.Y + r.Height && left < r.X + r.Width && right >= r.X) return false;
        foreach (var r in layout.Floor)
            if (r.Contains(left, y) && r.Contains(right, y)) return true;
        return false;
    }
}
