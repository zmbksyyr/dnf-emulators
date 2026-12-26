using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Game.Protocol.Handlers;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private sealed record Cn110StorySettlementReceiptR114(bool WeeklySettlementApplied);

    private static readonly ConditionalWeakTable<QuestAdventureState, Cn110StorySettlementReceiptR114>
        Cn110StorySettlementsR114 = new();

    private static bool IsStorySettlementR114(QuestAdventureState run) =>
        !run.Profile.Ordinary &&
        !run.Profile.IsWeiyang &&
        !run.Profile.IsBoostUpTraining &&
        run.Profile.Quest != 0 &&
        run.Legion == null &&
        run.Raid == null;

    private static void RememberStorySettlementR114(
        QuestAdventureState run,
        bool weeklySettlementApplied)
    {
        if (!IsStorySettlementR114(run))
        {
            return;
        }

        Cn110StorySettlementsR114.Remove(run);
        Cn110StorySettlementsR114.Add(
            run,
            new Cn110StorySettlementReceiptR114(weeklySettlementApplied));
    }

    private async Task<bool> ReplayStorySettlementR114Async(
        GameConnectionState connection,
        CharacterRecord requested,
        QuestAdventureState run,
        CancellationToken ct)
    {
        if (!OwnsStoryPartyDeliveryR343(connection, run) || !run.Clear || !run.Settled || !IsStorySettlementR114(run))
        {
            return false;
        }

        CharacterRecord character = _characters.Find(requested.AccountId, requested.Id)
            ?? throw new InvalidDataException("Missing story settlement replay owner");
        var settlementOwnerR1440Story = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        byte[] result = Convert.FromHexString(run.Profile.ResultHex);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)character.Id));

        byte[] rewards = Convert.FromHexString(run.Profile.RewardsHex);
        if (run.Profile.UsesGraph && _ordinaryRewards != null)
        {
            if (!run.ClearGold.HasValue)
            {
                throw new InvalidDataException("Story settlement reward view was not frozen");
            }

            rewards = DungeonRewardsCn115.Common(
                rewards, run.MonsterExperience, run.BossExperience, run.ClearGold.Value);
            if (OrdinaryCards != null && run.Abyss == null && !run.Profile.DisableCardReward)
            {
                if (run.Cards == null)
                {
                    throw new InvalidDataException("Story settlement cards were not frozen");
                }
                rewards = Cn115OrdinaryCards.View(run, rewards);
            }
        }

        if (run.Profile.IsPractice || run.Wisdom != null)
        {
            rewards = DungeonRewardsCn115.NoCardCompletion(
                run.MonsterExperience, run.BossExperience);
        }

        await Send(connection, 0, 34, result, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await Send(connection, 0, 35, rewards, ct, compressed: true);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await RefreshOdysseyAwakeningAsync(connection, requested, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await _progression.SendExperienceAsync(connection, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        _runtime?.RefreshCollections(character);
        await _progression.SendProgressAsync(connection, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await ReplayStorySettlementViewsR115Async(connection, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await ReplayStoryPendingObjectiveR116Async(connection, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await ReplayStoryCompletionRecordsR117Async(connection, character, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        await ReplaySpecialSharedCompletionR120Async(connection, character, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Story)) return false;
        byte deliveredR343 = StoryPartyResultR343;
        if (run.PendingObjectiveRequest == null) deliveredR343 |= StoryPartyObjectiveR343;
        ConfirmStoryPartyDeliveryR343(connection, run, deliveredR343);
        return true;
    }

    private Task ReplayStorySettlementViewsR115Async(
        GameConnectionState connection,
        CharacterRecord character,
        CancellationToken ct) =>
        ReplayOrdinarySettlementViewsR100Async(connection, character, ct);

    private async Task ReplayStoryPendingObjectiveR116Async(
        GameConnectionState connection,
        QuestAdventureState run,
        CancellationToken ct)
    {
        byte[]? request = run.PendingObjectiveRequest;
        if (request == null || !run.Settled || !IsStorySettlementR114(run))
        {
            return;
        }

        var objectiveOwnerR1440 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, connection.Session.AccountId.Value, connection.Session.SelectedCharacterId.Value);
        if (!Cn110TownReturnOwnershipR780.Current(connection, objectiveOwnerR1440)) return;

        await new Cn115QuestProgressHandler(_progression, _options)
            .HandleAsync(connection, request, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, objectiveOwnerR1440)) return;
        run.PendingObjectiveRequest = null;
    }

    private async Task ReplayStoryCompletionRecordsR117Async(
        GameConnectionState connection,
        CharacterRecord character,
        QuestAdventureState run,
        CancellationToken ct)
    {
        if (!run.Settled || run.Profile.IsPractice ||
            !Cn110StorySettlementsR114.TryGetValue(run, out Cn110StorySettlementReceiptR114? receipt))
        {
            return;
        }

        var completionOwnerR1440 = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1440)) return;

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
                if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1440)) return;
            }
            else
            {
                await SpecEvents.RecordAsync(
                    connection, character, "clear dungeon", [(int)run.Profile.Id], ct);
                if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1440)) return;
            }
        }

        if (WeeklyActivity != null)
        {
            await WeeklyActivity.RecordWeekClearAsync(
                connection, character, run, receipt.WeeklySettlementApplied, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1440)) return;
        }
        if (Passes != null)
        {
            await Passes.RecordDungeonAsync(connection, character, run, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1440)) return;
        }
        if (NativeGuild != null)
        {
            await NativeGuild.RecordDungeonClearAsync(connection, character, ResolveGuildClearContent(run, character), $"adventure:{ResolveGuildClearRunId(run)}", ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, completionOwnerR1440)) return;
        }
        RecordCn110OrdinaryPlayCompletion(character, run);
    }
}
