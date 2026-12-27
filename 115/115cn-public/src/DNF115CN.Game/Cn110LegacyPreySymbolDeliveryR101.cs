#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Publishes changed Prey symbols in chunks and preserves every confirmed
/// chunk so retries resume after the last successful send.
/// </summary>
public static class Cn110LegacyPreySymbolDeliveryR101
{
    public sealed record Result(bool Complete, Dictionary<int, int> Confirmed);

    public static async Task<Result> PublishAsync(
        IReadOnlyDictionary<int, int> desired,
        IReadOnlyDictionary<int, int> delivered,
        int chunkSize,
        Func<RaidWorldCn115.Symbol[], Task<bool>> publish)
    {
        ArgumentNullException.ThrowIfNull(desired);
        ArgumentNullException.ThrowIfNull(delivered);
        ArgumentNullException.ThrowIfNull(publish);
        if (chunkSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize));
        }

        Dictionary<int, int> confirmed = new(delivered);
        IEnumerable<RaidWorldCn115.Symbol> changes =
            desired
                .Where(pair => !delivered.TryGetValue(pair.Key, out int old) || old != pair.Value)
                .Select(pair => new RaidWorldCn115.Symbol(pair.Key, pair.Value))
                .Concat(delivered.Keys
                    .Where(key => !desired.ContainsKey(key))
                    .Select(key => new RaidWorldCn115.Symbol(key, 0)))
                .OrderBy(symbol => symbol.Id);

        foreach (RaidWorldCn115.Symbol[] chunk in changes.Chunk(chunkSize))
        {
            if (!await publish(chunk))
            {
                return new Result(false, confirmed);
            }

            foreach (RaidWorldCn115.Symbol symbol in chunk)
            {
                if (desired.TryGetValue(symbol.Id, out int value))
                {
                    confirmed[symbol.Id] = value;
                }
                else
                {
                    confirmed.Remove(symbol.Id);
                }
            }
        }

        return new Result(true, new Dictionary<int, int>(desired));
    }
}
