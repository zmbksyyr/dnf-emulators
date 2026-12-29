using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110OrdinaryEntryReceiptR98(
        uint Dungeon,
        ushort Quest,
        byte Difficulty,
        byte Mode,
        bool Practice);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110OrdinaryEntryReceiptR98>
        Cn110OrdinaryEntriesR98 = new();

    private static void RememberOrdinaryEntryR98(
        QuestAdventureState run,
        Cn115DungeonEntry selection)
    {
        if (!run.Profile.Ordinary || run.Profile.IsWeiyang || run.Profile.IsBoostUpTraining ||
            run.LegacyHell != null || run.Wisdom != null || run.Tournament != null ||
            run.Subjugation != null)
        {
            return;
        }

        Cn110OrdinaryEntriesR98.Remove(run);
        Cn110OrdinaryEntriesR98.Add(
            run,
            new Cn110OrdinaryEntryReceiptR98(
                selection.Dungeon,
                selection.Quest,
                selection.Difficulty,
                selection.Mode,
                selection.Practice));
    }

    private async Task<bool> ReplayOrdinaryEntryR98Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        long characterId,
        CancellationToken ct)
    {
        if (run.Loaded || run.Clear || run.Settled ||
            !Cn110OrdinaryEntriesR98.TryGetValue(run, out Cn110OrdinaryEntryReceiptR98? receipt))
        {
            return false;
        }

        Cn115DungeonEntry? parsed = Cn115DungeonEntry.Parse(
            request,
            allowLegacyHell: true,
            allowTrainingRoom: run.Profile.IsTrainingRoom,
            allowPractice: true);
        if (!parsed.HasValue || parsed.Value.Dungeon != receipt.Dungeon ||
            parsed.Value.Quest != receipt.Quest ||
            parsed.Value.Difficulty != receipt.Difficulty ||
            parsed.Value.Mode != receipt.Mode ||
            parsed.Value.Practice != receipt.Practice)
        {
            return false;
        }

        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        await InstallRoom(connection, run, ct, 0, null, forceFull: true);
        await SendDungeonUserStateAsync(connection, characterId, ct);
        return true;
    }
}
