using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static class BattlePassGameplayEventTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Battle Pass gameplay facts distinguish fatigue reset restore and initialization",Fatigue);
        yield return("Battle Pass gameplay facts count real repair craft attempts and completed quests once",Receipts);
        yield return("Battle Pass gameplay facts count a frozen paid gold card once and exclude empty or free claims",PaidCard);
        yield return("Battle Pass gold card progress commits and rolls back with the dungeon wallet and item",LocalDungeonSettlementTests.PaidBattlePass);
        yield return("Battle Pass gameplay facts advance the adventure mission only for a gold eleven recruit",Recruit);
    }
    private static (LocalAccountSnapshot Account,LocalCharacter Character,LocalAssetsSnapshot Assets) Fixture()
    {
        var owner=Guid.NewGuid();
        var c=new LocalCharacter(1,0,"pass-events",0,20,0,7,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,"")
        {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Fatigue=90,FatigueDay=20261019}}};
        var a=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[c],c);
        return(a,c,new(owner,1,c.Id,c.Revision,[]));
    }
    private static Task Fatigue()
    {
        var (account,c,assets)=Fixture();
        LocalCharacter With(ushort fatigue,long day)=>c with {Gameplay=c.Gameplay with {Progression=c.Gameplay.Progression with {Fatigue=fatigue,FatigueDay=day}}};
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,With(89,20261019),assets).SequenceEqual(new[]{new LocalBattlePassMissionEvent(3)}));
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,With(155,20261020),assets).SequenceEqual(new[]{new LocalBattlePassMissionEvent(3)}));
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,With(156,20261020),assets).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,With(100,20261019),assets).Length);
        var uninitialized=c with {Gameplay=c.Gameplay with {Initialized=false}};
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account with {Selected=uninitialized},assets,With(1,20261019),assets).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,With(89,20261018),assets).Length);
        return Task.CompletedTask;
    }
    private static Task Receipts()
    {
        var (account,c,assets)=Fixture();
        LocalRewardReceipt Receipt(string key,object input,object result)=>new(key,JsonSerializer.Serialize(input),JsonSerializer.Serialize(result));
        LocalAssetsSnapshot Add(LocalRewardReceipt receipt)=>assets with {Receipts=assets.Receipts.Add(receipt.Key,receipt)};
        var repair=Receipt("equipment-repair:1:8",new LocalEquipmentRepairInput(new(1,0,0,1,0,0),
            [new(Guid.NewGuid(),1,new(10,new string('A',64),1,1,2,1)),new(Guid.NewGuid(),1,new(11,new string('A',64),1,1,2,1))]),new LocalEquipmentRepairResult(2));
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,c,Add(repair)).SequenceEqual(new[]{new LocalBattlePassMissionEvent(18)}));
        var repaired=Add(repair);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,repaired,c,repaired).Length);
        LocalRewardReceipt Craft(LocalEquipmentCraftMethod method,bool success)=>Receipt("equipment-craft:1:8",
            new LocalEquipmentCraftInput(new(1,method,0,9,10),Guid.NewGuid(),0,new(1,1,1,1,0,0,ImmutableDictionary<uint,uint>.Empty),new string('A',64),""),
            new LocalEquipmentCraftResult(success,1,success?(byte)2:(byte)1,success?(byte)0:(byte)1,65,1,1));
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,c,Add(Craft(LocalEquipmentCraftMethod.Reinforce,false))).SequenceEqual(new[]{new LocalBattlePassMissionEvent(16)}));
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,c,Add(Craft(LocalEquipmentCraftMethod.Amplify,true))).SequenceEqual(new[]{new LocalBattlePassMissionEvent(38)}));
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,Add(Craft(LocalEquipmentCraftMethod.Forge,true))).Length);
        var enchant=Add(Craft(LocalEquipmentCraftMethod.Enchant,true));
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,c,enchant).SequenceEqual(new[]{new LocalBattlePassMissionEvent(27)}));
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,enchant,c,enchant).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,Add(Craft(LocalEquipmentCraftMethod.Enchant,false))).Length);
        var ticket=Craft(LocalEquipmentCraftMethod.Reinforce,true);
        var ticketResult=JsonSerializer.Deserialize<LocalEquipmentCraftResult>(ticket.Result)!;
        foreach(var kind in new[]{LocalEquipmentTicketKind.Reinforce,LocalEquipmentTicketKind.PortableReinforce})
            Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,
                Add(ticket with {Result=JsonSerializer.Serialize(ticketResult with {Consumable=kind})})).Length);
        var ticketInput=JsonSerializer.Deserialize<LocalEquipmentCraftInput>(ticket.Input)!;
        ticket=ticket with {Input=JsonSerializer.Serialize(ticketInput with {Command=ticketInput.Command with {Mode=1}})};
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,Add(ticket)).Length);
        var quest=Receipt("quest:4",new LocalQuestCompleteCommand(4),new LocalQuestCompletionReceipt(4,new string('A',64),0,20,0,0,[]));
        var completed=c with {Gameplay=c.Gameplay with {Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.Add(4,1)}}};
        Check.True(LocalBattlePassGameplayEvents.Events(account,assets,completed,Add(quest)).SequenceEqual(new[]{new LocalBattlePassMissionEvent(13)}));
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,Add(quest)).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,completed,assets).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account with {Selected=completed},assets,completed,Add(quest)).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,Add(new("equipment-repair:1:8","not-json","not-json"))).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,Add(new("dungeon-result:fake","{}","{\"RankPoint\":99}"))).Length);
        return Task.CompletedTask;
    }
    private static Task PaidCard()
    {
        var (account,c,assets)=Fixture();
        var run=LocalDungeonState.Empty with {Owner=assets.Owner,Epoch=assets.Epoch,CharacterId=c.Id,RunId=Guid.NewGuid()};
        var reward=new LocalDungeonPaidCardRewardPlan("SyntheticPaidGold/v1",new('B',64),20,7,[]);
        var result=new LocalDungeonSettlementReceiptResult(1000,0,[],PaidCardReward:reward);
        var key=LocalDungeonSettlementRules.ResultKey(run);
        var before=assets with {Gold=100,Receipts=assets.Receipts.Add(key,new(key,"{}",JsonSerializer.Serialize(result),assets.Revision))};
        var receipt=LocalDungeonSettlementRules.PaidCardReceipt(run,result);
        LocalAssetsSnapshot Add(LocalRewardReceipt row,long delta)=>LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:delta),row);
        var paid=Add(receipt,-13);
        Check.True(LocalBattlePassGameplayEvents.Events(account,before,c,paid).SequenceEqual(new[]{new LocalBattlePassMissionEvent(22,1,1)}));
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,paid,c,paid).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,assets,c,before).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,before,c,paid with {Gold=100}).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,before with {Receipts=assets.Receipts},c,paid).Length);
        var other=LocalDungeonSettlementRules.PaidCardReceipt(run with {RunId=Guid.NewGuid()},result);
        var forged=LocalDungeonSettlementRules.PaidCardReceipt(run,result with {PaidCardReward=reward with {Cost=21,Gold=8}});
        var noCharge=LocalDungeonSettlementRules.PaidCardReceipt(run,result with
            {PaidCardReward=reward with {Cost=0,Gold=0,UnavailableReason="Unsupported reward"}});
        foreach(var row in new[]{other,forged,receipt with {Revision=1},LocalDungeonSettlementRules.PaidCardReceipt(run),noCharge,
            LocalDungeonSettlementRules.FreeCardReceipt(run,new("Free",new('C',64),7))})
            Check.Equal(0,LocalBattlePassGameplayEvents.Events(account,before,c,Add(row,-13)).Length);

        return Task.CompletedTask;
    }
    private static Task Recruit()
    {
        var draws=Enumerable.Range(0,11).Select(_=>new LocalMercenaryDraw(7,0,7,4,false)).ToImmutableArray();
        var result=new LocalMercenaryResult(new LocalMercenaryState(),2000,0,draws);
        Check.True(LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1801,2),result)
            .SequenceEqual(new[]{new LocalBattlePassMissionEvent(60)}));
        foreach(int mode in new[]{-1,0,1,3})
            Check.Equal(0,LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1801,mode),result).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1800,2),result).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1801,2),null).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1801,2),result with {Draws=draws.RemoveAt(0)}).Length);
        var single=new LocalMercenaryResult(result.State,2000,0,[draws[0]]);
        Check.Equal(0,LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1801,0),single).Length);
        Check.Equal(0,LocalBattlePassGameplayEvents.Adventure(new LocalAdventureCommand(1801,2),single).Length);
        return Task.CompletedTask;
    }
}
