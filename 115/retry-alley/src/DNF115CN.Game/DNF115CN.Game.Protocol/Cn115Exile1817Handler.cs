#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Diagnostics;
using DNF115CN.Game.Sessions;
using DNF115CN.Protocol.Game;
using Microsoft.Data.Sqlite;

namespace DNF115CN.Game.Protocol;

public sealed class Cn115Exile1817Handler(IProtocolLog log, bool evildom = false):IGameMessageHandler
{
    public byte Category=>1;
    public ushort OpCode=>evildom ? SemiraidCn115.EvildomStart : SemiraidCn115.ExileStart;
    public async Task HandleAsync(GameConnectionState c,ReadOnlyMemory<byte> frame,CancellationToken ct)
    {
        bool valid = evildom
            ? EmptyTransfer1645Cn115.IsValidRequestFrame(frame.Span) && EmptyTransfer1645Cn115.TryRead(frame.Span[13..])
            : EmptyTransfer1817Cn115.IsValidRequestFrame(frame.Span) && EmptyTransfer1817Cn115.TryRead(frame.Span[13..]);
        if(!valid
            || c.Session.State!=SessionState.CharacterSelected || c.Session.AccountId is not long a || c.Session.SelectedCharacterId is not long owner
            || (evildom ? c.MainMissions?.EvildomGuide : c.MainMissions?.ExileGuide) is not {} guide || c.Cn115KeyMaterial is not { Length:334 } keys)return;
        long rev=c.Session.SelectionRevision;var selection=Cn115TitleSync.CaptureSelection(c);
        if(!Cn115TitleSync.IsCurrentSelection(c,a,owner,selection))return;
        void Current()
        {
            ct.ThrowIfCancellationRequested();c.Disconnected.ThrowIfCancellationRequested();
            if(c.Session.State!=SessionState.CharacterSelected || c.Session.AccountId!=a || c.Session.SelectedCharacterId!=owner ||
                c.Session.SelectionRevision!=rev || !Cn115TitleSync.IsCurrentSelection(c,a,owner,selection) || !ReferenceEquals(keys,c.Cn115KeyMaterial))throw new OperationCanceledException("Exile selection changed");
        }
        async Task Notify(ushort op,byte[] payload)
        {
            Current();var body=Cn115PacketCipher.Transform(keys,op,payload,true);Current();
            await c.Sink.SendAsync(GamePacketCn115.Seal(0,op,body),evildom ? "CN115 Evildom guide status" : "CN115 Exile guide status",ct).ConfigureAwait(false);
        }
        try
        {
            // [SERVER_POLICY] A bare start never creates a run or pays rewards. Only the current
            // selection that prepared or explicitly resumed the solo board may consume the quote.
            Current();var result=guide.Execute(c,a,owner,evildom ? "!evildom start" : "!exile start",Current);
            if(evildom)
            {
                // [SERVER_POLICY] Only a committed mode-2 admission projects the Evildom board.
                // An unprepared or repeated request must not advertise a new admission.
                if(result.Accepted)
                    await Notify(SemiraidCn115.EvildomState,result.Board ?? throw new InvalidDataException("Missing admission board")).ConfigureAwait(false);
                log.Write(ProtocolLogLevel.Info,"EVILDOM",$"C1645 character={owner} started={result.Accepted}",c.ConnectionId);
                return;
            }
            await Notify(SemiraidCn115.ExileCounts,result.Counts).ConfigureAwait(false);
            if(result.Accepted && result.Board!=null)await Notify(SemiraidCn115.ExileState,result.Board).ConfigureAwait(false);
            log.Write(ProtocolLogLevel.Info,"EXILE",$"C1817 character={owner} started={result.Accepted}",c.ConnectionId);
        }
        catch(Exception ex)when(ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,evildom ? "EVILDOM" : "EXILE",$"C{OpCode} character={owner} refused type={ex.GetType().Name}",c.ConnectionId);
        }
    }
}
