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
        yield return("Wisdom base rates use only the dungeon extension and preserve the product pool",WisdomBaseRates);
        yield return("Wisdom entry and pillar deaths share SQL rollback replay pickup and cold-load contracts",Transactions);
        yield return("Wisdom potion C44 actual 13 PVF editions solo admissions reset and cold state",Potion);
        yield return("Wisdom pursuit potions raise only their own dungeon encounters and keep separate entries",PursuitPotion);
        yield return("Wisdom native entry TCP missing stones notice funding admission and replay",AdmissionFeedbackTcp);
        yield return("Wisdom pillar releases its rewards only after ordinary monsters and every earlier phase over TCP",()=>NativeEntryOptionsTcp(false));
        yield return("Wisdom cleared TCP no-card result progresses once and all exit choices return",()=>FinishFeedbackTcp(false));
        yield return("Watcher of Crack clears on its real boss ignores the marker and retries for 27 stones over TCP",()=>FinishFeedbackTcp(true));
        yield return("Watcher of Crack shortage notice names the dungeon and unlimited passes stay in the bag",WatcherAdmission);
        yield return("Watcher of Crack End Guide TCP charges gauge stones and fatigue once and rechecks retry",EndGuideAdmissionTcp);
        yield return("Watcher of Crack End Guide TCP reserves one guest outside N29 and waits for both deaths in either order",EndGuideGuestTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual Wisdom prepares all native maps phases product epic mythology pools and fixed outcomes",Actual);
     yield return("Actual Wisdom ticket scope checks three entrances and an unconsumed unlimited pass",GuidanceTickets);
     yield return("Actual Watcher of Crack prepares four weighted mazes passes boss loot and level100 admission",ActualWatcher);}
    private static Task GuidanceTickets()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var materials=LocalDungeonCatalog.ReadGuidanceMaterials(provider);
        Check.Equal(new LocalWisdomPass(490022683,0),materials.Passes[0]);
        var template=new LocalItemTemplate(490022683,LocalItemKind.Stackable,121,176,ushort.MaxValue,999999,0,1,ushort.MaxValue,new('A',64));
        var slot=new LocalItemAsset(Guid.NewGuid(),template,1,0,121,new(0,0),new byte[119].ToImmutableArray(),[]);
        LocalAssetsSnapshot Bag(params LocalItemAsset[] rows)=>new(Guid.NewGuid(),1,1,1,[]){Items=[..rows]};
        var stone=slot with {InstanceId=Guid.NewGuid(),Template=template with {TemplateId=490705561},Count=27,Slot=122};
        var ticket=slot with {InstanceId=Guid.NewGuid(),Template=template with {TemplateId=490014522},Slot=123};
        Check.True(LocalWisdomRules.TryEntryDebits(Bag(ticket,slot,stone),18,materials.Passes,out var free,materials.Wisdom)&&free.IsEmpty);
        foreach(var attributes in new[]{slot.Attributes with {Locked=true},slot.Attributes with {ExpiresAt=1}})
        {
            Check.True(LocalWisdomRules.TryEntryDebits(Bag(slot with {Attributes=attributes},stone),18,materials.Passes,out var debit,materials.Wisdom));
            Check.Equal((stone.InstanceId,18u),(debit.Single().InstanceId,debit.Single().Count));
        }
        foreach(var stones in new[]{materials.Watcher,materials.EndGuide})
        {
            Check.True(!LocalWisdomRules.TryEntryDebits(Bag(stone,slot),27,[],out var denied,stones)&&denied.IsEmpty);
            Check.True(stones.Contains(490706031u)&&!stones.Contains(10314145u));
        }
        Check.True(materials.Wisdom.Contains(490706031u)&&!materials.Wisdom.Contains(10314145u));
        return Task.CompletedTask;
    }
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
    private static Task WisdomBaseRates()
    {
        const string field="[s9a1 base drop rates]\n";
        static string Info(uint dungeon,string extra="")=>
            $"[info]\n[dungeon index]\n{dungeon}\n[area]\n78 0\n[drop rate]\n20 50\n{extra}[/info]\n";
        string other=Info(100002511,field+"200000 900\n");
        LocalWisdomBaseRates Parse(string extra)=>LocalWisdomEquipmentCatalog.ParseWisdomRates(
            other+Info(LocalWisdomRules.Dungeon,extra),130000,700);
        // 原生 [drop rate] 和其他副本的扩展字段都不能覆盖智慧的服务端权重。
        Check.Equal(new LocalWisdomBaseRates(130000,700,"server",1000),Parse(""));
        Check.Equal(new LocalWisdomBaseRates(150000,800,"server",1000),
            LocalWisdomEquipmentCatalog.ParseWisdomRates(Info(LocalWisdomRules.Dungeon),150000,800));
        Check.Equal(new LocalWisdomBaseRates(160000,1100,"pvf",1000),Parse(field+"160000 1100\n"));
        Check.Equal(new LocalWisdomBaseRates(999000,0,"pvf",1000),Parse(field+"999000 0\n"));
        foreach(string invalid in new[]{"","130000","130000 700 1000","-1 700","130000 bad","999000 1","130000 700\n"+field+"130000 700"})
            Check.Throws<InvalidDataException>(()=>Parse(field+invalid+"\n"));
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
            id=>provider.ReadDungeonMapText(maps.Entries[id],1048576),id=>mobs.Entries.ContainsKey(id),equipment.Hash,LocalDungeonCatalog.ReadGuidanceMaterials(provider));
        Check.Equal(32,definitions.Length);Check.Equal(4,definitions.Select(d=>d.Rooms.Single(r=>r.X==1).MapId).Distinct().Count());
        foreach(var definition in definitions)
        {
            Check.Equal((uint)18,definition.EntryTicketCount);Check.True(definition.DisableClearReward);
            Check.Equal(1,definition.WisdomPasses.Count(pass=>pass.Item==490014522));
            Check.True(definition.WisdomStones.Contains(490022159U)&&definition.WisdomStones.Contains(LocalWisdomRules.Ticket)
                &&!definition.WisdomStones.Contains(10312873U));
            Check.Equal((ushort)8,definition.EntryFatigueCost);Check.Equal((ushort)0,definition.RoomFatigueCost);
            var actors=definition.Rooms.Single(room=>room.X==1).Monsters;
            Check.Equal(7,actors.Count(m=>m.HellPhase!=0));Check.Equal(1,actors.Count(m=>m.Type==3));
            Check.True(actors.Any(m=>m.HellPhase==8&&m.Code==109010702));
        }
        var baseline=new LocalWisdomBaseRates(130000,700,"server",1000);
        var counts=new int[4];
        for(uint draw=0;draw<LocalWisdomRules.Denominator;draw+=100)
            counts[LocalWisdomRules.Pool(draw,baseRates:baseline)]++;
        Check.Equal((8683,10,1300,7),(counts[0],counts[1],counts[2],counts[3]));
        foreach(var (draw,pool) in new (uint,byte)[]{(0,3),(699,3),(700,2),(130699,2),(130700,1),(131699,1),(131700,0),(999999,0)})
        {
            int calls=0;var plan=equipment.Plan(17,bound=>calls++==0?draw:bound-1);
            Check.Equal(baseline,plan.BaseRates);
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
                int calls=0;var chosen=equipment.Plan(17,bound=>calls++==0?700U:end==0?0U:bound-1,buff:new(5,set));
                Check.True(chosen.EpicSet==set&&members.Contains(chosen.Reward!.Template!.TemplateId));LocalWisdomRules.Validate(chosen);
            }
        }
        foreach(uint draw in new uint[]{0,130700,999999})
        {
            LocalWisdomReward Roll(int set){int calls=0;return equipment.Plan(17,bound=>calls++==0?draw:bound-1,buff:set==0?default:new(5,set));}
            Check.Equal(Roll(0).Reward,Roll(31).Reward);
        }
        // 防具、首饰、武器三个池合起来正好是全部史诗；本职业武器只出能用的。
        uint[] weapons=[..shared.EpicSetItems(4)],armor=[..shared.EpicSetItems(21)],accessories=[..shared.EpicSetItems(22)];
        Check.Equal((74,82,42),(weapons.Length,armor.Length,accessories.Length));
        Check.Equal(198,weapons.Concat(armor).Concat(accessories).Distinct().Count());
        LocalWisdomReward Buffed(LocalWisdomBuff buff,uint draw,Func<uint,uint> rest){int calls=0;return equipment.Plan(17,bound=>calls++==0?draw:rest(bound),buff:buff);}
        foreach(uint part in new uint[]{0,1,2,3,4})
        {
            uint Rest(uint bound)=>(uint)((bound-1UL)*part/4);
            Check.True(armor.Contains(Buffed(new(1),700,Rest).Reward!.Template!.TemplateId));
            Check.True(accessories.Contains(Buffed(new(2),700,Rest).Reward!.Template!.TemplateId));
            for(int job=0;job<16;job++)
            {
                var weapon=Buffed(new(3,job),700,Rest).Reward!.Template!;
                Check.True(weapons.Contains(weapon.TemplateId)&&(weapon.UsableJobs&1<<job)!=0,"job "+job);
            }
            // 额外史诗：第一件和材料不变，只多一件。
            var plain=Buffed(default,700,Rest);var twice=Buffed(new(4),700,Rest);
            Check.Equal(plain.Reward,twice.Reward);Check.True(twice.ExtraEpic is not null&&plain.NormalMaterials.SequenceEqual(twice.NormalMaterials));
            ushort phase=plain.PillarRewards?(ushort)8:(ushort)3;
            foreach(byte difficulty in new byte[]{0,1})
                Check.Equal(LocalWisdomRules.PhaseRewards(plain,difficulty,phase).Length+1,LocalWisdomRules.PhaseRewards(twice,difficulty,phase).Length);
            Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(twice with {ExtraEpic=null}));
            var restored=System.Text.Json.JsonSerializer.Deserialize<LocalWisdomReward>(System.Text.Json.JsonSerializer.Serialize(twice))!;
            Check.Equal(new LocalWisdomBuff(4),restored.Buff);Check.Equal(System.Text.Json.JsonSerializer.Serialize(twice),System.Text.Json.JsonSerializer.Serialize(restored));
        }
        // 没出史诗时增益不凭空给装备；神话增益只放宽神话区间，史诗区间宽度不变。
        foreach(byte kind in new byte[]{1,2,4})foreach(uint draw in new uint[]{0,130700,999999})
            Check.True(Buffed(new(kind),draw,bound=>bound-1) is {ExtraEpic:null} same&&same.Reward==Buffed(default,draw,bound=>bound-1).Reward);
        foreach(var (draw,pool) in new (uint,byte)[]{(741,3),(742,2),(130741,2),(130742,1),(131741,1),(131742,0)})
            Check.Equal(pool,Buffed(new(6,3),draw,bound=>bound-1).Pool);
        foreach(var (draw,pool) in new (uint,byte)[]{(699,3),(700,2),(130699,2),(130700,1),(131699,1),(131700,2),(261699,2),(261700,0)})
        {
            int calls=0;var boosted=equipment.Plan(17,bound=>calls++==0?draw:bound-1,true);
            Check.Equal(pool,boosted.Pool);Check.True(boosted.DoubleEpic);LocalWisdomRules.Validate(boosted);
            if(draw==131700)Check.Throws<InvalidDataException>(()=>LocalWisdomRules.Validate(boosted with {DoubleEpic=false}));
        }
        // 四项热更新给出最终概率，不能再叠加基础权重、倍率、增益或药剂。
        foreach(var (draw,pool) in new (uint,byte)[]{(9999,3),(10000,2),(209999,2),(210000,1),(229999,1),(230000,0)})
        {
            int calls=0;var hot=equipment.Plan(17,bound=>calls++==0?draw:bound-1,true,new(6,3),200,200,3,[20,1,2,77]);
            Check.Equal(pool,hot.Pool);LocalWisdomRules.Validate(hot);
        }
        var materials=new LocalAwakeningMaterialDropCatalog(provider,items);materials.Prepare(definitions);
        var drops=new LocalDungeonDropCatalog(provider,items,equipment);drops.Prepare(definitions);
        {
            // 真正掷一次掉落：额外的史诗必须和第一件一起落地。
            uint seed=1;while(equipment.Plan(seed,false,new LocalWisdomBuff(4)).ExtraEpic is null)seed++;
            var reward=equipment.Plan(seed,false,new LocalWisdomBuff(4));
            var chosen=definitions.First(d=>d.Rooms.SelectMany(r=>r.Monsters).Any(m=>m.HellPhase==3&&m.Code==109010632U)) with {WisdomReward=reward};
            var room=chosen.Rooms.Single(r=>r.X==1);int at=room.Monsters.ToList().FindIndex(m=>m.HellPhase==(reward.PillarRewards?8:3));
            var run=new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,182,[LocalWisdomRules.Dungeon],chosen)
                {RunId=Guid.NewGuid(),Room=room,Seed=seed,RewardLevel=100};
            var fallen=drops.Roll(run,checked((ushort)(LocalDungeonNavigation.ActorBase(run)+at)),room.Monsters[at]);
            Check.True(fallen.Contains(reward.Reward!)&&fallen.Contains(reward.ExtraEpic!));
            // 领主和柱子复验必须使用进图时冻结的倍率和四项概率，不能按默认值重算。
            foreach(double[]? rates in new double[]?[]{null,[100,0,0,0]})
            {
                var frozen=equipment.Plan(seed,false,default,100,100,3,rates);
                var adjusted=run with {Definition=chosen with {WisdomReward=frozen}};
                var loot=drops.Roll(adjusted,checked((ushort)(LocalDungeonNavigation.ActorBase(adjusted)+at)),room.Monsters[at]);
                Check.True(frozen.Pool==2&&loot.Contains(frozen.Reward!));
            }
        }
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
