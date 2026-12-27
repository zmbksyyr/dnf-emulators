#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    // R351 deliberately uses R175's live participant identity instead of inventing a
    // second protocol token.  A restored process cannot have an old live connection,
    // while an in-process reconnect replaces the participant atomically.
    private static bool OwnsOrdinaryPartyMemberR351(
        GameConnectionState connection, QuestAdventureState run)
    {
        Cn110OrdinaryPartyR175? party = run.OrdinaryPartyR175;
        if (party == null) return true;
        return party.Members.Any(member => member.Current &&
            ReferenceEquals(member.State, run) &&
            ReferenceEquals(member.Connection, connection) &&
            member.Account == connection.Session.AccountId &&
            member.Character == connection.Session.SelectedCharacterId);
    }

    private async Task ReplayOrdinaryPartyMemberResultR351Async(
        Cn110OrdinaryPartyR175.Participant member, CancellationToken ct)
    {
        QuestAdventureState run = member.State;
        if (!run.Profile.Ordinary || !run.Settled ||
            !OwnsOrdinaryPartyMemberR351(member.Connection, run)) return;
        await ReplayOrdinarySettlementR92Async(member.Connection, member.Player, run, ct);
    }
}
