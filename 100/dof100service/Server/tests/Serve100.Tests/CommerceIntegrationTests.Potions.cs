using System.Buffers.Binary;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static void AssertPotionDelta(byte[] body,ushort slot,uint template,uint count)
    {
        Check.Equal(3+ItemCore.Width,body.Length);
        Check.Equal((byte)0,body[0]);
        Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(1)));
        Check.Equal(slot,BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(3)));
        Check.Equal(template,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(5)));
        Check.Equal(count,BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(9)));
    }

    internal static async Task PotionTcp()
    {
        string folder=Path.Combine(Program.Work,"potion-native-tcp");Directory.CreateDirectory(folder);
        var seed=await PotionTests.Fixture.Create();
        // Fill all remaining consumable slots without moving the four test potions.
        var full=LocalAssetMutations.PlanChange(seed.F.Account,seed.F.Assets,[],
            [..Enumerable.Range(1000,28+seed.F.Assets.BagExpansion).Select(id=>new LocalAssetGrant(PotionTests.Template((uint)id),1,new(0,0)))],
            new(),preferQuickSlots:false);
        using(var write=await seed.F.Store.PrepareGameplayChangeAsync(seed.F.Account,seed.F.Assets,seed.F.Account.Selected!,full,default))
            write.Commit();
        await seed.F.Store.ReleaseOwnerAsync(seed.F.Account.OwnerGuid,default);
        using(var source=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=seed.F.File,Pooling=false}.ToString()))
        using(var destination=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(folder,"commerce.db"),Pooling=false}.ToString()))
        {source.Open();destination.Open();source.BackupDatabase(destination);}
        await using var fixture=await Fixture.Create(folder,potions:new PotionTests.Catalog());
        byte[] hp=Convert.FromHexString("410000040302010A0000000000000000"),mp=Convert.FromHexString("420000050302010B00000000000000");
        using(var socket=await fixture.Open())
        {
            await Enter(socket);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,44,hp,701);
            Check.Bytes(Convert.FromHexString("01410000040302010A00000000000000"),(await Expected(socket,1,44,701)).Body);
            AssertPotionDelta((await Expected(socket,0,14,701)).Body,65,10,2);
            Check.Equal(2800u,fixture.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(revision+1,fixture.Account.Selected.Revision);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var row=LocalItemRules.All(saved).Single(i=>i.Template.TemplateId==10);Check.Equal(2u,row.Count);
            Check.Equal(65,(int)row.Slot);Check.Equal(0,saved.Receipts.Count);
            // Replaying success would invoke the native recovery and decrement twice.
            // The replay instead releases pending via the full failure envelope and replaces the bag.
            await Send(socket,44,hp,701);Check.Bytes(Convert.FromHexString("00000000040302010A00000000000000"),(await Expected(socket,1,44,701)).Body);
            Check.Bytes(LocalAssetsModule.BagPacket(saved),(await Expected(socket,0,13,701)).Body);Check.Equal(saved.Revision,fixture.Account.Selected.Revision);
            await Send(socket,44,hp,702);Check.Bytes(Convert.FromHexString("00000000040302010A00000000000000"),(await Expected(socket,1,44,702)).Body);
            await CashCartBarrier(socket,703);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            Sql(Path.Combine(folder,"commerce.db"),"CREATE TRIGGER reject_potion_tcp BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'potion tcp rollback'); END");
            await Send(socket,44,mp,704);Check.Bytes(Convert.FromHexString("00000000050302010B00000000000000"),(await Expected(socket,1,44,704)).Body);
            await CashCartBarrier(socket,705);Check.True(LocalItemRules.SameAssets(saved,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            Check.Equal(500u,fixture.Account.Selected.Gameplay.Progression.Mp);Check.True(!fixture.Account.Selected.Gameplay.PotionCooldowns.ContainsKey("group:1"));
            Sql(Path.Combine(folder,"commerce.db"),"DROP TRIGGER reject_potion_tcp");
            await Send(socket,44,mp,706);Check.Bytes(Convert.FromHexString("01420000050302010B00000000000000"),(await Expected(socket,1,44,706)).Body);
            AssertPotionDelta((await Expected(socket,0,14,706)).Body,66,11,2);
            Check.Equal(2000u,fixture.Account.Selected.Gameplay.Progression.Mp);
            // Unsupported effects take a bounded failure without dispatching a different gameplay command.
            var unknown=(byte[])hp.Clone();BinaryPrimitives.WriteUInt32LittleEndian(unknown.AsSpan(7),999);
            await Send(socket,44,unknown,707);Check.Bytes(Convert.FromHexString("0000000004030201E703000000000000"),(await Expected(socket,1,44,707)).Body);await CashCartBarrier(socket,708);
        }
        using(var reconnect=await fixture.Open())
        {
            await Enter(reconnect);var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            Check.Equal(2800u,fixture.Account.Selected!.Gameplay.Progression.Hp);Check.Equal(2000u,fixture.Account.Selected.Gameplay.Progression.Mp);
            await Send(reconnect,44,hp,709);Check.Bytes(Convert.FromHexString("00000000040302010A00000000000000"),(await Expected(reconnect,1,44,709)).Body);
            await CashCartBarrier(reconnect,710);Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
            // An unchecked inventory index must never reach the native failure pointer lookup.
            var malformed=(byte[])hp.Clone();malformed[2]=255;await Send(reconnect,44,malformed,711);
            Check.Equal(0,await reconnect.ReceiveAsync(new byte[1],System.Net.Sockets.SocketFlags.None).WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }
}
