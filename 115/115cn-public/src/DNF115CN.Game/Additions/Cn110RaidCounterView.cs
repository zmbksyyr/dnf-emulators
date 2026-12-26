#nullable enable
using System;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public readonly record struct Cn110RaidCounterView(LogicalSession.IdentityStamp Owner, byte Server, byte Channel,
    string Week, int Dungeon, byte EntriesRemaining, int RewardsUsed)
{
    private bool Matches(GameConnectionState connection) =>
        connection.Cn115ServerNo == Server && connection.Cn115ChannelNo == Channel && connection.Session.Owns(Owner);

    public async Task PublishAsync(GameConnectionState connection, Func<ushort, byte[], Task> send)
    {
        if (connection.AsrahanRaidCounterView == this || !Matches(connection)) return;
        await send(AsrahanPreCn115.EntryCountsOpcode, AsrahanPreCn115.EntryCounts(Dungeon, EntriesRemaining));
        if (!Matches(connection)) return;
        await send(AsrahanPreCn115.RewardCountsOpcode, AsrahanPreCn115.RewardCounts(RewardsUsed));
        if (Matches(connection)) connection.AsrahanRaidCounterView = this;
    }
}
