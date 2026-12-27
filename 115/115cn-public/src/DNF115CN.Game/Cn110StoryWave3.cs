using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;
using DNF115CN.Pvf;

namespace DNF115CN.Game.Protocol;

public sealed record QuestMovieWarp(int Scene, QuestAutoMove Target, bool AutoWarpOnMovieEnd = true, bool AllowsLiveEnemy = false, bool UseClientPlacement = false);

internal static class Cn110TutorialActors
{
    public static byte Kind(JsonElement actor)
    {
        if (actor.TryGetProperty("tags", out var tags))
        {
            var flags = tags.EnumerateArray().Select(s => s.GetString()).ToArray();
            if (flags.FirstOrDefault() == "[monster]" && !flags.Contains("[cinematic]"))
                return flags.Contains("[boss]") ? (byte)8 : (byte)7;
        }
        return 5;
    }
}

internal sealed partial class PvfAdventureBuilder
{
    private QuestAdventureRoom BindStageSignals(ushort quest, QuestAdventureRoom room)
    {
        var map = room.Map;
        // CN 1.1.0 v95 authored quest profiles. Bind by monster and rank to the
        // current room's local entity numbers, never by the reference spawn ID.
        (uint Code, byte Rank)[] targets = (quest, map.MapId) switch
        {
            (22913, 100014521) => [(109018299,0),(109018297,0),(109018292,0),(75099,0),(75099,0)],
            (22913, 100014523) => [(109018292,0),(109018296,0)],
            (22913, 100014524 or 100014525) => [(75099,3)],
            (22916, 100014554) => [(109017262,3)],
            (22917, 100014585) => [(109017259,3),(109017260,3)],
            (22917, 100014586) => [(109017235,3),(109017236,3)],
            (22918, 100014594) => [(109017253,3),(75099,3)],
            _ => []
        };
        if (targets.Length != 0)
        {
            var matched = map.Records.Select(r => (Id: BinaryPrimitives.ReadUInt16LittleEndian(r.AsSpan(6)),
                Key: (BinaryPrimitives.ReadUInt32LittleEndian(r.AsSpan(8)), r[13]))).Where(r => targets.Contains(r.Key)).ToArray();
            if (targets.Order().SequenceEqual(matched.Select(m => m.Key).Order()))
                room = room with { ClearSignalEntities = room.ClearSignalEntities.Concat(matched.Select(m => m.Id)
                    .Where(room.NonBlockingEntities.Contains)).Distinct().ToArray() };
        }
        return room;
    }
}

public sealed partial class Cn115QuestAdventure
{
    private async Task<bool> TryStoryMovieWarp(GameConnectionState c, CharacterRecord character, QuestAdventureState run,
        int? endedMovie, byte[]? move, CancellationToken ct)
    {
        if (!run.Loaded || run.Clear || run.Settled || run.Profile.Ordinary || !run.Profile.Graph ||
            run.Profile.Quest == 0 || c.QuestAdventure != run || c.Session.AccountId != character.AccountId ||
            c.Session.SelectedCharacterId != character.Id) return false;
        var options = ResolveMovieWarpOptions(run, endedMovie, move, c.QuestObservedCinematics);
        if (options.Length != 1) return false;
        var movieWarp = options[0];
        bool cleared = RoomClear(run) && run.CurrentRoom.ClearSignalEntities.All(run.Dead.Contains);
        if (!cleared && !movieWarp.AllowsLiveEnemy) return false;
        var warp = movieWarp.Target;
        int target = Array.FindIndex(run.Profile.Rooms, room => room.Map.Prefix[0] == warp.X && room.Map.Prefix[1] == warp.Y);
        if (target < 0 || target == run.Room) return false;
        byte[]? nativePlacement = movieWarp.UseClientPlacement ? RequestPlacement(move) : null;
        short[]? position = movieWarp.UseClientPlacement ? null : [warp.PositionX, warp.PositionY];
        RememberStoryMovieWarpR107(run, target, position ?? [0, 0], endedMovie, move, warp.X, warp.Y, nativePlacement, movieWarp.UseClientPlacement);
        run.Room = target;
        run.Layer = -1;
        run.DeferredLayerMove = false;
        run.EntryDirection = null;
        _log.Write(ProtocolLogLevel.Info, "SCENE",
            $"Movie warp quest={run.Profile.Quest} dungeon={run.Profile.Id} movie={endedMovie ?? movieWarp.Scene} live={!cleared} -> ({warp.X},{warp.Y}) pos={(position != null ? $"({position[0]},{position[1]})" : "client")}",
            c.ConnectionId);
        await InstallRoom(c, run, ct, 0, position, forceFull: false, nativePlacement);
        return true;
    }

    private static QuestMovieWarp[] ResolveMovieWarpOptions(
        QuestAdventureState run,
        int? endedMovie,
        byte[]? move,
        IReadOnlySet<int> observedCinematics)
    {
        var authored = run.CurrentRoom.MovieWarps
            .Where(w => endedMovie.HasValue
                ? w.AutoWarpOnMovieEnd && w.Scene == endedMovie
                : move != null && move[10] == 0 && w.Target.X == move[0] && w.Target.Y == move[1] && observedCinematics.Contains(w.Scene))
            .GroupBy(w => (w.Target.X, w.Target.Y))
            .Select(g => g.First() with
            {
                AutoWarpOnMovieEnd = g.Any(x => x.AutoWarpOnMovieEnd),
                AllowsLiveEnemy = g.Any(x => x.AllowsLiveEnemy),
                UseClientPlacement = g.All(x => x.UseClientPlacement)
            })
            .Take(2)
            .ToArray();
        if (authored.Length != 0)
        {
            return authored;
        }

        // Q=23130 (DGN 100005276) Room 100017836 (5,14) omits passive object 109138833 (MoveMap.obj)
        // in both 100005276_100017836.map and fallensaintmichaela_1p_c_2918.cmt, unlike the other three
        // sanctums (100017816/2919, 100017826/2917, 100017846/2916). Its action file MoveMap lacks
        // [IS IGNORE STATE CHECK]/[IS FORCE], so clients can stall permanently after C1417(2918).
        if (run.Profile.Quest == 23130 &&
            run.Profile.Id == 100005276u &&
            run.CurrentRoom.Map.MapId == 100017836u &&
            endedMovie == 2918)
        {
            bool sawCasillas = run.Visited.Any(v => v.Layer < 0 && v.Room >= 0 && v.Room < run.Profile.Rooms.Length &&
                run.Profile.Rooms[v.Room].Map.MapId == 100017939u);
            byte targetX = sawCasillas ? (byte)2 : (byte)5;
            byte targetY = sawCasillas ? (byte)10 : (byte)2;
            short posX = sawCasillas ? (short)445 : (short)0;
            short posY = sawCasillas ? (short)313 : (short)0;
            if (run.CurrentRoom.WarpTargets.Any(w => w.Length == 2 && w[0] == targetX && w[1] == targetY))
            {
                return [new QuestMovieWarp(2918, new QuestAutoMove(targetX, targetY, posX, posY))];
            }
        }

        return [];
    }
}
