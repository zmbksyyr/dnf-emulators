using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task ActualBroadItems()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var resources=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(resources);items.PrepareGm(490701707);
        var catalog=items.Teleports;var teleport=catalog.Get(490701707);
        Check.True(teleport is not null,catalog.UnavailableReason??"Missing actual teleport definition");
        Check.Equal((byte)60,teleport!.Item.MinimumLevel);Check.Equal(10000U,teleport.CooldownMilliseconds);
        Check.True(teleport.Destinations.Contains(new LocalTownPoint(39,0,582,177,5)));
        var restoredItems=new LocalPvfItemTemplates(resources);restoredItems.Prepare([490701707]);
        Check.True(restoredItems.Teleports.Get(490701707) is {} restoredTeleport
            &&LocalItemRules.SameBoxSourceTemplate(teleport.Item,restoredTeleport.Item),"Owned item startup preparation must retain teleport eligibility");
        await using var h=await Harness.New("pvf-acquisition",new LocalGmPolicy(["local"]),resources:resources,specialResources:true,weight:1000000000);
        using var socket=await h.Connect();ushort sequence=110;bool hasFood=false,hasGem=false;
        foreach(var (id,count,special) in new (uint,uint,bool)[]{(490701707,111,false),(607,2,false),(3600,1,false),
            (10600191,2,false),(90000,2,false),(2050,2,false),(26001,1,false),(33900,1,false),(24,7,false),
            (106530427,1,true),(412580025,1,true),(53180,1,true),(100330962,1,true),(400960001,1,true),(39113,1,true)})
        {
            await Send(socket,$"//item {id} {count}",sequence);
            await h.Dispatched(sequence);
            Check.True(h.Sink.Traces.Any(t=>t.Opcode==176&&t.Payload?.Sequence==sequence&&t.Outcome=="LocalGmGranted"),
                $"GM {id}: "+string.Join(" | ",h.Sink.Traces.Where(t=>t.Opcode==176&&t.Payload?.Sequence==sequence).Select(t=>t.Outcome+": "+t.Detail)));
            foreach(ushort opcode in new ushort[]{13,14,53})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            hasFood|=id==24;
            if(hasFood)
            {var pets=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal((byte)7,pets.Body[0]);}
            await LocalEntryTests.ReadExpected(socket,0,13,sequence);
            // 守护珠放在勋章栏，持有后每次完整同步都在仓库列表后带上勋章列表。
            hasGem|=id==90000;
            if(hasGem)
            {var medals=await LocalEntryTests.ReadExpected(socket,0,13,sequence);Check.Equal(LocalMedalInventory.Location,medals.Body[0]);}
            if(special)foreach(ushort opcode in new ushort[]{13,13,105,14,14,14})await LocalEntryTests.ReadExpected(socket,0,opcode,sequence);
            var assets=h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            var account=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var ordinary=LocalItemRules.All(assets).Where(r=>r.Template.TemplateId==id).ToArray();
            var details=account.Selected!.Gameplay.SpecialAssets.Items.Where(r=>r.Template.TemplateId==id).ToArray();
            Check.Equal((ulong)count,ordinary.Aggregate(0UL,(sum,row)=>sum+row.Count)+(ulong)details.Length);
            Check.True(ordinary.All(row=>row.InstanceId!=Guid.Empty&&row.Raw119.Length==119));
            Check.True(details.All(row=>row.InstanceId!=Guid.Empty&&LocalSpecialAssetsRules.DetailIdentity(row)!=Guid.Empty));
            if(id==106530427)Check.True(details.Single().Attributes.ExpiresAt>DateTimeOffset.UtcNow.AddDays(299).ToUnixTimeSeconds());
            if(id==412580025)Check.Equal((byte)2,details.Single().Template.InitialAvatarSocketCount);
            if(id==39113)
            {
                long? expiry=details.Single().Attributes.ExpiresAt;
                Check.True(expiry>DateTimeOffset.UtcNow.AddDays(6).ToUnixTimeSeconds()&&expiry<=DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds());
            }
            sequence++;
        }
        await NoReply(socket);
        var savedAccount=h.Owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var restored=await h.Fixture.Store.ReadLocalEntryAsync(savedAccount.OwnerGuid,savedAccount.Epoch,default);
        Check.True(LocalItemRules.SameProfile(savedAccount.Selected!.Gameplay,restored.Selected!.Gameplay));
        var savedAssets=h.Owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(LocalItemRules.SameAssets(savedAssets,await h.Fixture.Store.ReadAssetsAsync(restored,default)));
    }
}
