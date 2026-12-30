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

public sealed class Cn115Evolution271Handler(ICharacterStore characters, Cn115Inventory inventory,
    Cn115AncientEvolution service, IProtocolLog log) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => EmancipateEnchantCn115.OpCode;

    public async Task HandleAsync(GameConnectionState connection, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var session=connection.Session;
        if(session.State!=SessionState.CharacterSelected || session.AccountId is not long owner ||
            session.SelectedCharacterId is not long character || characters.Find(owner,character) is not {} role)return;
        long revision=session.SelectionRevision;
        bool Selected()=>!connection.Disconnected.IsCancellationRequested && session.State==SessionState.CharacterSelected &&
            session.SelectionRevision==revision && session.AccountId==owner && session.SelectedCharacterId==character;
        void Current()
        {
            ct.ThrowIfCancellationRequested();
            if(!Selected())throw new OperationCanceledException("C271 selection changed");
        }
        InventoryUseResult? applied=null;
        try
        {
            Current();
            if(EmancipateEnchantCn115.IsValidRequestFrame(frame.Span) && connection.QuestTownId.HasValue &&
                connection.QuestAdventure==null && !connection.QuestDungeonMenu &&
                (!connection.SceneEntrySent || connection.TutorialReturnSent) &&
                connection.PendingReturnTownCharacterId==null && !connection.ReturnRosterPending)
            {
                var request=EmancipateEnchantCn115.ParseRequest(Cn115AvatarFamilyWire.OpenBody(connection,OpCode,frame.Span));
                applied=service.ApplyBook(role,request,Current);
            }
        }
        catch(Exception ex) when(ex is InvalidDataException or ArgumentException or OverflowException or SqliteException)
        {
            log.Write(ProtocolLogLevel.Warn,"EVOLUTION",$"C271 refused owner={character} type={ex.GetType().Name}",connection.ConnectionId);
        }
        Current();
        // A replay may require a fresh projection, never a second client-side debit.
        byte[] reply=applied is { Replayed:false } ? applied.Response : Cn115AvatarFamilyWire.Failure(0);
        await Cn115AvatarFamilyWire.SendAsync(connection,OpCode,reply,"CN115 evolution book result",ct).ConfigureAwait(false);
        if(applied!=null)
        {
            Current();
            await inventory.SendBagsAsync(connection,role,ct,Selected,includeAncillary:false).ConfigureAwait(false);
        }
        log.Write(ProtocolLogLevel.Info,"EVOLUTION",$"[SERVER_POLICY] C271 character={character} applied={applied is {Replayed:false}} replay={applied?.Replayed??false}",connection.ConnectionId);
    }
}
