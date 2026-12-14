using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public static class StorySelector
{
    // Town/area -> PVF world map. Each [dungeon] row holds ID, minimum level,
    // quest condition (0 completed, 1 in progress, 2 not completed), quest ID.
    private sealed record Rules(Dictionary<string,int> Areas, Dictionary<int,int[][]> Gates);
    private static readonly Lazy<Rules> Data = new(() =>
    {
        using var input = typeof(StorySelector).Assembly.GetManifestResourceStream("FreshRoot.story-selector.json")!;
        return JsonSerializer.Deserialize<Rules>(input)!;
    });

    public static int[] Available(GameSession s)
    {
        if (s.Selected == null || s.Phase != "Town" || s.SpecialRunKind != 0 ||
            !Data.Value.Areas.TryGetValue($"{s.Town}/{s.Area}",out int gate))
            return Array.Empty<int>();
        var complete = QuestCatalog.EffectiveCompleted(s.Selected).ToHashSet();
        var active = QuestCatalog.EffectiveAccepted(s.Selected,s.AcceptedQuests).ToHashSet();
        var ids = new SortedSet<int>();
        foreach (var rule in Data.Value.Gates[gate])
        {
            if (s.Selected.Level < rule[1]) continue;
            uint quest = (uint)Math.Max(rule[3],0);
            bool allowed = rule[2] switch
            {
                0 => quest == 0 || complete.Contains(quest),
                1 => active.Contains(quest),
                2 => !complete.Contains(quest),
                _ => false
            };
            if (allowed) ids.Add(rule[0]);
        }
        return ids.ToArray();
    }
}

public sealed partial class GameServer
{
    private async Task SendStoryPermissionsAsync(Stream stream, GameSession s)
    {
        var ids = StorySelector.Available(s);
        if (ids.Length == 0) return;
        var packet = new List<byte>(2 + 5 * ids.Length);
        Wire.PutU16(packet, checked((ushort)ids.Length));
        foreach (int id in ids)
        {
            Wire.PutU32(packet, (uint)id);
            packet.Add(1);
        }
        await SendAsync(stream,s,0,5,packet.ToArray(),"story-selector-permissions5");
        _log.Write($"DIAG story-selector char={s.Selected.Id} town={s.Town}/{s.Area} permitted={string.Join(",",ids)}");
    }
}
