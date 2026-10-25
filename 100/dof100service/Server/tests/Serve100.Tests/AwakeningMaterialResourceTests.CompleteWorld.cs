using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;
internal static partial class AwakeningMaterialResourceTests
{
    private static LocalItemTemplate WorldTemplate(uint id,ushort first,ushort last)=>new(id,LocalItemKind.Stackable,first,last,
        ushort.MaxValue,100,0,1,ushort.MaxValue,new('A',64)){PvfGiftItem=true};
    internal static void ActualWorldSources(LocalPvfItemTemplates items,LocalAwakeningMaterialDropCatalog world)
    {
        foreach(var (id,first) in new (uint,ushort)[]{(3019,121),(3027,121),(3030,121),(2600065,65),(2500051,289)})
        {
            Check.True(world.HasPreparedItem(id),"Missing actual world source: "+id);
            var template=items.Get(id)!;Check.True(LocalAwakeningMaterialDropRules.IsMaterialTemplate(template));
            Check.Equal(first,template.FirstBagSlot);
        }
        Check.True(!world.HasPreparedItem(3053));Check.True(!world.HasPreparedItem(2683441));
    }
    private static Task CompleteWorldSources()
    {
        LocalItemTemplate Seal(uint id)=>new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new('B',64));
        foreach(var (first,last) in new (ushort,ushort)[]{(65,120),(121,176),(289,360)})
        {
            var template=WorldTemplate(6001,first,last);var monster=new LocalDungeonMonster(42,31,0);
            var room=new LocalDungeonRoom(0,0,77,[monster]);var definition=new LocalDungeonDefinition(3,1,0,1,0,room){ResourceHash=new('A',64)};
            var catalog=LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n31 0 6001 100000 -1\n[/world drop]",
                [Seal(3051),Seal(3052),template],[definition]);
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,2,[],definition,1)
                {RunId=Guid.NewGuid(),Room=room};
            var reward=catalog.Roll(run,402,monster).Single();
            Check.Equal(template,reward.Template);Check.Equal(1U,reward.StackCount);Check.True(reward.PvfDungeonReward);
            LocalAwakeningMaterialDropRules.ValidateSelection([reward]);LocalDungeonDropRules.ValidateReward(reward);
            Check.True(catalog.Hash!=LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n31 0 6001 100000 -1\n[/world drop]",
                [Seal(3051),Seal(3052),template with {StackLimit=99}],[definition]).Hash);
            foreach(var bad in new[]{reward with {StackCount=0},reward with {StackCount=2},reward with {PvfDungeonReward=false},
                reward with {QualitySeed=1},reward with {ExpiresAt=123}})
                Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropRules.ValidateSelection([bad]));
            foreach(var bad in new[]{template with {RelativeLifetimeSeconds=60},template with {DailyDeletion=true},
                template with {AccountAfterFirstTrade=true},template with {PetConsumable=true},template with {FateCollection=true}})
            {
                Check.True(!LocalAwakeningMaterialDropRules.IsMaterialTemplate(bad));
                Check.Throws<InvalidDataException>(()=>LocalAwakeningMaterialDropCatalog.Parse("[world drop]\n31 0 6001 100000 -1\n[/world drop]",
                    [Seal(3051),Seal(3052),bad],[definition]));
            }
        }
        return Task.CompletedTask;
    }
}
