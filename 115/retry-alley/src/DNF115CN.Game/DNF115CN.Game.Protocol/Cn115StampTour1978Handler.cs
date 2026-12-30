#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115StampTour1978Handler(IProtocolLog log):IGameMessageHandler
{
    public byte Category=>1;
    public ushort OpCode=>Cn115StampTour1978Wire.RequestOpCode;
    public async Task HandleAsync(GameConnectionState connection,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        if(connection.Session.State!=SessionState.CharacterSelected
            || connection.Session.AccountId is not long account || connection.Session.SelectedCharacterId is not long character
            || connection.MainMissions?.StampTour is not {} tour)return;
        long selection=connection.Session.SelectionRevision;
        void Current()
        {
            ct.ThrowIfCancellationRequested();connection.Disconnected.ThrowIfCancellationRequested();
            if(connection.Session.State!=SessionState.CharacterSelected || connection.Session.SelectionRevision!=selection
                || connection.Session.AccountId!=account || connection.Session.SelectedCharacterId!=character)
                throw new OperationCanceledException("Stamp selection changed");
        }
        StampTourDetail? detail=null;
        StampTourActionStatus status=StampTourActionStatus.InvalidOperation;
        try
        {
            Current();
            if(!RawTransfer1978Cn115.IsValidRequestFrame(frame.Span)
                || !RawTransfer1978Cn115.TryRead(Cn115AvatarFamilyWire.OpenBody(connection,OpCode,frame.Span),out var request)
                || request is null)throw new InvalidDataException("Invalid C1978 request");
            detail=tour.Native(account,character,request.Raw1,request.Raw5,request.Raw6,Current);
            status=detail.ActionStatus;
        }
        catch(Exception ex)when(ex is InvalidDataException or ArgumentException or InvalidOperationException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"STAMP-TOUR",$"C1978 refused owner={character} type={ex.GetType().Name}",connection.ConnectionId);
        }
        Current();
        await Cn115AvatarFamilyWire.SendAsync(connection,OpCode,Cn115StampTour1978Wire.BuildReply(status),"CN115 stamp-tour C1978 result",ct).ConfigureAwait(false);
        try
        {
            detail??=tour.Detail(account,character,Current);
            await Cn115StampTour1978Wire.SendSnapshotAsync(connection,detail,Current,ct).ConfigureAwait(false);
        }
        catch(Exception ex)when(ex is InvalidDataException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"STAMP-TOUR",$"S2226 projection deferred owner={character} type={ex.GetType().Name}",connection.ConnectionId);
        }
        log.Write(ProtocolLogLevel.Info,"STAMP-TOUR",$"C1978 owner={character} result={status}",connection.ConnectionId);
    }
}
