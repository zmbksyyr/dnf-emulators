using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class MedalDropTests
{
    internal const string Definition="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[equipment type]\n`[flag]` 21\n[durability]\n0\n";
    internal static LocalItemTemplate Template=>LocalPvfItemTemplates.Parse(100380021,true,Definition,new('A',64));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Medal native38 grant capacity wear and repair preserve complete equipment boundaries",Rules);
        yield return("Guardian gems stack only in inventory38 slots56 through111 and never displace medals",GemPartition);
        yield return("Guardian gems migrate legacy quick and bag slots to inventory38 with native locks and UIDs",GemMigration);
        yield return("Medal schema25 preserves legacy instances receipts and auxiliary graph with atomic failure",Migration);
    }
    private static Task GemPartition()
    {
        const string text="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[stackable type]\n`[flag gem]` 0\n[stack limit]\n1000\n[packagable]\n0\n";
        var gem=LocalPvfGiftItemTemplates.Parse(90003,false,text,new('B',64));
        Check.Equal(gem,LocalPvfItemTemplates.ParseGm(90003,false,text,new('B',64)));
        Check.True(LocalMedalInventory.IsGem(gem));
        var c=new LocalCharacter(1,0,"GEM",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new('A',64));
        var account=new LocalAccountSnapshot("gem",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]);
        var grant=LocalGiftBoxRules.Grant(gem,1,DateTimeOffset.UtcNow);
        var both=LocalAssetsRules.PlanGrant(account,empty,LocalGiftBoxRules.Grant(Template,1,DateTimeOffset.UtcNow),grant);
        Check.True(both.Items.Any(x=>x.Location==38&&x.Slot==0&&x.Template==Template));
        var row=both.Items.Single(x=>x.Template==gem);
        Check.Equal(((byte)38,(ushort)56),(row.Location,row.Slot));
        var full=LocalAssetsRules.PlanGrant(account,both,grant with {Count=55999});
        Check.Equal(57,full.Items.Length);Check.True(full.Items.Any(x=>x.Location==38&&x.Slot==111&&x.Count==1000));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,full,grant));
        Check.True(!LocalItemRules.Position(row with {Slot=55},both)&&!LocalItemRules.Position(row with {Slot=112},both));
        var wire=Serve100.Host.LocalAssetsModule.MedalPacket(full);
        Check.Bytes([38,57,0],wire[..3]);Check.Equal((ushort)56,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(3+119)));
        Check.Equal(1000U,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(3+119+6)));
        Check.Bytes(Serve100.Host.LocalAssetsModule.BagPacket(empty),Serve100.Host.LocalAssetsModule.BagPacket(full));
        return Task.CompletedTask;
    }
    private static Task Rules()
    {
        var template=Template;Check.True(LocalItemRules.ValidTemplate(template));
        Check.Equal((ushort)0,template.MaximumDurability);Check.Equal((ushort)32,template.WornSlot);
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow);Check.Equal((ushort)0,grant.Attributes.Durability);
        Check.True(grant.Detail.IsDefaultOrEmpty);Check.True(grant.Attributes.QualitySeed>0);
        var c=new LocalCharacter(1,0,"MEDAL",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new('A',64));
        var account=new LocalAccountSnapshot("medal",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,38,0,grant.Attributes,grant.Raw119,[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[row]};
        LocalItemRules.Validate(row,assets);
        var wear=new LocalAssetMove(1,38,0,template.TemplateId,1,3,32,0,0,uint.MaxValue,0,0);
        var next=LocalAssetsRules.Plan(account,assets,wear).Next;
        var worn=LocalItemRules.All(next).Single();Check.Equal(row.InstanceId,worn.InstanceId);Check.Equal((ushort)32,worn.Slot);
        Check.Equal(row.Attributes,worn.Attributes);Check.Equal((ushort)0,worn.Attributes.Durability);
        var wornAccount=LocalAssetsRules.ProposedAccount(account,assets,next);
        var restored=LocalAssetsRules.Plan(wornAccount,next,new(2,38,0,0,1,3,32,template.TemplateId,0,uint.MaxValue,0,0)).Next.Items.Single();
        Check.Equal(row.InstanceId,restored.InstanceId);Check.Equal((byte)38,restored.Location);Check.Equal((ushort)0,restored.Slot);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.Plan(account,assets,new(3,38,0,template.TemplateId,1,0,9,0,0,uint.MaxValue,0,0)));
        var empty=assets with {Items=[]};
        var filled=LocalAssetsRules.PlanGrant(account,empty,Enumerable.Repeat(grant,56).ToArray());
        Check.Equal(56,filled.Items.Length);Check.True(filled.Items.All(item=>item.Location==38));
        Check.True(filled.Items.Select(item=>item.Slot).SequenceEqual(Enumerable.Range(0,56).Select(n=>(ushort)n)));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.PlanGrant(account,filled,grant));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(row with {Slot=56},assets));
        var wire=Serve100.Protocol.LocalMedalPackets.Inventory(filled.Items.Select(Serve100.Host.LocalAssetsModule.ItemView).ToArray());
        Check.Equal(3+56*119,wire.Length);Check.Bytes(new byte[]{38,56,0},wire[..3]);
        Check.Equal((ushort)55,System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(3+55*119)));
        Check.Bytes(new byte[]{38,0,0},Serve100.Host.LocalAssetsModule.MedalPacket(empty));
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(row with {Attributes=row.Attributes with {Durability=1}},assets));
        foreach(var changed in new[]{template with {WornSlot=14},template with {WornSlot=12,Kind=LocalItemKind.Weapon},template with {WornSlotIsNative=false}})
            Check.True(!LocalItemRules.ValidTemplate(changed));
        // Since schema26 a weapon may also have 0/0 durability. It is still not a medal.
        var weapon=LocalPvfItemTemplates.Parse(33900,true,Definition.Replace("[flag]","[weapon]",StringComparison.Ordinal),new('A',64));
        Check.True(LocalItemRules.ValidTemplate(weapon)&&weapon.MaximumDurability==0&&!weapon.WornSlotIsNative);
        Check.True(!LocalMedalInventory.Dedicated(weapon)&&!LocalItemRules.Position(row with {Template=weapon},assets));
        foreach(string kind in new[]{"coat","odd"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(1,true,Definition.Replace("[flag]",$"[{kind}]",StringComparison.Ordinal),new('A',64)));
        foreach(string value in new[]{"-1","65536","0 0"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(1,true,Definition.Replace("[durability]\n0","[durability]\n"+value,StringComparison.Ordinal),new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Cost(new(template.TemplateId,template.ResourceHash,50,1,0,0.1f),0));
        return Task.CompletedTask;
    }
}
