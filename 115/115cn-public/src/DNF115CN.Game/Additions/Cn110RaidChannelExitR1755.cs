#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115RaidRecruitment
{
    /// <summary>
    /// Release only an unpaid recruitment seat when the native client exits or
    /// changes channel.  A roster with RunId is a paid/durable run and must be
    /// retained for the reconnect paths instead of being treated as a stale
    /// lobby.
    /// </summary>
    public async Task ExitGameAsyncR1755(
        GameConnectionState connection,
        ushort sequence,
        CancellationToken ct)
    {
        Cn115RaidDirectory.Snapshot? snapshot = raids.Find(connection);
        if (snapshot == null || snapshot.RunId != null)
            return;

        try
        {
            Cn115RaidDirectory.Departure departure = raids.Leave(connection);
            if (departure.After is { } remaining)
                await PublishAsync(remaining, force: true, ct, connection).ConfigureAwait(false);

            foreach (var key in published.Keys
                .Where(key => key.Raid == departure.Before.Key && key.Connection == connection.ConnectionId)
                .ToArray())
                published.Remove(key);

            await ReconcileApplicationsAsync(ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "RAID",
                $"Unpaid recruitment seat released on C3; raid={departure.Before.Key} sequence={sequence}",
                connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException)
        {
            // The connection can race an explicit C657 leave.  If that request
            // already removed the seat, C3 cleanup is complete and must not
            // disturb a newer roster owned by the same character.
            if (raids.Find(connection) != null)
                log.Write(ProtocolLogLevel.Warn, "RAID",
                    "C3 recruitment cleanup retained: " + ex.Message, connection.ConnectionId);
        }
    }
}
