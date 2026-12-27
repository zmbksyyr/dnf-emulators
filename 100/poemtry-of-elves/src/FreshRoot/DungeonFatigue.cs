using System;
using System.Collections.Generic;
using System.Text.Json;
namespace FreshRoot;
public static class DungeonFatigue
{
    static readonly Lazy<Dictionary<uint,int[]>> Rules = new(() => {
        using var input=typeof(DungeonFatigue).Assembly.GetManifestResourceStream("FreshRoot.v34-fatigue.json");
        return JsonSerializer.Deserialize<Dictionary<uint,int[]>>(input)!;
    });
    // -1 means one point per newly visited room. Mode-specific raids charge at their own entry.
    public static int Cost(uint id) => Rules.Value.TryGetValue(id,out var row) ? row[0] : SeasonCatalog.Find(id,0)?.Fatigue ?? (BladeSongDungeons.IsBladeSongDungeon(id)?-BladeSongDungeons.FatiguePerRoom(id):1);
    public static int Minimum(uint id) => Rules.Value.TryGetValue(id,out var row) ? row[1] : Cost(id)==0 ? 0 : 1;
    public static bool Standard(uint id) => !SpecialObjectives.Tower(id) && !TutorialCatalog.IsTutorial(id) &&
        !Packets.IsTrainingRoom(id) && (SpecialDungeons.Find(id)==null || BlackCrowRun.IsDailyDungeon(id) || BladeSongDungeons.FatiguePerRoom(id)>0)
        && !ExileRun.IsExileDungeon(id) && !BlackCrowRun.IsChargedDungeon(id) && !AntonRaidCatalog.IsAntonRaidDungeon((int)id);
}
