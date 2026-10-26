using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Wisdom selected legacy probability intervals and attached native spawn bytes preserve ordinary grammar",Intervals);
        yield return("Wisdom entry and pillar deaths share SQL rollback replay pickup and cold-load contracts",Transactions);
        yield return("Wisdom pillar Time Guide Stone qualification survives rollback pickup cold load and refuses forged sources",()=>Transactions(true));
        yield return("Wisdom observed C16 field7 options preserve ordinary and unsupported request boundaries",NativeEntryFields);
        yield return("Wisdom legacy admission ordinary and GM TCP deaths C46 clear replay and connection barrier",NativeEntryOptionsTcp);
        yield return("Wisdom unavailable reward source rejects stale selector C16 without ticket fatigue or receipt changes",()=>NativeEntryOptionsTcp(true));
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Wisdom restores legacy draws materials PVF pools and qualified solo entry",Actual);}
    private static Task Intervals()
    {
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(599,3),(600,2),(100599,2),(100600,1),(101599,1),(101600,0),(999999,0)})
            Check.Equal(pool,LocalWisdomRules.Pool(draw));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Pool(1000000));
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(299999,3),(300000,2),(599999,2),(600000,1),(600999,1),(601000,0),(999999,0)})
            Check.Equal(pool,LocalWisdomRules.Pool(draw,true));
        Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Pool(1000000,true));
        var run=new LocalDungeonWireRun(100000151,0,1,0,1,0,100000222,7,[new(109010633,135,3){HellPhase=3}],402);
        byte[] start=LocalDungeonPackets.Start(run);
        // Patched wire spawn at19: phase3, source0, actor402, monster109010633,
        // level135, native category0, no override, attached1, team100, presence0.
        Check.Bytes(Convert.FromHexString("0300000000009201C95E7F06870000016400000000"),start.AsSpan(19,21).ToArray());
        var expected=new byte[36];Convert.FromHexString("97E1F5050000000001000100060000000C000000FFFFFFFF").CopyTo(expected,0);
        Check.Bytes(expected,LocalDungeonPackets.Info(run with {Wisdom=true,HellType=6}));
        Check.Bytes([0,0],LocalDungeonPackets.WisdomPreparedDrop(0));
        Check.Bytes([3,3],LocalDungeonPackets.WisdomPreparedDrop(3));
        Check.Bytes([6,6],LocalDungeonPackets.WisdomPreparedDrop(6));
        foreach(byte invalid in new byte[]{1,2,4,5,7,255})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.WisdomPreparedDrop(invalid));
        var entry=new EnterDungeonRequest(100000151,1,0,0,1,ushort.MaxValue,0,0,0,0,null);
        Check.True(LocalDungeonPackets.SupportedOptions(entry));
        Check.True(!LocalDungeonPackets.SupportedOptions(entry with {Dungeon=3}));
        Check.True(!LocalDungeonPackets.SupportedOptions(entry with {Field8=2}));
        return Task.CompletedTask;
    }
    private static Task NativeEntryFields()
    {
        foreach(string hex in new[]{"97E1F5050000000100FFFF00000000000000000000","97E1F5050100000100FFFF00000000000000000000"})
        foreach(bool native in new[]{false,true})
        {
            byte[] body=Convert.FromHexString(hex);if(native)body=body.Concat(new byte[4]).ToArray();
            var request=RequestParser.Enter(body);
            Check.Equal(100000151U,request.Dungeon);Check.Equal((byte)1,request.Field7);Check.Equal((byte)0,request.Field8);
            Check.Equal(ushort.MaxValue,request.Field9);Check.True(LocalDungeonPackets.SupportedOptions(request));
            Check.True(!LocalDungeonPackets.NormalOptions(request));
            foreach(var denied in new[]{request with {Dungeon=3},request with {Difficulty=2},request with {Field5=1},
                request with {Field7=2},request with {Field8=1},request with {Field8=2},request with {Field9=1},
                request with {Field11=1},request with {Field15=1},request with {Flag=1},request with {NativeExtension=1}})
                Check.True(!LocalDungeonPackets.SupportedOptions(denied));
            Check.True(LocalDungeonPackets.SupportedOptions(request with {Field7=0}));
            Check.True(LocalDungeonPackets.SupportedOptions(request with {Field7=0,Field8=1}));
            Check.True(!LocalDungeonPackets.SupportedOptions(request with {Field7=0,Difficulty=2}));
            Check.True(LocalDungeonPackets.SupportedOptions(request with {Dungeon=3,Field7=0}));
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
            Check.True(rolled.All(row=>row.Template?.TemplateId is not (10313459 or 10312874)&&row.Template?.Kind==LocalItemKind.Stackable));
            var pillar=room.Monsters.Select((monster,index)=>(monster,index)).Single(row=>row.monster.HellPhase==8);
            var finalRows=drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+pillar.index)),pillar.monster);
            if(reward.Reward is {} item)Check.Equal(1,finalRows.Count(candidate=>candidate==item));
            Check.True(finalRows.Where(row=>row.Template?.Kind==LocalItemKind.Stackable).All(row=>row.StackCount==1));
            Check.Equal(7,finalRows.Count(row=>row.Template?.TemplateId==10313459));
            Check.True(rolled.SequenceEqual(drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+index)),room.Monsters[index])));
        }
        // Same PVF pools, separate frozen test hash, default hash and legacy plans unchanged.
        var testing=new LocalWisdomEquipmentCatalog(provider,items,shared,true);testing.Prepare();
        Check.True(testing.Hash!=equipment.Hash);
        foreach(var (draw,pool) in new (uint,byte)[]{(299999,3),(300000,2),(599999,2),(600000,1),(600999,1),(601000,0)})
        {
            int calls=0;var plan=testing.Plan(17,bound=>calls++==0?draw:bound-1);
            Check.True(plan.PillarTest403030);Check.Equal(pool,plan.Pool);LocalWisdomRules.Validate(plan);
            Check.True(!LocalWisdomRules.Same(plan,plan with {PillarTest403030=false}));
            if(LocalWisdomRules.Pool(draw)!=pool)
                Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(plan with {PillarTest403030=false}));
        }
        var restored=new LocalWisdomEquipmentCatalog(provider,items,shared);restored.Prepare();
        Check.Equal(equipment.Hash,restored.Hash);Check.True(LocalWisdomRules.Same(equipment.Plan(77),restored.Plan(77)));
        Check.True(equipment.RewardsAvailable);
        Check.Throws<InvalidDataException>(()=>equipment.Plan(17,bound=>bound));
        var allMaterials=equipment.Plan(17,_=>0);
        Check.Equal((uint)1,allMaterials.NormalMaterials.Single(row=>row.Template!.TemplateId==LocalWisdomRules.Ticket).StackCount);
        Check.Equal((uint)3,allMaterials.AdventureMaterials.Single(row=>row.Template!.TemplateId==LocalWisdomRules.Ticket).StackCount);
        foreach(uint optional in new uint[]{10158124,10313659,10313633})
            Check.Equal((uint)1,allMaterials.NormalMaterials.Single(row=>row.Template!.TemplateId==optional).StackCount);
        Check.Equal(14,LocalWisdomRules.PhaseRewards(allMaterials,1,8).Length);
        Check.True(LocalWisdomRules.PhaseRewards(allMaterials,1,8).Where(row=>row.Template?.Kind==LocalItemKind.Stackable).All(row=>row.StackCount==1));
        Check.Equal(4,LocalWisdomRules.PhaseRewards(allMaterials,1,3).Length);
        var qualified=new LocalCharacter(1,0,"NATIVE",0,100,0,1,new(ImmutableDictionary<string,long>.Empty),78,0,0,0,0,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Quests=LocalQuestState.Empty with
                {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(12177,1)}}};
        var catalog=new LocalDungeonCatalog(provider,wisdomEquipment:equipment);
        Check.True(catalog.AvailableForCharacter(LocalWisdomRules.Gate,qualified).Contains(LocalWisdomRules.Dungeon));
        foreach(byte difficulty in new byte[]{0,1})
        {
            var admitted=catalog.GetForCharacter(LocalWisdomRules.Gate,LocalWisdomRules.Dungeon,qualified,0,[],difficulty,17);
            Check.True(admitted?.WisdomReward is not null);
            Check.Equal(difficulty,admitted!.Difficulty);Check.Equal((uint)18,admitted.EntryTicketCount);
            Check.Equal((ushort)8,admitted.EntryFatigueCost);
        }
        return Task.CompletedTask;
    }
}
