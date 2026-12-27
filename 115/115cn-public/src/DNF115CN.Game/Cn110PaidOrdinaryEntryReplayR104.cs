using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110PaidOrdinaryEntryReceiptR104(
        uint Dungeon,
        ushort Quest,
        byte Difficulty,
        byte Mode,
        bool Practice);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110PaidOrdinaryEntryReceiptR104>
        Cn110PaidOrdinaryEntriesR104 = new();

    private static void RememberPaidOrdinaryEntryR104(
        QuestAdventureState run,
        Cn115DungeonEntry selection)
    {
        bool managed = run.LegacyHell != null || run.Wisdom != null ||
            run.Tournament != null || run.Subjugation != null;
        if (!managed || !run.Profile.Ordinary || run.Profile.IsWeiyang ||
            run.Profile.IsBoostUpTraining)
        {
            return;
        }

        Cn110PaidOrdinaryEntriesR104.Remove(run);
        Cn110PaidOrdinaryEntriesR104.Add(
            run,
            new Cn110PaidOrdinaryEntryReceiptR104(
                selection.Dungeon,
                selection.Quest,
                selection.Difficulty,
                selection.Mode,
                selection.Practice));
    }

    private async Task<bool> ReplayPaidOrdinaryEntryR104Async(
        GameConnectionState connection,
        QuestAdventureState run,
        byte[] request,
        long characterId,
        CancellationToken ct)
    {
        if (run.Loaded || run.Clear || run.Settled ||
            !Cn110PaidOrdinaryEntriesR104.TryGetValue(run, out Cn110PaidOrdinaryEntryReceiptR104? receipt))
        {
            return false;
        }

        Cn115DungeonEntry? parsed = Cn115DungeonEntry.Parse(
            request,
            allowLegacyHell: true,
            allowTrainingRoom: false,
            allowPractice: true);
        if (!parsed.HasValue || parsed.Value.Dungeon != receipt.Dungeon ||
            parsed.Value.Quest != receipt.Quest ||
            parsed.Value.Difficulty != receipt.Difficulty ||
            parsed.Value.Mode != receipt.Mode ||
            parsed.Value.Practice != receipt.Practice)
        {
            return false;
        }

        var character = _characters.Find(connection.Session.AccountId!.Value, characterId);
        if (character == null)
        {
            return false;
        }

        if (_inventory != null &&
            (run.Subjugation != null || run.Tournament != null || run.LegacyHell != null))
        {
            await _inventory.SendBagsAsync(connection, character, ct);
        }

        await Send(connection, 0, 28, Convert.FromHexString(run.Profile.InfoHex), ct);
        if (run.Wisdom != null)
        {
            if (_inventory != null)
            {
                await _inventory.SendBagsAsync(connection, character, ct);
            }
            await Send(connection, 0, 1766, run.Wisdom.Preview, ct);
        }

        await InstallRoom(connection, run, ct, 0, null, forceFull: true);
        await SendDungeonUserStateAsync(connection, characterId, ct);
        return true;
    }
}
