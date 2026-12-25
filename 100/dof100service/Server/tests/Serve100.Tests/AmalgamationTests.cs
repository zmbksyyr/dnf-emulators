using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AmalgamationTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Amalgamation weapon fusion, residue reroll and separation preserve host and verify costs",()=>RoundTrip(true));
        yield return("Amalgamation equipment separation returns the original reinforced source and rejects mismatches",()=>RoundTrip(false));
        yield return("Ozma fusion keeps grade and Black Crow selection in both equipment formats",()=>RoundTrip(false,true));
    }

    private static readonly string Hash=new('A',64);
    private sealed class Catalog:ILocalEquipmentCraftCatalog
    {
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint id)=>id switch
        {
            101000860=>new(id,Hash,"[weapon]",12,100,106,4),
            100322713 or 100322826=>new(id,Hash,"[ring]",21,100,106,4),
            100300001=>new(id,Hash,"[amulet]",19,100,106,4),
            _=>null
        };
        public LocalEquipmentEnchantDefinition? FindEnchant(uint id)=>null;
        public LocalEquipmentTicketDefinition? FindEquipmentTicket(uint id)=>null;
        public void PrepareUse(uint target,uint material){}
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command){}
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition d,byte level,LocalEquipmentCraftMethod method)=>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition d,byte level)=>throw new NotSupportedException();
    }

    private static LocalItemAsset Gear(uint id,ushort slot,bool weapon,byte reinforcement)
    {
        var template=new LocalItemTemplate(id,weapon?LocalItemKind.Weapon:LocalItemKind.Equipment,9,64,
            weapon?(ushort)12:(ushort)21,1,50,100,ushort.MaxValue,Hash){WornSlotIsNative=true};
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,slot,new(345678,37),[..new byte[119]],[]);
        return LocalEquipmentCraftRules.WithAttributes(row,row.Attributes with {Reinforcement=reinforcement,Enchantment=781});
    }

    private static LocalItemAsset Stack(uint id,ushort slot,uint count)=>new(Guid.NewGuid(),
        new(id,LocalItemKind.Stackable,121,176,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash),
        count,0,slot,new(0,0),[..new byte[119]],[]);

    private static async Task RoundTrip(bool weapon,bool ozma=false)
    {
        var fixture=await QuestCinematicTests.Fixture.Create(weapon?"fusion-weapon":ozma?"fusion-ozma":"fusion-ring");
        var hero=fixture.Account.Selected!;
        var quests=hero.Gameplay.Quests;
        hero=hero with {Town=(ushort)(ozma?80:40),Area=(ushort)(ozma?0:3),Level=100,Gameplay=hero.Gameplay with
            {Quests=quests with {Cleared=quests.Cleared.SetItem((ushort)(ozma?12384:12312),1)}}};
        var account=fixture.Account with {Selected=hero,Characters=[hero]};
        var host=Gear(weapon?101000860u:100322713u,9,weapon,11);
        var source=weapon?Stack(10316033,121,1):Gear(100322826,10,false,7);
        if(ozma)
        {
            host=host with {Template=host.Template with {TemplateId=100300001,WornSlot=19},
                Attributes=host.Attributes with {ChangeAbility=5}};
            source=source with {Template=source.Template with {TemplateId=400300504,WornSlot=19},
                Raw119=source.Raw119.SetItem(114,3)};
        }
        var iolite=Stack(10312876,122,50);
        var soul=Stack(10309021,123,10);
        var petals=Stack(10316031,124,8);
        var before=LocalItemRules.WithItems(fixture.Assets,[host,source,iolite,soul,petals]);
        var catalog=new Catalog();
        var templates=new EquipmentCraftTests.Templates();
        LocalItemAsset Host()=>LocalItemRules.All(before).Single(x=>x.InstanceId==host.InstanceId);
        LocalEquipmentCraftPlan Plan(LocalAssetsSnapshot state,LocalEquipmentCraftCommand command,int seed=123)
            =>LocalEquipmentCraftRules.Plan(account,state,command,catalog,templates,0,seed);
        LocalEquipmentCraftResult Apply(LocalEquipmentCraftCommand command,int seed=123)
        {
            var plan=Plan(before,command,seed);
            Check.True(plan.Result.Succeeded);
            var touched=LocalEquipmentCraftRules.ValidateTransition(account,before,hero,plan.Assets,catalog,templates);
            Check.True(touched.Contains(host.InstanceId));
            hero=hero with {Revision=before.Revision+1};
            account=account with {Selected=hero,Characters=[hero]};
            before=plan.Assets with {Revision=hero.Revision};
            return plan.Result;
        }
        var fuse=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Fuse,0,host.Slot,host.Template.TemplateId,
            SourceSlot:source.Slot){FusionMaterial=source.Template.TemplateId};
        var split=new LocalEquipmentCraftCommand(3,LocalEquipmentCraftMethod.Separate,0,host.Slot,host.Template.TemplateId);
        var reroll=new LocalEquipmentCraftCommand(2,LocalEquipmentCraftMethod.Residue,0,host.Slot,0,SourceSlot:petals.Slot);
        Check.Throws<InvalidDataException>(()=>Plan(before,fuse with {FusionMaterial=1}));
        Check.Throws<InvalidDataException>(()=>Plan(before,split));
        var shortfall=LocalItemRules.WithItems(before,[host,source,iolite,soul with {Count=9},petals]);
        Check.Throws<InvalidDataException>(()=>Plan(shortfall,fuse));
        Check.Equal(50u,shortfall.Items.Single(x=>x.InstanceId==iolite.InstanceId).Count);
        Check.True(LocalItemRules.Same(source,shortfall.Items.Single(x=>x.InstanceId==source.InstanceId)));
        Apply(fuse);
        Check.Equal(source.Template.TemplateId,Host().Attributes.Amalgamation);
        Check.Equal(host.Attributes.Reinforcement,Host().Attributes.Reinforcement);
        Check.Equal(host.Attributes.Enchantment,Host().Attributes.Enchantment);
        Check.True(!before.Items.Any(x=>x.Template.TemplateId is 10312876 or 10309021||x.InstanceId==source.InstanceId));
        if(weapon)
        {
            ulong first=Host().Attributes.FusionGrades;
            Check.True(first!=0);
            Apply(reroll,999);
            Check.True(Host().Attributes.FusionGrades!=0&&Host().Attributes.FusionGrades!=first);
            Check.True(!before.Items.Any(x=>x.Template.TemplateId==10316031));
            Check.Throws<InvalidDataException>(()=>Plan(before,reroll));
        }
        else
        {
            Check.True(Host().Attributes.FusionSource!=null);
            var full=LocalItemRules.WithItems(before,before.Items.Concat(Enumerable.Range(10,55)
                .Select(i=>Gear(100322713,(ushort)i,false,0))));
            Check.Throws<InvalidDataException>(()=>Plan(full,split));
            Check.Throws<InvalidDataException>(()=>Plan(before,reroll));
            Check.Equal(8u,before.Items.Single(x=>x.Template.TemplateId==10316031).Count);
            if(ozma)
            {
                bool previous=NativeGameCodec.Enabled;
                try
                {
                    NativeGameCodec.Enabled=true;
                    var bag=LocalAssetsPackets.ItemRow(LocalAssetsModule.ItemView(Host()));
                    var worn=LocalEquipmentPackets.NativeActorRow(LocalAssetsModule.EquipmentView(Host() with {Location=3,Slot=19}));
                    Check.Equal((byte)3,bag[114]);
                    Check.Equal(4,bag[123]&4);
                    Check.Equal(source.Template.TemplateId,BitConverter.ToUInt32(bag,124));
                    Check.Equal(5u,BitConverter.ToUInt32(bag,144));
                    Check.Equal((byte)3,worn[62]);
                    Check.Equal(4,worn[81]&4);
                    Check.Equal(source.Template.TemplateId,BitConverter.ToUInt32(worn,82));
                    Check.Equal(5u,BitConverter.ToUInt32(worn,90));
                }
                finally{NativeGameCodec.Enabled=previous;}
            }
        }
        var result=Apply(split);
        Check.Equal(source.Template.TemplateId,result.MaterialId);
        var restored=before.Items.Single(x=>x.Slot==result.MaterialSlot&&x.Location==0);
        Check.Equal(source.Template.TemplateId,restored.Template.TemplateId);
        Check.Equal(1u,restored.Count);
        if(!weapon)
        {
            Check.Equal(source.Attributes,restored.Attributes);
            Check.True(source.Raw119.SequenceEqual(restored.Raw119));
            Check.True(source.Detail.SequenceEqual(restored.Detail));
        }
        Check.True(Host().Attributes is {Amalgamation:0,FusionGrades:0,FusionSource:null});
        Check.Equal(host.Attributes.ChangeAbility,Host().Attributes.ChangeAbility);
        Check.Equal(host.Attributes.Durability,Host().Attributes.Durability);
        Check.Throws<InvalidDataException>(()=>Plan(before,split));
    }
}
