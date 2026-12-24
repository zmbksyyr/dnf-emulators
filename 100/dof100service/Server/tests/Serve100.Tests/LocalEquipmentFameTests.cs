using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class LocalEquipmentFameTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment fame applies Siroco directional bonuses and both independent residue tiers",Fusion);
        yield return("Equipment fame counts only applied Black Crow rolls and matched Ozma parts",Options);
        yield return("Equipment fame unlocks second and third light properties at remodel six and seven",Light);
        yield return("Native dungeon Mode1 activates only earned light effects and keeps the full town roll and fusion",Battle);
        yield return("Equipment fame affects challenge admission, excludes bag gear and preserves explicit scores",Admission);
    }

    private static LocalItemAsset Row(ushort slot,uint id,uint material=0,ulong grades=0,uint applied=0,uint pending=0)
    {
        var template=new LocalItemTemplate(id,slot==12?LocalItemKind.Weapon:LocalItemKind.Equipment,9,64,slot,
            1,50,100,ushort.MaxValue,new('A',64)){WornSlotIsNative=true};
        return new(Guid.NewGuid(),template,1,3,slot,new(555,50){Amalgamation=material,FusionGrades=grades,
            ChangeAbility=applied,PendingChangeAbility=pending},[..new byte[119]],[]);
    }

    private static Task Fusion()
    {
        var weapon=Row(12,101000860,10316033,0x0302);
        var pants=Row(16,100100783,100100843);
        var ring=Row(21,100322713,100322826);
        var support=Row(22,100345240,100345352);
        Check.Equal(61,LocalEquipmentFame.Bonus([weapon]));
        Check.Equal(58,LocalEquipmentFame.Bonus([pants]));
        Check.Equal(174,LocalEquipmentFame.Bonus([pants,ring]));
        Check.Equal(348+61+39,LocalEquipmentFame.Bonus([weapon,pants,ring,support]));
        var mixed=Row(21,100322713,100322827);
        Check.Equal(232+61+39,LocalEquipmentFame.Bonus([weapon,pants,mixed,support]));
        Check.Equal(348+77+31,LocalEquipmentFame.Bonus([Row(12,101000860,10319954,0x070D),pants,ring,support]));
        Check.Equal(0,LocalEquipmentFame.Bonus([Row(12,101000860,10316033,0x0100),Row(16,100100783,100110796)]));
        Check.Equal(58,LocalEquipmentFame.Bonus([pants,pants]));
        return Task.CompletedTask;
    }

    private static Task Options()
    {
        Check.Equal(116,LocalEquipmentFame.Bonus([Row(19,100312943,400300504,3)]));
        Check.Equal(0,LocalEquipmentFame.Bonus([Row(19,100312943,400350506,3),Row(23,100390411,400350506,4)]));
        Check.Equal(0,LocalEquipmentFame.Bonus([Row(21,100322713,pending:4)]));
        Check.Equal(69+58,LocalEquipmentFame.Bonus([Row(21,100322713,100322826,applied:1,pending:4)]));
        Check.Equal(116,LocalEquipmentFame.Bonus([Row(12,101000860,applied:48)]));
        Check.Equal(98,LocalEquipmentFame.Bonus([Row(16,100140514,applied:23)]));
        Check.Equal(83,LocalEquipmentFame.Bonus([Row(16,100100910,applied:12)]));
        Check.Equal(116,LocalEquipmentFame.Bonus([Row(21,100323033,applied:25)]));
        Check.Equal(0,LocalEquipmentFame.Bonus([Row(21,100322713,applied:25),Row(22,100345559,applied:26),
            Row(12,404000086,applied:1)]));
        return Task.CompletedTask;
    }

    private static Task Light()
    {
        var light=Row(12,101001013,applied:0x030201);
        int Points(byte grade)=>LocalEquipmentFame.Bonus([LocalEquipmentCraftRules.WithAttributes(light,light.Attributes with {Reinforcement=grade})]);
        Check.Equal(54,Points(5));
        Check.Equal(66,Points(6));
        Check.Equal(76,Points(7));
        Check.Equal(91,LocalEquipmentFame.Bonus([Row(22,400340589,applied:0x010103)]));
        Check.Equal(71,LocalEquipmentFame.Bonus([Row(15,100150917,applied:0x010102)]));
        Check.Equal(0,LocalEquipmentFame.Bonus([Row(12,101000997,applied:0x030201),Row(21,100323058,applied:0x01020103),
            Row(15,100150917,applied:0x030001)]));
        return Task.CompletedTask;
    }

    private static async Task Battle()
    {
        var fixture=await QuestCinematicTests.Fixture.Create("light-combat");
        var ring=Row(21,100323058,100322826,applied:0x030201);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            foreach(var (grade,active) in new[]{(5,1u),(6,0x0201u),(7,0x030201u),(5,1u)})
            {
                var item=LocalEquipmentCraftRules.WithAttributes(ring,ring.Attributes with {Reinforcement=(byte)grade});
                var hero=fixture.Account.Selected! with {Level=100,Worn=[item]};
                var combat=LocalEntryPackets.Mode1(LocalEntryModule.CombatView(hero));
                const int row=131;
                Check.Equal((byte)1,combat[row-1]);
                Check.Equal((byte)21,combat[row]);
                Check.Equal((byte)grade,combat[row+9]);
                Check.Equal(100322826u,BitConverter.ToUInt32(combat,row+82));
                Check.Equal(active,BitConverter.ToUInt32(combat,row+90));
                Check.Equal(0x030201u,LocalEntryModule.View(hero).Worn.Single().ChangeAbility);
                Check.Equal(0x030201u,BitConverter.ToUInt32(LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(item)),144));
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }

    private static async Task Admission()
    {
        var f=await QuestCinematicTests.Fixture.Create("equipment-fame");
        var actor=f.Account.Selected!;
        var slots=new ushort[]{12,14,15,16,17,18,19,20,21,22};
        var gear=slots.Select((slot,i)=>
        {
            var item=Row(slot,slot==12?101000860u:8000u+slot);
            return LocalEquipmentCraftRules.WithAttributes(item,item.Attributes with {Reinforcement=(byte)(i<4?9:8)});
        }).ToArray();
        var baseActor=actor with {Level=100,Stats=new(actor.Stats.Values.Remove("fame")),Worn=[..gear]};
        Check.Equal(9860L,LocalFarmingDungeonRules.Fame(baseActor));
        Check.True(!LocalFarmingDungeonRules.ChallengeFameEligible(baseActor));
        var fused=gear[0] with {Attributes=gear[0].Attributes with {Amalgamation=10316033,FusionGrades=0x0101}};
        var upgraded=baseActor with {Worn=baseActor.Worn.SetItem(0,fused)};
        Check.Equal(9906L,LocalFarmingDungeonRules.Fame(upgraded));
        Check.True(LocalFarmingDungeonRules.ChallengeFameEligible(upgraded));
        Check.Equal(0,LocalEquipmentFame.Bonus([fused with {Location=0}]));
        Check.Equal(13284L,LocalFarmingDungeonRules.Fame(upgraded with {Stats=new(actor.Stats.Values.SetItem("fame",13284))}));
    }
}
