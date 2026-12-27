using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AutumnTitleUpgradeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Autumn title upgrade converts four unsealed titles in place and rejects stale or invalid input",Upgrade);
        yield return ("Autumn title upgrade reads native slots and reports the converted title to the result window",Wire);
    }
    private static Task Wire()
    {
        var command=LocalAutumnTitleUpgradePackets.Read(Convert.FromHexString("12009F8EDC174700"));
        Check.Equal((ushort)18,command.TitleSlot);
        Check.Equal(400330399u,command.TitleTemplate);
        Check.Equal((ushort)71,command.CubeSlot);
        Check.Bytes(Convert.FromHexString("0100A38EDC1700001200000000"),
            LocalAutumnTitleUpgradePackets.Accepted(LocalAutumnTitleUpgrade.ResultId(command.TitleTemplate),command.TitleSlot));
        Check.Bytes(Convert.FromHexString("001300"),LocalAutumnTitleUpgradePackets.Rejected());
        Check.Throws<ProtocolException>(()=>LocalAutumnTitleUpgradePackets.Read(new byte[6]));
        Check.Throws<ProtocolException>(()=>LocalAutumnTitleUpgradePackets.Read(new byte[9]));
        return Task.CompletedTask;
    }

    private sealed class Templates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id switch
        {
            490709593=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,
                LocalAutumnTitleUpgrade.CubeHash){PvfGiftItem=true,ResourceExpiration=int.MaxValue},
            >=400330397 and <=400330404=>new(id,LocalItemKind.Equipment,9,64,13,1,0,1,ushort.MaxValue,new string('A',64))
                {WornSlotIsNative=true,PvfGiftItem=id<=400330400,InitialSealed=id<=400330400},
            _=>null
        };
    }

    private static Task Upgrade()
    {
        var player=TownRouteCatalogTests.Character(100);
        player=player with {Gameplay=player.Gameplay with {Initialized=true,Progression=player.Gameplay.Progression with {Hp=100}}};
        var account=new LocalAccountSnapshot("autumn",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[player],player);
        var templates=new Templates();
        LocalItemAsset Item(uint id,ushort slot,uint count=1)
        {
            var grant=LocalGiftBoxRules.Grant(templates.Get(id)!,count,DateTimeOffset.UnixEpoch,12345);
            return LocalBindingOnWearRules.Unseal(new LocalItemAsset(Guid.NewGuid(),grant.Template,count,0,slot,
                grant.Attributes,grant.Raw119,[]));
        }
        var cube=Item(490709593,65,2);
        var other=Item(400330400,10);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,player.Id,player.Revision,[]){Gold=987};
        foreach(uint source in new uint[]{400330397,400330398,400330399,400330400})
        {
            var title=Item(source,9);
            title=LocalEquipmentCraftRules.WithAttributes(title,title.Attributes with {Enchantment=490017790,EnchantUpgradeCount=2});
            var before=assets with {Items=[cube,title,other]};
            var plan=LocalAutumnTitleUpgrade.Plan(account,before,65,9,templates);
            Check.Equal(source+4,plan.Title.Template.TemplateId);
            Check.True(LocalItemRules.Same(title with {Template=templates.Get(source+4)!},plan.Title));
            Check.True(plan.Assets.Items.Any(row=>LocalItemRules.Same(plan.Title,row)));
            Check.True(plan.Assets.Items.Any(row=>LocalItemRules.Same(other,row)));
            Check.True(plan.Assets.Items.Any(row=>LocalItemRules.Same(cube with {Count=1},row)));
            Check.True(plan.CubeSlot==65&&plan.Remaining==1&&plan.Assets.Receipts.Count==1&&plan.Assets.Gold==987);
            Check.True(LocalItemRules.SameAssets(plan.Assets,LocalAutumnTitleUpgrade.Plan(account,before,65,9,templates).Assets));
            Check.Throws<InvalidDataException>(()=>LocalAutumnTitleUpgrade.Plan(account,plan.Assets,65,9,templates));
        }
        var target=Item(400330399,9);
        var last=assets with {Items=[cube with {Count=1,Slot=3},target]};
        var final=LocalAutumnTitleUpgrade.Plan(account,last,3,9,templates);
        Check.True(final.Remaining==0&&final.Assets.Items.Single().Template.TemplateId==400330403);
        void Reject(LocalItemAsset device,LocalItemAsset title)
        {
            var before=assets with {Items=[device,title]};
            Check.Throws<InvalidDataException>(()=>LocalAutumnTitleUpgrade.Plan(account,before,device.Slot,title.Slot,templates));
            Check.True(before.Items[0]==device&&before.Items[1]==title&&before.Receipts.IsEmpty);
        }
        Reject(cube,target with {Attributes=target.Attributes with {Binding=1},Raw119=target.Raw119.SetItem(13,1)});
        Reject(cube,target with {Attributes=target.Attributes with {Locked=true}});
        Reject(cube,target with {Attributes=target.Attributes with {ExpiresAt=1}});
        Reject(cube,target with {Location=3,Slot=13});
        Reject(cube,target with {Location=2});
        Reject(cube,target with {Template=target.Template with {ResourceHash=new string('B',64)}});
        Reject(cube,Item(400330403,9));
        Reject(cube with {Attributes=cube.Attributes with {Locked=true}},target);
        Reject(cube with {Attributes=cube.Attributes with {ExpiresAt=1}},target);
        Reject(cube with {Template=cube.Template with {TemplateId=490709594}},target);
        Reject(cube with {Location=2},target);
        Check.Throws<InvalidDataException>(()=>LocalAutumnTitleUpgrade.Plan(account,last with
            {BagExpansion=0,Items=[cube,target with {Slot=64}]},65,64,templates));
        Check.Throws<LocalEntryLeaseException>(()=>LocalAutumnTitleUpgrade.Plan(account,last with {Epoch=2},3,9,templates));
        return Task.CompletedTask;
    }
}
