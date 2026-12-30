using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol.Handlers;

/// <summary>
/// Handles the 56.2.17 C1/op433 session self-check.  This operation is
/// deliberately stateless: the client sends a fixed eight-byte body and
/// expects a fixed 24-byte acknowledgement.  It must not touch inventory,
/// PVF or progression state, and it is distinct from the C0/op433 combo page
/// notification emitted by <see cref="Cn115Skills"/>.
/// </summary>
public sealed class Cn115AbilityReportAckHandler(Cn115BootstrapOptions options, IProtocolLog log) : IGameMessageHandler
{
    private static readonly byte[] CanonicalRequest = { 6, 1, 2, 3, 4, 5, 6, 0 };

    private readonly byte[] _trailer = ParseTrailer(options);

    public byte Category => 1;

    public ushort OpCode => 433;

    private static byte[] ParseTrailer(Cn115BootstrapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        byte[] trailer = Convert.FromHexString(options.AbilityReportTrailerHex);
        if (trailer.Length != 5)
        {
            throw new ArgumentException("Ability report ACK trailer must be exactly 5 bytes", nameof(options));
        }
        return trailer;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 21 || connection.Session.State != SessionState.CharacterSelected)
        {
            log.Write(ProtocolLogLevel.Warn, "ABILITY-433", $"Rejected frame shape/state len={frame.Length} state={connection.Session.State}", connection.ConnectionId);
            return;
        }

        if (connection.Cn115KeyMaterial is not { Length: 334 } keys)
        {
            log.Write(ProtocolLogLevel.Warn, "ABILITY-433", "Rejected frame: missing 334-byte session material", connection.ConnectionId);
            return;
        }

        byte[] plain;
        try
        {
            plain = Cn115PacketCipher.Transform(keys, OpCode, frame.Span[13..], encrypt: false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn, "ABILITY-433", $"Rejected encrypted body: {ex.Message}", connection.ConnectionId);
            return;
        }

        if (plain.Length != CanonicalRequest.Length || !plain.AsSpan().SequenceEqual(CanonicalRequest))
        {
            log.Write(ProtocolLogLevel.Warn, "ABILITY-433", $"Rejected non-canonical body len={plain.Length} hex={Convert.ToHexString(plain).ToLowerInvariant()}", connection.ConnectionId);
            return;
        }

        byte[] ack = new byte[24];
        ack[0] = 1;
        ack[1] = 1;
        _trailer.CopyTo(ack, 15);
        byte[] wire = GamePacketCn115.Seal(1, OpCode, Cn115PacketCipher.Transform(keys, OpCode, ack, encrypt: true));
        await connection.Sink.SendAsync(wire, "CN115 C1/op433 ability report ACK", ct).ConfigureAwait(false);
        log.Write(ProtocolLogLevel.Info, "ABILITY-433", $"Accepted canonical self-check and sent 24B ACK trailer={Convert.ToHexString(_trailer).ToLowerInvariant()}", connection.ConnectionId);
    }
}
