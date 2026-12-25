using System.Collections.Immutable;
using Serve100.Game;
using Fixture=Serve100.Tests.QuestCinematicTests.Fixture;

namespace Serve100.Tests;

internal static class TitleItemEventTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Title item usage credits overlapping PVF lists, batches and no skill cubes",Use);
        yield return("Title disassembly checks one color per transaction and persists only committed grants",Disassemble);
        yield return("Title reinforcement distinguishes actual destruction, downgrade and successful stages",Craft);
        yield return("Title skill reset credits a refund once and ignores a second empty reset",Reset);
    }
    private static ushort Left(LocalCharacter c,uint quest)=>LocalTitleQuestRules.Remaining(c,
        LocalTitleQuestRules.Catalog.Single(q=>q.Quest==quest));
    private static async Task Use()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([
            new(6532,1,0,26648,10000,10,"use item",[1,3037,1],false),
            new(6576,1,61,26684,1000,10,"use item",[1,2600655,1],false),
            new(6579,1,64,26687,500,10,"use item",[2,2600000,1,2600655,1],false),
            new(6569,1,50,26677,100,10,"use item",[1,7138,1],false)]);
        var f=await Fixture.Create("title-use");
        var actor=f.Account.Selected!;
        Check.True(ReferenceEquals(actor,LocalTitleItemEvents.Used(actor,3037)));
        Check.True(ReferenceEquals(actor,LocalTitleItemEvents.Used(actor,7139)));
        var changed=LocalTitleItemEvents.Used(actor,2600655);
        Check.Equal((ushort)999,Left(changed,6576));Check.Equal((ushort)499,Left(changed,6579));
        changed=LocalTitleItemEvents.Used(changed,7138,12);
        Check.Equal((ushort)88,Left(changed,6569));
        Check.Equal((ushort)0,Left(LocalTitleItemEvents.Used(changed,7138,100),6569));
        Check.Equal((ushort)100,Left(LocalTitleItemEvents.Used(actor with {Level=9},7138),6569));

        // 测试目录把药水设为 10，核实 C44 实际扣除、重放和重登。
        using var synthetic=LocalTitleQuestRules.UseCatalog([new(6576,1,61,26684,1000,10,"use item",[1,10,1],false)]);
        var potion=await PotionTests.Fixture.Create();var use=potion.Request();
        await potion.Apply(LocalPotionStatus.Used,use);
        await potion.Apply(LocalPotionStatus.Replay,use);
        await potion.F.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)999,Left(potion.F.Account.Selected!,6576));
    }
    private sealed class Salvage : ILocalCommerceCatalog,ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,1,new('A',64));
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>new Dictionary<uint,uint>{{3033,25},{3034,25}};
        public void RequireNpc(LocalCharacter character,uint npc){ }
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint id)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint id)=>throw new NotSupportedException();
    }
    private static async Task Disassemble()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([
            new(6537,1,5,26653,100,10,"disjoint item",[2,3033,50,3034,50],false){SubType=1},
            new(6584,1,74,26692,10,10,"disjoint item",[-1,-1,-1],false){SubType=0}]);
        var f=await EquipmentCraftTests.Seed("title-disassemble");var catalog=new Salvage();
        var slots=LocalItemRules.All(f.Assets).Where(i=>i.Template.Kind!=LocalItemKind.Stackable).Select(i=>i.Slot).ToImmutableArray();
        var batch=new LocalDisassembleCommand(1,0,ushort.MaxValue,1,slots);
        var single=LocalEquipmentDisassemblyRules.Plan(f.Account,f.Assets,batch with {Slots=[slots[0]]},catalog,catalog,0);
        Check.Equal((ushort)100,Left(LocalTitleItemEvents.Disassembled(f.Account.Selected!,f.Assets,single),6537));
        var executor=new LocalCommerceExecutor(f.Store,catalog,catalog,new FoundationExecutor());
        string before=f.Facts();
        var effect=await executor.ExecuteAsync(batch,f.Context(),default);
        using(var abandoned=effect.Prepared!)
            Check.Equal((ushort)99,Left(((LocalCommerceOutcome)abandoned.Success.Outcome!).Account.Selected!,6537));
        Check.Equal(before,f.Facts());
        using(var accepted=(await executor.ExecuteAsync(batch,f.Context(),default)).Prepared!)
            Check.True(accepted.Commit() is null);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)99,Left(f.Account.Selected!,6537));Check.Equal((ushort)10,Left(f.Account.Selected!,6584));
    }
    private static async Task Craft()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([
            new(6589,1,90,26698,20,10,"amplify item",[-1,2,-1],false){SubType=3},
            new(6590,1,91,26699,30,10,"amplify item",[10,2,-1],false){SubType=0},
            new(6591,1,92,26700,1,10,"amplify item",[15,-1,-1],false){SubType=0}]);
        var f=await EquipmentCraftTests.Seed("title-craft");
        var catalog=new EquipmentCraftTests.Catalog();var templates=new EquipmentCraftTests.Templates();
        var item=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==EquipmentCraftTests.Weapon);
        var material=f.Assets.Items.Single(x=>x.Template.TemplateId==EquipmentCraftTests.Material);
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Reinforce,item.Location,item.Slot,
            item.Template.TemplateId,MaterialSlot:(short)material.Slot,Npc:1);
        var staged=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.InstanceId==item.InstanceId?
            LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=14}):row));
        LocalCharacter Try(int draw)
        {
            var plan=LocalEquipmentCraftRules.Plan(f.Account,staged,command,catalog,templates,draw);
            return LocalTitleItemEvents.Crafted(f.Account.Selected!,staged,plan.Assets,catalog);
        }
        var success=Try(99999);
        Check.Equal((ushort)29,Left(success,6590));Check.Equal((ushort)0,Left(success,6591));
        catalog.Cost=catalog.Cost with {PenaltyType=2,PenaltyLoss=2};
        Check.Equal((ushort)20,Left(Try(0),6589));
        catalog.Cost=catalog.Cost with {PenaltyType=3,PenaltyLoss=0,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Reward,7)};
        var executor=new LocalEquipmentCraftExecutor(f.Store,catalog,templates,new FoundationExecutor(),()=>0);
        using(var write=(await executor.ExecuteAsync(command,f.Context(),default)).Prepared!)
            Check.True(write.Commit() is null);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)19,Left(f.Account.Selected!,6589));Check.Equal((ushort)30,Left(f.Account.Selected!,6590));
    }
    private static async Task Reset()
    {
        using var scope=LocalTitleQuestRules.UseCatalog([new(6577,1,62,26685,5,10,"ui click",[1],false)]);
        var f=await Fixture.Create("title-reset");var actor=f.Account.Selected!;
        await f.Save(actor with {Gameplay=actor.Gameplay with {Skills=[new(12,1,0),new(10,1,1)]}});
        var skills=new LocalSkillsExecutor(f.Store,new LocalGameplayRulesTests.SkillsCatalog(),
            new LocalGameplayRulesTests.ProgressionCatalog(),new FoundationExecutor());
        var reset=new LocalSkillResetCommand(0,0);
        using(var write=(await skills.ExecuteAsync(reset,f.Context(),default)).Prepared!)
            Check.True(write.Commit() is null);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)4,Left(f.Account.Selected!,6577));
        var again=await skills.ExecuteAsync(reset,f.Context(),default);
        Check.True(again.Prepared is null&&again.Outcome is LocalGameplayOutcome {Result:LocalGameplayStatus.Unchanged});
    }
}
