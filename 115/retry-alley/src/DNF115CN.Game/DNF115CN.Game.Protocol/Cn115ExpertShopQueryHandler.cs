using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>C591 queries an already delivered town entity. It never purchases or transfers assets.</summary>
public sealed class Cn115ExpertShopQueryHandler(Cn115ExpertShopLifecycle lifecycle,ICharacterStore characters,IProtocolLog log):IGameMessageHandler
{
    public byte Category=>1;
    public ushort OpCode=>Cn115ExpertShopWire.Query;
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Cn115KeyMaterial is not {Length:334} keys||frame.Length!=29||frame.Span[0]!=Category
            ||BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..])!=OpCode
            ||BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..])!=frame.Length
            ||connection.Session.State!=SessionState.CharacterSelected||connection.Disconnected.IsCancellationRequested
            ||connection.Session.AccountId is not long account||connection.Session.SelectedCharacterId is not long character
            ||characters.Find(account,character)==null)return;
        var owner=lifecycle.CurrentOwner(connection);if(owner==null)return;
        byte[] plain;
        try{plain=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],false);}
        catch(Exception ex)when(ex is ArgumentException or InvalidDataException or OverflowException){return;}
        if(!Cn115ExpertShopWire.TryQuery(plain,out ushort entity))return;
        string? sessionToken=connection.Session.Token;
        var selection=Cn115TitleSync.CaptureSelection(connection);
        CancellationToken requestCancellation=ct;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct,selection.Cancellation,connection.Disconnected);
        ct=lifetime.Token;
        ExpertShopStateCn115? queriedShop=null;bool queryCompleted=false;byte[] response;
        try
        {
            queriedShop=lifecycle.Query(connection,entity,characters);queryCompleted=true;
            response=queriedShop==null?Cn115ExpertShopWire.Failure():Cn115ExpertShopWire.QuerySuccess(queriedShop,entity);
        }
        catch(Exception ex)when(ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
        {
            log.Write(ProtocolLogLevel.Warn,"EXPERT-QUERY","Query unavailable: "+ex.Message,connection.ConnectionId);
            response=Cn115ExpertShopWire.Failure();
        }
        bool Current()
        {
            if(ct.IsCancellationRequested||!Cn115TitleSync.IsCurrentSelection(connection,account,character,selection)
                ||connection.Session.State!=SessionState.CharacterSelected||!ReferenceEquals(connection.Session.Token,sessionToken)
                ||!ReferenceEquals(connection.Cn115KeyMaterial,keys))return false;
            try
            {
                // Visibility, seller selection, location or shop state may expire while
                // the actual socket writer is queued. Never reopen an obsolete shop UI.
                return lifecycle.CurrentOwner(connection)==owner
                    &&(!queryCompleted||lifecycle.Query(connection,entity,characters)==queriedShop);
            }
            catch(Exception ex)when(ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
            {
                log.Write(ProtocolLogLevel.Warn,"EXPERT-QUERY","Queued query invalidated: "+ex.Message,connection.ConnectionId);
                return false;
            }
        }
        try
        {
            if(!Current())return;
            var packet=GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,response,true));
            if(connection.Sink is IGuardedPacketSink guarded)
                await guarded.SendGuardedAsync(packet,"CN115 visible expert shop query",Current,ct).ConfigureAwait(false);
            else if(Current())
                await connection.Sink.SendAsync(packet,"CN115 visible expert shop query",ct).ConfigureAwait(false);
        }
        catch(OperationCanceledException)when(!requestCancellation.IsCancellationRequested&&!Current())
        {
            // Selection/disconnect invalidation ends only this obsolete response.
            // Explicit caller cancellation and I/O failures retain their original contract.
        }
    }
}
