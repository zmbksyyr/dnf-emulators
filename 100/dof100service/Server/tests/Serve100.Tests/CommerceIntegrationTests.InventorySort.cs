using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static async Task PersonalCargoSortTcp()
    {
        string folder=Path.Combine(Program.Work,"personal-cargo-sort-tcp");Directory.CreateDirectory(folder);
        string database=Path.Combine(folder,"commerce.db");await Seed(database);
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(equipment:true));
        using var socket=await fixture.Open();await Enter(socket);
        for(ushort sequence=800;sequence<803;sequence++)
        {
            await Send(socket,21,Convert.FromHexString("1400000000000000020000000100000000"),sequence);
            Check.Equal((byte)1,(await Expected(socket,1,21,sequence)).Body[0]);await Expected(socket,0,13,sequence);
        }
        foreach(var (source,destination,hint,sequence) in new (ushort,ushort,uint,ushort)[]{(9,2,2,803),(10,20,0,804)})
        {
            var request=new PacketWriter().U8(0).U16(source).U32(20).U32(1).U8(2).U16(destination).U32(hint).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            await Send(socket,19,request,sequence);Check.Equal((byte)1,(await Expected(socket,1,19,sequence)).Body[0]);
            foreach(ushort opcode in new ushort[]{13,13,14,2})await Expected(socket,0,opcode,sequence);
        }
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var cargo=LocalItemRules.All(before).Where(x=>x.Location==2).OrderBy(x=>x.Slot).ToArray();Check.Equal(2,cargo.Length);
        Check.Equal((ushort)2,cargo[0].Slot);Check.Equal((ushort)20,cargo[1].Slot);
        Sql(database,"CREATE TRIGGER reject_cargo_sort BEFORE UPDATE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'cargo sort rollback'); END");
        byte[] requestSort=Convert.FromHexString("06000000100218142000");
        await Send(socket,20,requestSort,805);
        Check.Bytes(Convert.FromHexString("0000000400000008021000"),(await Expected(socket,1,20,805)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Sql(database,"DROP TRIGGER reject_cargo_sort");
        await Send(socket,20,requestSort,806);var projection=await Expected(socket,0,13,806);
        Check.Bytes(Convert.FromHexString("010400000008021000"),(await Expected(socket,1,20,806)).Body);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Bytes(LocalAssetsModule.CargoPacket(after,2),projection.Body);Check.Equal(before.Revision+1,after.Revision);
        Check.Equal(before.AccountRevision,after.AccountRevision);Check.Equal(before.Gold,after.Gold);Check.Equal(before.Cera,after.Cera);
        for(int index=0;index<cargo.Length;index++)Check.True(LocalItemRules.Same(cargo[index] with {Slot=(ushort)index},LocalItemRules.All(after).Single(x=>x.InstanceId==cargo[index].InstanceId)));
        foreach(var row in LocalItemRules.All(before).Where(x=>x.Location!=2))Check.True(LocalItemRules.Same(row,LocalItemRules.All(after).Single(x=>x.InstanceId==row.InstanceId)));
        foreach(ushort sequence in new ushort[]{806,807})
        {
            await Send(socket,20,requestSort,sequence);await Expected(socket,0,13,sequence);Check.Bytes(Convert.FromHexString("010400000008021000"),(await Expected(socket,1,20,sequence)).Body);
            Check.Equal(after.Revision,fixture.Account.Selected!.Revision);
        }
        await Send(socket,20,Convert.FromHexString("06000000100218142001"),808);
        Check.Bytes(Convert.FromHexString("0000000400000008021000"),(await Expected(socket,1,20,808)).Body);
        await Send(socket,20,requestSort,809);await Expected(socket,0,13,809);await Expected(socket,1,20,809);
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        foreach(var row in LocalItemRules.All(after))Check.True(LocalItemRules.Same(row,LocalItemRules.All(restored).Single(x=>x.InstanceId==row.InstanceId)));
    }
    private static async Task InventorySortTcp()
    {
        string folder=Path.Combine(Program.Work,"inventory-sort-tcp");Directory.CreateDirectory(folder);
        string database=Path.Combine(folder,"commerce.db");await Seed(database);
        await using var fixture=await Fixture.Create(folder,commerce:CommerceTests.FixtureCatalog(equipment:true));
        using var socket=await fixture.Open();await Enter(socket);
        for(ushort sequence=700;sequence<703;sequence++)
        {
            await Send(socket,21,Convert.FromHexString("1400000000000000020000000100000000"),sequence);
            Check.Equal((byte)1,(await Expected(socket,1,21,sequence)).Body[0]);await Expected(socket,0,13,sequence);
        }
        foreach(var (from,to,sequence) in new (ushort,ushort,ushort)[]{(9,18,703),(10,25,704)})
        {
            var move=new PacketWriter().U8(0).U16(from).U32(20).U32(1).U8(0).U16(to).U32(0).U32(0).U32(uint.MaxValue).U8(0).U8(0).Bytes();
            await Send(socket,19,move,sequence);Check.Equal((byte)1,(await Expected(socket,1,19,sequence)).Body[0]);
            await Expected(socket,0,13,sequence);await Expected(socket,0,14,sequence);await Expected(socket,0,2,sequence);
        }
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        var sortedIds=LocalItemRules.All(before).OrderBy(x=>x.Slot).Select(x=>x.InstanceId).ToArray();
        Check.Equal(3,sortedIds.Length);
        Sql(database,"CREATE TRIGGER reject_sort BEFORE UPDATE ON local_weapon_assets BEGIN SELECT RAISE(ABORT,'sort rollback'); END");
        await Send(socket,20,Convert.FromHexString("06000000100018012000"),705);
        Check.Bytes(Convert.FromHexString("0000000400000008001000"),(await Expected(socket,1,20,705)).Body);
        Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        Check.Equal(before.Revision,fixture.Account.Selected!.Revision);
        Sql(database,"DROP TRIGGER reject_sort");
        await Send(socket,20,Convert.FromHexString("06000000100018012000"),706);
        var bag=await Expected(socket,0,13,706);
        Check.Bytes(Convert.FromHexString("010400000008001000"),(await Expected(socket,1,20,706)).Body);
        var after=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        Check.Equal(before.Revision+1,after.Revision);Check.Bytes(LocalAssetsModule.BagPacket(after),bag.Body);
        for(int index=0;index<sortedIds.Length;index++)
        {
            var original=LocalItemRules.All(before).Single(x=>x.InstanceId==sortedIds[index]);
            var actual=LocalItemRules.All(after).Single(x=>x.InstanceId==sortedIds[index]);
            Check.True(LocalItemRules.Same(original with {Slot=(ushort)(9+index)},actual));
        }
        foreach(ushort sequence in new ushort[]{706,707})
        {
            await Send(socket,20,Convert.FromHexString("06000000100018012000"),sequence);
            await Expected(socket,0,13,sequence);Check.Bytes(Convert.FromHexString("010400000008001000"),(await Expected(socket,1,20,sequence)).Body);
            Check.Equal(after.Revision,fixture.Account.Selected!.Revision);
        }
        await Send(socket,20,Convert.FromHexString("06000000100018012007"),708);
        Check.Bytes(Convert.FromHexString("0000000400000008001000"),(await Expected(socket,1,20,708)).Body);
        Check.Equal(after.Revision,fixture.Account.Selected!.Revision);
        await Send(socket,20,Convert.FromHexString("060000001000180120FF"),709);
        // A truncated varint closes this connection; reconnect recovers the committed inventory.
        await Check.ThrowsAsync<EndOfStreamException>(async()=>{await Read(socket);});
        using var reconnect=await fixture.Open();await Enter(reconnect);
        var restored=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        foreach(var row in LocalItemRules.All(after))Check.True(LocalItemRules.Same(row,LocalItemRules.All(restored).Single(x=>x.InstanceId==row.InstanceId)));
    }
}
