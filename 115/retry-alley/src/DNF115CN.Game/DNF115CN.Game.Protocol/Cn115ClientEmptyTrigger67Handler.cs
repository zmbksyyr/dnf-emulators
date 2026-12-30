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

/// Current C1/67 parser starts with serverProxyId:u32 and two u16 list headers;

/// its selected account owner pointer resolves no active local ResourceManager

/// entry (runtime 0) for the current 56.2.17.0 process. [SERVER_POLICY] Return

/// the exact empty snapshot (0,0,0) rather than inventing row fields. Re-evaluate

/// row production only after those fields are recovered from the native reader.

/// </summary>

public sealed class Cn115ClientEmptyTrigger67Handler(IProtocolLog log) : IGameMessageHandler

{

    public const ushort RequestOpCode=67;

    public byte Category=>1;

    public ushort OpCode=>RequestOpCode;

    public static byte[] BuildEmptyCurrentSnapshot()

    {

        byte[] body=new byte[9];
        body[0]=1; // category-1 callback success prefix consumed by native wrapper
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1,4),0); // current live scheduler lookup returns 0
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(5,2),0); // opaque preamble under explicit local policy
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7,2),0); // row count=0: no speculative row schema
        return body;

    }

    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)

    {

        ct.ThrowIfCancellationRequested();

        if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.AccountId is not long accountId || accountId<=0 || connection.Session.SelectedCharacterId is not long characterId || characterId<=0)

        {log.Write(ProtocolLogLevel.Warn,"GAP26","C67 rejected: authenticated selected character required",connection.ConnectionId);return;}

        if(frame.Length!=13 || connection.Cn115KeyMaterial is not {Length:334})

        {log.Write(ProtocolLogLevel.Warn,"GAP26","C67 rejected: expected exact 13-byte empty trigger",connection.ConnectionId);return;}

        try

        {

            byte[] body=BuildEmptyCurrentSnapshot();

            await Cn115AvatarFamilyWire.SendAsync(connection,RequestOpCode,body,"C67 empty current owner snapshot [SERVER_POLICY]",ct).ConfigureAwait(false);

            log.Write(ProtocolLogLevel.Info,"GAP26",$"C67 empty owner snapshot replied account={accountId} character={characterId} serverProxyId=0 rows=0 bytes=9 [SERVER_POLICY]",connection.ConnectionId);

        }

        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or InvalidOperationException or IOException)

        {log.Write(ProtocolLogLevel.Warn,"GAP26",$"C67 reply withheld: {ex.GetType().Name}",connection.ConnectionId);}

    }

}

