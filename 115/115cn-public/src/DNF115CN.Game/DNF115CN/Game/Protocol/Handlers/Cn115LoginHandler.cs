using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Accounts;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Persistence.Model;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

public sealed class Cn115LoginHandler(AccountService accounts, IProtocolLog log,
    TimeProvider? clock = null, Cn115BootstrapFlow? bootstrap = null,
    byte[]? legacySecret = null, Cn115ChannelHandoffs? handoffs = null) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 1;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        byte[]? keys = connection.Cn115KeyMaterial;
        if (keys == null || keys.Length != 334 || frame.Length <= 13 || (frame.Length - 13) % 8 != 0)
            return;
        try
        {
            LoginRequestCn115.Prefix prefix = LoginRequestCn115.Parse(
                Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],false));
            string text = new UTF8Encoding(false,true).GetString(prefix.PlatformData);
            DateTimeOffset now = (clock ?? TimeProvider.System).GetUtcNow();
            string material = text;
            LoginSessionRecord? session = handoffs == null
                ? null : await handoffs.TakeAsync(connection,material,ct).ConfigureAwait(false);
            bool transferred = session != null;
            if (!transferred) text = RemoteTicketEnvelope.Unwrap(accounts,material,now);
            bool oneTimeTicket;
            if (transferred)
                oneTimeTicket = true;
            else if (text.Length == 32 && text.All(Uri.IsHexDigit))
            {
                session = accounts.RedeemLoginTicket(text,now);
                oneTimeTicket = true;
            }
            else if (legacySecret is { Length: >= 32 and <= 64 } &&
                LocalLoginJwt.TryRead(text,legacySecret,now,out LocalLoginJwt.Credentials credentials))
            {
                session = accounts.Login(credentials.Account,credentials.Password).Session;
                oneTimeTicket = false;
            }
            else
            {
                log.Write(ProtocolLogLevel.Warn,"LOGIN",
                    "Login material is neither a valid one-time ticket nor an enabled legacy JWT",
                    connection.ConnectionId);
                return;
            }
            if (session == null)
            {
                string reason = "Loopback legacy JWT did not resolve to an active local account";
                string suffix = "";
                if (oneTimeTicket)
                {
                    bool redeemed = accounts.FindSession(text)?.RedeemedAt != null;
                    reason = redeemed
                        ? "One-time login ticket already used"
                        : "One-time login ticket unknown or expired";
                    if (redeemed)
                    {
                        suffix = "; channel handoff rejected: " +
                            (handoffs?.DescribeRejected(connection, material) ?? "handoff service disabled") +
                            "; a restarted client must request a fresh /api/login ticket";
                    }
                }
                log.Write(ProtocolLogLevel.Warn,"LOGIN",
                    $"{reason}; port={connection.LocalPort} server={connection.Cn115ServerNo} " +
                    $"channel={connection.Cn115ChannelNo}{suffix}",connection.ConnectionId);
                return;
            }
            connection.Session.Authenticate(session.AccountId,session.AccountName,session.Token);
            connection.ChannelProof = handoffs != null && oneTimeTicket && accounts.UsesRandomLoginTickets
                ? Cn115ChannelHandoffs.Capture(session,material) : null;
            log.Write(ProtocolLogLevel.Info,"LOGIN",transferred
                ? $"Channel handoff accepted; port={connection.LocalPort} server={connection.Cn115ServerNo} channel={connection.Cn115ChannelNo}"
                : oneTimeTicket ? "One-time login ticket redeemed; local account authenticated"
                : "Loopback legacy JWT accepted; local account authenticated",connection.ConnectionId);
            if (bootstrap != null) await bootstrap.SendAsync(connection,ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
        {
            log.Write(ProtocolLogLevel.Warn,"LOGIN","Malformed local login request; no account accepted",
                connection.ConnectionId);
        }
    }
}
