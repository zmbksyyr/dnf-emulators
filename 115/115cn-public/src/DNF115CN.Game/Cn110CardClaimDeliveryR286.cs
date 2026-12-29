#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    public Cn110CardClaimDeliveryStoreR286? CardClaimDeliveryStoreR286 { get; set; }

    private void CommitCardClaimDeliveryR286(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, bool paid)
    {
        Cn110CardClaimDeliveryStoreR286? store = CardClaimDeliveryStoreR286;
        Cn115OrdinaryCards.Plan? cards = run.Cards;
        if (store == null || cards == null || (paid ? !cards.PaidClaimed : !cards.FreeClaimed)) return;

        // The inventory transaction is already committed at this point. Persist its view before network delivery.
        SaveDurablePaidRecoveryR159(run);
        SaveDurableOrdinarySoloR302(run);
        SaveDurableOrdinaryPartyR175(run);
        byte[] response = paid
            ? Cn115OrdinaryCards.Selection(cards, null)
            : Cn110CardDelivery.Layout();
        try
        {
            store.Save(new Cn110CardClaimDeliveryStoreR286.Receipt(
                run.RunId, character.AccountId, character.Id, paid ? 1 : 0,
                CardClaimRulesR286(run.Profile), paid ? (ushort)71 : (ushort)70,
                response, false));
            RememberCardDeliveryOwnerR480(connection, character, run, paid);
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            _log.Write(ProtocolLogLevel.Warn, "DUNGEON",
                "R286 card delivery receipt retained by inventory transaction only: " + ex.Message,
                connection.ConnectionId);
        }
    }

    private void AcknowledgeCardClaimDeliveryR286(
        GameConnectionState connection, CharacterRecord character, QuestAdventureState run, bool paid)
    {
        if (!OwnsCardDeliveryR480(connection, character, run, paid)) return;
        CardClaimDeliveryStoreR286?.Acknowledge(
            character.AccountId, character.Id, run.RunId, paid ? 1 : 0);
    }

    private async Task ReplayPendingCardClaimDeliveryR286Async(
        GameConnectionState connection, CharacterRecord character, CancellationToken ct)
    {
        Cn110CardClaimDeliveryStoreR286? store = CardClaimDeliveryStoreR286;
        if (store == null) return;
        foreach (Cn110CardClaimDeliveryStoreR286.Receipt receipt in store.Pending(character.AccountId, character.Id))
        {
            Cn110DungeonDeliveryStampR480 owner =
                CaptureDungeonDeliveryR480(connection, character, receipt.RunId);
            await PublishOrdinaryCardClaimR90Async(connection, character, ct);
            if (!OwnsDungeonDeliveryR480(connection, character, owner)) return;
            await Send(connection, 1, receipt.ResponseOp, receipt.Response, ct);
            if (!OwnsDungeonDeliveryR480(connection, character, owner)) return;
            store.Acknowledge(character.AccountId, character.Id, receipt.RunId, receipt.ClaimType);
        }
    }

    private static string CardClaimRulesR286(QuestAdventureProfile profile)
    {
        string source = $"cn110-card-delivery-r286/{profile.Id}/{profile.Difficulty}/" +
            $"{profile.InfoHex}/{profile.ResultHex}/{profile.RewardsHex}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));
    }
}
