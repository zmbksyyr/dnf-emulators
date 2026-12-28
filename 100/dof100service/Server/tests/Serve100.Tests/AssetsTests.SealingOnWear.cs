using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AssetsTests
{
    private const uint SealedEquipmentTemplate=0x11223345;
    public static IEnumerable<(string,Func<Task>)> SealingOnWearCases()
    {
        yield return("Assets sealed ordinary equipment unseals only when worn or removed from wear",SealedOrdinaryWear);
        yield return("Assets sealed title retains the bag seal until first wear",SealedTitleGrant);
        yield return("Assets timed wear restores missing core deadline and uses the pet projection clock",TimedWearProjection);
        yield return("Assets sealed avatar unseals on first wear and remains valid after reload validation",SealedSpecialWear);
        yield return("Assets sealed pet unseals on first wear and remains valid after reload validation",SealedPetWear);
        yield return("Assets sealed pet artifact unseals on first wear and remains valid after reload validation",SealedPetArtifactWear);
    }

    private static Task TimedWearProjection()
    {
        const int deadline=1800192559;
        var original=SealedOrdinary(0,9);
        var item=original with {Attributes=original.Attributes with {ExpiresAt=deadline}};
        var worn=LocalBindingOnWearRules.Position(item,0,3) with {Location=3,Slot=19};
        var bag=LocalBindingOnWearRules.Position(worn,3,0) with {Location=0,Slot=9};
        foreach(var row in new[]{item,worn,bag})
        {
            Check.Equal(deadline,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(LocalAssetsModule.ItemView(row).Raw119.AsSpan(56)));
            Check.Equal(0,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4)));
            Check.Equal((long?)deadline,row.Attributes.ExpiresAt);
        }
        Check.Equal((byte)0,bag.Attributes.Binding);Check.Equal((byte)0,bag.Raw119[13]);
        Check.Equal(deadline,System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(LocalAssetsModule.EquipmentView(worn).Raw119.AsSpan(56)));
        var existing=worn with {Raw119=worn.Raw119.SetItem(56,9)};
        Check.Equal((byte)9,LocalAssetsModule.ItemView(existing).Raw119[56]);
        Check.Equal((byte)0,LocalAssetsModule.ItemView(original).Raw119[56]);
        var pet=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet);
        var timed=pet with {Attributes=pet.Attributes with {ExpiresAt=deadline}};
        var now=DateTimeOffset.FromUnixTimeSeconds(deadline-3600);
        Check.Equal(3600,LocalSpecialAssetsModule.ItemView(timed,now).Pet!.RemainingSeconds);
        Check.Equal(1,LocalSpecialAssetsModule.ItemView(timed,now.AddSeconds(3599)).Pet!.RemainingSeconds);
        Check.Equal(0,LocalSpecialAssetsModule.ItemView(timed,now.AddSeconds(3600)).Pet!.RemainingSeconds);
        Check.Equal(-1,LocalSpecialAssetsModule.ItemView(pet,now).Pet!.RemainingSeconds);
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var actor=new LocalCharacterView(1,"Tester",0,100,0,0,new byte[LocalEntryPackets.StatsBytes],true);
            Check.Equal(deadline,BitConverter.ToInt32(LocalEquipmentPackets.NativeActorRow(LocalAssetsModule.EquipmentView(worn)),31));
            foreach(int remaining in new[]{3600,1,0,-1})
            {
                var source=remaining==-1?pet:timed;
                int end=remaining==-1?0:deadline;
                var view=LocalSpecialAssetsModule.ItemView(source with {Location=3,Slot=26},DateTimeOffset.FromUnixTimeSeconds(deadline-remaining));
                var update=LocalSpecialAssetsPackets.PetWorn(view);
                Check.Equal(Math.Max(remaining,0),BitConverter.ToInt32(update,3+22));
                Check.Equal(end,BitConverter.ToInt32(update,3+56));
                var detail=actor with {Pet=view.Pet,PetSkin=view.Pet! with {NativeSerial=456}};
                foreach(var (body,offset) in new[]{(LocalEntryPackets.Mode1(detail),131),(LocalEntryPackets.Mode3(detail),126)})
                {
                    Check.Equal((byte)2,body[offset-1]);
                    foreach(var (at,slot) in new[]{(offset,26),(offset+107,33)})
                    {
                        Check.Equal((byte)slot,body[at]);
                        Check.Equal(slot==26?view.Pet!.NativeSerial:456u,BitConverter.ToUInt32(body,at+5));
                        Check.Equal(Math.Max(remaining,0),BitConverter.ToInt32(body,at+30));
                        Check.Equal(end,BitConverter.ToInt32(body,at+35));
                    }
                }
            }
            Check.True(timed.Core153.All(b=>b==0));
        }
        finally{NativeGameCodec.Enabled=previous;}
        return Task.CompletedTask;
    }

    private static LocalItemTemplate SealedTemplate()=>new(SealedEquipmentTemplate,LocalItemKind.Equipment,9,64,19,1,45,1,1,new string('C',64))
        {WornSlotIsNative=true,InitialSealed=true,PvfGiftItem=true};

    private static LocalItemAsset SealedOrdinary(byte location,ushort slot,Guid? instance=null)
    {
        var raw=new byte[119];raw[13]=1;
        return new(instance??Guid.NewGuid(),SealedTemplate(),1,location,slot,
            new LocalItemAttributes(Quality,45,Binding:1),ImmutableArray.Create(raw),[]);
    }

    private static Task SealedTitleGrant()
    {
        var account=Account(null);
        var empty=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,0,[],null);
        LocalAssetsSnapshot Grant(ushort slot)=>LocalAssetMutations.PlanGrant(account,empty,
            LocalGiftBoxRules.Grant(SealedTemplate() with {WornSlot=slot},1,DateTimeOffset.UtcNow,Quality));
        // PlanGrant 产出待入库行；移动前与入库一样分配实例号。
        var title=Grant(13).Items.Single() with {InstanceId=Guid.NewGuid()};
        var assets=empty with {Items=[title]};
        Check.Equal((byte)1,title.Attributes.Binding);
        Check.Equal((byte)1,LocalAssetsModule.ItemView(title).Raw119[13]);
        var worn=LocalAssetsRules.Plan(account,assets,new LocalAssetMove(30,0,title.Slot,SealedEquipmentTemplate,1,3,13,0,0,uint.MaxValue,0,0)).Next;
        var equipped=worn.Items.Single();
        Check.Equal(title.InstanceId,equipped.InstanceId);
        Check.True(equipped is {Location:3,Slot:13,Attributes.Binding:0}&&equipped.Raw119[13]==0);
        Check.True(Grant(19).Items.Single() is {Attributes.Binding:0});
        return Task.CompletedTask;
    }

    private static Task SealedOrdinaryWear()
    {
        var account=Account(null);
        var item=SealedOrdinary(0,9);
        var assets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,0,[],null){Items=[item]};
        LocalAssetsRules.Validate(assets,account);
        var worn=LocalAssetsRules.Plan(account,assets,new LocalAssetMove(30,0,9,SealedEquipmentTemplate,1,3,19,0,0,uint.MaxValue,0,0)).Next;
        var equipped=worn.Items.Single();
        Check.Equal((byte)3,equipped.Location);Check.Equal((ushort)19,equipped.Slot);
        Check.Equal((byte)0,equipped.Attributes.Binding);Check.Equal((byte)0,equipped.Raw119[13]);
        Check.Equal((byte)0,LocalAssetsModule.ItemView(equipped).Binding);
        Check.True(LocalItemRules.SameQuantities(assets,worn),"first wear unseal must conserve the frozen quantity");
        // Full gameplay-plan validation (also used by the SQLite move commit)
        // must accept the sanctioned seal bit transition as the same instance.
        var wornAccount=account with {Selected=account.Selected! with {Revision=worn.Revision,Worn=worn.Worn}};
        LocalAssetsRules.ValidateGameplayPlan(wornAccount,assets,wornAccount.Selected!,worn);
        LocalAssetsRules.Validate(worn,account with {Selected=account.Selected! with {Revision=worn.Revision,Worn=worn.Worn}});

        // Moving between bag slots is not wearing: the seal remains.
        var bagMove=LocalAssetsRules.Plan(account,assets,new LocalAssetMove(31,0,9,SealedEquipmentTemplate,1,0,10,0,0,uint.MaxValue,0,0)).Next;
        var bag=bagMove.Items.Single();
        Check.Equal((byte)0,bag.Location);Check.Equal((ushort)10,bag.Slot);
        Check.Equal((byte)1,bag.Attributes.Binding);Check.Equal((byte)1,bag.Raw119[13]);

        // Legacy saves already worn while still marked sealed normalize when taken off.
        var legacyWorn=SealedOrdinary(3,19,item.InstanceId);
        var legacyAssets=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,account.Selected!.Id,0,[],null){Items=[legacyWorn]};
        LocalAssetsRules.Validate(legacyAssets,account);
        var removed=LocalAssetsRules.Plan(account,legacyAssets,new LocalAssetMove(32,3,19,SealedEquipmentTemplate,1,0,9,0,0,uint.MaxValue,0,0)).Next;
        var removedItem=removed.Items.Single();
        Check.Equal((byte)0,removedItem.Location);Check.Equal((byte)0,removedItem.Attributes.Binding);Check.Equal((byte)0,removedItem.Raw119[13]);
        return Task.CompletedTask;
    }

    private static Task SealedSpecialWear()
        =>SealedSpecialWear(LocalSpecialItemKind.Avatar);
    private static Task SealedPetWear()
        =>SealedSpecialWear(LocalSpecialItemKind.Pet);
    private static Task SealedPetArtifactWear()
        =>SealedSpecialWear(LocalSpecialItemKind.PetArtifact);
    private static Task SealedSpecialWear(LocalSpecialItemKind kind)
    {
        var account=Account(null);
        var source=SpecialAssetsTests.Asset(kind,0);
        var avatar=source with
        {
            Template=source.Template with {InitialSealed=true},
            Attributes=source.Attributes with {Binding=1},
            Core153=source.Core153.SetItem(13,(byte)1)
        };
        var character=account.Selected! with
        {
            Gameplay=account.Selected!.Gameplay with {SpecialAssets=new LocalSpecialAssetsState([avatar])}
        };
        account=account with {Selected=character,Characters=[character]};
        byte bagList=LocalSpecialAssetsRules.Bag(kind).List;
        var move=new LocalAssetMove(40,bagList,avatar.Slot,avatar.Template.TemplateId,1,3,avatar.Template.WornSlot,0,0,uint.MaxValue,0,0);
        var next=LocalSpecialMoveRules.Plan(account,character.Gameplay,move).Next;
        var worn=next.SpecialAssets.Items.Single();
        Check.Equal((byte)3,worn.Location);Check.Equal((ushort)avatar.Template.WornSlot,worn.Slot);
        Check.Equal((byte)0,worn.Attributes.Binding);Check.Equal((byte)0,worn.Core153[13]);
        LocalSpecialAssetsRules.Validate(next.SpecialAssets);

        var bagOnly=avatar;
        var bagProfile=character.Gameplay with {SpecialAssets=new LocalSpecialAssetsState([bagOnly])};
        var bagBag=LocalSpecialMoveRules.Plan(account,bagProfile,new LocalAssetMove(41,bagList,avatar.Slot,avatar.Template.TemplateId,1,bagList,checked((ushort)(avatar.Slot+1)),0,0,uint.MaxValue,0,0)).Next.SpecialAssets.Items.Single();
        Check.Equal((byte)1,bagBag.Attributes.Binding);Check.Equal((byte)1,bagBag.Core153[13]);
        return Task.CompletedTask;
    }
}
