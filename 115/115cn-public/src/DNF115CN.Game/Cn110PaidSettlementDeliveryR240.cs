#nullable enable
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed class Cn110PaidSettlementDeliveryReceiptR240(Cn110DungeonDeliveryStampR480 owner)
    {
        internal Cn110DungeonDeliveryStampR480 Owner { get; } = owner;
        internal bool Delivered { get; set; }
    }

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110PaidSettlementDeliveryReceiptR240>
        Cn110PaidSettlementDeliveryR240 = new();

    private static bool IsPaidSettlementReplayR240(QuestAdventureState run) =>
        run.LegacyHell != null || run.Wisdom != null || run.ParadoxBattle != null;

    private static bool CanExitPaidSettlementR240(QuestAdventureState run, long connection)
    {
        if (!Cn110PaidSettlementDeliveryR240.TryGetValue(
                run, out Cn110PaidSettlementDeliveryReceiptR240? receipt))
            // Ordinary/story runs do not use the paid settlement receipt.  A
            // paid run, however, must never treat an absent volatile receipt
            // as successful delivery: that is exactly the crash/reconnect
            // window restored by R1763.  The restored result path installs a
            // fresh receipt and marks it delivered only after the complete
            // replay has reached this connection.
            return !IsPaidSettlementReplayR240(run);

        return receipt.Owner.Connection == connection && receipt.Delivered;
    }

    private Cn110PaidSettlementDeliveryReceiptR240 BeginPaidSettlementDeliveryR1753(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run)
    {
        Cn110PaidSettlementDeliveryR240.Remove(run);
        var receipt = new Cn110PaidSettlementDeliveryReceiptR240(
            CaptureDungeonDeliveryR480(connection,character,run.RunId));
        Cn110PaidSettlementDeliveryR240.Add(run,receipt);
        return receipt;
    }

    private bool FinishPaidSettlementDeliveryR1753(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run,
        Cn110PaidSettlementDeliveryReceiptR240 receipt)
    {
        if (!OwnsDungeonDeliveryR480(connection,character,receipt.Owner,run)) return false;
        receipt.Delivered = true;
        return true;
    }

    private async Task ReplayPaidSettlementR240Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        CancellationToken ct)
    {
        if (!run.Settled || !run.Clear || !run.Profile.Ordinary ||
            !IsPaidSettlementReplayR240(run))
            return;

        Cn110PaidSettlementDeliveryReceiptR240 receipt =
            BeginPaidSettlementDeliveryR1753(connection,character,run);

        // R92 reprojects the already committed result. It does not grant the
        // durable rewards again; the stores behind R100-R103 keep their own
        // idempotent receipts.
        if (await ReplayOrdinarySettlementR92Async(connection, character, run, ct))
            FinishPaidSettlementDeliveryR1753(connection,character,run,receipt);
    }
}
