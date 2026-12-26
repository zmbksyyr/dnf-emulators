#nullable enable
using System;
using System.IO;
using System.Linq;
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
        // A durable receipt belongs to just this character. Peer claims
        // change independently and must not change this receipt on retry.
        byte[] response = paid
            ? Cn115OrdinaryCards.Selection(new[] { (Cn115OrdinaryCards.OwnSeat(run), cards) })
            : Cn110CardDelivery.Layout(run: run);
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

    private async Task SendOrdinarySelectionAsync(GameConnectionState c, QuestAdventureState run,
        Cn115OrdinaryCards.Plan cards, bool success, CancellationToken ct)
    {
        if (run.OrdinaryPartyR175 is not { SharedLoading: true } team || !success)
        {
            await Send(c, 1, 71, Cn115OrdinaryCards.Selection(
                new[] { (Cn115OrdinaryCards.OwnSeat(run), cards) }, success ? null : (ushort)4), ct);
            return;
        }
        var recipients = team.Members.Where(m => m.Current && m.State.Settled && m.State.Cards != null).ToArray();
        byte[] selection = Cn115OrdinaryCards.Selection(recipients.Select(m => (m.Seat, m.State.Cards!)).ToArray());
        await Send(c, 1, 71, selection, ct);
        foreach (var peer in recipients)
        {
            if (peer.Connection == c || !peer.Current) continue;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, peer.Connection.Disconnected);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await Send(peer.Connection, 1, 71, selection, timeout.Token);
            }
            catch (Exception ex) when (ex is IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                _log.Write(ProtocolLogLevel.Warn, "PARTY", "Card peer update deferred: " + ex.Message, peer.Connection.ConnectionId);
            }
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
