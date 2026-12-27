using System;
using System.Linq;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class ModernRaidRun
{
    public bool RequestAuctionDeparture(long account, long character, long connection)
    {
        if (!IsNabel || !HasAuction || State != RunState.Result || FrozenReward.Length == 0 ||
            !Owns(account, character, connection) || !members.TryGetValue(character, out var member))
            return false;
        members[character] = member with { ExitAfterAuction = true };
        return true;
    }
}
