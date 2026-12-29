using System.Linq;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

internal static class Cn110SubjugationPartyGuard
{
    // The ordinary-dungeon path does not yet own a shared party run.  At the
    // last pre-payment boundary, refuse a frozen roster if any member has left
    // the selected-character/town state or already entered another dungeon.
    // This prevents charging the initiator against a roster that can no longer
    // participate, while leaving the existing single-character path unchanged.
    internal static bool Ready(
        Cn115PartyDirectory.Snapshot expected,
        GameConnectionState? initiator = null) =>
        expected.Members.Length is >= 2 and <= 8 && expected.Members.All(member =>
        {
            GameConnectionState? connection = member.Connection;
            bool menuAllowed = initiator != null && ReferenceEquals(connection, initiator);
            return connection != null && !connection.StreamBroken &&
                !connection.Disconnected.IsCancellationRequested &&
                connection.Session.State == SessionState.CharacterSelected &&
                connection.Session.AccountId == member.Account &&
                connection.Session.SelectedCharacterId == member.Character &&
                connection.Cn115ServerNo == expected.Server && connection.Cn115ChannelNo == expected.Channel &&
                connection.QuestAdventure == null &&
                (menuAllowed || !connection.QuestDungeonMenu) &&
                connection.QuestTownId.HasValue;
        });
}
