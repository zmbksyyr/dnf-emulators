using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static async Task Texture()
    {
        const uint plate=100090536,cloth=100050897,fabric=3137,soul=10099775,device=490709546;
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var templates=new LocalPvfItemTemplates(provider);
        var mythology=new LocalOculusBossEquipmentCatalog(provider,templates);mythology.Prepare();
        var commerce=new LocalCommerceCatalog(provider);bool previous=ResourcePins.Strict;
        try
        {
            ResourcePins.Strict=!string.Equals(effective.Settings["Resources:StrictContentPins"],"false",StringComparison.OrdinalIgnoreCase);
            commerce.Prepare();
        }
        finally{ResourcePins.Strict=previous;}
        var catalog=new LocalEquipmentCraftCatalog(provider,commerce,templates,mythology);
        var f=await QuestCinematicTests.Fixture.Create("armor-texture");
        var actor=f.Account.Selected!;var quests=actor.Gameplay.Quests;
        await f.Save(actor with {Level=100,Gameplay=actor.Gameplay with
            {Quests=quests with {Cleared=quests.Cleared.Add(5936,1).Add(5942,1).Add(6045,1)}}});
        await f.Position(54,1,460,499);
        commerce.RequireCraft(f.Account.Selected!,LocalEquipmentCraftMethod.TextureChange,610);
        var visible=f.Account.Selected!;
        var hidden=visible with {Gameplay=visible.Gameplay with {Quests=visible.Gameplay.Quests with
            {Cleared=visible.Gameplay.Quests.Cleared.Remove(5942)}}};
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(hidden,LocalEquipmentCraftMethod.TextureChange,610));
        Check.Throws<InvalidDataException>(()=>commerce.RequireCraft(f.Account.Selected!,LocalEquipmentCraftMethod.TextureChange,611));
        templates.Prepare([plate,soul]);templates.PrepareGm(fabric);templates.PrepareGm(device);
        var myth=mythology.WithMythology(templates.Get(plate)!);
        var options=new LocalMythologyState(myth.MythologyHash!,3,2,1,5);
        var raw=LocalMythologyRules.Raw(options).ToArray();raw[60]=2;raw.AsSpan(61,8).Fill(255);
        var source=new LocalItemAsset(Guid.NewGuid(),myth,1,0,25,new(393463027,60){Mythology=options},[..raw],[]);
        source=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=10,AmplificationType=3});
        var deadline=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(deadline.AsSpan(56),int.MaxValue);
        InsertCraftRows(f,source,new(Guid.NewGuid(),templates.GetGm(fabric)!,1000,0,125,new(0,0),[..new byte[119]],[]),
            new(Guid.NewGuid(),templates.GetGm(device)!,2,0,90,new(0,0,ExpiresAt:int.MaxValue),[..deadline],[]));
        f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var grant=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(templates.Get(soul)!,1000,new(0,0))],new(Gold:1000000));
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,grant,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var before=f.Assets;
        Check.Equal((ushort)373,Item(before,soul).Slot);
        var request=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.TextureChange,0,25,0)
            {TextureType=0,TextureDeviceId=uint.MaxValue};
        var executor=new LocalEquipmentCraftExecutor(f.Store,catalog,templates,new FoundationExecutor());
        async Task Convert(LocalEquipmentCraftCommand command)
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);
            using var prepared=effect.Prepared;
            Check.True(prepared is not null,(effect.Outcome as LocalEquipmentCraftOutcome)?.Reason??"Conversion did not prepare");
            var outcome=(LocalEquipmentCraftOutcome)prepared!.Success.Outcome!;
            Check.True(prepared.Commit() is null);f.Account=outcome.Account;
            await f.Reconnect(Guid.NewGuid());
        }
        await Convert(request);
        var after=f.Assets;
        var converted=Item(after,cloth);
        Check.Equal(before.Gold-500000,after.Gold);Check.Equal(920u,Item(after,fabric).Count);Check.Equal(999u,Item(after,soul).Count);
        Check.Equal(2u,Item(after,device).Count);Check.Equal(source.InstanceId,converted.InstanceId);Check.Equal(source.Slot,converted.Slot);
        Check.Equal(source.Attributes.QualitySeed,converted.Attributes.QualitySeed);
        Check.True(converted.Attributes is {Durability:28,Reinforcement:10,AmplificationType:3,Mythology:{First:2,Second:1,Third:5}});
        Check.Equal(converted.Template.MythologyHash,converted.Attributes.Mythology!.SourceHash);
        Check.True(source.Raw119.SequenceEqual(converted.Raw119));
        Check.Throws<InvalidDataException>(()=>catalog.PrepareTexture(cloth,0,uint.MaxValue));
        var reverse=request with {Sequence=2,TextureType=4,TextureDeviceId=device};
        catalog.PrepareTexture(cloth,4,device);
        foreach(var invalid in new[]{reverse with {TextureType=5},reverse with {TextureDeviceId=0},
            reverse with {TextureDeviceId=490709547},reverse with {List=3},reverse with {Slot=37}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.Plan(f.Account,after,invalid,catalog,templates,0));
        await Convert(reverse);
        Check.True(LocalItemRules.Same(source,Item(f.Assets,plate)));
        Check.Equal(1u,Item(f.Assets,device).Count);Check.Equal(after.Gold,f.Assets.Gold);
        Check.True(LocalItemRules.Same(Item(after,soul),Item(f.Assets,soul)) && LocalItemRules.Same(Item(after,fabric),Item(f.Assets,fabric)));
    }
}
