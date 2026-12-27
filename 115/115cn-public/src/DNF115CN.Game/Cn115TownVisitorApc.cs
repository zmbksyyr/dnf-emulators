#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Protocol.Game;
using DNF115CN.Pvf;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed partial class QuestAdventureState
{
    // Not part of the checkpoint, the account roster, or the room's kill targets.
    internal TownVisitorApcs? VisitorApcs { get; set; }
}

internal sealed record TownVisitorApcs(long Leader, uint[] Templates)
{
    internal int SentGeneration { get; set; } = -1;

    // Mode 2 rides the native room N29 [ai character] records (type 5), the
    // same path the client already uses for authored support APCs. Mode 1
    // keeps the unconfirmed post-N30 N2194 experiment available for A/B tests.
    internal bool NativeRoomRecords { get; init; }

    internal static int Mode()
    {
        try
        {
            var config = new FileInfo(Path.Combine(AppContext.BaseDirectory, "config", "town-visitor-apc.txt"));
            if (!config.Exists || config.Length > 16) return 0;
            string text = File.ReadAllText(config.FullName).Trim();
            return text is "1" or "2" ? text[0] - '0' : 0;
        }
        catch (IOException)
        {
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return 0;
        }
    }

    // AI characters in the shipped PVF, by town job and growth (1..4).
    // These are independent combat templates, not the visitor's inventory or skill page.
    private static readonly int[,] Codes =
    {
        { 4987, 417, 1010, 1613 },
        { 5412, 6303, 6402, 5402 },
        { 11303, 10405, 10406, 10407 },
        { 15408, 17001, 15406, 16713 },
        { 20410, 20412, 21403, 21507 }
    };

    internal static uint Template(PvfGameContent game, byte job, byte growth)
    {
        if (job >= Codes.GetLength(0) || growth is < 1 or > 4) return 0;
        int code = Codes[job, growth - 1];
        if (!game.Documents.Index("aicharacter").TryGetValue(code, out string? relative)) return 0;
        string path = game.Documents.Resolve("aicharacter", relative);
        var tokens = game.Source.Read(path);
        var info = PvfSpecialFields.Field(tokens, "minimum info");
        var ai = PvfSpecialFields.Field(tokens, "ai pattern");
        string directory = path[..(path.LastIndexOf('/') + 1)] + "ai/";
        if (info.Count < 6 || !info[1].IsInteger || info[1].Bits != job ||
            !info[2].IsInteger || info[2].Bits != growth ||
            PvfSpecialFields.Field(tokens, "skill").Count == 0 ||
            PvfSpecialFields.Field(tokens, "key stream").Count == 0 ||
            ai.Count != 4 || ai.Any(t => string.IsNullOrWhiteSpace(t.Text) ||
                !game.Source.Contains(directory + t.Text.ToLowerInvariant()))) return 0;
        return (uint)code;
    }

    // Use the active map, never town coordinates or a made-up [ai character] slot.
    internal static (int X, int Y)[] Positions(PvfGameContent game, uint map, int count)
    {
        if (!game.Documents.Index("map").TryGetValue(checked((int)map), out string? relative)) return [];
        var tokens = game.Source.Read(game.Documents.Resolve("map", relative));
        var area = PvfSpecialFields.Integers(tokens, "dungeon start area");
        if (area.Length == 4 && area[0] > 0 && area[1] > 0 && area[2] > count && area[3] > 0)
            return Enumerable.Range(1, count).Select(i =>
                (checked(area[0] + i * area[2] / (count + 1)), checked(area[1] + area[3] / 2))).ToArray();

        var points = PvfSpecialFields.Integers(tokens, "event monster position");
        if (points.Length % 3 != 0) return [];
        return points.Chunk(3).Where(p => p[0] > 0 && p[1] > 0 && p[2] == 0)
            .Select(p => (p[0], p[1])).Distinct().Take(count).ToArray();
    }
}

public sealed partial class Cn115QuestAdventure
{
    private static bool IsVisitorResourceError(Exception ex) =>
        ex is IOException or InvalidDataException or PvfFormatException or SqliteException
            or UnauthorizedAccessException or OverflowException;

    // Opt in only: N29's friendly character kind is known, N2194's support for it
    // still needs confirmation in a normal client. A sent packet isn't a spawn ack.
    // Mode 2 selects before the room N29, so the visitors can be appended as native
    // [ai character] (type 5) room records instead of a dynamic N2194 spawn.
    internal static bool TrySelectVisitorApcs(GameConnectionState c, QuestAdventureState run,
        long leader, IProtocolLog log)
    {
        if (c.QuestAdventure != run || c.Session.SelectedCharacterId != leader ||
            c.CanDeployTownVisitors || run.TownVisitorSelectionSent || run.VisitorApcs != null ||
            run.TownBots.Length is < 1 or > 3 || run.Clear || run.Settled ||
            !run.Profile.Ordinary || run.Profile.IsPractice || run.Profile.IsTrainingRoom ||
            run.Profile.IsOdyssey || run.Profile.CinematicScene != 0 || run.Profile.QuestOnlyEntry ||
            run.Profile.IsBoostUpTraining || run.Abyss != null || run.OrdinaryPartyR175 != null ||
            !OrdinarySoloPersistenceR302.TryGetValue(run, out var solo) || solo.Character != leader ||
            solo.Account != c.Session.AccountId || !solo.Writable ||
            solo.Selection.Mode != 0 || solo.Selection.Practice ||
            Cn115AiCompanionService.CountOtherHumansInRun(run) != 0 ||
            PvfGameContent.Current is not { } game) return false;

        try
        {
            int mode = TownVisitorApcs.Mode();
            if (mode is not (1 or 2)) return false;
            uint[] codes = run.TownBots.Select(b =>
                TownVisitorApcs.Template(game, b.Character.Job, b.Character.Growth)).ToArray();
            if (codes.Contains(0u)) throw new InvalidDataException("No matching combat template");
            run.VisitorApcs = new(leader, codes) { NativeRoomRecords = mode == 2 };
            return true;
        }
        catch (Exception ex) when (IsVisitorResourceError(ex))
        {
            log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"APC selection skipped: {ex.GetType().Name}", c.ConnectionId);
            return false;
        }
    }

    // Append the invited visitors to the room N29 exactly like a map's authored
    // [ai character] entries: kind 5, the PVF AIC template, the visitor's level
    // and a fresh instance/actor pair. The server's room records stay unchanged,
    // so these friendly actors never enter clear/drop/kill accounting.
    internal static StartMapCn115.Body AppendVisitorApcRoomRecords(GameConnectionState c,
        QuestAdventureState run, long leader, StartMapCn115.Body map, IProtocolLog log)
    {
        if (run.VisitorApcs is not { NativeRoomRecords: true } squad || squad.Leader != leader ||
            c.QuestAdventure != run || run.Clear || run.Settled ||
            run.TownBots.Length is < 1 or > 3 || run.TownBots.Length != squad.Templates.Length)
            return map;
        int count = run.TownBots.Length;
        if (map.Records.Length + count > 255)
        {
            log.Write(ProtocolLogLevel.Warn, "AI-TOWN",
                $"No N29 record budget for visitor APCs map={map.MapId} count={count}", c.ConnectionId);
            return map;
        }
        var used = new HashSet<int> { checked((int)leader) };
        foreach (var bot in run.TownBots) used.Add(checked((int)bot.Character.Id));
        foreach (byte[] row in map.Records)
            if (row.Length == 22) used.Add(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)));
        int firstActor = Math.Max(c.NextOrdinaryMonster, 1);
        while (used.Any(id => id >= firstActor && id < firstActor + count)) firstActor++;
        if (firstActor > ushort.MaxValue - count + 1)
        {
            log.Write(ProtocolLogLevel.Warn, "AI-TOWN",
                $"No N29 actor budget for visitor APCs map={map.MapId} count={count}", c.ConnectionId);
            return map;
        }
        uint nextIndex = 0;
        foreach (byte[] row in map.Records)
            if (row.Length == 22 && row[13] == 5)
                nextIndex = Math.Max(nextIndex, BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2)) + 1);
        var records = new List<byte[]>(map.Records.Length + count);
        records.AddRange(map.Records);
        for (int i = 0; i < count; i++)
        {
            byte[] record = new byte[22];
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(2), checked(nextIndex + (uint)i));
            BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), checked((ushort)(firstActor + i)));
            BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), squad.Templates[i]);
            record[12] = run.TownBots[i].Character.Level;
            record[13] = 5;
            records.Add(record);
        }
        c.NextOrdinaryMonster = firstActor + count;
        squad.SentGeneration = run.RoomGeneration;
        log.Write(ProtocolLogLevel.Info, "AI-TOWN",
            $"Sent N29 visitor APCs as room AI characters count={count} map={map.MapId} firstActor={firstActor} generation={run.RoomGeneration}",
            c.ConnectionId);
        return map with { Records = records.ToArray() };
    }

    internal StartMapCn115.Body ProjectVisitorApcRoom(GameConnectionState c, QuestAdventureState run,
        StartMapCn115.Body map, bool revisit)
    {
        if (revisit || TownVisitorApcs.Mode() != 2 || !run.Profile.Ordinary) return map;
        if (run.TownBots.Length == 0 && AiCompanions != null &&
            c.Session.SelectedCharacterId is long visitorLeader)
            AiCompanions.PrepareTownVisitorSeatsForRoom(c, run, visitorLeader);
        if (run.TownBots.Length == 0 || c.Session.SelectedCharacterId is not long leader) return map;
        if (run.VisitorApcs == null && !TrySelectVisitorApcs(c, run, leader, _log)) return map;
        if (run.VisitorApcs is not { NativeRoomRecords: true }) return map;
        var projected = AppendVisitorApcRoomRecords(c, run, leader, map, _log);
        if (!ReferenceEquals(projected, map)) return projected;
        // Never leave a room-record selection behind when this room refused it:
        // the next room gets a fresh attempt and the old N2194 path stays off.
        run.VisitorApcs = null;
        return map;
    }

    private async Task SendVisitorApcsAsync(GameConnectionState c, QuestAdventureState run, CancellationToken ct)
    {
        if (run.VisitorApcs is not { } squad || c.QuestAdventure != run ||
            squad.Leader != c.Session.SelectedCharacterId || !run.Loaded || run.Settled || run.Clear ||
            squad.SentGeneration == run.RoomGeneration || run.TownVisitorSelectionSent ||
            c.StreamBroken || c.Disconnected.IsCancellationRequested ||
            PvfGameContent.Current is not { } game) return;
        if (squad.NativeRoomRecords) return; // Already carried by the room N29.

        var room = run.CurrentRoom;
        var map = room.Map;
        // Don't spawn in a lobby, an already cleared room or a cinematic.
        if (!map.Records.Any(r => !room.NonBlockingEntities.Contains(TutorialSpawnCn115.Entity(r))
            && !run.Dead.Contains(TutorialSpawnCn115.Entity(r)))) return;
        int count = squad.Templates.Length;
        (int X, int Y)[] positions;
        try
        {
            positions = TownVisitorApcs.Positions(game, map.MapId, count);
        }
        catch (Exception ex) when (IsVisitorResourceError(ex))
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"APC placement skipped: {ex.GetType().Name}", c.ConnectionId);
            return;
        }

        int first = c.NextOrdinaryMonster;
        if (positions.Length < count || map.Prefix[0] > 127 || map.Prefix[1] > 127 ||
            count != run.TownBots.Length ||
            first <= 0 || first > ushort.MaxValue - count ||
            (squad.Leader >= first && squad.Leader < first + count) ||
            run.TownBots.Any(b => b.Character.Id >= first && b.Character.Id < first + count))
        {
            _log.Write(ProtocolLogLevel.Warn, "AI-TOWN", $"No APC placement or actor budget: dungeon={run.Profile.Id} map={map.MapId} count={count}", c.ConnectionId);
            return;
        }
        var actors = new BakalBattleCn115.Monster[count];
        for (int i = 0; i < count; i++)
        {
            var pos = positions[i];
            actors[i] = new((sbyte)map.Prefix[0], (sbyte)map.Prefix[1], first + i,
                squad.Templates[i], run.TownBots[i].Character.Level, 5, pos.X, pos.Y) { NativeValue = 0 };
        }
        var body = BakalBattleCn115.EncodeMonsters(actors);
        c.NextOrdinaryMonster += count;
        squad.SentGeneration = run.RoomGeneration;
        await Send(c, 0, BakalBattleCn115.Spawn, body, ct);
        _log.Write(ProtocolLogLevel.Info, "AI-TOWN",
            $"Sent N2194 visitor APCs count={count} dungeon={run.Profile.Id} generation={squad.SentGeneration}", c.ConnectionId);
    }
}
