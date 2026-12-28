using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task ItemQuickSlotTypesTcp()
    {
        string folder=Path.Combine(Program.Work,"quickbar-types-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        string database=Path.Combine(folder,"commerce.db");
        var seed=await PotionTests.Fixture.Create();
        var granted=LocalAssetsRules.PlanGrant(seed.F.Account,seed.F.Assets,ItemQuickSlotsTests.OrdinaryTypes()
            .Select(t=>new LocalAssetGrant(t,t.Kind==LocalItemKind.Stackable?7u:1u,t.Kind==LocalItemKind.Stackable?new(0,0):new(12345,45))).ToArray());
        using(var write=await seed.F.Store.PrepareGameplayChangeAsync(seed.F.Account,seed.F.Assets,seed.F.Account.Selected!,granted,default))
        {write.Commit();seed.F.Account=write.ProposedAccount;seed.F.Assets=write.ProposedAssets;}
        var originals=LocalItemRules.All(seed.F.Assets).Where(r=>r.Template.TemplateId is >=700 and <=704).OrderBy(r=>r.Template.TemplateId).ToArray();
        await seed.F.Store.ReleaseOwnerAsync(seed.F.Account.OwnerGuid,default);
        using(var source=Open(seed.F.File))using(var destination=Open(database))source.BackupDatabase(destination);
        await using var fixture=await Fixture.Create(folder);
        using(var socket=await fixture.Open())
        {
            await Enter(socket);
            for(int i=0;i<originals.Length;i++)
            {
                var original=originals[i];ushort quick=checked((ushort)(3+i)),sequence=checked((ushort)(850+i));
                byte[] move=new PacketWriter().U8(0).U16(quick).U32(0).U32(0).U8(0).U16(original.Slot)
                    .U32(original.Template.TemplateId).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
                if(i==0)
                {
                    var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                    Sql(database,"CREATE TRIGGER fail_quick_weapon BEFORE UPDATE OF slot ON local_weapon_assets WHEN NEW.slot=3 BEGIN SELECT RAISE(ABORT,'quick weapon rollback'); END");
                    await Send(socket,19,move,849);Check.Equal((byte)0,(await Expected(socket,1,19,849)).Body[0]);
                    Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                    Sql(database,"DROP TRIGGER fail_quick_weapon");
                }
                await Send(socket,19,move,sequence);
                Check.Bytes(LocalAssetsPackets.MoveAccepted(0,quick,0,0,original.Slot),(await Expected(socket,1,19,sequence)).Body);
                byte[] inventory=(await Expected(socket,0,13,sequence)).Body;
                int count=BinaryPrimitives.ReadUInt16LittleEndian(inventory.AsSpan(3));
                int at=Enumerable.Range(0,count).Select(n=>5+n*119).Single(n=>BinaryPrimitives.ReadUInt16LittleEndian(inventory.AsSpan(n))==quick);
                Check.Equal(original.Template.TemplateId,BinaryPrimitives.ReadUInt32LittleEndian(inventory.AsSpan(at+2)));
                Check.Equal(original.Template.Kind==LocalItemKind.Stackable?original.Count:original.Attributes.QualitySeed,
                    BinaryPrimitives.ReadUInt32LittleEndian(inventory.AsSpan(at+6)));
                await Expected(socket,0,14,sequence);await Expected(socket,0,2,sequence);
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                Check.True(LocalItemRules.Same(original with {Slot=quick},LocalItemRules.All(saved).Single(r=>r.InstanceId==original.InstanceId)));
            }
            await Send(socket,3,[0],860);await Expected(socket,1,3,860);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        for(int i=0;i<originals.Length;i++)
            Check.True(LocalItemRules.Same(originals[i] with {Slot=checked((ushort)(3+i))},LocalItemRules.All(restored).Single(r=>r.InstanceId==originals[i].InstanceId)));
    }
    internal static async Task AcquisitionEquipmentTcp()
    {
        string folder=Path.Combine(Program.Work,"acquisition-equipment-tcp");Directory.CreateDirectory(folder);
        await Seed(Path.Combine(folder,"commerce.db"));
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(equipment:true),acquisitionProjection:true);
        using var socket=await fixture.Open();await Enter(socket);
        var request=Convert.FromHexString("1400000000000000020000000100000000");
        await Send(socket,21,request,880);var ack=await Expected(socket,1,21,880);Check.Equal((byte)1,ack.Body[0]);
        var delta=(await Expected(socket,0,14,880)).Body;
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(1)));
        Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(delta.AsSpan(3+238)));
        Check.Equal(20u,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(3+238+2)));
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);long revision=saved.Revision;
        Check.Equal(saved.Weapons.Single().Weapon.QualitySeed,BinaryPrimitives.ReadUInt32LittleEndian(delta.AsSpan(3+238+6)));
        await Send(socket,21,request,880);Check.Bytes(ack.Body,(await Expected(socket,1,21,880)).Body);
        await Expected(socket,0,13,880);
        Check.Equal(revision,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Revision);
        await CashCartBarrier(socket,881);
    }
    internal static async Task AcquisitionMailTcp()
    {
        string folder=Path.Combine(Program.Work,"acquisition-mail-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        await using var fixture=await Fixture.Create(folder,acquisitionProjection:true);
        using var socket=await fixture.Open();await Enter(socket);
        Guid firstUid=Guid.Empty;
        for(int index=0;index<2;index++)
        {
            var draft=Draft();
            // Header bytes are projected from typed slot/template/count. A
            // different acquisition source may retain zeroes in these bytes.
            if(index==1)draft=draft with {Attachments=[draft.Attachments[0] with {Raw119=default}]};
            await Run(fixture.Sessions.Last(),new LocalSystemMailCommand("acquisition-mail-"+index,draft,(uint)(10+index)));
            var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Last();
            long claimId=mail.Attachments[0].ClaimId;
            var request=new PacketWriter().U32(1).I64(claimId).Bytes();
            await Send(socket,96,[],(ushort)(840+index));
            await Expected(socket,1,96,(ushort)(840+index));await Expected(socket,0,97,(ushort)(840+index));
            if(index==0)
            {
                firstUid=mail.Attachments[0].Asset.InstanceId;
                Sql(path,"CREATE TRIGGER acquisition_fail BEFORE INSERT ON local_item_assets BEGIN SELECT RAISE(ABORT,'acquisition rollback'); END");
                await Send(socket,95,request,850);Check.Bytes([0,4,0],(await Expected(socket,1,95,850)).Body);
                await Expected(socket,0,LocalServerNoticePackets.Opcode,850);
                Check.Equal(0,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Items.Length);
                Sql(path,"DROP TRIGGER acquisition_fail");
            }
            ushort sequence=(ushort)(851+index);
            await Send(socket,95,request,sequence);
            // Mail transfers use ordinary bag slots and send their own N14 before ACK95 and N98.
            var delta=(await Expected(socket,0,14,sequence)).Body;
            if(index==0)AssertDelta(delta,623,(65,10,3));
            else AssertDelta(delta,746,(65,10,5),(66,10,1));
            var ack=await Expected(socket,1,95,sequence);
            Check.Equal(25,ack.Body.Length);Check.Equal((byte)1,ack.Body[0]);
            Check.Equal(mail.MailId,BinaryPrimitives.ReadInt64LittleEndian(ack.Body.AsSpan(5)));
            Check.Equal(claimId,BinaryPrimitives.ReadInt64LittleEndian(ack.Body.AsSpan(13)));
            var removed=await Expected(socket,0,98,sequence);
            Check.Equal(1u,BinaryPrimitives.ReadUInt32LittleEndian(removed.Body));
            Check.Equal(mail.MailId,BinaryPrimitives.ReadInt64LittleEndian(removed.Body.AsSpan(4)));
            var stored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(firstUid,stored.Items.Single(row=>row.Slot==65).InstanceId);
            if(index==1)Check.Equal(1u,stored.Items.Single(row=>row.Slot==66).Count);
            await Send(socket,95,request,(ushort)(860+index));
            Check.Bytes([0,0,0],(await Expected(socket,1,95,(ushort)(860+index))).Body);
            await Expected(socket,0,LocalServerNoticePackets.Opcode,(ushort)(860+index));
        }
        await Send(socket,3,[0],870);await Expected(socket,1,3,870);
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var cold=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(6L,cold.Items.Sum(row=>(long)row.Count));Check.Equal(firstUid,cold.Items.Single(row=>row.Slot==65).InstanceId);
        await CashCartBarrier(reconnect,871);
    }
    internal static async Task ItemQuickSlotsTcp()
    {
        string folder=Path.Combine(Program.Work,"quickbar-tcp");Directory.CreateDirectory(folder);string database=Path.Combine(folder,"commerce.db");
        var seed=await PotionTests.Fixture.Create();await seed.F.Store.ReleaseOwnerAsync(seed.F.Account.OwnerGuid,default);
        using(var source=Open(seed.F.File))using(var destination=Open(database))source.BackupDatabase(destination);
        await using var fixture=await Fixture.Create(folder,items:new ItemQuickSlotsTests.Items(),potions:new PotionTests.Catalog());
        using(var socket=await fixture.Open())
        {
            await Enter(socket);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var original=LocalItemRules.All(before).Single(r=>r.Template.TemplateId==10);
            byte[] move=Convert.FromHexString("00080000000000000000000041000A00000000000000FFFFFFFF0000");
            Sql(database,"CREATE TRIGGER fail_quick_tcp BEFORE UPDATE OF slot ON local_item_assets WHEN NEW.slot=8 BEGIN SELECT RAISE(ABORT,'quick TCP rollback'); END");
            await Send(socket,19,move,820);Check.Bytes(Convert.FromHexString("000400000000000000"),(await Expected(socket,1,19,820)).Body);
            Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));Sql(database,"DROP TRIGGER fail_quick_tcp");
            await Send(socket,19,move,821);Check.Bytes(Convert.FromHexString("0100080000000000004100"),(await Expected(socket,1,19,821)).Body);
            await Expected(socket,0,13,821);await Expected(socket,0,14,821);await Expected(socket,0,2,821);
            var moved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.Equal((ushort)8,LocalItemRules.All(moved).Single(r=>r.InstanceId==original.InstanceId).Slot);
            await Send(socket,19,move,821);await Expected(socket,1,19,821);await Expected(socket,0,13,821);await Expected(socket,0,14,821);await Expected(socket,0,2,821);
            Check.True(LocalItemRules.SameAssets(moved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            byte[] use=Convert.FromHexString("080000040302010A00000000000000");
            await Send(socket,44,use,822);Check.Bytes(Convert.FromHexString("01080000040302010A00000000000000"),(await Expected(socket,1,44,822)).Body);
            AssertPotionDelta((await Expected(socket,0,14,822)).Body,8,10,2);
            Check.Equal(2u,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(r=>r.InstanceId==original.InstanceId).Count);
            await Send(socket,44,use,822);Check.Equal((byte)0,(await Expected(socket,1,44,822)).Body[0]);await Expected(socket,0,13,822);
            // The final two units are discarded to prove clearing a quick position.
            await Send(socket,18,Convert.FromHexString("0E00000010001A0808011008180A2002200000"),823);await Expected(socket,1,18,823);await Expected(socket,0,13,823);
            Check.True(LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).All(r=>r.Slot!=8));
            await Send(socket,3,[0],824);await Expected(socket,1,3,824);
        }
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);Check.True(LocalItemRules.All(saved).All(r=>r.Template.TemplateId!=10));
        byte[] reverse=Convert.FromHexString("00420000000000000000000003000B00000000000000FFFFFFFF0000");
        // Put MP into3, then use the empty bag endpoint to move it back.
        byte[] into=Convert.FromHexString("00030000000000000000000042000B00000000000000FFFFFFFF0000");
        await Send(reconnect,19,into,825);await Expected(reconnect,1,19,825);await Expected(reconnect,0,13,825);await Expected(reconnect,0,14,825);await Expected(reconnect,0,2,825);
        await Send(reconnect,19,reverse,826);await Expected(reconnect,1,19,826);await Expected(reconnect,0,13,826);await Expected(reconnect,0,14,826);await Expected(reconnect,0,2,826);
        Check.Equal((ushort)66,LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(r=>r.Template.TemplateId==11).Slot);
        await Send(reconnect,19,Convert.FromHexString("00040000000000000000000044000D00000000000000FFFFFFFF0000"),827);
        await Expected(reconnect,1,19,827);await Expected(reconnect,0,13,827);await Expected(reconnect,0,14,827);await Expected(reconnect,0,2,827);
        var lastUid=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Single(r=>r.Template.TemplateId==13).InstanceId;
        foreach(ushort sequence in new ushort[]{828,829,830})
        {
            await Send(reconnect,44,Convert.FromHexString("040000040302010D00000000000000"),sequence);
            Check.Equal((byte)1,(await Expected(reconnect,1,44,sequence)).Body[0]);
            AssertPotionDelta((await Expected(reconnect,0,14,sequence)).Body,4,sequence==830?uint.MaxValue:13u,(uint)(830-sequence));
            var rows=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default));
            if(sequence==830)Check.True(rows.All(r=>r.InstanceId!=lastUid));
            else Check.Equal((uint)(830-sequence),rows.Single(r=>r.InstanceId==lastUid).Count);
        }
        await CashCartBarrier(reconnect,831);
    }
}
