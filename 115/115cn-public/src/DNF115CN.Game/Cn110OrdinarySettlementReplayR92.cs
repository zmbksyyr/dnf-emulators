using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DNF115CN.Persistence;
using DNF115CN.Protocol.Game;

namespace DNF115CN.Game.Protocol;

public sealed partial class Cn115QuestAdventure
{
    private async Task<bool> ReplayOrdinarySettlementR92Async(
        GameConnectionState connection,
        CharacterRecord requested,
        QuestAdventureState run,
        CancellationToken ct)
    {
        CharacterRecord character = _characters.Find(requested.AccountId, requested.Id)
            ?? throw new InvalidDataException("Missing ordinary settlement replay owner");
        var settlementOwnerR1440Ordinary = Cn110TownReturnOwnershipR780.Capture(
            connection, run, character.AccountId, character.Id);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        byte[] result = Convert.FromHexString(run.Profile.ResultHex);
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(9), checked((ushort)character.Id));

        byte[] rewards = Convert.FromHexString(run.Profile.RewardsHex);
        if (run.ParadoxBattle != null)
        {
            rewards = BuildParadoxRewardsPayload(run);
        }
        else if (run.Profile.IsPractice || run.Wisdom != null)
        {
            rewards = DungeonRewardsCn115.NoCardCompletion(run.MonsterKills, run.BossKills);
        }
        else if (run.Profile.UsesGraph && _ordinaryRewards != null)
        {
            uint clearGold = run.ClearGold ?? 0u;
            rewards = DungeonRewardsCn115.Common(
                rewards, run.MonsterKills, run.BossKills, clearGold);
            if (OrdinaryCards != null && run.Abyss == null && !run.Profile.DisableCardReward && run.Cards != null)
            {
                rewards = Cn115OrdinaryCards.View(run, rewards);
            }
        }

        await Send(connection, 0, 34, result, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        await Send(connection, 0, 35, rewards, ct, compressed: true);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        if (run.ParadoxBattle == null)
        {
            await _progression.SendExperienceAsync(connection, character, ct);
            if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        }
        await _progression.SendProgressAsync(connection, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        await ReplayOrdinarySettlementViewsR100Async(connection, character, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        await ReplayOrdinaryPendingObjectiveR101Async(connection, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        await ReplayOrdinaryCompletionRecordsR102Async(connection, character, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        await ReplayPendingOdysseyExitR103Async(connection, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        await ReplaySpecialSharedCompletionR120Async(connection, character, run, ct);
        if (!Cn110TownReturnOwnershipR780.Current(connection, settlementOwnerR1440Ordinary)) return false;
        return true;
    }
}
