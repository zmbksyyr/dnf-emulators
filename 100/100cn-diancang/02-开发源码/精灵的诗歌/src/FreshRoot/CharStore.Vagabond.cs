using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Wire 24 is the Vagabond light saber. Internal 24 already represents avatar wire 11.
    public const int OffHandSlot = 25;
    private static readonly Lazy<HashSet<long>> VagabondLightsabers = new(() =>
    {
        using var input = typeof(CharStore).Assembly.GetManifestResourceStream("FreshRoot.vagabond-lightsabers.json")!;
        return JsonSerializer.Deserialize<HashSet<long>>(input)!;
    });

    internal static bool FitsOffHand(CharRow row, long item)
        => row.Job == 11 && (GetGrowType(row) & 15) == 4
           && VagabondLightsabers.Value.Contains(item);

    public static bool CanUseOffHand(CharRow row, long item)
        => FitsOffHand(row,item) && EquipmentMetadata.Level(item) <= row.Level;
}
