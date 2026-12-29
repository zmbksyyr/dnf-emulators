#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>Current sender sub_140D5D8B0 SetOpcode(2036) copies exactly five bytes: one caller-owned byte followed by int32 LE. The category-0 2036 reader is a separate ReadBytes configuration handler. [SERVER_POLICY] validate/consume this one-way diagnostic; do not invent an acknowledgement or durable state.</summary>
public sealed class Cn115ClientStatusEvent2036Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode=2036;
    public byte Category=>1;
    public ushort OpCode=>RequestOpCode;
    public readonly record struct Event(byte CallerByte,int Value);
    public static Event Parse(ReadOnlySpan<byte> body)
    {
        if(body.Length<5 || body.Length-5>=Cn115GapAck.BlockSize(RequestOpCode) || body[5..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("C2036 requires five sender bytes and zero cipher padding");
        return new Event(body[0],BinaryPrimitives.ReadInt32LittleEndian(body[1..5]));
    }
    public Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.AccountId is not long accountId || accountId<=0 || connection.Session.SelectedCharacterId is not long characterId || characterId<=0)
        {log.Write(ProtocolLogLevel.Warn,"GAP26","C2036 rejected: authenticated selected character required",connection.ConnectionId);return Task.CompletedTask;}
        try
        {
            Event e=Parse(Cn115AvatarFamilyWire.OpenBody(connection,RequestOpCode,frame.Span));
            log.Write(ProtocolLogLevel.Info,"GAP26",$"C2036 five-byte caller status consumed account={accountId} character={characterId} callerByte={e.CallerByte:X2} value={e.Value}; no response/state mutation [SERVER_POLICY]",connection.ConnectionId);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException)
        {log.Write(ProtocolLogLevel.Warn,"GAP26",$"C2036 rejected: {ex.Message}",connection.ConnectionId);}
        return Task.CompletedTask;
    }
}
