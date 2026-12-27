using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115PartyInvitations
{
    private sealed class Cn110PartyDeclineReplayR88(byte[] body)
    {
        public byte[] Body { get; } = body ?? throw new ArgumentNullException(nameof(body));
        public bool Delivered { get; set; }
    }

    private async Task PublishDeclineReplayAsync(Receipt receipt, CancellationToken ct)
    {
        Cn110PartyDeclineReplayR88? delivery = receipt.Decline;
        if (delivery == null || delivery.Delivered || !Current(receipt.Inviter))
        {
            return;
        }

        try
        {
            await Send(receipt.Inviter.Connection, 0, 8, delivery.Body, ct);
            if (!Current(receipt.Inviter) || !ReferenceEquals(receipt.Decline, delivery)) return;
            delivery.Delivered = true;
        }
        catch (Exception ex) when (ex is IOException ||
            ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            log.Write(
                ProtocolLogLevel.Warn,
                "PARTY",
                "Decline notification retained for duplicate-answer replay: " + ex.Message,
                receipt.Inviter.Connection.ConnectionId);
        }
    }
}
