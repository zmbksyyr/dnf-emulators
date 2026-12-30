#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>
/// Current-client C1/op2178 serializes length:u32 and a compact Base64 report
/// from the native 600-byte report buffer. The registered S2C callback is a
/// no-op. [SERVER_POLICY] Validate and consume the report, retaining only its
/// digest in diagnostics; never send an invented reply or mutate game state.
/// </summary>
public sealed class Cn115ClientSnapshot2178Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode = 2178;
    public byte Category => 1;
    public ushort OpCode => RequestOpCode;
    public readonly record struct Report(int BodyLength, int EncodedLength, string Sha256);

    public static Report Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4 || body.Length > 612)
            throw new InvalidDataException("C2178 report envelope exceeds the native bounded buffer");
        uint length = BinaryPrimitives.ReadUInt32LittleEndian(body[..4]);
        if (length == 0 || length > 600 || length % 4 != 0 || length > body.Length - 4)
            throw new InvalidDataException("C2178 encoded length is invalid");
        int used = checked(4 + (int)length);
        if (body.Length - used >= Cn115GapAck.BlockSize(RequestOpCode)
            || body[used..].IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("C2178 cipher padding is invalid");
        ReadOnlySpan<byte> encoded = body[4..used];
        foreach (byte value in encoded)
            if (value > 0x7F || char.IsWhiteSpace((char)value))
                throw new InvalidDataException("C2178 requires compact ASCII Base64");
        Span<byte> decoded = stackalloc byte[450];
        if (!Convert.TryFromBase64String(Encoding.ASCII.GetString(encoded), decoded, out int written)
            || written == 0)
            throw new InvalidDataException("C2178 payload is invalid Base64");
        return new Report(body.Length, checked((int)length), Convert.ToHexString(SHA256.HashData(decoded[..written])).ToLowerInvariant());
    }

    public Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (connection.Session.State != SessionState.CharacterSelected
            || connection.Session.AccountId is not long accountId || accountId <= 0
            || connection.Session.SelectedCharacterId is not long characterId || characterId <= 0)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", "C2178 rejected: authenticated selected character required", connection.ConnectionId);
            return Task.CompletedTask;
        }
        try
        {
            Report report = Parse(Cn115AvatarFamilyWire.OpenBody(connection, RequestOpCode, frame.Span));
            log.Write(ProtocolLogLevel.Info, "GAP26", $"C2178 one-way snapshot consumed account={accountId} character={characterId} body={report.BodyLength} encoded={report.EncodedLength} sha256={report.Sha256}; body discarded; no S2C/state mutation [SERVER_POLICY]", connection.ConnectionId);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {
            log.Write(ProtocolLogLevel.Warn, "GAP26", $"C2178 rejected: {ex.Message}", connection.ConnectionId);
        }
        return Task.CompletedTask;
    }
}
