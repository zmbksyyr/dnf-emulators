using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Wire 24 is the Vagabond light saber. Internal 24 already represents avatar wire 11.
    public const int OffHandSlot = 25;

    // Current PVF [usable job] entries for equipment in the main-hand slot.
    private static readonly Lazy<Dictionary<long,int>> WeaponJobs = new(() =>
    {
        using var stream = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.weapon-job-masks.json.gz")!;
        using var gzip = new System.IO.Compression.GZipStream(stream,System.IO.Compression.CompressionMode.Decompress);
        return JsonSerializer.Deserialize<Dictionary<long,int>>(gzip)!;
    });

    public static bool WeaponMatchesJob(int job, long id) =>
        !WeaponJobs.Value.TryGetValue(id, out var mask) || (job is >= 0 and < 16 && (mask & (1 << job)) != 0);
    private static readonly Lazy<HashSet<long>> VagabondLightsabers = new(() =>
    {
        using var input = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.vagabond-lightsabers.json")!;
        return JsonSerializer.Deserialize<HashSet<long>>(input)!;
    });

    public static bool CanUseOffHand(CharRow row, long item)
        => row.Job == 11 && (GetGrowType(row) & 15) == 4
           && VagabondLightsabers.Value.Contains(item) && EquipmentMetadata.Level(item) <= row.Level;
}
