using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MainlineQuestDropTests
{
    private static async Task CollectionDifficulties()
    {
        var f=await Fixture.Create(awakening:true);
        Check.True(f.Quest.DestinationRequirements.SequenceEqual(new[]{new LocalQuestDungeonRequirement(14,2)}));
        for(byte difficulty=0;difficulty<=4;difficulty++)
        {
            var run=f.Run with {Definition=f.Run.Definition! with {Difficulty=difficulty}};
            var plan=LocalQuestDrops.Plan(f.Account,f.Assets,run,f.Key,Code,1,f.Quests,_=>Template());
            Check.Equal(difficulty>=2,!plan.Grants.IsEmpty);
            Check.Equal(difficulty>=2,LocalQuestDrops.HasSource(f.Account.Selected!,f.Quests,14,Code,1,difficulty));
            if(difficulty>=2)LocalQuestsRules.RequireDungeonObjective(f.Quest,run);
            else Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(f.Quest,run));
        }
        // A wildcard source cannot discard the quest's paired minimum or borrow another dungeon's lower minimum.
        var paired=f.Quest with {DestinationDungeons=[14,15],DestinationRequirements=[new(14,3),new(15,1)],
            DropRules=[new(Code,1,-1,-1,Item,2,100,2)]};
        Check.True(!LocalQuestDrops.BelongsToDungeon(paired,14,2));Check.True(LocalQuestDrops.BelongsToDungeon(paired,14,3));
        Check.True(LocalQuestDrops.BelongsToDungeon(paired,15,1));Check.True(!LocalQuestDrops.BelongsToDungeon(paired,16,4));
        foreach(var definition in new[]{f.Run.Definition! with {DisableDrops=true},f.Run.Definition! with {UsesOrdinaryMonsterDrops=false}})
            Check.True(LocalQuestDrops.Plan(f.Account,f.Assets,f.Run with {Definition=definition},f.Key,Code,1,f.Quests,_=>Template()).Grants.IsEmpty);
        string text=Text().Replace("`[epic]`","`[achievement]`",StringComparison.Ordinal)
            +"[job change quest]\n2\n[reward int data]\n0 0\n[/reward int data]\n[dungeon info]\n14 2 15 3\n[/dungeon info]\n";
        var empty=LocalQuestCatalog.Parse(158,text);Check.True(empty.Rewards.IsEmpty&&empty.RewardRows.IsEmpty&&empty.AwakeningAward is null);
        Check.True(empty.DestinationRequirements.SequenceEqual(new[]{new LocalQuestDungeonRequirement(14,2),new LocalQuestDungeonRequirement(15,3)}));
        foreach(string invalid in new[]{text.Replace("14 2 15 3","14 5 15 3",StringComparison.Ordinal),
            text.Replace("0 0\n[/reward int data]","0 1\n[/reward int data]",StringComparison.Ordinal),
            text.Replace("[job change quest]\n2","[job change quest]\n3",StringComparison.Ordinal),
            text+"[dungeon info]\n14 0 15 3\n[/dungeon info]\n"})
            Check.Throws<InvalidDataException>(()=>LocalQuestCatalog.Parse(158,invalid));
    }
    private static Task LegacyDropReceipts()
    {
        var run=LocalDungeonState.Empty with {RunId=Guid.Parse("11111111-2222-3333-4444-555555555555"),Seed=20,
            Definition=new(14,1,0,0,0,new(0,0,1,[]))};
        const string key="legacy-drop-vector";
        // Frozen from the prior a5d3545 Game assembly: draws 1,12,70,27,27,58,29,29.
        // Validation must use the persisted v1 seed namespace, not the new planner version.
        foreach(var (rate,count) in new (byte,uint)[]{(10,1),(20,2),(30,6),(60,7),(90,8)})
        {
            var rule=new LocalQuestDropRule(Code,1,14,-1,Item,8,rate,10);
            var drop=new LocalQuestDropReceipt(LocalQuestDrops.LegacyVersion,[new(3229,new('C',64),0,rule,0,10,count,count)]);
            var receipt=new LocalRewardReceipt(key,"legacy","legacy"){Grants=[new(Guid.NewGuid(),Item,0,177,count)]};
            LocalQuestDrops.ValidateReceipt(drop,receipt,run,key,Code,1);
            Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(drop with {Version="unknown"},receipt,run,key,Code,1));
            var narrowed=drop with {Rolls=drop.Rolls.SetItem(0,drop.Rolls[0] with {Rule=rule with {Difficulty=0}})};
            Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(narrowed,receipt,run with {Definition=run.Definition! with {Difficulty=1}},key,Code,1));
            var impossible=drop with {Rolls=drop.Rolls.SetItem(0,drop.Rolls[0] with {Rule=rule with {Difficulty=2}})};
            Check.Throws<InvalidDataException>(()=>LocalQuestDrops.ValidateReceipt(impossible,receipt,run with {Definition=run.Definition! with {Difficulty=2}},key,Code,1));
        }
        return Task.CompletedTask;
    }
    private static Task ActualLegacyAwakeningDrops()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        int count=0,untyped=0;
        foreach(var (id,path) in provider.ReadIndex("quest",1024*1024).Entries)
        {
            string raw=provider.ReadText(path,1024*1024);
            if(!Regex.IsMatch(raw,@"\b62110\s+1\s+53\s+2\s+10089420\s+1\s+100\s+1\b"))continue;
            var q=LocalQuestCatalog.Parse(checked((ushort)id),raw);count++;
            Check.Equal("achievement",q.Grade);Check.Equal(LocalQuestKind.Seeking,q.Kind);Check.Equal(2,q.AdvancementChain);
            Check.True(q.Targets.Length!=0&&q.Required.Length!=0&&q.MinimumLevel>=50);
            Check.True(q.Rewards.IsEmpty&&q.RewardRows.IsEmpty&&q.AwakeningAward is null);
            Check.Equal(new LocalQuestItemRequirement(10089420,1),q.Materials.Single());
            Check.Equal(new LocalQuestDungeonRequirement(53,2),q.DestinationRequirements.Single());
            Check.Equal(new LocalQuestDropRule(62110,1,53,2,10089420,1,100,1),q.DropRules.Single());
            for(byte difficulty=0;difficulty<=4;difficulty++)
            {
                Check.Equal(difficulty>=2,LocalQuestDrops.BelongsToDungeon(q,53,difficulty));
                var run=LocalDungeonState.Empty with {Definition=new(53,1,0,0,0,new(0,0,1,[])){Difficulty=difficulty}};
                if(difficulty>=2)LocalQuestsRules.RequireDungeonObjective(q,run);
                else Check.Throws<InvalidDataException>(()=>LocalQuestsRules.RequireDungeonObjective(q,run));
            }
            if(!Regex.IsMatch(raw,@"(?m)^\[reward type\]"))untyped++;
        }
        Check.Equal(60,count);Check.Equal(15,untyped);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([10089420]);
        Check.True(items.Get(10089420) is {Kind:LocalItemKind.Stackable,FirstBagSlot:177,LastBagSlot:232,ResourceExpiration:null});
        return Task.CompletedTask;
    }
}
