using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class MedalDropTests
{
    internal const string Definition="[minimum level]\n1\n[usable job]\n`[all]`\n[/usable job]\n[attach type]\n`[trade]`\n[equipment type]\n`[flag]` 21\n[durability]\n0\n";
    internal static LocalItemTemplate Template=>LocalPvfItemTemplates.Parse(100380021,true,Definition,new('A',64));
    public static IEnumerable<(string,Func<Task>)> Cases()
    {yield return("Medal zero durability keeps ordinary acquisition wear and repair boundaries without relaxing other equipment",Rules);}
    private static Task Rules()
    {
        var template=Template;Check.True(LocalItemRules.ValidTemplate(template));
        Check.Equal((ushort)0,template.MaximumDurability);Check.Equal((ushort)32,template.WornSlot);
        var grant=LocalGiftBoxRules.Grant(template,1,DateTimeOffset.UtcNow);Check.Equal((ushort)0,grant.Attributes.Durability);
        Check.True(grant.Detail.IsDefaultOrEmpty);Check.True(grant.Attributes.QualitySeed>0);
        var c=new LocalCharacter(1,0,"MEDAL",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new('A',64));
        var account=new LocalAccountSnapshot("medal",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[c],c);
        var row=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,grant.Attributes,grant.Raw119,[]);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,1,1,0,[]){Items=[row]};
        LocalItemRules.Validate(row,assets);
        var wear=new LocalAssetMove(1,0,9,template.TemplateId,0,3,32,0,0,uint.MaxValue,0,0);
        var next=LocalAssetsRules.Plan(account,assets,wear).Next;
        var worn=LocalItemRules.All(next).Single();Check.Equal(row.InstanceId,worn.InstanceId);Check.Equal((ushort)32,worn.Slot);
        Check.Equal(row.Attributes,worn.Attributes);Check.Equal((ushort)0,worn.Attributes.Durability);
        Check.Throws<InvalidDataException>(()=>LocalItemRules.Validate(row with {Attributes=row.Attributes with {Durability=1}},assets));
        foreach(var changed in new[]{template with {WornSlot=14},template with {WornSlot=12,Kind=LocalItemKind.Weapon,WornSlotIsNative=false},template with {WornSlotIsNative=false}})
            Check.True(!LocalItemRules.ValidTemplate(changed));
        foreach(string kind in new[]{"coat","weapon","odd"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(1,true,Definition.Replace("[flag]",$"[{kind}]",StringComparison.Ordinal),new('A',64)));
        foreach(string value in new[]{"-1","65536","0 0"})
            Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(1,true,Definition.Replace("[durability]\n0","[durability]\n"+value,StringComparison.Ordinal),new('A',64)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Cost(new(template.TemplateId,template.ResourceHash,50,1,0,0.1f),0));
        return Task.CompletedTask;
    }
}
