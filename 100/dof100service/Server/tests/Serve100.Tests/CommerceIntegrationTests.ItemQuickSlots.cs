using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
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
            await Send(socket,44,use,822);Check.Bytes(Convert.FromHexString("01080000040302010A000000"),(await Expected(socket,1,44,822)).Body);await Expected(socket,0,13,822);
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
            Check.Equal((byte)1,(await Expected(reconnect,1,44,sequence)).Body[0]);await Expected(reconnect,0,13,sequence);
            var rows=LocalItemRules.All(await fixture.Store.ReadAssetsAsync(fixture.Account,default));
            if(sequence==830)Check.True(rows.All(r=>r.InstanceId!=lastUid));
            else Check.Equal((uint)(830-sequence),rows.Single(r=>r.InstanceId==lastUid).Count);
        }
        await CashCartBarrier(reconnect,831);
    }
}
