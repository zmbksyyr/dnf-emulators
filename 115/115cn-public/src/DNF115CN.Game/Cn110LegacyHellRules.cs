using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyHell
{
    public Cn115GmDropRules? GmDrops { get; set; }
}

internal static class Cn110LegacyHellRules
{
    // Native e670a0 reads the access setting before constructing the ticket plan.
    // Only this explicit material waiver changes costs; qualification is earlier.
    public static bool FreeEntryMaterials(Cn115GmDropRules? rules) =>
        rules?.Read().Access.FreeEntryMaterials == true;

    // Native 1351780 filters the authored hell-quest list through the current
    // quest index before Prepare checks completion. Deleted quests cannot block
    // entry; surviving prerequisites still must be completed.
    public static int[] CurrentQuests(IEnumerable<int> authored, IReadOnlySet<int> known) =>
        authored.Where(known.Contains).Distinct().ToArray();

    // Native 1352c00 retains the rarity/level window without a positive-weight
    // filter; 1352a10 maps a zero generation weight to one in this pool only.
    public static long[][] EquipmentPool(IEnumerable<long[]> equipment, int rarity,
        int basisLevel, int lowerWindow, int upperWindow)
    {
        long minimum = Math.Max(1L, (long)basisLevel - lowerWindow);
        long maximum = (long)basisLevel + upperWindow;
        var result = new List<long[]>();
        foreach (var row in equipment)
        {
            if (row.Length != 4 || row[0] <= 0 || row[3] < 0)
                throw new InvalidDataException("Invalid Hell equipment weight row");
            if (row[2] == rarity && row[1] >= minimum && row[1] <= maximum)
                result.Add(new[] { row[0], row[3] == 0 ? 1L : row[3] });
        }
        return result.ToArray();
    }
}
