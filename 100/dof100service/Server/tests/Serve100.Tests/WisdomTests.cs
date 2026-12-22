using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Wisdom explicit reference intervals and attached native spawn bytes preserve ordinary grammar",Intervals);
        yield return("Wisdom entry and pillar deaths share SQL rollback replay pickup and cold-load contracts",Transactions);
        yield return("Wisdom potion C44 actual 13 PVF editions solo admissions reset and cold state",Potion);
        yield return("Wisdom native entry TCP missing stones notice funding admission and replay",AdmissionFeedbackTcp);
        yield return("Wisdom cleared TCP no-card result progresses once and all exit choices return",FinishFeedbackTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Wisdom prepares all native maps phases product epic mythology pools and fixed outcomes",Actual);}
    private static Task Intervals()
    {
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(599,3),(600,2),(100599,2),(100600,1),(101599,1),(101600,0),(999999,0)})
            Check.Equal(pool,LocalWisdomRules.Pool(draw));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Pool(1000000));
        var run=new LocalDungeonWireRun(100000151,0,1,0,1,0,100000222,7,[new(109010633,135,3){HellPhase=3}],402);
        byte[] start=LocalDungeonPackets.Start(run);
        // Patched wire spawn at19: phase3, source0, actor402, monster109010633,
        // level135, native category0, no override, attached1, team100, presence0.
        Check.Bytes(Convert.FromHexString("0300000000009201C95E7F06870000016400000000"),start.AsSpan(19,21).ToArray());
        var expected=new byte[36];Convert.FromHexString("97E1F5050000000001000100060000000C000000FFFFFFFF").CopyTo(expected,0);
        Check.Bytes(expected,LocalDungeonPackets.Info(run with {Wisdom=true,HellType=6}));
        var entry=new EnterDungeonRequest(100000151,1,0,0,1,ushort.MaxValue,0,0,0,0,null);
        Check.True(LocalDungeonPackets.SupportedOptions(entry));
        Check.True(!LocalDungeonPackets.SupportedOptions(entry with {Dungeon=3}));
        Check.True(!LocalDungeonPackets.SupportedOptions(entry with {Field8=2}));
        foreach(byte difficulty in new byte[]{0,1})
        {
            var native=RequestParser.Enter(Convert.FromHexString(difficulty==0?"97E1F5050000000100FFFF00000000000000000000":"97E1F5050100000100FFFF00000000000000000000"));
            Check.True(LocalDungeonPackets.SupportedOptions(native));
            foreach(var invalid in new[]{native with {Dungeon=3},native with {Difficulty=2},native with {Field5=1},
                native with {Field7=2},native with {Field8=1},native with {Field9=1},native with {Field11=1},
                native with {Field15=1},native with {Flag=1},native with {NativeExtension=1}})
                Check.True(!LocalDungeonPackets.SupportedOptions(invalid));
        }
        return Task.CompletedTask;
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);var shared=new LocalOculusBossEquipmentCatalog(provider,items);
        var equipment=new LocalWisdomEquipmentCatalog(provider,items,shared);Check.Equal(241,equipment.Prepare());
        var composed=new LocalDungeonCatalog(provider,wisdomEquipment:equipment).PreparedDefinitions();
        Check.Equal(32,composed.Count(definition=>definition.Id==LocalWisdomRules.Dungeon));
        Check.True(new LocalDungeonPaidCardRewardCatalog(provider,items).Prepare(composed)>0);
        var maps=provider.ReadIndex("map",1048576);var mobs=provider.ReadIndex("monster",1048576);
        var definitions=LocalDungeonCatalog.BuildWisdom(provider.ReadText("worldmap/airship_public.wdm",1048576),
            provider.ReadText("dungeon/kcontents3/hell/hell.dgn",1048576),provider.ReadText("etc/hellparty.etc",1048576),
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>mobs.Entries.ContainsKey(id),equipment.Hash,provider.ReadText("etc/freepassitem.etc",1048576));
        Check.Equal(32,definitions.Length);Check.Equal(4,definitions.Select(d=>d.Rooms.Single(r=>r.X==1).MapId).Distinct().Count());
        foreach(var definition in definitions)
        {
            Check.Equal((uint)18,definition.EntryTicketCount);Check.True(definition.DisableClearReward);
            Check.Equal(1,definition.WisdomPasses.Count(pass=>pass.Item==490014522));
            Check.Equal((ushort)8,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
            var actors=definition.Rooms.Single(room=>room.X==1).Monsters;
            Check.Equal(7,actors.Count(m=>m.HellPhase!=0));Check.Equal(1,actors.Count(m=>m.Type==3));
            Check.True(actors.Any(m=>m.HellPhase==8&&m.Code==109010702));
        }
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(599,3),(600,2),(100599,2),(100600,1),(101599,1),(101600,0),(999999,0)})
        {
            int calls=0;var plan=equipment.Plan(17,bound=>calls++==0?draw:bound-1);
            Check.Equal(pool,plan.Pool);LocalWisdomRules.Validate(plan);
            Check.Equal((uint)7,plan.NormalMaterials.Single(item=>item.Template!.TemplateId==10313459).StackCount);
            Check.Equal((uint)10,plan.AdventureMaterials.Single(item=>item.Template!.TemplateId==10313459).StackCount);
            Check.Equal((uint)2,plan.AdventureMaterials.Single(item=>item.Template!.TemplateId==10312874).StackCount);
            Check.Equal((uint)1,plan.NormalMaterials.Single(item=>item.Template!.TemplateId==490020105).StackCount);
            Check.Equal((byte?)4,plan.NormalMaterials.Single(item=>item.Template!.TemplateId==490020105).Template!.WeeklyDeletionDay);
            if(plan.Reward is {} reward)Check.True(LocalItemRules.SupportedNew(new(Guid.Empty,reward.Template!,1,0,9,
                new(reward.QualitySeed,reward.Durability){Mythology=reward.Mythology},
                reward.Mythology is null?new byte[119].ToImmutableArray():LocalMythologyRules.Raw(reward.Mythology),[])));
        }
        Check.True(LocalWisdomRules.Same(equipment.Plan(77),equipment.Plan(77)));
        // 指定套装：32 套都能出，史诗只在该套里，神话和不出装备的结果不变。
        foreach(int set in Enumerable.Range(LocalWiseDnfLifeRules.FirstSet,LocalWiseDnfLifeRules.Sets.Length))
        {
            var members=shared.EpicSetItems(set).ToHashSet();Check.True(members.Count==(set<45?5:3),set+":"+members.Count);
            foreach(uint end in new uint[]{0,1})
            {
                int calls=0;var chosen=equipment.Plan(17,bound=>calls++==0?600U:end==0?0U:bound-1,epicSet:set);
                Check.True(chosen.EpicSet==set&&members.Contains(chosen.Reward!.Template!.TemplateId));LocalWisdomRules.Validate(chosen);
            }
        }
        foreach(uint draw in new uint[]{0,100600,999999})
        {
            LocalWisdomReward Roll(int set){int calls=0;return equipment.Plan(17,bound=>calls++==0?draw:bound-1,epicSet:set);}
            Check.Equal(Roll(0).Reward,Roll(31).Reward);
        }
        foreach(var (draw,pool) in new (uint,byte)[]{(599,3),(600,2),(100599,2),(100600,1),(101599,1),(101600,2),(201599,2),(201600,0)})
        {
            int calls=0;var boosted=equipment.Plan(17,bound=>calls++==0?draw:bound-1,true);
            Check.Equal(pool,boosted.Pool);Check.True(boosted.DoubleEpic);LocalWisdomRules.Validate(boosted);
            if(draw==101600)Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(boosted with {DoubleEpic=false}));
        }
        var materials=new LocalAwakeningMaterialDropCatalog(provider,items);materials.Prepare(definitions);
        var drops=new LocalDungeonDropCatalog(provider,items,equipment);drops.Prepare(definitions);
        foreach(var definition in definitions)
        {
            uint seed=77;var reward=equipment.Plan(seed);
            if(definition.Rooms.SelectMany(room=>room.Monsters).Single(m=>m.HellPhase==3).Code!=(reward.Pool==3?109010633U:109010632U))continue;
            var actual=definition with {WisdomReward=reward};var room=actual.Rooms.Single(room=>room.X==1);
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[LocalWisdomRules.Dungeon],actual)
                {RunId=Guid.NewGuid(),Room=room,Seed=seed,RewardLevel=100};
            int index=room.Monsters.Select((monster,index)=>(monster,index)).Single(row=>row.monster.HellPhase==3).index;
            var rolled=drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index)),room.Monsters[index]);
            foreach(byte difficulty in new byte[]{0,1})
            {
                var admitted=run with {Definition=actual with {Difficulty=difficulty}};
                ushort actor=checked((ushort)(LocalDungeonNavigation.ActorBase(admitted)+index));
                Check.True(materials.Roll(admitted,actor,room.Monsters[index]).SequenceEqual(materials.Roll(admitted,actor,room.Monsters[index])));
            }
            Check.True(!LocalAwakeningMaterialDropRules.Eligible(run,room.Monsters.Single(monster=>monster.HellPhase==8)));
            if(reward.Reward is {} item)Check.Equal(1,rolled.Count(candidate=>candidate==item));
            Check.True(rolled.SequenceEqual(drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index)),room.Monsters[index])));
        }
        return Task.CompletedTask;
    }
}
