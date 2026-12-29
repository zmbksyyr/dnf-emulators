using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Pvf;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

internal static class Cn110TrainingRooms
{
    private const string Base = "dungeon/poongjintrainingroom/poongjintrainingroom";
    private static readonly Dictionary<uint, string> Paths = new()
    {
        [5000] = Base + ".dgn",
        [7142] = "dungeon/cataclysm/changeclass/7142_changeclass.dgn",
        [100003314] = Base + "_eachmap.dgn",
        [100003651] = Base + "_movedungeon.dgn",
        [100003652] = Base + "_movedungeon_eachmap.dgn",
        [100003653] = Base + "_movedungeon_keepstate.dgn",
        [100003654] = Base + "_movedungeon_keepstate_eachmap.dgn"
    };

    internal static bool IsTrainingId(uint id) => Paths.ContainsKey(id);

    internal static bool Matches(int id, string path) =>
        Paths.TryGetValue((uint)id, out var expected) &&
        string.Equals(path.Replace('\\', '/'), expected, StringComparison.OrdinalIgnoreCase);

    internal static void Configure(IReadOnlyList<PvfToken> tokens, QuestAdventureProfile profile)
    {
        var rooms = profile.Rooms;
        bool single = profile.Id is 5000 or 7142;
        if (!IsTrainingId(profile.Id) || profile.Quest != 0 || rooms.Length != (single ? 1 : 3) ||
            tokens.Count(t => t.Kind == 3 && t.Text == "[maze info]") != 1 ||
            rooms.Any(r => r.Map.Records.Length != 0 || r.Layers.Length != 0 || r.Map.Prefix[1] != 0))
            throw new InvalidDataException("Unexpected training room layout");

        if (single)
        {
            if (rooms[0].Map.Prefix[0] != 0 || rooms[0].Map.MapId != (profile.Id == 5000 ? 36250 : 76032) ||
                rooms[0].WarpTargets.Length != 0)
                throw new InvalidDataException("Unexpected single practice map");
            return;
        }

        var cells = rooms.Select(r => (int)r.Map.Prefix[0]).ToHashSet();
        var targets = new HashSet<int>();
        bool inside = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Text == "[warp map condition]") { inside = true; continue; }
            if (tokens[i].Text == "[/warp map condition]") { inside = false; continue; }
            if (!inside) continue;
            if (i + 5 >= tokens.Count || tokens[i].Text != "[source grid pos]" ||
                tokens[i+1] is not { Kind: 0, Bits: -1 } || tokens[i+2] is not { Kind: 0, Bits: -1 } ||
                tokens[i+3].Text != "[dest grid pos]" || tokens[i+4].Kind != 0 ||
                tokens[i+5] is not { Kind: 0, Bits: 0 } || !targets.Add(tokens[i+4].Bits))
                throw new InvalidDataException("Unexpected practice warp");
            i += 5;
        }
        if (inside || rooms[0].Map.Prefix[0] != 1 || !cells.SetEquals(new[] { 0, 1, 2 }) || !targets.SetEquals(cells))
            throw new InvalidDataException("Incomplete practice room routes");
        foreach (var room in rooms)
            room.WarpTargets = targets.Where(x => x != room.Map.Prefix[0]).OrderBy(x => x).Select(x => new[] { x, 0 }).ToArray();
    }
}

public sealed partial class Cn115QuestAdventure
{
    private async Task MoveTrainingRoomAsync(GameConnectionState c, QuestAdventureState run,
        ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (!run.Loaded || run.Clear || frame.Length != 141) return;
        byte[] request = Cn115PacketCipher.Transform(c.Cn115KeyMaterial!, 45, frame.Span[13..], false);
        if (request[10] != 0 || !run.CurrentRoom.WarpTargets.Any(p => p[0] == request[0] && p[1] == request[1])) return;
        int target = Array.FindIndex(run.Profile.Rooms, r => r.Map.Prefix[0] == request[0] && r.Map.Prefix[1] == request[1]);
        if (target < 0 || target == run.Room) return;
        run.EntryDirection = null;
        run.Room = target;
        await InstallRoom(c, run, ct, forceFull: true);
    }
}
