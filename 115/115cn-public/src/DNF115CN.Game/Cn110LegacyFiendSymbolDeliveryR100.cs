#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes missing Fiend War symbols in chunks and preserves each confirmed
/// chunk so a later retry resumes after the last successful send.
/// </summary>
public static class Cn110LegacyFiendSymbolDeliveryR100
{
    public sealed record Result(bool Complete, (int Id, int Value)[] Confirmed);

    public static async Task<Result> PublishAsync(
        IReadOnlyList<(int Id, int Value)> desired,
        IReadOnlyList<(int Id, int Value)> delivered,
        int chunkSize,
        Func<(int Id, int Value)[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);
        if (chunkSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize));
        }

        List<(int Id, int Value)> confirmed = delivered.ToList();
        foreach ((int Id, int Value)[] chunk in desired.Except(delivered).Chunk(chunkSize))
        {
            if (!await publish(chunk))
            {
                return new Result(false, confirmed.ToArray());
            }

            confirmed.AddRange(chunk);
        }

        return new Result(true, desired.ToArray());
    }
}
