#nullable enable
using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

/// <summary>PVF-backed durable handler for the current growth-equipment window.</summary>
public sealed class Cn115GrowthEquipmentReceiveHandler(Cn115DesktopServices services,IProtocolLog log):IGameMessageHandler
{
    public const ushort RequestOpCode=1011;
    public byte Category=>1;
    public ushort OpCode=>RequestOpCode;

    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        if(frame.Length<16||frame.Span[0]!=Category||BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1,2))!=OpCode)return;
        if(connection.Session.State!=SessionState.CharacterSelected||connection.Session.AccountId is not long account||connection.Session.SelectedCharacterId is not long characterId)return;
        byte[] body;
        try
        {
            body=Cn115AvatarFamilyWire.OpenBody(connection,OpCode,frame.Span);
            if(body.Length<5||body.Length>16||body.AsSpan(5).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Growth receive must be a 5-byte request with zero block padding");
            uint mode=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1,4));
            CharacterRecord character=services.GetCharacter(account,characterId);
            SqliteReturnSystemStore.Growth state=services.ClaimGrowth(character,mode,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            byte[] reply=new byte[16];reply[0]=1;reply[1]=checked((byte)mode);BinaryPrimitives.WriteInt32LittleEndian(reply.AsSpan(4),state.Points);
            reply[8]=(byte)((state.Box?1:0)|(state.Upgrade?2:0)|(state.Unlimited?4:0));
            await connection.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(connection.Cn115KeyMaterial,OpCode,reply,encrypt:true)),"CN115 growth equipment reward committed",ct).ConfigureAwait(false);
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"DESKTOP-GROWTH",$"op={OpCode} rejected: {ex.Message}",connection.ConnectionId);
            byte[] negative=new byte[16];await connection.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(connection.Cn115KeyMaterial,OpCode,negative,encrypt:true)),"CN115 growth equipment rejection",ct).ConfigureAwait(false);
        }
    }
}

/// <summary>Durable loader for the confirmed NewReturnSystemWindow open request.</summary>
public sealed class Cn115NewReturnSystemHandler(Cn115DesktopServices services,IProtocolLog log):IGameMessageHandler
{
    public const ushort RequestOpCode=1759;
    public byte Category=>1;
    public ushort OpCode=>RequestOpCode;

    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        if(frame.Length<16||frame.Span[0]!=Category||BinaryPrimitives.ReadUInt16LittleEndian(frame.Span.Slice(1,2))!=OpCode)return;
        if(connection.Session.State!=SessionState.CharacterSelected||connection.Session.AccountId is not long account||connection.Session.SelectedCharacterId is not long characterId)return;
        byte[] reply=new byte[12];
        try
        {
            byte[] body=Cn115AvatarFamilyWire.OpenBody(connection,OpCode,frame.Span);
            if(body.Length<9||body.Length>16||body.AsSpan(9).IndexOfAnyExcept((byte)0)>=0)throw new InvalidDataException("Return system request must be 9 bytes with zero block padding");
            uint action=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(1,4));
            uint argument=BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5,4));
            if(body[0]!=0||action!=1||argument!=0)throw new InvalidDataException($"Unimplemented/invalid return-window operation action={action} argument={argument}");
            services.OpenReturn(account,characterId,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            reply=services.ReturnSnapshot(account,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            reply[0]=1;
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or Microsoft.Data.Sqlite.SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"DESKTOP-RETURN",$"op={OpCode} rejected: {ex.Message}",connection.ConnectionId);
        }
        await connection.Sink.SendAsync(GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(connection.Cn115KeyMaterial,OpCode,reply,encrypt:true)),"CN115 return-system state reply",ct).ConfigureAwait(false);
    }
}
