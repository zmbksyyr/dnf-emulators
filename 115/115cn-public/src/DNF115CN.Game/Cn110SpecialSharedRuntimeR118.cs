using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110SpecialSharedBindingR118(
        int ChannelType,
        uint Dungeon,
        string Content);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110SpecialSharedBindingR118>
        Cn110SpecialSharedRunsR118 = new();

    private string? ValidateSpecialSharedR118(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureProfile profile)
    {
        try
        {
            SpecialChannelTown?.SharedRuntime(
                connection,
                character,
                profile.Id,
                DateOnly.FromDateTime(Clock.GetLocalNow().DateTime));
            return null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or KeyNotFoundException)
        {
            return ex.Message;
        }
    }

    private void BindSpecialSharedR118(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run)
    {
        int? type = SpecialChannelTown?.SharedRuntime(
            connection,
            character,
            run.Profile.Id,
            DateOnly.FromDateTime(Clock.GetLocalNow().DateTime));
        if (!type.HasValue) return;

        string content = type.Value switch
        {
            101 => "moon-lake",
            122 => "final-trial",
            130 => "ember-resistance",
            113 => "world-boss-infection",
            _ => throw new InvalidDataException("Unsupported shared special runtime")
        };
        Cn110SpecialSharedRunsR118.Remove(run);
        Cn110SpecialSharedRunsR118.Add(
            run,
            new Cn110SpecialSharedBindingR118(type.Value, run.Profile.Id, content));
        BindSpecialRulesR143(connection, character, run, type.Value);
    }

    private async Task ReplaySpecialSharedCompletionR120Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        CancellationToken ct)
    {
        if (!run.Settled ||
            !Cn110SpecialSharedRunsR118.TryGetValue(run, out Cn110SpecialSharedBindingR118? binding) ||
            binding.Dungeon != run.Profile.Id)
        {
            return;
        }

        var sharedOwnerR1480 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, sharedOwnerR1480)) return;

        await NotifyCn110ContentCompletionAsync(
            connection,
            character.AccountId,
            character.Id,
            run,
            binding.Content,
            ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, sharedOwnerR1480)) return;
    }
}
