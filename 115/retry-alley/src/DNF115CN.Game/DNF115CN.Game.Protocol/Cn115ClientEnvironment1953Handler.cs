#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current-client (1,1953) reports an opaque byte, StartFromLauncher:u16,
/// and LoginClientPlatform:u16; the native sender writes five logical bytes
/// and the current decrypted frame is padded to eight with three zero bytes.
/// The native S2C reader consumes u16/u16/u32. The reply mapping below is an
/// explicit SERVER_POLICY, not a claim about undocumented native server behavior.
/// </summary>
public sealed class Cn115ClientEnvironment1953Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 1953;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;

    public readonly record struct Report(byte OpaqueTag, ushort StartFromLauncher, ushort LoginClientPlatform);

    public static Report Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 8)
            throw new InvalidDataException("C1953 requires the current eight-byte decrypted body");
        if (body[5..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C1953 requires three zero padding bytes");
        ushort startFromLauncher = BinaryPrimitives.ReadUInt16LittleEndian(body[1..3]);
        return new Report(body[0], startFromLauncher,
            BinaryPrimitives.ReadUInt16LittleEndian(body[3..5]));
    }

    /// <summary>
    /// [SERVER_POLICY] Echo the two current sender values in the current client's
    /// S2C u16/u16 reader slots and set its remaining u32 field to zero.
    /// This is bounded negotiation; no database state or gameplay reward changes.
    /// </summary>
    public static byte[] BuildReply(Report report)
    {
        byte[] reply = new byte[9];
        reply[0] = 1; // Current cat1 dispatcher consumes the success byte before callback payload.
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(1, 2), report.StartFromLauncher);
        BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(3, 2), report.LoginClientPlatform);
        BinaryPrimitives.WriteUInt32LittleEndian(reply.AsSpan(5, 4), 0);
        return reply;
    }

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        Report report;
        try
        {
            report = Parse(Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", $"C1953 rejected: {ex.Message}", connection.ConnectionId);
            return;
        }

        byte[] reply = BuildReply(report);
        try
        {
            await Cn115AvatarFamilyWire.SendAsync(connection, RequestOpCode, reply,
                "C1953 current-client environment negotiation [SERVER_POLICY]", ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info, "GAP26",
                $"C1953 reply opaqueTag={report.OpaqueTag} startFromLauncher={report.StartFromLauncher} loginClientPlatform={report.LoginClientPlatform} reserved=0 plaintext={Convert.ToHexString(reply)}; no persistent state mutation",
                connection.ConnectionId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", $"C1953 reply send failed: {ex.GetType().Name}: {ex.Message}", connection.ConnectionId);
        }
    }
}