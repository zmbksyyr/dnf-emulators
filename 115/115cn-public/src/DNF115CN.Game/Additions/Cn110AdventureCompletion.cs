using System;
using System.Buffers.Binary;
using System.Linq;

namespace DNF115CN.Game.Protocol;

// Native 93d6b0: authored alternative clear maps are independent of the primary
// endpoint's return-to-base and terminal-cinematic conditions.
internal static class Cn110AdventureCompletion
{
    public static bool Ready(QuestAdventureState run, bool roomClear)
    {
        if (run.Clear || !roomClear) return false;
        var profile = run.Profile;
        var room = run.CurrentRoom;
        bool alternative = profile.AlternativeClearMaps.Contains(room.Map.MapId);
        if (!alternative && run.Room != profile.Rooms.Length - 1) return false;

        var root = profile.Rooms[run.Room];
        var visit = root.SceneVisit;
        if (visit != null && (!run.ReturnedWarps.Contains(run.Room) || room.Map.Records.Any(row =>
            visit.ReturnDeaths.Contains(BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(8))) &&
            !run.Dead.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))))) return false;

        if (!alternative)
        {
            if (room.Map.MapId != (profile.ClearMap == 0 ? root.Map.MapId : profile.ClearMap)) return false;
            if (root.ReturnToBase && !run.ReturnedScenes.Contains(run.Room)) return false;
            if (profile.TerminalScene != null && !run.TerminalSceneReached) return false;
        }

        // An empty transit map is not itself proof of a clear. It still needs a
        // completed authored signal, combat encounter, or reached terminal scene.
        return run.TerminalSceneReached ||
            room.Map.Records.Any(row => !room.NonBlockingEntities.Contains(BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(6)))) ||
            (room.ClearSignalEntities.Length != 0 && room.ClearSignalEntities.All(run.Dead.Contains));
    }
}
