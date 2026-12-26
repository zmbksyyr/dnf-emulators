using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>
/// Derives mission facts from an already validated gameplay plan. This does not
/// validate or authorize the underlying operation and must run in its transaction.
/// </summary>
public static class LocalBattlePassGameplayEvents
{
    public static ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot nextAssets,LocalAdventurePlan? adventure=null)
        =>Events(account,before,nextCharacter,nextAssets,adventure,null);

    internal static ImmutableArray<LocalBattlePassMissionEvent> Events(LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter nextCharacter,LocalAssetsSnapshot nextAssets,LocalAdventurePlan? adventure,
        LocalReceiptAdditions? additions)
    {
        if(account.Selected is not {} previous||previous.Id!=nextCharacter.Id||before.CharacterId!=previous.Id
            ||nextAssets.CharacterId!=previous.Id||before.Owner!=account.OwnerGuid||nextAssets.Owner!=before.Owner
            ||before.Epoch!=account.Epoch||nextAssets.Epoch!=before.Epoch)
            throw new InvalidDataException("Battle Pass gameplay facts require the same selected character and owner");
        var events=ImmutableArray.CreateBuilder<LocalBattlePassMissionEvent>();
        if(FatigueSpent(previous,nextCharacter) is >0 and var spent)events.Add(new(3,spent));
        foreach(var pair in LocalReceiptAdditions.Enumerate(before,nextAssets,additions))
        {
            var receipt=pair.Value;
            if(pair.Key!=receipt.Key||receipt.Revision!=0)continue;
            string suffix=$"{before.CharacterId}:{checked(before.Revision+1)}";
            if(pair.Key=="equipment-repair:"+suffix)
            {
                var input=Read<LocalEquipmentRepairInput>(receipt.Input);
                var result=Read<LocalEquipmentRepairResult>(receipt.Result);
                if(input is not null&&!input.Items.IsDefaultOrEmpty&&result is not null)
                    events.Add(new(18)); // Repair-all is one operation, not one event per item.
            }
            else if(pair.Key=="equipment-craft:"+suffix)
            {
                var input=Read<LocalEquipmentCraftInput>(receipt.Input);
                var result=Read<LocalEquipmentCraftResult>(receipt.Result);
                if(input?.Command is null||result is null||result.Consumable is not null||input.Command.Mode!=0
                    ||input.Command.ProtectionSlot!=-1||input.Command.NpcMaterialSlot!=-1)continue;
                // Only NPC attempts count here, including probability failures.
                if(input.Command.Method==LocalEquipmentCraftMethod.Reinforce)events.Add(new(16));
                else if(input.Command.Method==LocalEquipmentCraftMethod.Amplify)events.Add(new(38));
                // PVF type27 is an actual enchant, not an attempt. The bead
                // transaction validates and consumes its source even when the
                // same enchantment is applied again to the target equipment.
                else if(input.Command.Method==LocalEquipmentCraftMethod.Enchant&&result.Succeeded)events.Add(new(27));
            }
            else if(pair.Key.StartsWith("quest:",StringComparison.Ordinal))
            {
                var result=Read<LocalQuestCompletionReceipt>(receipt.Result);
                if(result is not null&&pair.Key=="quest:"+result.QuestId
                    &&previous.Gameplay.Quests.Cleared.GetValueOrDefault(result.QuestId)==0
                    &&nextCharacter.Gameplay.Quests.Cleared.GetValueOrDefault(result.QuestId)!=0)
                    events.Add(new(13));
            }
            // 真领主先死、剩余小怪由脚本清理时，最后一条不是玩家击杀，不能重复发击杀事件。
            else if(pair.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                &&Read<LocalDungeonDeathReceiptInput>(receipt.Input) is {Dungeon:LocalWisdomRules.Watcher,
                    Version:LocalDungeonCombatRules.BossCleanupVersion,CleanupBossActor:>0} cleanup
                &&Read<LocalDungeonDeathReceiptResult>(receipt.Result) is {DungeonCleared:true}
                &&before.Receipts.TryGetValue($"dungeon-death:{cleanup.RunId:N}:{cleanup.MazeIndex}:{cleanup.RoomX}:{cleanup.RoomY}:{cleanup.CleanupBossActor}",out var boss)
                &&Read<LocalDungeonDeathReceiptInput>(boss.Input) is {Source:LocalDungeonCombatRules.Source,
                    Version:LocalDungeonCombatRules.Version,Dungeon:LocalWisdomRules.Watcher,Code:109013263 or 109013264} kill
                &&System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(Convert.FromBase64String(kill.Body).AsSpan(4))==previous.Id)
                events.Add(new(8,Parameter:95));
            else if(pair.Key.StartsWith("dungeon-empty-paid-card:v1:",StringComparison.Ordinal)
                &&PaidCard(before,nextAssets,receipt))
                events.Add(new(22,1,1));
            else if(pair.Key.StartsWith(LocalOculusRewardEntitlements.CounterPrefix,StringComparison.Ordinal)
                &&Read<LocalOculusRewardClaimReceiptInput>(receipt.Input) is {} claim
                &&LocalOculusRewardEntitlements.IsPendingGrant(account,before,nextAssets,claim.RunId,pair.Key))
                events.Add(new(57,Parameter:96));
        }
        if(adventure is not null)foreach(var fact in Adventure(adventure.Command,adventure.Result))events.Add(fact);
        return events.ToImmutable();
    }

    internal static int FatigueSpent(LocalCharacter previous,LocalCharacter next)
    {
        var oldProgress=previous.Gameplay.Progression;var newProgress=next.Gameplay.Progression;
        if(!previous.Gameplay.Initialized||!next.Gameplay.Initialized
            ||newProgress.FatigueDay<oldProgress.FatigueDay||oldProgress.FatigueLimit!=newProgress.FatigueLimit)return 0;
        // Match RefreshFatigue's saved day transition, without consulting a
        // second wall clock during commit verification.
        int refreshed=oldProgress.FatigueDay!=0&&newProgress.FatigueDay>oldProgress.FatigueDay
            ?oldProgress.FatigueLimit:oldProgress.Fatigue;
        return Math.Max(0,refreshed-newProgress.Fatigue);
    }

    // The legacy empty card and actual gold card share a key. Recreate the
    // claim from the previously committed settlement, not the client selector.
    private static bool PaidCard(LocalAssetsSnapshot before,LocalAssetsSnapshot next,LocalRewardReceipt receipt)
    {
        var input=Read<LocalDungeonPaidRewardReceiptInput>(receipt.Input);
        var claim=Read<LocalDungeonPaidCardReceiptResult>(receipt.Result);
        if(input is null||input.RunId==Guid.Empty||claim is not {Cost:>0})return false;
        var run=LocalDungeonState.Empty with
            {Owner=before.Owner,Epoch=before.Epoch,CharacterId=before.CharacterId,RunId=input.RunId};
        string resultKey=LocalDungeonSettlementRules.ResultKey(run);
        if(receipt.Key!=LocalDungeonSettlementRules.PaidCardKey(run)
            ||!before.Receipts.TryGetValue(resultKey,out var settlement)||settlement.Key!=resultKey
            ||settlement.Revision<=0||settlement.Revision>before.Revision)return false;
        var result=Read<LocalDungeonSettlementReceiptResult>(settlement.Result);
        if(result?.PaidCardReward is not {Cost:>0} reward||before.Gold<reward.Cost
            ||next.Gold!=before.Gold-reward.Cost+reward.Gold)return false;
        var expected=LocalDungeonSettlementRules.PaidCardReceipt(run,result,claim.Luck);
        return receipt.Input==expected.Input&&receipt.Result==expected.Result;
    }

    // PVF mission 3 ("参加阿拉德冒险", event 60) is the only mission using event 60.
    // Captured native play advances it only after a successful gold eleven-recruit
    // (C1801 mode 2); free and ruby draws remain unchanged until separately verified.
    public static ImmutableArray<LocalBattlePassMissionEvent> Adventure(LocalAdventureCommand command,LocalMercenaryResult? result)
    {
        if(command.Opcode!=1801||command.Argument!=2||result is null||result.Draws.Length!=11)return [];
        return [new(60)];
    }

    private static T? Read<T>(string value) where T:class
    {
        try{return JsonSerializer.Deserialize<T>(value);}
        catch(JsonException){return null;}
    }
}
