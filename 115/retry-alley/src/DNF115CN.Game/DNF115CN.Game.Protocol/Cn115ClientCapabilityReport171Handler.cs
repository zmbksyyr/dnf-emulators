#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>Current IDB sender sub_145242EB0 sends header 3B plus four (u8,u32,u32) records and cipher zero padding. [SERVER_POLICY] consume this client-local snapshot; no C0/C1 acknowledgement is registered.</summary>
public sealed class Cn115ClientCapabilityReport171Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode=171;
    public byte Category=>1;
    public ushort OpCode=>RequestOpCode;
    public readonly record struct Report(byte Source,byte SnapshotFlag,byte Count,uint ValuesHash);
    public static Report Parse(ReadOnlySpan<byte> body)
    {
        if(body.Length!=48 || body[2]!=4 || body[39..].IndexOfAnyExcept((byte)0)>=0)
            throw new InvalidDataException("C171 requires header/count=4, four fixed records and zero cipher padding");
        uint hash=2166136261;
        for(int i=3;i<39;i++){hash^=body[i];hash*=16777619;}
        return new Report(body[0],body[1],body[2],hash);
    }
    public Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.AccountId is not long accountId || accountId<=0 || connection.Session.SelectedCharacterId is not long characterId || characterId<=0)
        { log.Write(ProtocolLogLevel.Warn,"GAP26","C171 rejected: authenticated selected character required",connection.ConnectionId);return Task.CompletedTask; }
        try
        {
            var report=Parse(Cn115AvatarFamilyWire.OpenBody(connection,RequestOpCode,frame.Span));
            log.Write(ProtocolLogLevel.Info,"GAP26",$"C171 four-entry client report consumed account={accountId} character={characterId} source={report.Source} snapshotFlag={report.SnapshotFlag} count={report.Count} fieldsFnv32={report.ValuesHash:X8}; no response/state mutation [SERVER_POLICY]",connection.ConnectionId);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException)
        { log.Write(ProtocolLogLevel.Warn,"GAP26",$"C171 rejected: {ex.Message}",connection.ConnectionId); }
        return Task.CompletedTask;
    }
}
