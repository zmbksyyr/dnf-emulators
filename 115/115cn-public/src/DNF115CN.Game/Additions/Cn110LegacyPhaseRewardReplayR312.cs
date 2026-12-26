#nullable enable
using DNF115CN.Game.Sessions;
using DNF115CN.Game.SpecialDungeons;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115LegacyRaidPreparation
{
    private static void RestoreLegacyPhaseRewardR312(
        RaidRun run, GameConnectionState connection, ResultDelivery sent)
    {
        long? account = connection.Session.AccountId;
        long? character = connection.Session.SelectedCharacterId;
        if (account.HasValue && character.HasValue &&
            run.PhaseRewardDeliveredR312(account.Value, character.Value))
            sent.Cards = true;
    }
}
