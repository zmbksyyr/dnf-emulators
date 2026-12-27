using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class QuestSeries
{
    internal sealed record Rule(string Mode, bool Daily, int[] Args, int[] Dungeons, int[][] Targets, int[][] Rules);
    internal static readonly Dictionary<uint,Rule> Catalog = Load();
    private static Dictionary<uint,Rule> Load()
    {
        using var stream = typeof(QuestSeries).Assembly.GetManifestResourceStream("FreshRoot.quest-series.json");
        var rules=JsonSerializer.Deserialize<Dictionary<uint,Rule>>(stream)!;
        ClassQuestRules.AddTo(rules);
        // Ekon asks for three regular clears and a trial clear. 53764 is a
        // passive object, not an enemy actor. Count only confirmed settlements.
        rules[2942]=rules[2942] with {Mode="repeat", Targets=[[5097,0,3,-1],[5098,0,1,-1]]};
        return rules;
    }

    public static bool Trigger(uint id) => Catalog.GetValueOrDefault(id)?.Mode is "range" or "play";
    public static bool InRange(uint id, GameSession s)
    {
        if (s.Phase != "Town") return false;
        var a = Catalog[id].Args;
        // NPC-relative objectives use the town phase placements from the V34 maps.
        bool Near(int town,int area,int x,int y) => s.Town==town && s.Area==area &&
            Math.Abs(s.X-x)<=a[1] && Math.Abs(s.Y-y)<=a[2];
        if (a.Length == 3) return a[0] switch {
            15 => Near(39,0,838,156) || Near(2,2,485,197),
            11 => Near(40,6,1557,149) || Near(40,1,1557,149) || Near(40,4,885,238) || Near(4,1,449,205),
            78 => Near(14,1,1397,210),
            344 => Near(32,1,681,241) || Near(22,1,681,241),
            _ => false
        };
        return (a.Length == 6 && s.Town == a[0] && s.Area == a[1] &&
            s.X >= a[2] && s.Y >= a[3] && s.X <= a[2]+a[4] && s.Y <= a[3]+a[5]);
    }

    public static void ResetDaily(JsonObject state)
    {
        var completed = state["completed_quests"] as JsonArray;
        if (completed != null)
            for (int i = completed.Count-1; i >= 0; i--)
                if (uint.TryParse(completed[i]?.ToString(),out uint id) && Catalog.GetValueOrDefault(id)?.Daily == true)
                    completed.RemoveAt(i);
        foreach (var (id, rule) in Catalog)
            if (rule.Daily) (state["epic_hunt_counts"] as JsonObject)?.Remove(id.ToString());
    }

    public static string Receipt(uint id) => Catalog.GetValueOrDefault(id)?.Daily == true
        ? $"{id}:{CharStore.FatigueDay(DateTimeOffset.UtcNow)}" : id.ToString();

    public static bool Match(Rule r, int i, uint dungeon, uint code, int difficulty, int kind)
    {
        var t = r.Targets[i];
        if (t[0] >= 0 && t[0] != dungeon || difficulty < t[3]) return false;
        if (r.Mode == "clear")
        {
            for (int j=0; j+1<r.Args.Length; j+=2)
                if (r.Args[j] == dungeon && difficulty >= r.Args[j+1]) return true;
            return false;
        }
        if (r.Mode == "repeat") return true;
        if (r.Mode is "trial" or "raid") return t[1] == code;
        if (r.Dungeons.Length != 0 && !r.Dungeons.Contains((int)dungeon)) return false;
        return t[1] switch { -1 => true, -2 => kind == 2, -3 => kind is 3 or 8, _ => t[1] == code };
    }
}

public sealed partial class GameServer
{
    private async Task SeriesFactAsync(Stream stream, GameSession s, string fact, uint code)
    {
        if (s.Selected == null || s.Account != s.Selected.AccountId || !s.AcceptedQuests.Any(id =>
            id==8736 && (fact=="trial" || fact=="raid") || QuestSeries.Catalog.TryGetValue(id,out var rule) && (rule.Mode == fact || fact=="clear" && rule.Mode=="repeat"))) return;
        var progress = _store.RecordEpicHuntKill(s.Selected,s.DungeonId,code,difficulty:s.DungeonDifficulty,
            fact:fact,solo:s.Sirocco?.TrialMode ?? (s.SpecialRunMembers==1));
        if (!progress.Changed || progress.Row == null) return;
        ApplyTicketRow(s,progress.Row);
        await SendAsync(stream,s,0,561,Packets.ActiveQuestList(s.AcceptedQuests,s.Selected),"series-progress561");
    }
}
