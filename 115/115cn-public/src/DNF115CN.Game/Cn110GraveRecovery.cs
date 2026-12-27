using System;
using DNF115CN.Persistence;

namespace DNF115CN.Game.SpecialDungeons;

public sealed partial class GraveRun
{
    // 1.1.0 RVA 107050. Keep the old overload for callers retaining their channel.
    public bool Reconnect(SpecialDungeonOwner owner, long connection, DateTimeOffset now)
        => Reconnect(owner, connection, now, Server, Channel);

    public bool Reconnect(SpecialDungeonOwner owner, long connection, DateTimeOffset now,
        byte server, byte channel)
    {
        if (Closed || owner != Owner || connection <= 0 ||
            (Connection != 0 && (Connection != connection || Server != server || Channel != channel)))
            return false;

        Settle(now);
        if (Closed)
            return false;

        if (DisconnectedAt.HasValue && StartedAt.HasValue)
            Attempt++;
        Server = server;
        Channel = channel;
        Connection = connection;
        DisconnectedAt = null;
        RoomLoaded = false;
        if (State == RunState.Suspended)
            State = RunState.Fighting;
        return true;
    }
}
