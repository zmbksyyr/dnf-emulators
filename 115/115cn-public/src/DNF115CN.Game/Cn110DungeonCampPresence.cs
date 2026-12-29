namespace DNF115CN.Game.Protocol;

public sealed class Cn110DungeonCampPresence(PvfGameContent content, Cn115PartyDirectory parties, Cn115RaidDirectory raids)
{
    public long? Group(GameConnectionState c, uint town, uint area)
    {
        if (raids.Find(c) is { } raid &&
            content.GetPvfModernRaids().Entries.TryGetValue(raid.Options.Raid, out var route) &&
            (Matches(route.WaitingRoom,town,area) || Matches(route.RecruitingRoom,town,area)))
            return 1L + raid.Key;

        var party = parties.Find(c);
        if (party?.Options.Mode == 0)
            return Cn110OrdinaryTownGroup.Resolve(c, party, town, area, content.Documents.Index("town"));
        if (party == null || party.Closing || !Cn110WaitingRoomPolicy.OwnsParty(c, party) ||
            Cn115LegionState.Content(party.Options.Mode) is not { } name ||
            !content.GetPvfLegions().Definitions.TryGetValue(name, out var legion))
            return null;
        return (legion.Waiting.Town == town && legion.Waiting.Index == area) ||
               (legion.Recruiting.Town == town && legion.Recruiting.Index == area) ? -1L - party.Id : null;
    }

    private static bool Matches(int[] rooms, uint town, uint area) =>
        rooms.Length >= 2 && rooms[0] == town && rooms[1] == area;
}
