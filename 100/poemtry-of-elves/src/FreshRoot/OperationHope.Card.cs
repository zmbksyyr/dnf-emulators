#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class OperationHope
{
    // Lazy initialization avoids a dependency on partial class file ordering.
    // Job 14 / 0 and 14 / 1 share all 18 entries. Give each ID one slot.
    private static readonly Lazy<uint[]> Pool = new(BuildCardPool);
    private static uint[] BuildCardPool() =>
        GearByJob.Values.SelectMany(items=>items).Distinct().Order().ToArray();
    internal static bool IsDrop(long item) => item is >0 and <=uint.MaxValue &&
        Array.BinarySearch(Pool.Value,(uint)item)>=0;

    internal static uint Draw(CharRow row,Random random)
    {
        // The source specifies a current-job bonus of 12 without a denominator.
        // Keep the original solo interpretation on the single boss drop.
        var pool=GearByJob.TryGetValue((row.Job,CharStore.GetGrowType(row)&15),out var own) &&
            random.Next(100)<PersonalBonus ? own : OrdinaryBossPool.Value;
        return pool[random.Next(pool.Length)];
    }
}
