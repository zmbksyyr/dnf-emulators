#nullable enable
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private static bool CanReturnPaidDungeonR1770(QuestAdventureState? run, long connection)
    {
        if (run == null || !IsPaidSettlementReplayR240(run)) return true;
        return run.Settled && run.Clear && CanExitPaidSettlementR240(run,connection);
    }

    private bool ClosePaidDungeonAfterReturnR1770(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState? run)
    {
        if (run == null || !IsPaidSettlementReplayR240(run)) return true;
        if (PaidDungeonStoreR159 == null)
        {
            ReleaseDungeonRecoveryR121(connection,character,run);
            return true;
        }
        if (!CloseDurablePaidRecoveryR159(run))
        {
            if (run.Settled && run.Clear &&
                PaidDungeonStoreR159.RejectPaidDungeonR159(character.AccountId, character.Id, run.RunId))
            {
                ReleaseDungeonRecoveryR121(connection, character, run);
                return true;
            }
            return false;
        }
        ReleaseDungeonRecoveryR121(connection,character,run);
        return true;
    }
}
