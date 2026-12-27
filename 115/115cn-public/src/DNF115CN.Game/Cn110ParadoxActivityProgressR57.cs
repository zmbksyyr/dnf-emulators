using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

internal static class Cn110ParadoxActivityProgressR57
{
    // These names and comparison values are authored by the CN 56.0.21.0 PVF activity scripts.
    // Cn115SpecEvents remains responsible for active-window filtering, optimistic persistence,
    // reset periods, goal caps, reward claims, and duplicate completion protection.
    private const string MoveChannel = "move channel";
    private const string EnterLabyrinthStage = "enter labyrinth stage";
    private const string ClearDungeonKind = "clear dungeon by dungeon kind";

    internal const int ParadoxChannel = 118;
    internal const int PeripheralTicket = 0;
    internal const int CenterTicket = 1;
    internal const int ParadoxDungeonKind = 208;

    internal static Task ChannelEnteredAsync(Cn115SpecEvents? events, IProtocolLog log, GameConnectionState connection,
        CharacterRecord character, CancellationToken ct) =>
        RecordAsync(events, log, connection, character, MoveChannel, [ParadoxChannel], "channel", ct);

    internal static Task TicketConsumedAsync(Cn115SpecEvents? events, IProtocolLog log, GameConnectionState connection,
        CharacterRecord character, int ticketKind, Guid token, CancellationToken ct) =>
        RecordAsync(events, log, connection, character, EnterLabyrinthStage, [ticketKind], "ticket", token, ct);

    internal static Task DungeonClearedAsync(Cn115SpecEvents? events, IProtocolLog log, GameConnectionState connection,
        CharacterRecord character, Guid token, CancellationToken ct) =>
        RecordAsync(events, log, connection, character, ClearDungeonKind, [ParadoxDungeonKind], "clear", token, ct);

    private static Task RecordAsync(Cn115SpecEvents? events, IProtocolLog log, GameConnectionState connection,
        CharacterRecord character, string mission, int[] values, string source, CancellationToken ct)
        => RecordAsync(events, log, connection, character, mission, values, source, null, ct);

    private static async Task RecordAsync(Cn115SpecEvents? events, IProtocolLog log, GameConnectionState connection,
        CharacterRecord character, string mission, int[] values, string source, Guid? token, CancellationToken ct)
    {
        if (events == null) return;
        try
        {
            if (token.HasValue)
                await events.RecordCompletionAsync(connection, character, mission, values,
                    $"paradox-{source}", token.Value.ToString("N"), ct);
            else
                await events.RecordAsync(connection, character, mission, values, ct);
        }
        catch (Exception ex) when (ex is IOException or SqliteException)
        {
            // The gameplay transaction has already committed. Activity delivery is deliberately
            // best-effort here so a board/ticket/clear receipt is never rolled back or replayed.
            log.Write(ProtocolLogLevel.Warn, "ACTIVITY", $"paradox {source} progress retained: {ex.Message}", connection.ConnectionId);
        }
    }
}
