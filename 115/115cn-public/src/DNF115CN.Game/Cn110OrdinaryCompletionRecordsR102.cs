using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110OrdinaryCompletionReceiptR102(bool WeeklySettlementApplied);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110OrdinaryCompletionReceiptR102>
        Cn110OrdinaryCompletionsR102 = new();

    private static void RememberOrdinaryCompletionR102(
        QuestAdventureState run,
        bool weeklySettlementApplied)
    {
        if (!run.Profile.Ordinary || run.Profile.IsWeiyang)
        {
            return;
        }

        Cn110OrdinaryCompletionsR102.Remove(run);
        Cn110OrdinaryCompletionsR102.Add(
            run,
            new Cn110OrdinaryCompletionReceiptR102(weeklySettlementApplied));
    }

    private async Task ReplayOrdinaryCompletionRecordsR102Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        CancellationToken ct)
    {
        if (!run.Settled || run.Profile.IsPractice || run.Profile.IsWeiyang ||
            !Cn110OrdinaryCompletionsR102.TryGetValue(run, out Cn110OrdinaryCompletionReceiptR102? receipt))
        {
            return;
        }

        var completionOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;

        if (SpecEvents != null)
        {
            string? specRun = Cn110DefaultSpecReceiptR72.DungeonRun(run);
            if (specRun != null)
            {
                await SpecEvents.RecordCompletionAsync(
                    connection,
                    character,
                    "clear dungeon",
                    [(int)run.Profile.Id],
                    Cn110DefaultSpecReceiptR72.OrdinaryContent,
                    specRun,
                    ct);
                if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;
            }
            else
            {
                await SpecEvents.RecordAsync(
                    connection, character, "clear dungeon", [(int)run.Profile.Id], ct);
                if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;
            }
        }

        if (WeeklyActivity != null)
        {
            await WeeklyActivity.RecordWeekClearAsync(
                connection, character, run, receipt.WeeklySettlementApplied, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;
        }
        if (Passes != null)
        {
            await Passes.RecordDungeonAsync(connection, character, run, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;
        }
        if (BoostUpPass != null)
        {
            string runKey = string.IsNullOrWhiteSpace(run.RunId) ? $"profile-{run.Profile.Id}" : run.RunId;
            if (run.Subjugation is not null)
                await BoostUpPass.RecordContentAsync(connection, character, "subjugation", unchecked((int)run.Profile.Id), runKey, ct);
            else
                await BoostUpPass.RecordDungeonAsync(connection, character, unchecked((int)run.Profile.Id), runKey, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;
        }
        if (NativeGuild != null)
        {
            await NativeGuild.RecordDungeonClearAsync(connection, character, ResolveGuildClearContent(run, character), $"adventure:{ResolveGuildClearRunId(run)}", ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1480)) return;
        }
        RecordCn110OrdinaryPlayCompletion(character, run);
    }
}
