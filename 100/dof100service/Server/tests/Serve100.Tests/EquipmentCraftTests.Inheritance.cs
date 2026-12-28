using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class EquipmentCraftTests
{
    internal static async Task Inheritance()
    {
        const uint donor=100090536,receiver=100050921,device=490709547;
        uint[] devices=[490709102,device,490014785,490016691,490017275,490017306,490017348,490017974,
            490018546,490018625,490019070,490019423,490019687,490019710,490019822,490020412,490020439,
            490021145,490021254,490021677,490022108,490023537];
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var catalog=new LocalEquipmentCraftCatalog(provider);
        catalog.Prepare(devices);
        foreach(uint id in devices)
            Check.True(catalog.FindEquipmentTicket(id) is {Kind:LocalEquipmentTicketKind.PortableInherit,
                MinimumStage:0,MaximumStage:30,MaximumEquipmentLevel:100});
        Check.Equal(100,catalog.FindEquipmentTicket(device)!.MinimumEquipmentLevel);
        var templates=new LocalPvfItemTemplates(provider);
        templates.Prepare([donor,receiver]);templates.PrepareGm(device);
        var mythology=new LocalOculusBossEquipmentCatalog(provider,templates);mythology.Prepare();
        var myth=mythology.WithMythology(templates.Get(donor)!);
        var options=new LocalMythologyState(myth.MythologyHash!,3,2,1,5);
        // Rebuild the observed plate-to-cloth pair in this test's private SQLite
        // database. Both sockets on the mythic coat are open and empty.
        var raw=LocalMythologyRules.Raw(options).ToArray();raw[60]=2;raw.AsSpan(61,8).Fill(255);
        var source=new LocalItemAsset(Guid.NewGuid(),myth,1,0,25,new(393463027,60){Mythology=options},[..raw],[]);
        source=LocalEquipmentCraftRules.WithAttributes(source,source.Attributes with {Reinforcement=10,AmplificationType=3});
        var target=new LocalItemAsset(Guid.NewGuid(),templates.Get(receiver)!,1,0,37,new(746261549,28),[..new byte[119]],[]);
        var stack=templates.GetGm(device)!;
        var deviceRaw=new byte[119];BinaryPrimitives.WriteInt32LittleEndian(deviceRaw.AsSpan(56),int.MaxValue);
        var material=new LocalItemAsset(Guid.NewGuid(),stack,3,0,90,new(0,0,ExpiresAt:int.MaxValue),[..deviceRaw],[]);
        var f=await QuestCinematicTests.Fixture.Create("portable-inheritance");
        InsertCraftRows(f,source,target,material);
        var before=f.Assets=await f.Store.ReadAssetsAsync(f.Account,default);
        var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Inherit,0,25,donor,SourceSlot:37)
            {InheritTargetId=receiver,InheritDeviceId=device};
        var executor=new LocalEquipmentCraftExecutor(f.Store,catalog,templates,new FoundationExecutor());
        var effect=await executor.ExecuteAsync(command,f.Context(),default);
        using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null,(effect.Outcome as LocalEquipmentCraftOutcome)?.Reason??"Inheritance did not prepare");
            var outcome=(LocalEquipmentCraftOutcome)prepared!.Success.Outcome!;
            Check.True(outcome.Result is {Succeeded:true,MaterialSlot:90,MaterialId:device,MaterialRemaining:2});
            Check.True(prepared.Commit() is null);f.Account=outcome.Account;
        }
        await f.Reconnect(Guid.NewGuid());
        var after=f.Assets;
        var clean=Item(after,donor);var upgraded=Item(after,receiver);
        await AssertTarget(source,clean);await AssertTarget(target,upgraded);
        Check.True(clean.Attributes is {Reinforcement:0,AmplificationType:0} && clean.Attributes.Mythology==options);
        Check.True(clean.Raw119.AsSpan(114,5).SequenceEqual(options.Bytes()) && clean.Raw119[60]==0);
        Check.True(upgraded.Attributes is {Reinforcement:10,AmplificationType:3,Mythology:null,
            BanTransportStone:true,InheritedTransportRestriction:true});
        Check.True(upgraded.Raw119[10]==10 && upgraded.Raw119[19]==3 && upgraded.Raw119.AsSpan(60,9).SequenceEqual(raw.AsSpan(60,9)));
        Check.True(LocalItemRules.Same(material with {Count=2},Item(after,device)));
        Check.Equal(before.Gold,after.Gold);
        LocalEquipmentCraftPlan Plan(LocalAssetsSnapshot assets,LocalEquipmentCraftCommand request)
            =>LocalEquipmentCraftRules.Plan(f.Account,assets,request,catalog,templates,0);
        Check.Throws<InvalidDataException>(()=>Plan(after,command));
        var reverse=command with {Sequence=2,Slot=37,TemplateId=receiver,SourceSlot=25,InheritTargetId=donor};
        foreach(var invalid in new[]{reverse with {SourceSlot=37},reverse with {InheritTargetId=receiver},
            reverse with {TemplateId=donor},reverse with {InheritDeviceId=490709102},reverse with {MaterialSlot=89}})
            Check.Throws<InvalidDataException>(()=>Plan(after,invalid));
        foreach(uint id in new[]{donor,receiver,device})
            Check.Throws<InvalidDataException>(()=>Plan(Replace(after,id,x=>x with {Attributes=x.Attributes with {Locked=true}}),reverse));
        var restored=Plan(after,reverse).Assets;
        Check.True(LocalItemRules.Same(target,Item(restored,receiver)));
        Check.True(!Item(restored,receiver).Attributes.BanTransportStone);
        Check.Equal(1U,Item(restored,device).Count);
        foreach(var forged in new[]{Replace(restored,device,_=>Item(after,device)),Replace(restored,donor,_=>Item(after,donor)),
            Replace(restored,receiver,_=>Item(after,receiver))})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentCraftRules.ValidateTransition(f.Account,after,f.Account.Selected!,forged,catalog,templates));

        const uint sword=101040585;
        templates.Prepare([sword]);catalog.Prepare([sword]);
        var blade=templates.Get(sword)!;
        var sourceBlade=new LocalItemAsset(Guid.NewGuid(),blade,1,0,25,new(123456,blade.MaximumDurability)
            {Reinforce11=3,Reinforce12=4},[..new byte[119]],[]);
        var to=sourceBlade with {InstanceId=Guid.NewGuid(),Slot=37,Attributes=sourceBlade.Attributes with {Reinforce11=1,Reinforce12=0}};
        var weapons=LocalItemRules.WithItems(after,[sourceBlade,to,Item(after,device)]);
        var moved=Plan(weapons,command with {TemplateId=sword,InheritTargetId=sword}).Assets;
        Check.True(LocalItemRules.All(moved).Single(row=>row.InstanceId==sourceBlade.InstanceId).Attributes is {Reinforce11:0,Reinforce12:0});
        Check.True(LocalItemRules.All(moved).Single(row=>row.InstanceId==to.InstanceId).Attributes is {Reinforce11:3,Reinforce12:4});
    }
    private static void InsertCraftRows(QuestCinematicTests.Fixture f,params LocalItemAsset[] rows)
    {
        using(var db=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=f.File,Pooling=false}.ToString()))
        {
            db.Open();
            foreach(var row in rows)
            {
                using var insert=db.CreateCommand();
                insert.CommandText="""
                    INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail)
                    VALUES($id,$uid,$template,$count,0,$slot,$attributes,$raw,x'')
                    """;
                insert.Parameters.AddWithValue("$id",f.Account.Selected!.Id);
                insert.Parameters.AddWithValue("$uid",row.InstanceId.ToString("N"));
                insert.Parameters.AddWithValue("$template",JsonSerializer.Serialize(row.Template));
                insert.Parameters.AddWithValue("$count",row.Count);
                insert.Parameters.AddWithValue("$slot",row.Slot);
                insert.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(row.Attributes));
                insert.Parameters.AddWithValue("$raw",row.Raw119.ToArray());
                Check.Equal(1,insert.ExecuteNonQuery());
            }
        }
    }
}
