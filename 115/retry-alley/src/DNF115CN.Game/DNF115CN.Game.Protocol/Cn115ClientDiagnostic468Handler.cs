#nullable enable
using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>Current sender sub_140CC3C70 is gated on a local file and serializes 2×u8,u32,4×u16,2×u8 (16B). [SERVER_POLICY] consume a bounded opaque diagnostic digest only; no reply or business mutation.</summary>
public sealed class Cn115ClientDiagnostic468Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode=468;
    public byte Category=>1;
    public ushort OpCode=>RequestOpCode;
    public static string Digest(ReadOnlySpan<byte> body)
    {
        if(body.Length!=16)throw new InvalidDataException("C468 requires the exact current 16-byte client diagnostic layout");
        return Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
    }
    public Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.AccountId is not long accountId || accountId<=0 || connection.Session.SelectedCharacterId is not long characterId || characterId<=0)
        {log.Write(ProtocolLogLevel.Warn,"GAP26","C468 rejected: authenticated selected character required",connection.ConnectionId);return Task.CompletedTask;}
        try
        {
            string digest=Digest(Cn115AvatarFamilyWire.OpenBody(connection,RequestOpCode,frame.Span));
            log.Write(ProtocolLogLevel.Info,"GAP26",$"C468 client diagnostic consumed account={accountId} character={characterId} body=16 sha256={digest}; opaque fields discarded; no S2C/state mutation [SERVER_POLICY]",connection.ConnectionId);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {log.Write(ProtocolLogLevel.Warn,"GAP26",$"C468 rejected: {ex.Message}",connection.ConnectionId);}
        return Task.CompletedTask;
    }
}
