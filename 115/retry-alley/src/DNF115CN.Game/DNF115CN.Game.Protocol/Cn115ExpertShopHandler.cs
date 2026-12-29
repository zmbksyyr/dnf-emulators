using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

/// <summary>Actual native player-service open/close entry. C591 stays gated until town entity resolution is proved.</summary>
public sealed class Cn115ExpertShopHandler:IGameMessageHandler
{
    private readonly Cn115ExpertShopLifecycle lifecycle;private readonly ICharacterStore characters;private readonly IProtocolLog log;
    public byte Category=>1;public ushort OpCode{get;}
    public Cn115ExpertShopHandler(ushort opCode,Cn115ExpertShopLifecycle lifecycle,ICharacterStore characters,IProtocolLog log)
    {
        if(opCode is not (Cn115ExpertShopWire.Open or Cn115ExpertShopWire.Close))throw new ArgumentOutOfRangeException(nameof(opCode));
        OpCode=opCode;this.lifecycle=lifecycle;this.characters=characters;this.log=log;
    }
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(connection.Cn115KeyMaterial is not {Length:334} keys||frame.Length!=13+Cn115ExpertShopWire.EncryptedBodyLength
            ||frame.Span[0]!=1||BinaryPrimitives.ReadUInt16LittleEndian(frame.Span[1..])!=OpCode
            ||BinaryPrimitives.ReadUInt32LittleEndian(frame.Span[3..])!=frame.Length
            ||connection.Session.State!=SessionState.CharacterSelected||connection.Disconnected.IsCancellationRequested
            ||connection.Session.AccountId is not long account||connection.Session.SelectedCharacterId is not long character
            ||characters.Find(account,character)==null)return;
        byte[] plain;try{plain=Cn115PacketCipher.Transform(keys,OpCode,frame.Span[13..],false);}
        catch(Exception ex)when(ex is ArgumentException or InvalidDataException or OverflowException){return;}
        Cn115ExpertShopWire.OpenRequest? request=null;
        if(OpCode==Cn115ExpertShopWire.Open)
        {
            if(!Cn115ExpertShopWire.TryOpen(plain,out var opened))return;request=opened;
        }
        else if(!Cn115ExpertShopWire.TryClose(plain,out byte value)||value!=0)return;
        string? sessionToken=connection.Session.Token;
        var selection=Cn115TitleSync.CaptureSelection(connection);
        CancellationToken requestCancellation=ct;
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct,selection.Cancellation,connection.Disconnected);
        ct=lifetime.Token;
        var state=lifecycle.State(connection);byte[]? response=null;
        void BeforeCommit()
        {
            ct.ThrowIfCancellationRequested();
            if(!Current())throw new OperationCanceledException("Expert shop selection changed inside transaction");
        }
        try
        {
            lock(state.Gate)
            {
                if(!Current())return;
                // Only the authenticated selection hook can establish an owner. An OPEN
                // packet cannot revive a reset or superseded connection and steal ownership.
                if(state.Account!=account||state.Character!=character||state.Epoch!=selection.Epoch||state.Owner==null)return;
                string owner=state.Owner;
                long seq=GameDispatcher.ObserveRequestSequence(connection,Cn115AvatarFamilyWire.Sequence(frame.Span));
                // Read the durable receipt every time: an in-memory response cache must not
                // bypass ownership invalidation when another authenticated selection takes over.
                {
                    try
                    {
                        bool town=connection.QuestAdventure==null&&!connection.QuestDungeonMenu&&(!connection.SceneEntrySent||connection.TutorialReturnSent);
                        string key="expert-shop:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{owner}:{OpCode}:{seq}")));
                        var result=!town&&request!=null?new ExpertShopResultCn115(false):lifecycle.Store.Change(account,character,owner,key,request,lifecycle.Clock(),BeforeCommit);
                        response=result.Success?Cn115ExpertShopWire.Success():Cn115ExpertShopWire.Failure();
                    }
                    catch(Exception ex)when(ex is SqliteException or InvalidDataException or ArgumentException or OverflowException)
                    {
                        log.Write(ProtocolLogLevel.Warn,"EXPERT-SHOP","Change not committed: "+ex.Message,connection.ConnectionId);
                        response=Cn115ExpertShopWire.Failure();
                    }
                }
            }
            // There is no native alt/C592 consumer: closing never invents an ACK or a town broadcast.
            if(OpCode==Cn115ExpertShopWire.Open&&Current())
            {
                var packet=GamePacketCn115.Seal(1,OpCode,Cn115PacketCipher.Transform(keys,OpCode,response!,true));
                if(connection.Sink is IGuardedPacketSink guarded)
                    await guarded.SendGuardedAsync(packet,"CN115 expert shop open",Current,ct).ConfigureAwait(false);
                else await connection.Sink.SendAsync(packet,"CN115 expert shop open",ct).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException)when(!requestCancellation.IsCancellationRequested&&!Current())
        {
            // Invalidation suppresses an uncommitted request or an obsolete queued response.
            // A receipt committed before invalidation remains durable for a valid replay.
        }
        bool Current()=>!ct.IsCancellationRequested&&Cn115TitleSync.IsCurrentSelection(connection,account,character,selection)
            &&connection.Session.State==SessionState.CharacterSelected&&ReferenceEquals(connection.Session.Token,sessionToken)
            &&ReferenceEquals(connection.Cn115KeyMaterial,keys);
    }
}
