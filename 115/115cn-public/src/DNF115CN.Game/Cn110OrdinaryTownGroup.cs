using System;
using System.Collections.Generic;

namespace DNF115CN.Game.Protocol;

public static class Cn110OrdinaryTownGroup
{
    public static long? Resolve(GameConnectionState connection, Cn115PartyDirectory.Snapshot? party,
        uint town, uint area, IReadOnlyDictionary<int,string> townIndex)
    {
        if (area != 0 || connection.QuestTownId != town || connection.QuestTownArea != area ||
            connection.QuestAdventure != null || connection.QuestDungeonMenu ||
            connection.PendingReturnTownCharacterId.HasValue || connection.PendingQuestContinuation != null ||
            connection.EnteredTownCinematic != null || connection.ReturnedQuestCinematic != null ||
            connection.SceneEntrySent && !connection.TutorialReturnSent ||
            party == null || party.Options.Mode != 0 || party.RunId != null ||
            !Cn110WaitingRoomPolicy.OwnsParty(connection, party)) return null;
        string? expected = town switch
        {
            198 => "forestofawakening.twn",
            237 => "godforsaken_plaza.twn",
            240 => "grandconstellationturtlelibrary.twn",
            248 => "halloftrials.twn",
            _ => null
        };
        if (expected == null || !townIndex.TryGetValue((int)town, out var relative)) return null;
        string path = relative.Replace('\\','/').Trim('/');
        if (!string.Equals(path,expected,StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(path,"town/"+expected,StringComparison.OrdinalIgnoreCase)) return null;
        return -1L-party.Id;
    }
}
