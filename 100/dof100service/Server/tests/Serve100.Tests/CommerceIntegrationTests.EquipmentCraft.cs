using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static IEnumerable<(string,Func<Task>)> EquipmentCraftCases()
    {
        yield return ("Equipment crafting C204 purifies the saved hidden value with a registered material, replay and reconnect",PurifyTcp);
        yield return ("Equipment crafting real TCP reinforce amplify ACK absolute projections replay and SQL rejection preserve the connection",EquipmentUpgradeTcp);
        yield return ("Equipment crafting C80 protection tickets preserve the item and debit once after SQL rollback and TCP replay",EquipmentProtectionTcp);
        yield return ("Equipment crafting real TCP forge and bead use their distinct projection order and retain complete native fields",EquipmentForgeBeadTcp);
        yield return ("Equipment crafting real TCP downgrade destruction returns and immediate replay preserve committed costs and identities",EquipmentFailureTcp);
        yield return ("Equipment crafting serial owner replay reuses one random draw and expires after a new click or owner retirement",EquipmentOwnerReplay);
        yield return ("Equipment crafting TCP upgrade delta clears exhausted material stacks and updates only the worn target",EquipmentUpgradeDeltaEdges);
    }
    private static LocalItemAsset CraftItem(LocalAssetsSnapshot assets,uint id)=>LocalItemRules.All(assets).Single(x=>x.Template.TemplateId==id);
    private static async Task<string> CraftSeed(string suffix,bool amplified=false,byte reinforcement=0,LocalAssetGrant[]? extra=null)
    {
        string folder=Path.Combine(Program.Work,"craft-tcp-"+suffix+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string database=Path.Combine(folder,"commerce.db");await Seed(database);
        Sql(database,"UPDATE local_entry_characters SET gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        var store=new SqliteStateStore(database);LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with {Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();account=select.Proposed;}
        var templates=new EquipmentCraftTests.Templates();var before=await store.ReadAssetsAsync(account,default);
        var grants=new[]{new LocalAssetGrant(templates.Get(EquipmentCraftTests.Weapon)!,1,new(123456,45)),
            new LocalAssetGrant(templates.Get(EquipmentCraftTests.Armor)!,1,new(987654,50)),
            new LocalAssetGrant(templates.Get(EquipmentCraftTests.Material)!,20,new(0,0)),
            new LocalAssetGrant(templates.Get(EquipmentCraftTests.Bead)!,3,new(0,0))};
        var next=LocalAssetMutations.PlanChange(account,before,[],grants.Concat(extra??[]).ToImmutableArray(),new(Gold:9500));LocalAssetsSnapshot saved;
        using(var write=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default))
        {write.Commit();account=write.ProposedAccount;saved=write.ProposedAssets;}
        using(var exit=await store.PrepareSaveAsync(account,account with {Selected=null,OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        if(amplified || reinforcement!=0)
        {
            // Independent, offline synthetic fixture data models an already infected/upgraded saved item.
            var original=CraftItem(saved,EquipmentCraftTests.Weapon);
            var changed=LocalEquipmentCraftRules.WithAttributes(original,original.Attributes with
                {AmplificationType=amplified?(byte)1:(byte)0,AmplificationValue=amplified?(ushort)12:(ushort)0,Reinforcement=reinforcement});
            using var db=Open(database);using var sql=db.CreateCommand();
            sql.CommandText="UPDATE local_weapon_assets SET attributes_json=$attributes,raw119=$raw WHERE template_id=$id; UPDATE local_entry_characters SET revision=revision+1";
            sql.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(changed.Attributes));sql.Parameters.AddWithValue("$raw",changed.Raw119.ToArray());
            sql.Parameters.AddWithValue("$id",(long)EquipmentCraftTests.Weapon);Check.Equal(2,sql.ExecuteNonQuery());
        }
        return folder;
    }
    private static byte[] UpgradeRequest(LocalAssetsSnapshot assets,byte method,short? material=null)
    {
        var target=CraftItem(assets,EquipmentCraftTests.Weapon);
        return new PacketWriter().U8(method).U8(target.Location).U16(target.Slot).U32(target.Template.TemplateId)
            .U16(unchecked((ushort)(material??checked((short)CraftItem(assets,EquipmentCraftTests.Material).Slot))))
            .U16(65535).U32(0).U16(1).U16(65535).Bytes();
    }
    private static byte[] UpgradeAck(byte method,ushort material,uint remaining,byte previous,byte result,byte level,ushort slot,LocalItemAsset? reward=null)
    {
        var w=new PacketWriter().U8(1).U8(method).U16(material).U32(remaining).U16(65535).U8(0)
            .U8(previous).U8(result).U8(level).U8(0).U16(slot).U16(65535);
        if(result==3)
        {w.U8(reward is null?(byte)0:(byte)1);if(reward is not null)w.U16(reward.Slot).U32(reward.Template.TemplateId).U32(reward.Count);}
        return w.U16(65535).U32(0).U8(0).U8(0).Bytes();
    }
    private static byte[] CraftBagRow(byte[] body,uint id)
    {
        Check.Equal((byte)0,body[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3));Check.Equal(5+119*count,body.Length);
        return Enumerable.Range(0,count).Select(i=>body.AsSpan(5+119*i,119).ToArray()).Single(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==id);
    }
    private static async Task<byte[]> CraftProjection(Socket socket,ushort sequence)
    {
        var bag=(await Expected(socket,0,13,sequence)).Body;
        var worn=(await Expected(socket,0,14,sequence)).Body;Check.Equal((byte)3,worn[0]);
        Check.Equal(3+119*(LocalItemRules.OrdinaryWearSlots.Length+1),worn.Length);await Expected(socket,0,2,sequence);return bag;
    }
    private static byte[] CraftDeltaRow(byte[] body,uint id)
    {
        Check.Equal((byte)0,body[0]);int count=BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1));Check.Equal(3+119*count,body.Length);
        return Enumerable.Range(0,count).Select(i=>body.AsSpan(3+119*i,119).ToArray()).Single(row=>BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(2))==id);
    }
    // 没到全服门槛的强化、增幅、锻造也要给本人发一条 0/86。
    private static async Task CraftOwnNotice(Socket socket,uint item,byte level)
    {
        var body=(await Expected(socket,0,86,0)).Body;
        Check.Equal((byte)1,body[1]);Check.Equal(item,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(4)));
        Check.Equal(level,body[body[0]==14?9:8]);
    }
    private static async Task<byte[]> CraftUpgradeProjection(Socket socket,ushort sequence)=>(await Expected(socket,0,14,sequence)).Body;
    internal static async Task MagicSealTicketTcp()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(pvf);
        var craft=new LocalEquipmentCraftCatalog(pvf);
        const uint sword=101010374,ticket=2682152;
        items.Prepare([sword]);
        items.PrepareGm(ticket);
        var weapon=items.Get(sword)!;
        string folder=await CraftSeed("unsealed-ticket",extra:[
            new(weapon,1,new(123456,checked((ushort)(weapon.MaximumDurability-1)))),
            LocalGiftBoxRules.Grant(items.GetGm(ticket)!,1,DateTimeOffset.UtcNow,123456)]);
        Sql(Path.Combine(folder,"commerce.db"),"UPDATE local_entry_characters SET level=27,revision=revision+1");
        TcpServer? ownerServer=null,observerServer=null;
        using var announcements=new LocalGmOperatorService(folder,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
            items,route:s=>ownerServer?.GameRoute(s)??observerServer?.GameRoute(s),craft:craft);
        await using var fixture=await Fixture.Create(folder,items:items,craft:craft,announcements:announcements);
        var observerFolder=await CraftSeed("craft-observer");
        var visitorStore=new SqliteStateStore(Path.Combine(observerFolder,"commerce.db"));
        LocalAccountSnapshot visitor;
        using(var login=await visitorStore.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();visitor=login.Proposed;}
        using(var list=await visitorStore.PrepareSaveAsync(visitor,visitor with {Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();visitor=list.Proposed;}
        using(var create=await visitorStore.PrepareCreateAsync(visitor,"VISITOR",new Characters().Get(0)!,1,default))
        {create.Commit();visitor=create.Proposed;}
        using(var exit=await visitorStore.PrepareSaveAsync(visitor,visitor with {OwnerGuid=Guid.Empty,Phase=LocalEntryPhase.Exited},true,default))exit.Commit();
        Sql(Path.Combine(observerFolder,"commerce.db"),"UPDATE local_entry_characters SET town=38,area=1,gameplay_json=json_set(gameplay_json,'$.Initialized',json('true'),'$.Progression.Hp',100,'$.Progression.Mp',80),revision=revision+1");
        await using var observer=await Fixture.Create(observerFolder,announcements:announcements);
        ownerServer=fixture.Server;observerServer=observer.Server;
        using var peer=await observer.Open();await Enter(peer,index:1);
        Task<LocalAssetsSnapshot> Read()=>fixture.Store.ReadAssetsAsync(fixture.Account,default);
        byte[] upgraded;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);
            var before=await Read();
            var target=CraftItem(before,sword);
            Check.Equal((ushort)44,target.Attributes.Durability);
            ushort slot=CraftItem(before,ticket).Slot;
            await Send(socket,393,new PacketWriter().U16(target.Slot).U16(65535).Bytes(),1880);
            var unsealed=CraftDeltaRow(await CraftUpgradeProjection(socket,1880),sword);
            Check.Bytes([1],(await Expected(socket,1,393,1880)).Body);
            var opened=await Read();
            Check.Equal(before.Gold-150,opened.Gold);
            Check.True(unsealed[0x47]>0);
            var seal=CraftItem(opened,sword).Attributes.MagicSeal!;
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            var name=System.Text.Encoding.GetEncoding(936).GetBytes("密制短太刀 [灵心：B]");
            var request=new PacketWriter().U8(0).U8(0).U16(target.Slot).U32(sword).U16(slot).U16(65535)
                .Block(name).U16(65535).U16(65535).Bytes();
            await Send(socket,80,request,1881);
            var ack=UpgradeAck(0,slot,0,0,0,12,target.Slot);ack[10]=1;
            Check.Bytes(ack,(await Expected(socket,1,80,1881)).Body);
            var delta=await CraftUpgradeProjection(socket,1881);
            upgraded=CraftDeltaRow(delta,sword);
            ushort actor=fixture.Account.Selected!.Id;
            Check.True(observer.Account.Selected!.Id!=actor);
            var builder=new PacketWriter().U8(1).U8(1).U16(actor).U32(sword).U8(12).U8(unsealed[0x47]);
            for(int i=0;i<unsealed[0x47];i++)builder.U8(unsealed[0x48+i]).U8(unsealed[0x4b+i]).U8(unsealed[0x4e+i]);
            var notice=builder.U8(unsealed[0x51]).U8(255).U8(0).U32(0).Bytes();
            Check.Bytes(notice,(await Expected(socket,0,86,0)).Body);
            Check.Equal((byte)0,(await Expected(peer,0,2,0)).Body[0]);
            Check.Bytes(notice,(await Expected(peer,0,86,0)).Body);
            Check.Bytes(new PacketWriter().U16(actor).Bytes(),(await Expected(peer,0,6,0)).Body);
            unsealed[10]=12;
            Check.Bytes(unsealed,upgraded);
            var saved=await Read();
            Check.Equal(opened.Gold,saved.Gold);
            Check.Equal(target.InstanceId,CraftItem(saved,sword).InstanceId);
            Check.Equal(seal,CraftItem(saved,sword).Attributes.MagicSeal);
            Check.True(LocalItemRules.All(saved).All(x=>x.Template.TemplateId!=ticket));
            await Send(socket,80,request,1881);
            Check.Bytes(ack,(await Expected(socket,1,80,1881)).Body);
            Check.Bytes(delta,await CraftUpgradeProjection(socket,1881));
            await CashCartBarrier(socket,1882);await CashCartBarrier(peer,1882);
            Check.True(LocalItemRules.SameAssets(saved,await Read()));
        }
        using var reconnect=await fixture.Open();
        Check.Bytes(upgraded,CraftBagRow((await Enter(reconnect)).Body,sword));
    }
    internal static async Task EquipmentConsumableTcp()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var craft=new LocalEquipmentCraftCatalog(pvf);craft.Prepare([]);
        var items=new LocalPvfItemTemplates(pvf);
        const uint sword=401040091,device=490705643,ticket=490705642,furnace=490706424,forgeTicket=490016538;
        const uint amplified=101040585,amplifier=490705646,amplifyTicket=490705645,amplify12=8237;
        LocalAssetGrant Grant(uint id,uint count=1)
        {
            items.PrepareGm(id);
            return LocalGiftBoxRules.Grant(items.GetGm(id)!,count,DateTimeOffset.UtcNow,123456);
        }
        var red=Grant(amplified);
        red=red with {Attributes=red.Attributes with {InitialAmplification=true,AmplificationType=2,AmplificationValue=12},
            Raw119=red.Raw119.SetItem(19,(byte)2).SetItem(20,(byte)12)};
        string folder=await CraftSeed("consumables",extra:[Grant(sword),Grant(furnace),Grant(forgeTicket),Grant(device,2),Grant(ticket),
            red,Grant(amplifier),Grant(amplifyTicket),Grant(amplify12)]);
        TcpServer? server=null;
        using var announcements=new LocalGmOperatorService(folder,new(["local"]),NullLogger<LocalGmOperatorService>.Instance,
            items,route:s=>server?.GameRoute(s),craft:craft);
        await using var fixture=await Fixture.Create(folder,items:items,craft:craft,announcements:announcements);
        server=fixture.Server;
        using var socket=await fixture.Open();await Enter(socket);
        Task<LocalAssetsSnapshot> Read()=>fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var before=await Read();var target=CraftItem(before,sword);
        Check.Equal((ushort)11,target.Slot);Check.Equal((ushort)6,CraftItem(before,device).Slot);
        Check.True(craft.FindEquipment(sword) is null && craft.FindEquipmentTicket(device) is null);
        byte[] Use(ushort slot,byte method=0)=>new PacketWriter().U8(method).U8(0).U16(target.Slot).U32(sword)
            .U16(slot).U16(65535).U32(10).Raw(Convert.FromHexString("D1B5C1B7D3C3B9E2BDA3")).U16(65535).U16(65535).Bytes();
        byte[] Forge(uint id,byte mode=0)=>new PacketWriter().U8(0).U16(target.Slot).U32(sword)
            .U16(CraftItem(before,id).Slot).U32(0).U8(mode).Bytes();
        await Send(socket,80,Use(6,1),1870);Check.Bytes([0,19,0],(await Expected(socket,1,80,1870)).Body);
        await Send(socket,430,Forge(furnace,2),1871);Check.Bytes([0,19,0],(await Expected(socket,1,430,1871)).Body);
        await Send(socket,430,Forge(forgeTicket,1),1882);Check.Bytes([0,19,0],(await Expected(socket,1,430,1882)).Body);
        await Send(socket,80,Use(CraftItem(before,forgeTicket).Slot,1),1883);Check.Bytes([0,19,0],(await Expected(socket,1,80,1883)).Body);
        Check.True(LocalItemRules.SameAssets(before,await Read()));
        string db=Path.Combine(folder,"commerce.db");
        Sql(db,"CREATE TRIGGER refuse_device BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'device rollback'); END");
        await Send(socket,80,Use(6),1872);Check.Bytes([0,19,0],(await Expected(socket,1,80,1872)).Body);
        Sql(db,"DROP TRIGGER refuse_device");Check.True(LocalItemRules.SameAssets(before,await Read()));
        for(int attempt=0;attempt<2;attempt++)
        {
            await Send(socket,80,Use(6),1873);
            Check.Bytes(UpgradeAck(0,6,1,0,0,1,target.Slot),(await Expected(socket,1,80,1873)).Body);
            var delta=await CraftUpgradeProjection(socket,1873);
            Check.Equal((byte)1,CraftDeltaRow(delta,sword)[10]);Check.Equal(1U,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(delta,device).AsSpan(6)));
            if(attempt==0)await CraftOwnNotice(socket,sword,1);
        }
        var first=await Read();Check.Equal(before.Revision+1,first.Revision);Check.Equal(1u,CraftItem(first,device).Count);
        ushort slot=CraftItem(before,ticket).Slot;
        await Send(socket,80,Use(slot),1874);var expected=UpgradeAck(0,slot,0,1,0,10,target.Slot);expected[10]=1;
        Check.Bytes(expected,(await Expected(socket,1,80,1874)).Body);
        Check.Equal((byte)10,CraftDeltaRow(await CraftUpgradeProjection(socket,1874),sword)[10]);
        await CraftOwnNotice(socket,sword,10);
        foreach(var (id,old,level,seq) in new (uint,byte,byte,ushort)[]{(furnace,0,1,1875),(forgeTicket,1,8,1876)})
        {
            await Send(socket,430,Forge(id,id==furnace?(byte)1:(byte)0),seq);
            var ack=new PacketWriter().U8(1).U16(CraftItem(before,id).Slot).U32(0).U8(old).U8(0).U8(level).U8(0).U16(target.Slot).Bytes();
            Check.Bytes(ack,(await Expected(socket,1,430,seq)).Body);
            var changed=CraftDeltaRow(await CraftUpgradeProjection(socket,seq),sword);
            Check.Equal(level,changed[87]);Check.Equal((byte)10,changed[10]);
            if(level==8)
                Check.Bytes(new PacketWriter().U8(14).U8(1).U16(fixture.Account.Selected!.Id).U32(sword)
                    .U8(10).U8(8).U8(0).U32(0).Bytes(),(await Expected(socket,0,86,0)).Body);
            else await CraftOwnNotice(socket,sword,level);
        }
        var redTarget=CraftItem(before,amplified);
        foreach(var (id,old,level,seq) in new (uint,byte,byte,ushort)[]{(amplifier,0,1,1877),(amplifyTicket,1,7,1878)})
        {
            ushort source=CraftItem(before,id).Slot;
            var request=new PacketWriter().U8(1).U8(0).U16(redTarget.Slot).U32(amplified).U16(source).U16(65535).U32(0).U16(65535).U16(65535).Bytes();
            await Send(socket,80,request,seq);
            var ack=UpgradeAck(1,source,0,old,0,level,redTarget.Slot);if(id==amplifyTicket)ack[10]=1;
            Check.Bytes(ack,(await Expected(socket,1,80,seq)).Body);
            var changed=CraftDeltaRow(await CraftUpgradeProjection(socket,seq),amplified);
            Check.Equal(level,changed[10]);Check.Equal((byte)2,changed[19]);Check.Equal((byte)12,changed[20]);
            await CraftOwnNotice(socket,amplified,level);
        }
        var saved=await Read();Check.Equal(before.Gold,saved.Gold);
        Check.Equal(target.InstanceId,CraftItem(saved,sword).InstanceId);
        Check.Equal((byte)8,CraftItem(saved,sword).Attributes.Forge);
        Check.Equal((byte)10,CraftItem(saved,sword).Attributes.Reinforcement);
        Check.Equal((byte)7,CraftItem(saved,amplified).Attributes.Reinforcement);
        Check.True(LocalItemRules.All(saved).All(x=>x.Template.TemplateId is not (ticket or furnace or forgeTicket or amplifier or amplifyTicket)));
        await CashCartBarrier(socket,1879);

        // +12 crosses the actual amplification threshold. The item is resolved by the client, not named by the request.
        ushort source12=CraftItem(saved,amplify12).Slot;
        var redRequest=new PacketWriter().U8(1).U8(0).U16(redTarget.Slot).U32(amplified).U16(source12)
            .U16(65535).Block("untrusted name"u8.ToArray()).U16(65535).U16(65535).Bytes();
        await Send(socket,80,redRequest,1893);
        var redAck=UpgradeAck(1,source12,0,7,0,12,redTarget.Slot);redAck[10]=1;
        Check.Bytes(redAck,(await Expected(socket,1,80,1893)).Body);
        Check.Equal((byte)12,CraftDeltaRow(await CraftUpgradeProjection(socket,1893),amplified)[10]);
        Check.Bytes(new PacketWriter().U8(1).U8(1).U16(fixture.Account.Selected!.Id).U32(amplified)
            .U8(12).U8(0).U8(1).U32(0).Bytes(),(await Expected(socket,0,86,0)).Body);
        // Failed attempts use the pre-attempt item even if the transaction removed the equipment.
        var plus12=await Read();
        var failed=new LocalEquipmentCraftOutcome(fixture.Account,saved,
            new(false,12,0,3,-1,0,3242),Apply:true){BeforeAssets=plus12};
        var attempt13=new LocalEquipmentCraftCommand(1894,LocalEquipmentCraftMethod.Amplify,0,redTarget.Slot,amplified);
        await announcements.BroadcastEquipmentUpgradeAsync(attempt13,failed,default);
        Check.Bytes(new PacketWriter().U8(1).U8(0).U16(fixture.Account.Selected!.Id).U32(amplified)
            .U8(12).U8(0).U8(1).U32(0).Bytes(),(await Expected(socket,0,86,0)).Body);
        await CashCartBarrier(socket,1895);

        // C80 sends either method 2 or method 0 with a forging item. Echo the wire
        // method even after the last item is consumed and the client repeats C80.
        foreach(byte method in new byte[]{0,2})
        {
            string forgeFolder=await CraftSeed("forge80-"+method,extra:[Grant(sword),Grant(furnace),Grant(forgeTicket)]);
            await using var forgeFixture=await Fixture.Create(forgeFolder,items:items,craft:craft);
            using var forgeSocket=await forgeFixture.Open();await Enter(forgeSocket);
            var initial=await forgeFixture.Store.ReadAssetsAsync(forgeFixture.Account,default);
            Check.Equal(target.Slot,CraftItem(initial,sword).Slot);
            foreach(var (id,old,level,seq) in new (uint,byte,byte,ushort)[]{(furnace,0,1,1884),(forgeTicket,1,8,1885)})
            {
                var source=CraftItem(initial,id).Slot;
                var request=Use(source,method);
                for(int attempt=0;attempt<2;attempt++)
                {
                    await Send(forgeSocket,80,request,seq);
                    Check.Bytes(UpgradeAck(method,source,0,old,0,level,target.Slot),(await Expected(forgeSocket,1,80,seq)).Body);
                    var changed=CraftDeltaRow(await CraftUpgradeProjection(forgeSocket,seq),sword);
                    Check.Equal(level,changed[87]);Check.Equal((byte)0,changed[10]);
                }
            }
            var forged=await forgeFixture.Store.ReadAssetsAsync(forgeFixture.Account,default);
            Check.Equal(initial.Revision+2,forged.Revision);Check.Equal(initial.Gold,forged.Gold);
            Check.Equal((byte)8,CraftItem(forged,sword).Attributes.Forge);
            Check.True(LocalItemRules.All(forged).All(x=>x.Template.TemplateId is not (furnace or forgeTicket)));
        }

        // A timed +11 diamond ticket in the quick bar can fail its roll. Either outcome
        // consumes exactly one ticket, without charging gold or starting an NPC attempt.
        const uint diamond=490708604;
        string timed=await CraftSeed("diamond",extra:[Grant(sword),Grant(490708083,6),Grant(diamond)]);
        await using var other=await Fixture.Create(timed,items:items,craft:craft);
        using var client=await other.Open();await Enter(client);
        var inventory=await other.Store.ReadAssetsAsync(other.Account,default);
        Check.Equal((ushort)11,CraftItem(inventory,sword).Slot);
        Check.Equal((ushort)5,CraftItem(inventory,diamond).Slot);
        Check.True(CraftItem(inventory,diamond).Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        craft.PrepareUse(sword,diamond);
        var click=new LocalEquipmentCraftCommand(1890,LocalEquipmentCraftMethod.Reinforce,0,11,sword,5);
        var win=LocalEquipmentCraftRules.Plan(other.Account,inventory,click,craft,items,89999);
        var loss=LocalEquipmentCraftRules.Plan(other.Account,inventory,click,craft,items,90000);
        Check.Equal((byte)11,win.Result.NewLevel);Check.Equal((byte)0,loss.Result.NewLevel);
        Check.True(win.Result.Succeeded && !loss.Result.Succeeded);
        Check.True(LocalBattlePassGameplayEvents.Events(other.Account,inventory,other.Account.Selected!,win.Assets).IsEmpty);
        var body=Use(5);
        await Send(client,80,body,1890);
        var answer=(await Expected(client,1,80,1890)).Body;
        Check.Equal(27,answer.Length);Check.True(answer[12] is 0 or 1);
        var rolled=answer[12]==0?win:loss;
        var ticketAck=UpgradeAck(0,5,0,0,rolled.Result.ResultCode,rolled.Result.NewLevel,11);
        ticketAck[10]=1;Check.Bytes(ticketAck,answer);
        var update=await CraftUpgradeProjection(client,1890);
        Check.Equal((ushort)5,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(update,uint.MaxValue)));
        await Send(client,80,body,1890);
        Check.Bytes(answer,(await Expected(client,1,80,1890)).Body);
        Check.Bytes(update,await CraftUpgradeProjection(client,1890));
        var final=await other.Store.ReadAssetsAsync(other.Account,default);
        Check.Equal(inventory.Revision+1,final.Revision);Check.Equal(inventory.Gold,final.Gold);
        Check.Equal(rolled.Result.NewLevel,CraftItem(final,sword).Attributes.Reinforcement);
        Check.True(LocalItemRules.All(final).All(x=>x.Template.TemplateId!=diamond));
        Check.Equal(6U,CraftItem(final,490708083).Count);
    }
    internal static async Task EquipmentBookTcp()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var craft=new LocalEquipmentCraftCatalog(pvf);craft.Prepare([]);
        var items=new LocalPvfItemTemplates(pvf);
        const uint book=490709503,low=27098,eligible=101040585;
        LocalAssetGrant Grant(uint id)
        {
            items.PrepareGm(id);
            return LocalGiftBoxRules.Grant(items.GetGm(id)!,1,DateTimeOffset.UtcNow,123456);
        }
        var sword=Grant(low);
        sword=sword with {Attributes=sword.Attributes with {Reinforcement=31},Raw119=sword.Raw119.SetItem(10,31)};
        var red=Grant(eligible);
        red=red with {Attributes=red.Attributes with {InitialAmplification=true,AmplificationType=2,AmplificationValue=12},
            Raw119=red.Raw119.SetItem(19,(byte)2).SetItem(20,(byte)12)};
        string folder=await CraftSeed("amplification-book",extra:[sword,red,Grant(book)]);
        await using var fixture=await Fixture.Create(folder,items:items,craft:craft);
        Task<LocalAssetsSnapshot> ReadSaved()=>fixture.Store.ReadAssetsAsync(fixture.Account,default);
        LocalItemAsset applied;
        using(var socket=await fixture.Open())
        {
            await Enter(socket);var before=await ReadSaved();
            var source=CraftItem(before,book);var target=CraftItem(before,eligible);
            byte[] Use(uint id,uint bookId)=>new PacketWriter().U8(2).U16(CraftItem(before,id).Slot).U32(id)
                .U16(source.Slot).U32(bookId).U8(3).Block(Convert.FromHexString(id==low
                    ?"CEDED3B0BDA3202D20B0ACC0D7C5B5":"B0B5BADACAA5D5BDD6AECBDDBBD8203A20B9E2BDA3")).Bytes();
            await Send(socket,205,Use(low,book),1880);
            Check.Bytes([0,17,0],(await Expected(socket,1,205,1880)).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("该增幅书要求装备至少55级，当前装备为50级，未消耗增幅书。"),
                (await Expected(socket,0,488,1880)).Body);
            Check.True(LocalItemRules.SameAssets(before,await ReadSaved()));
            await Send(socket,205,Use(eligible,8238),1881);
            Check.Bytes([0,17,0],(await Expected(socket,1,205,1881)).Body);
            Check.True(LocalItemRules.SameAssets(before,await ReadSaved()));

            byte[] request=Use(eligible,book);
            await Send(socket,205,request,1882);
            var ack=(await Expected(socket,1,205,1882)).Body;
            Check.Equal(14,ack.Length);byte level=ack[13];Check.True(level is >=9 and <=12);
            Check.Bytes(new PacketWriter().U8(1).U8(2).U16(source.Slot).U32(0).U16(target.Slot).U8(3).U16(12).U8(level).Bytes(),ack);
            var delta=await CraftUpgradeProjection(socket,1882);var row=CraftDeltaRow(delta,eligible);
            Check.Equal(level,row[10]);Check.Equal((byte)3,row[19]);
            Check.Equal((ushort)12,BinaryPrimitives.ReadUInt16LittleEndian(row.AsSpan(20)));
            Check.Equal(source.Slot,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(delta,uint.MaxValue)));
            var saved=await ReadSaved();applied=CraftItem(saved,eligible);
            Check.Equal(before.Revision+1,saved.Revision);Check.Equal(before.Gold,saved.Gold);
            Check.Equal(target.InstanceId,applied.InstanceId);Check.Equal(level,applied.Attributes.Reinforcement);
            Check.Equal((byte)3,applied.Attributes.AmplificationType);Check.Equal((ushort)12,applied.Attributes.AmplificationValue);
            Check.True(LocalItemRules.Same(CraftItem(before,low),CraftItem(saved,low)));
            Check.True(LocalItemRules.All(saved).All(x=>x.Template.TemplateId!=book));
            await Send(socket,205,request,1882);
            Check.Bytes(ack,(await Expected(socket,1,205,1882)).Body);Check.Bytes(delta,await CraftUpgradeProjection(socket,1882));
            Check.True(LocalItemRules.SameAssets(saved,await ReadSaved()));await CashCartBarrier(socket,1883);
        }
        using var reconnect=await fixture.Open();var bag=(await Enter(reconnect)).Body;
        Check.Equal(applied.Attributes.Reinforcement,CraftBagRow(bag,eligible)[10]);
        Check.Equal((byte)3,CraftBagRow(bag,eligible)[19]);
        var restored=await ReadSaved();Check.True(LocalItemRules.Same(applied,CraftItem(restored,eligible)));
        Check.Equal((byte)31,CraftItem(restored,low).Attributes.Reinforcement);
        Check.True(LocalItemRules.All(restored).All(x=>x.Template.TemplateId!=book));
    }
    private static async Task EquipmentUpgradeTcp()
    {
        foreach(byte method in new byte[]{0,1})
        {
            string folder=await CraftSeed("upgrade-"+method,amplified:method==1);string database=Path.Combine(folder,"commerce.db");
            var catalog=new EquipmentCraftTests.Catalog(38);catalog.Cost=catalog.Cost with {FailureWeight=0};
            await using var fixture=await Fixture.Create(folder,items:new EquipmentCraftTests.Templates(),craft:catalog);
            using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var target=CraftItem(before,EquipmentCraftTests.Weapon);var material=CraftItem(before,EquipmentCraftTests.Material);byte[] request=UpgradeRequest(before,method);
            if(method==0)
            {
                foreach(ushort op in new ushort[]{80,430,272,1734,205})
                {
                    await Send(socket,op,[],op);
                    Check.Bytes([0,op==205?(byte)17:(byte)2,0],(await Expected(socket,1,op,op)).Body);
                }
                Check.Equal(0,catalog.QuoteCalls);
                Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                Sql(database,"CREATE TRIGGER reject_craft_tcp BEFORE UPDATE OF attributes_json ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'craft TCP rollback'); END");
                await Send(socket,80,request,1800);Check.Bytes([0,19,0],(await Expected(socket,1,80,1800)).Body);
                Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                Sql(database,"DROP TRIGGER reject_craft_tcp");
            }
            await Send(socket,80,request,1801);byte[] ack=(await Expected(socket,1,80,1801)).Body;
            Check.Bytes(UpgradeAck(method,material.Slot,18,0,0,1,target.Slot),ack);
            byte[] bag=await CraftUpgradeProjection(socket,1801);Check.Equal(9900U,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(bag,0).AsSpan(6)));
            Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1))); // Wallet, material, selected weapon; no unrelated shoes.
            byte[] row=CraftDeltaRow(bag,EquipmentCraftTests.Weapon);Check.Equal((byte)1,row[10]);Check.Equal((byte)(method==1?1:0),row[19]);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(target.InstanceId,CraftItem(saved,EquipmentCraftTests.Weapon).InstanceId);
            int quotes=catalog.QuoteCalls;long revision=saved.Revision;
            await Send(socket,80,request,1801);Check.Bytes(ack,(await Expected(socket,1,80,1801)).Body);Check.Bytes(bag,await CraftUpgradeProjection(socket,1801));
            Check.Equal(quotes,catalog.QuoteCalls);Check.Equal(revision,fixture.Account.Selected!.Revision);
            await Send(socket,80,request[..^1],1802);Check.Bytes([0,19,0],(await Expected(socket,1,80,1802)).Body);
            await Send(socket,80,UpgradeRequest(saved,method,checked((short)CraftItem(saved,EquipmentCraftTests.Bead).Slot)),1803);
            Check.Bytes([0,19,0],(await Expected(socket,1,80,1803)).Body);await CashCartBarrier(socket,1804);
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            await Send(socket,80,UpgradeRequest(saved,method),1805);
            Check.Bytes(UpgradeAck(method,material.Slot,16,1,0,2,target.Slot),(await Expected(socket,1,80,1805)).Body);
            var second=await CraftUpgradeProjection(socket,1805);Check.Equal((byte)2,CraftDeltaRow(second,EquipmentCraftTests.Weapon)[10]);
            var twice=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(target.InstanceId,CraftItem(twice,EquipmentCraftTests.Weapon).InstanceId);
            Check.Equal((byte)0,CraftItem(twice,EquipmentCraftTests.Armor).Attributes.Reinforcement);
            Check.Equal(9800L,twice.Gold);await CashCartBarrier(socket,1806);
        }
    }
    private static async Task EquipmentForgeBeadTcp()
    {
        string folder=await CraftSeed("forge-bead");var catalog=new EquipmentCraftTests.Catalog(38);catalog.Cost=catalog.Cost with {FailureWeight=0};
        await using var fixture=await Fixture.Create(folder,items:new EquipmentCraftTests.Templates(),craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var target=CraftItem(before,EquipmentCraftTests.Weapon);var material=CraftItem(before,EquipmentCraftTests.Material);var bead=CraftItem(before,EquipmentCraftTests.Bead);
        byte[] forge=new PacketWriter().U8(0).U16(target.Slot).U32(target.Template.TemplateId).U16(material.Slot).U32(0).U8(0).Bytes();
        await Send(socket,430,forge,1810);byte[] forgeAck=(await Expected(socket,1,430,1810)).Body;
        Check.Bytes(new PacketWriter().U8(1).U16(material.Slot).U32(18).U8(0).U8(0).U8(1).U8(0).U16(target.Slot).Bytes(),forgeAck);
        var forgeBag=await CraftProjection(socket,1810);Check.Equal((byte)1,CraftBagRow(forgeBag,EquipmentCraftTests.Weapon)[87]);int quotes=catalog.QuoteCalls;
        await Send(socket,430,forge,1810);Check.Bytes(forgeAck,(await Expected(socket,1,430,1810)).Body);Check.Bytes(forgeBag,await CraftProjection(socket,1810));Check.Equal(quotes,catalog.QuoteCalls);
        byte[] enchant=new PacketWriter().U8(0).U16(bead.Slot).U8(0).U16(target.Slot).I32(0).Bytes();
        await Send(socket,272,enchant,1811);byte[] bag=await CraftProjection(socket,1811);
        Check.Bytes(new PacketWriter().U8(1).U8(0).U16(target.Slot).Bytes(),(await Expected(socket,1,272,1811)).Body);
        var row=CraftBagRow(bag,EquipmentCraftTests.Weapon);Check.Equal(EquipmentCraftTests.Card,BinaryPrimitives.ReadUInt32LittleEndian(row.AsSpan(14)));
        Check.Equal((byte)0,row[18]);Check.Equal((byte)1,row[87]);Check.Equal(2U,BinaryPrimitives.ReadUInt32LittleEndian(CraftBagRow(bag,EquipmentCraftTests.Bead).AsSpan(6)));
        Check.Equal(9900U,BinaryPrimitives.ReadUInt32LittleEndian(CraftBagRow(bag,0).AsSpan(6)));var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        await Send(socket,272,enchant,1811);Check.Bytes(bag,await CraftProjection(socket,1811));await Expected(socket,1,272,1811);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await Send(socket,272,enchant[..^1],1812);Check.Bytes([0,19,0],(await Expected(socket,1,272,1812)).Body);
        await Send(socket,272,new PacketWriter().U8(0).U16(bead.Slot).U8(0).U16(target.Slot).I32(1).Bytes(),1813);
        Check.Bytes([0,19,0],(await Expected(socket,1,272,1813)).Body);await CashCartBarrier(socket,1814);
        Check.Equal(target.InstanceId,CraftItem(await fixture.Store.ReadAssetsAsync(fixture.Account,default),EquipmentCraftTests.Weapon).InstanceId);
    }
    private static async Task EquipmentFailureTcp()
    {
        string folder=await CraftSeed("penalties",reinforcement:3);var catalog=new EquipmentCraftTests.Catalog(38);
        catalog.Cost=catalog.Cost with {FailureWeight=100000,PenaltyType=2,PenaltyLoss=2};
        await using var fixture=await Fixture.Create(folder,items:new EquipmentCraftTests.Templates(),craft:catalog);
        using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var target=CraftItem(before,EquipmentCraftTests.Weapon);var material=CraftItem(before,EquipmentCraftTests.Material);byte[] request=UpgradeRequest(before,0);
        await Send(socket,80,request,1820);Check.Bytes(UpgradeAck(0,material.Slot,18,3,2,1,target.Slot),(await Expected(socket,1,80,1820)).Body);
        Check.Equal((byte)1,CraftDeltaRow(await CraftUpgradeProjection(socket,1820),EquipmentCraftTests.Weapon)[10]);
        catalog.Cost=catalog.Cost with {PenaltyType=3,DestroyRewards=ImmutableDictionary<uint,uint>.Empty.Add(EquipmentCraftTests.Reward,7)};
        await Send(socket,80,request,1821);var ack=await Expected(socket,1,80,1821);var bag=await CraftUpgradeProjection(socket,1821);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var reward=CraftItem(saved,EquipmentCraftTests.Reward);
        Check.Bytes(UpgradeAck(0,material.Slot,16,1,3,0,target.Slot,reward),ack.Body);
        Check.True(LocalItemRules.All(saved).All(x=>x.InstanceId!=target.InstanceId));Check.Equal(7U,reward.Count);
        Check.Equal(9800U,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(bag,0).AsSpan(6)));
        Check.Equal(target.Slot,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(bag,uint.MaxValue)));
        int quotes=catalog.QuoteCalls;await Send(socket,80,request,1821);Check.Bytes(ack.Body,(await Expected(socket,1,80,1821)).Body);
        Check.Bytes(bag,await CraftUpgradeProjection(socket,1821));Check.Equal(quotes,catalog.QuoteCalls);
        Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));await CashCartBarrier(socket,1822);
    }
    private static async Task EquipmentUpgradeDeltaEdges()
    {
        string split=await CraftSeed("split-materials");string database=Path.Combine(split,"commerce.db");
        // Fully offline synthetic split, before the fixture acquires its first owner.
        Sql(database,"UPDATE local_item_assets SET count=1 WHERE json_extract(template_json,'$.TemplateId')="+EquipmentCraftTests.Material+"; "+
            "INSERT INTO local_item_assets(account,character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) SELECT account,character_id,lower(hex(randomblob(16))),template_json,19,0,122,attributes_json,raw119,detail FROM local_item_assets WHERE json_extract(template_json,'$.TemplateId')="+EquipmentCraftTests.Material+"; "+
            "UPDATE local_entry_characters SET revision=revision+1");
        var catalog=new EquipmentCraftTests.Catalog(38);catalog.Cost=catalog.Cost with {FailureWeight=0};
        await using(var fixture=await Fixture.Create(split,items:new EquipmentCraftTests.Templates(),craft:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var material=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==EquipmentCraftTests.Material&&r.Count==1);
            byte[] request=UpgradeRequest(before,0,checked((short)material.Slot));
            await Send(socket,80,request,1840);await Expected(socket,1,80,1840);byte[] delta=await CraftUpgradeProjection(socket,1840);
            Check.Equal((ushort)4,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
            Check.Equal(material.Slot,BinaryPrimitives.ReadUInt16LittleEndian(CraftDeltaRow(delta,uint.MaxValue)));
            Check.Equal(18u,BinaryPrimitives.ReadUInt32LittleEndian(CraftDeltaRow(delta,EquipmentCraftTests.Material).AsSpan(6)));
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal(18u,CraftItem(saved,EquipmentCraftTests.Material).Count);
            await Send(socket,80,request,1840);await Expected(socket,1,80,1840);Check.Bytes(delta,await CraftUpgradeProjection(socket,1840));
            Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));await CashCartBarrier(socket,1841);
        }
        string worn=await CraftSeed("worn-delta");
        Sql(Path.Combine(worn,"commerce.db"),"UPDATE local_weapon_assets SET location=3,slot=12; UPDATE local_entry_characters SET revision=revision+1");
        await using(var fixture=await Fixture.Create(worn,items:new EquipmentCraftTests.Templates(),craft:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            await Send(socket,80,UpgradeRequest(before,0),1842);await Expected(socket,1,80,1842);var bag=await CraftUpgradeProjection(socket,1842);
            Check.Equal((ushort)2,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(1)));
            var update=(await Expected(socket,0,14,1842)).Body;Check.Equal((byte)3,update[0]);Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(1)));
            Check.Equal(122,update.Length);Check.Equal((ushort)12,BinaryPrimitives.ReadUInt16LittleEndian(update.AsSpan(3)));
            Check.Equal(EquipmentCraftTests.Weapon,BinaryPrimitives.ReadUInt32LittleEndian(update.AsSpan(5)));Check.Equal((byte)1,update[13]);
            await Expected(socket,0,2,1842);await Expected(socket,0,2,1842);
            await CashCartBarrier(socket,1843);
        }
    }
    private sealed record EquipmentCraftBoot(QuestCinematicTests.Fixture Fixture) : IModuleOutcome
    {public string Status=>"SyntheticEquipmentCraftBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets];}
    private sealed class EquipmentCraftBootstrap : ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture=null!;public ICommandExecutor Executor=null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"SyntheticEquipmentCraftBoot"}?ValueTask.FromResult(new CommandEffect("SyntheticEquipmentCraftBoot",new EquipmentCraftBoot(Fixture)))
                :Executor.ExecuteAsync(command,context,token);
    }
    private static async Task EquipmentOwnerReplay()
    {
        int draws=0;var boot=new EquipmentCraftBootstrap();await using var owner=new GameSession(8,boot);
        var f=await EquipmentCraftTests.Seed("owner-replay",owner.Id);boot.Fixture=f;var catalog=new EquipmentCraftTests.Catalog();
        catalog.Cost=catalog.Cost with {FailureWeight=0};boot.Executor=new LocalEquipmentCraftExecutor(f.Store,catalog,new EquipmentCraftTests.Templates(),new FoundationExecutor(),()=>{draws++;return 99999;});
        await owner.SubmitAsync(new ObserveFrameCommand("SyntheticEquipmentCraftBoot"));var target=CraftItem(f.Assets,EquipmentCraftTests.Weapon);
        var command=new LocalEquipmentCraftCommand(1830,LocalEquipmentCraftMethod.Reinforce,0,target.Slot,target.Template.TemplateId,
            MaterialSlot:checked((short)CraftItem(f.Assets,EquipmentCraftTests.Material).Slot),Npc:1);
        var first=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(command)).Outcome!;Check.True(first.Apply);Check.True(first.Result!.Succeeded);Check.Equal(1,draws);
        var committed=owner.Snapshot.Get<LocalAssetsSnapshot>()!;int quotes=catalog.QuoteCalls;
        var replay=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(command)).Outcome!;Check.Equal(first.Result,replay.Result);Check.Equal(1,draws);Check.Equal(quotes,catalog.QuoteCalls);
        Check.True(LocalItemRules.SameAssets(committed,owner.Snapshot.Get<LocalAssetsSnapshot>()!));
        await owner.SubmitAsync(command with {Sequence=1831});Check.Equal(2,draws);Check.Equal((byte)2,CraftItem(owner.Snapshot.Get<LocalAssetsSnapshot>()!,EquipmentCraftTests.Weapon).Attributes.Reinforcement);
        f.Account=owner.Snapshot.Get<LocalAccountSnapshot>()!;f.Assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;await f.Reconnect(Guid.NewGuid());
        var retired=(LocalEquipmentCraftOutcome)(await owner.SubmitAsync(command with {Sequence=1832})).Outcome!;Check.True(retired.LeaseLost);Check.Equal(2,draws);
        Check.Equal(9800L,f.Assets.Gold);Check.Equal(16U,CraftItem(f.Assets,EquipmentCraftTests.Material).Count);
    }
}
