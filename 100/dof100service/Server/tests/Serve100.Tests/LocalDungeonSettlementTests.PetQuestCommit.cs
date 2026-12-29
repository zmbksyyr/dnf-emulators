using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class PetTestCatalog(LocalQuestDefinition quest):ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id)=>id==quest.Id?quest:null;
        public ImmutableArray<LocalQuestDefinition> All=>[quest];
        public uint ExperienceReward(LocalQuestDefinition q,byte level)=>0;
    }

    private static async Task PetQuestCommit()
    {
        using var pvf=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalQuestCatalog(pvf);catalog.Prepare([20624,20627]);
        var original=catalog.Get(20627)!;
        var step=original.PetQuest!;
        var source=catalog.Get(20624)!.PetQuest!.Output!;
        var f=await QuestCinematicTests.Fixture.Create("pet-quest-serial");
        var now=DateTimeOffset.UtcNow;
        var character=f.Account.Selected!;
        var profile=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            [LocalGiftSpecialRewards.Pet(source,now,"First"),LocalGiftSpecialRewards.Pet(source,now,"Second")]);
        var material=new LocalItemTemplate(2749454,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,new string('B',64));
        var items=LocalAssetsRules.PlanGrant(f.Account,f.Assets,LocalGiftBoxRules.Grant(material,80,now));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character with {Gameplay=profile},items,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        LocalCharacter Actor()=>f.Account.Selected!;
        LocalSpecialAsset Worn()=>Actor().Gameplay.SpecialAssets.Items.Single(i=>i.Location==3&&i.Slot==26);
        long Count()=>LocalItemRules.All(f.Assets).Where(i=>i.Template.TemplateId==material.TemplateId).Sum(i=>i.Count);
        async Task Wear(string name)
        {
            var c=Actor();var state=c.Gameplay.SpecialAssets;
            var pet=state.Items.Single(i=>i.Pet?.Name==name);
            var swapped=state.Items.Select(i=>i==pet?i with {Location=3,Slot=26}:
                i.Location==3&&i.Slot==26?i with {Location=7,Slot=pet.Slot}:i).ToImmutableArray();
            await f.Save(c with {Gameplay=c.Gameplay with {SpecialAssets=state with {Items=swapped}}});
        }
        await Wear("First");
        Check.True(!LocalPetQuestRules.Eligible(Actor(),original));
        // New baseline pets start at one. Exercise the transaction with a synthetic level-one recipe
        // while the separate PVF case checks the actual thresholds and forms.
        var q=original with {PetQuest=step with {Level=1,MinimumExp=0}};
        var quests=new PetTestCatalog(q);
        async Task Send(SessionCommand command,LocalGameplayStatus expected)
        {
            var effect=await f.Executor(quests).ExecuteAsync(command,f.Context(),default);
            using var prepared=effect.Prepared;
            var output=prepared is null?effect:prepared.Commit()??prepared.Success;
            var outcome=(LocalGameplayOutcome)output.Outcome!;
            Check.True(outcome.Result==expected,$"{command} {outcome.Result} {outcome.Reason}");
            if(outcome.Apply){f.Account=outcome.Account;f.Assets=outcome.Assets!;f.Replay=outcome.QuestReplay??f.Replay;}
        }
        var accept=new LocalQuestAcceptCommand(q.Id);var complete=new LocalQuestCompleteCommand(q.Id);
        var first=Worn();
        await Send(accept,LocalGameplayStatus.Accepted);
        var bound=Actor();
        Check.True(!LocalQuestsModule.PetOffersChanged(bound,bound,quests));
        await Wear("Second");
        Check.True(LocalQuestsModule.PetOffersChanged(bound,Actor(),quests));
        Check.Equal(1u,LocalQuestsRules.Remaining(Actor(),f.Assets,q,quests));
        await Send(complete,LocalGameplayStatus.Rejected);Check.Equal(80L,Count());
        await Wear("First");await f.Reconnect(Guid.NewGuid());
        f.Sql("CREATE TRIGGER reject_pet_claim BEFORE INSERT ON local_receipt_entries BEGIN SELECT RAISE(ABORT,'pet claim rollback'); END");
        try{await Send(complete,LocalGameplayStatus.PersistenceFailure);}
        finally{f.Sql("DROP TRIGGER reject_pet_claim");}
        await f.Reconnect(Guid.NewGuid());Check.Equal(80L,Count());Check.Equal(source.TemplateId,Worn().Template.TemplateId);
        await Send(complete,LocalGameplayStatus.Completed);await f.Reconnect(Guid.NewGuid());
        Check.Equal(first.InstanceId,Worn().InstanceId);Check.Equal(first.Pet!,Worn().Pet!);
        Check.Equal(step.Output!.TemplateId,Worn().Template.TemplateId);Check.Equal(40L,Count());
        await Send(complete,LocalGameplayStatus.Completed);Check.Equal(40L,Count());
        await Send(accept,LocalGameplayStatus.Rejected);
        await Wear("Second");await Send(accept,LocalGameplayStatus.Accepted);await Send(complete,LocalGameplayStatus.Completed);
        Check.Equal(0L,Count());Check.Equal(2,f.Assets.Receipts.Keys.Count(k=>k.StartsWith("quest-pet:",StringComparison.Ordinal)));
        Check.True(!Actor().Gameplay.Quests.Cleared.ContainsKey(q.Id));
    }
}
