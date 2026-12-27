#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record StoryPartyMovieR327(int Room, short[] Position, int? Movie, byte? MoveX, byte? MoveY);
    private sealed record StoryPartyGraphR327(int Room, byte Layered, short[]? Position);
    private sealed record StoryPartyLayerR327(int Room, int Layer, byte Layered, short[] Position);
    private sealed record StoryPartyVisitR327(int Room, short[] Position);
    private sealed record StoryPartyOverlayR327(
        int Version, string Kind, uint Dungeon, ushort Quest, byte Difficulty,
        byte[]? PendingObjective, byte[]? PendingOdysseyExit, int? VisitingWarpRoom,
        int[] ReturnedWarps, DeferredQuestWarp? PendingWarpMove,
        StoryPartyMovieR327? Movie, StoryPartyGraphR327? Graph,
        StoryPartyLayerR327? Layer, StoryPartyVisitR327? Visit,
        bool? WeeklySettlementApplied,
        long DeliveryGenerationR343 = 0, byte DeliveryFlagsR343 = 0);

    private static byte[]? CaptureStoryPartyOverlayR327(QuestAdventureState run)
    {
        if (run.Profile.Ordinary || run.Profile.Quest == 0) return null;
        Cn110StoryMovieWarpsR107.TryGetValue(run, out Cn110StoryMovieWarpReceiptR107? movie);
        Cn110StoryGraphRoomMovesR110.TryGetValue(run, out Cn110StoryGraphRoomMoveReceiptR110? graph);
        Cn110StoryLayerMovesR111.TryGetValue(run, out Cn110StoryLayerMoveReceiptR111? layer);
        Cn110StorySceneVisitsR112.TryGetValue(run, out Cn110StorySceneVisitReceiptR112? visit);
        Cn110StorySettlementsR114.TryGetValue(run, out Cn110StorySettlementReceiptR114? settlement);
        return JsonSerializer.SerializeToUtf8Bytes(new StoryPartyOverlayR327(
            1, "cn110-story-party-r327", run.Profile.Id, run.Profile.Quest, run.Profile.Difficulty,
            run.PendingObjectiveRequest?.ToArray(), run.PendingOdysseyExitRequest?.ToArray(),
            run.VisitingWarpRoom, run.ReturnedWarps.Order().ToArray(), run.PendingWarpMove,
            movie == null ? null : new(movie.Room, movie.Position.ToArray(), movie.Movie, movie.MoveX, movie.MoveY),
            graph == null ? null : new(graph.Room, graph.Layered, graph.Position?.ToArray()),
            layer == null ? null : new(layer.Room, layer.Layer, layer.Layered, layer.Position.ToArray()),
            visit == null ? null : new(visit.Room, visit.Position.ToArray()),
            settlement?.WeeklySettlementApplied,
            run.StoryPartyDeliveryGenerationR343, run.StoryPartyDeliveryFlagsR343));
    }

    private static void RestoreStoryPartyOverlayR327(QuestAdventureState run, byte[]? bytes)
    {
        if (run.Profile.Ordinary || run.Profile.Quest == 0)
        {
            if (bytes is { Length: > 0 }) throw new InvalidDataException("R327 story overlay attached to ordinary run");
            return;
        }
        // Version-one R175 rows predate this overlay. They remain readable, but only new rows
        // can promise restoration of story-specific requests and visit receipts.
        if (bytes == null || bytes.Length == 0) return;
        StoryPartyOverlayR327 overlay;
        try
        {
            overlay = JsonSerializer.Deserialize<StoryPartyOverlayR327>(bytes)
                ?? throw new InvalidDataException("Missing R327 story party overlay");
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid R327 story party overlay", ex); }
        if (overlay.Version != 1 || overlay.Kind != "cn110-story-party-r327" ||
            overlay.Dungeon != run.Profile.Id || overlay.Quest != run.Profile.Quest ||
            overlay.Difficulty != run.Profile.Difficulty || overlay.ReturnedWarps == null ||
            overlay.DeliveryGenerationR343 < 0 || (overlay.DeliveryFlagsR343 & ~15) != 0 ||
            overlay.ReturnedWarps.Any(room => room < 0 || room >= run.Profile.Rooms.Length) ||
            overlay.VisitingWarpRoom is int visiting && (visiting < 0 || visiting >= run.Profile.Rooms.Length))
            throw new InvalidDataException("R327 story party overlay does not match the restored member");

        run.PendingObjectiveRequest = overlay.PendingObjective?.ToArray();
        run.PendingOdysseyExitRequest = overlay.PendingOdysseyExit?.ToArray();
        run.VisitingWarpRoom = overlay.VisitingWarpRoom;
        run.ReturnedWarps.UnionWith(overlay.ReturnedWarps);
        run.PendingWarpMove = overlay.PendingWarpMove;
        run.StoryPartyDeliveryGenerationR343 = overlay.DeliveryGenerationR343;
        run.StoryPartyDeliveryFlagsR343 = overlay.DeliveryFlagsR343;
        if (overlay.Movie is { } movie)
        {
            byte[]? move = movie.MoveX.HasValue && movie.MoveY.HasValue ? [movie.MoveX.Value, movie.MoveY.Value] : null;
            RememberStoryMovieWarpR107(run, movie.Room, movie.Position, movie.Movie, move);
        }
        if (overlay.Graph is { } graph)
            RememberStoryGraphRoomMoveR110(run, graph.Room, graph.Layered, graph.Position);
        if (overlay.Layer is { } layer)
            RememberStoryLayerMoveR111(run, layer.Room, layer.Layer, layer.Layered, layer.Position);
        if (overlay.Visit is { } visit)
            RememberStorySceneVisitR112(run, visit.Room, visit.Position);
        if (overlay.WeeklySettlementApplied.HasValue)
            RememberStorySettlementR114(run, overlay.WeeklySettlementApplied.Value);
    }
}
