#nullable enable
using System;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Confirms existing modern-raid potion state only after its recipient accepts
/// the authored packet, so later world state can be gated on that result.
/// </summary>
public static class Cn110RaidPotionStateDeliveryR92
{
    public static async Task<bool> PublishRemainingAsync(
        int? current,
        int next,
        Func<Task<bool>> publish,
        Action<int> confirm)
    {
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(confirm);
        if (current == next)
        {
            return true;
        }

        if (!await publish())
        {
            return false;
        }

        confirm(next);
        return true;
    }

    public static async Task<bool> PublishEncounterAsync(
        string? current,
        string next,
        Func<Task<bool>> publish,
        Action<string> confirm)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(publish);
        ArgumentNullException.ThrowIfNull(confirm);
        if (StringComparer.Ordinal.Equals(current, next))
        {
            return true;
        }

        if (!await publish())
        {
            return false;
        }

        confirm(next);
        return true;
    }
}
