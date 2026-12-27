#nullable enable

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class RaidRun
{
    internal bool ResultDeliveredR370(long character, bool auction)
    {
        if (!ResultStartedAt.HasValue ||
            !deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? marker) ||
            marker.Phase != PhaseIndex || marker.Account != Find(character)?.Account ||
            marker.ResultStartedUnixMilliseconds != ResultStartedAt.Value.ToUnixTimeMilliseconds())
            return false;
        return auction
            ? marker.AuctionProcess is { Length: 32 } && marker.AuctionConnection > 0
            : marker.ResultProcess is { Length: 32 } && marker.ResultConnection > 0;
    }

    internal bool DepartureDeliveredR370(long character)
    {
        if (!deliveryR168.TryGetValue(character, out Cn110LegacyRaidMemberDeliveryR168? marker) ||
            marker.Phase != PhaseIndex || marker.Account != Find(character)?.Account ||
            marker.DepartureProcess is not { Length: 32 } || marker.DepartureConnection <= 0 ||
            !departures.TryGetValue(character, out Departure? departure) || !departure.Saved)
            return false;
        long generation = (ResultStartedAt ?? PhaseStartedAt).ToUnixTimeMilliseconds();
        return marker.ResultStartedUnixMilliseconds == generation;
    }
}
