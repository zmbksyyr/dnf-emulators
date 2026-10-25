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
        foreach(var (id,first) in new (uint,ushort)[]{(3019,121),(3027,121),(3030,121),(2600065,65),(2500051,289),(3053,121),(2550116,289),(2550119,289),(2550120,289)})
        {
            Check.True(world.HasPreparedItem(id),"Missing actual world source: "+id);
            var template=items.Get(id)!;Check.True(LocalAwakeningMaterialDropRules.IsMaterialTemplate(template));
            Check.Equal(first,template.FirstBagSlot);
        }
        foreach(uint id in new uint[]{7454,2683441,2749933})Check.True(!world.HasPreparedItem(id));
    }
    private static Task CompleteWorldSources()
    {
        const string core="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade delete]`\n[stack limit]\n100\n[stackable type]\n`[avatar emblem]` 0\n";
        string hash=new('A',64);
        foreach(string targets in new[]{"`[A socket]`","`[B socket]` `[D socket]`","`[A socket]` `[B socket]` `[C socket]` `[D socket]`",
            "`[S socket]`\n`[M socket]`","`[A socket]` `[A socket]`"})
        {
            string source=core+"[avatar emblem target type]\n"+targets+"\n[/avatar emblem target type]\n";
            var template=LocalPvfGiftItemTemplates.Parse(2550116,false,source,hash,monsterTemplateSource:true);
            Check.Equal((ushort)289,template.FirstBagSlot);Check.Equal((ushort)360,template.LastBagSlot);
            Check.Equal(100U,template.StackLimit);Check.Equal(hash,template.ResourceHash);Check.True(template.PvfGiftItem);
            LocalDungeonDropRules.ValidateReward(new(0,template){StackCount=1,PvfDungeonReward=true});
        }
        foreach(string targets in new[]{"","`[Z socket]`","`[A socket]` `[Z socket]`","`[A socket]` trailing","[A socket]"})
            Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(2550116,false,
                core+"[avatar emblem target type]\n"+targets+"\n[/avatar emblem target type]\n",hash,monsterTemplateSource:true));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(2550116,false,core,hash,monsterTemplateSource:true));
        Check.Throws<InvalidDataException>(()=>LocalPvfGiftItemTemplates.Parse(2550116,false,core+
            "[avatar emblem target type]\n`[Z socket]`\n[/avatar emblem target type]\n[avatar emblem target type]\n`[A socket]`\n[/avatar emblem target type]\n",hash,monsterTemplateSource:true));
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
