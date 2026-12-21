using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

public static partial class Packets
{
    private sealed record SeriesMapData(SirocoQuestChain.Layout[] Layouts, ExtendedRoom[] Rooms, Dictionary<uint,uint[]> Dungeons);
    private static readonly Lazy<SeriesMapData> SeriesMaps = new(() => {
        using var file = typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.series-rooms.json");
        return JsonSerializer.Deserialize<SeriesMapData>(file)!;
    });
    internal static IEnumerable<SirocoQuestChain.Layout> SeriesLayouts => SeriesMaps.Value.Layouts;

    private sealed record StormCatalog(Dictionary<uint,uint[][]> Routes, ExtendedRoom[] Rooms);
    private static readonly Lazy<StormCatalog> StormData = new(() => {
        using var file = typeof(Packets).Assembly.GetManifestResourceStream("FreshRoot.storm-routes.json");
        return JsonSerializer.Deserialize<StormCatalog>(file)!;
    });

    // The same map can occur at different coordinates in different mazes.
    // V34 dungeonbuff.etc, worldmap 182, icon 294. Client applies it from N28.
    public static bool HasMichelleShield(uint id) => IsStorm(id) || id is 100000151 or 100002511 or 100002512 or 100002576;
    public static bool IsStorm(uint id) => id == 100000003 || id is >=100000008 and <=100000150;
    public static uint[][]? StormRoute(uint id) => IsStorm(id) ? StormData.Value.Routes.GetValueOrDefault(id) : null;

    public static uint NextStorm(Queue<uint> recent)
    {
        // stormlane.etc: choose the pool first, then exclude the last seven routes.
        bool hidden = Random.Shared.Next(100) < 10;
        var choices = StormData.Value.Routes.Keys.Where(k => (k>=100000139)==hidden).Except(recent).ToArray();
        uint id = choices[Random.Shared.Next(choices.Length)];
        recent.Enqueue(id);
        while (recent.Count > 7) recent.Dequeue();
        return id;
    }
}

