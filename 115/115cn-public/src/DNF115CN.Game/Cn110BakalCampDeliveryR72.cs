#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Delivers one already-committed Bakal camp relocation without allowing that
/// target's disconnect to interrupt later members in the pending delivery set.
/// </summary>
public sealed partial class Cn115RaidPreparation
{
    private async Task<bool> DeliverCommittedBakalCampR72(
        Cn115RaidDirectory.Member member,
        int area,
        CancellationToken ct)
    {
        GameConnectionState connection = member.Connection!;
        try
        {
            var ownerR704 = connection.Session.ReadIdentity();
            bool CurrentR704() => ownerR704.Account == member.Account && ownerR704.Character == member.Character &&
                connection.Session.Owns(ownerR704) && ReferenceEquals(member.Connection,connection) &&
                !connection.Disconnected.IsCancellationRequested;
            if (!CurrentR704()) return false;
            (int X, int Y) destination = area switch
            {
                2 => (90, 215),
                3 => (704, 436),
                4 => (540, 121),
                _ => throw new InvalidDataException("Invalid pending camp"),
            };

            connection.QuestTownId = 152u;
            connection.QuestTownArea = checked((uint)area);
            connection.QuestTownX = checked((ushort)destination.X);
            connection.QuestTownY = checked((ushort)destination.Y);
            await adventure!.MoveRaidCampAsync(
                connection,
                member.Account,
                member.Character,
                ct);
            if (!CurrentR704()) return false;
            return true;
        }
        catch (IOException ex)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                "Committed camp move retained: " + ex.Message,
                connection.ConnectionId);
            return false;
        }
        catch (OperationCanceledException ex)
            when (!ct.IsCancellationRequested &&
                  connection.Disconnected.IsCancellationRequested)
        {
            log.Write(ProtocolLogLevel.Warn, "RAID",
                "Committed camp move retained after member disconnect: " + ex.Message,
                connection.ConnectionId);
            return false;
        }
    }
}
