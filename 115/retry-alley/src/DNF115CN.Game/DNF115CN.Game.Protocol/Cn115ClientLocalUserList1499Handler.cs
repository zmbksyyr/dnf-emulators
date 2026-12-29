#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;

namespace DNF115CN.Game.Protocol;

/// <summary>Current sender sub_1431586A0 sends (u8=1,u8=0,u16=1). Registered S2C callback sub_144F6F630 consumes success:u8, mode:u8, u16, u16-count, then 84B rows. [SERVER_POLICY] In this isolated single-account baseline, return the proven empty user-list state; never expose another account's roster or fabricate 84B rows.</summary>
public sealed class Cn115ClientLocalUserList1499Handler(IProtocolLog log) : IGameMessageHandler
{
    public const ushort RequestOpCode=1499;
    public byte Category=>1;
    public ushort OpCode=>RequestOpCode;
    public static byte[] BuildEmptyList(ReadOnlySpan<byte> request)
    {
        if(request.Length!=4 || request[0]!=1 || request[1]!=0 || BinaryPrimitives.ReadUInt16LittleEndian(request[2..])!=1)
            throw new InvalidDataException("C1499 requires the exact current four-byte list request");
        byte[] body=new byte[6];body[0]=1;body[1]=0;BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2,2),0);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4,2),0);return body;
    }
    public async Task HandleAsync(GameConnectionState c,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(c.Session.State!=SessionState.CharacterSelected || c.Session.AccountId is not long account || account<=0 || c.Session.SelectedCharacterId is not long character || character<=0)
        {log.Write(ProtocolLogLevel.Warn,"GAP26","C1499 rejected: selected authenticated session required",c.ConnectionId);return;}
        try
        {
            byte[] decoded=Cn115AvatarFamilyWire.OpenBody(c,RequestOpCode,frame.Span);
            if(decoded.Length<4 || decoded[4..].IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("C1499 request cipher padding invalid");
            byte[] body=BuildEmptyList(decoded[..4]);
            await Cn115AvatarFamilyWire.SendAsync(c,RequestOpCode,body,"C1499 empty local user list [SERVER_POLICY]",ct).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info,"GAP26",$"C1499 local empty list replied account={account} character={character} rows=0 logicalBytes={body.Length} [SERVER_POLICY]",c.ConnectionId);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException)
        {log.Write(ProtocolLogLevel.Warn,"GAP26",$"C1499 rejected: {ex.Message}",c.ConnectionId);}
    }
}
