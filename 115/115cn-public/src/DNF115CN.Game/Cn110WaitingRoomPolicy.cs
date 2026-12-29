using System;
using System.Linq;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110WaitingRoomPolicy
{
    internal static bool OwnsParty(GameConnectionState connection, Cn115PartyDirectory.Snapshot? party)
    {
        if (party == null || party.Closing || connection.StreamBroken || connection.Disconnected.IsCancellationRequested ||
            connection.Session.State != SessionState.CharacterSelected ||
            party.Server != connection.Cn115ServerNo || party.Channel != connection.Cn115ChannelNo)
            return false;
        var identity = connection.Session.ReadIdentity();
        return party.Members.Any(member => ReferenceEquals(member.Connection, connection) &&
            member.Account == connection.Session.AccountId &&
            member.Character == connection.Session.SelectedCharacterId && member.Identity == identity);
    }

    // A camp is an area, not its default spawn coordinate. A successfully placed
    // character may move freely without triggering a new recovery teleport.
    internal static bool InArea(GameConnectionState connection, int town, int area) =>
        connection.QuestTownId == town && connection.QuestTownArea == area;
}

public sealed partial class Cn115OculusPreparation
{
    public bool CanEnterWaitingRoom(GameConnectionState connection, uint town, uint area)
    {
        var modes = catalog.Modes.Values.Where(mode => mode.Waiting.Town == town &&
            mode.Waiting.Index == area).ToArray();
        if (modes.Length == 0) return true;

        var party = parties.Find(connection);
        if (!Cn110WaitingRoomPolicy.OwnsParty(connection, party) || !Matches(party) ||
            (Channel != null && !Channel.Matches(connection)))
            return false;
        if (connection.Session.SelectedCharacterId is not long character ||
            departures.ContainsKey((connection.ConnectionId, character)))
            return false;
        return modes.Any(mode => mode.Id == party.Options.ModeValue);
    }
}
