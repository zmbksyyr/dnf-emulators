using System;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Sessions;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol.Handlers;

// 1.1.0 GameConnectionHandler: C475 has no payload or reply. It is not
// evidence of a kill: only persist a clear already established by this server.
public sealed class Cn115TutorialConfirmHandler(ICharacterStore characters, Cn115BootstrapOptions options,
    Cn115Progression? progression, PvfTutorialCatalog? tutorial, Cn115Odyssey? odyssey) : IGameMessageHandler
{
    public byte Category => 1;
    public ushort OpCode => 475;

    public Task HandleAsync(GameConnectionState c, ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        if (frame.Length != 13 || !options.TutorialSettlementEnabled || !options.TutorialRoomsEnabled ||
            progression == null || c.Session.State != SessionState.CharacterSelected ||
            c.Session.AccountId is not long account || c.Session.SelectedCharacterId is not long id ||
            c.DungeonSelectionCharacterId != id || c.Cn115KeyMaterial is not { Length: 334 } ||
            c.QuestAdventure != null || c.QuestDungeonMenu || !c.SceneEntrySent || !c.LoadingReplySent ||
            !c.TutorialClearSent || c.TutorialReturnSent || c.TutorialSettlementSent || c.TutorialConfirmationSaved ||
            c.TutorialDungeonId is not uint dungeon || dungeon is < 7110 or > 7119 ||
            (tutorial == null ? dungeon != options.DungeonSelectionId : tutorial.RoomCount(dungeon) <= 0) ||
            c.SceneRoomIndex != PvfTutorialCatalog.LastRoom(dungeon, tutorial, options.TutorialLastRoomIndex) ||
            !Cn115TutorialRoomState.IsClear(c))
            return Task.CompletedTask;

        ct.ThrowIfCancellationRequested();
        if (characters.Find(account, id) is not { Level: 1, TutorialCompleted: false } player)
            return Task.CompletedTask;

        long floor = progression.MinimumTutorialFinalExperience;
        if (player.CreatedAsOdyssey && odyssey != null)
            floor = Math.Max(floor, odyssey.MinimumExperience(2));

        // The normal C46 may arrive later. Its result display must still run once.
        c.TutorialConfirmationSaved = progression.Store.CompleteTutorial(account, id, floor)?.TutorialCompleted == true;
        return Task.CompletedTask;
    }
}
