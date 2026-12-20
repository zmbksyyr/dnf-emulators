using System.Buffers.Binary;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    internal static async Task NpcCommonProductTcp()
    {
        var catalog=NpcPurchaseTests.Catalog(common:false,commonProduct:true);
        var seeded=await QuestCinematicTests.Fixture.Create("npc-common-product");await NpcPurchaseTests.Seed(seeded,catalog,DateTimeOffset.UtcNow,12);
        var offer=NpcPurchaseTests.Offer(catalog,seeded.Account.Selected!);Check.True(offer.Purchase!.Product.AccountCommonInventory);
        await seeded.Store.ReleaseOwnerAsync(seeded.Account.OwnerGuid,default);
        string folder=Path.Combine(Program.Work,"npc-common-product-tcp");Directory.CreateDirectory(folder);File.Copy(seeded.File,Path.Combine(folder,"commerce.db"));
        Guid item;
        await using(var fixture=await Fixture.Create(folder,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await fixture.Open();await Enter(socket);
            await Send(socket,21,Convert.FromHexString("0A00000002000000020000000100000000"),30);
            var ack=(await Expected(socket,1,21,30)).Body;Check.Equal(171,ack.Length);Check.Equal((byte)1,ack[0]);
            Check.Equal((ushort)0,BinaryPrimitives.ReadUInt16LittleEndian(ack.AsSpan(17)));Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(19)));
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(23)));
            var common=(await Expected(socket,0,13,30)).Body;Check.Equal(122,common.Length);Check.Equal((byte)45,common[0]);
            Check.Equal((ushort)1,BinaryPrimitives.ReadUInt16LittleEndian(common.AsSpan(1)));Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(common.AsSpan(5)));
            Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(common.AsSpan(9)));Check.Equal((byte)0,(await Expected(socket,0,13,30)).Body[0]);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var product=saved.Items.Single(r=>r.Template.TemplateId==10);
            item=product.InstanceId;Check.Equal((byte)45,product.Location);Check.Equal(490L,saved.Gold);Check.Equal(6L,saved.Items.Where(r=>r.Template.TemplateId==11).Sum(r=>(long)r.Count));
        }
        await using(var restarted=await Fixture.Create(folder,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
        {
            using var socket=await restarted.Open();await Enter(socket,commonInventory:true);
            var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);var product=saved.Items.Single(r=>r.Template.TemplateId==10);
            Check.Equal(item,product.InstanceId);Check.Equal((byte)45,product.Location);Check.Equal(2u,product.Count);
        }
    }
    internal static async Task NpcPurchasesTcp()
    {
        foreach(bool limited in new[]{false,true})
        {
            var catalog=NpcPurchaseTests.Catalog(limited?NpcPurchaseTests.Quota(false,"weekly"):"");
            var seeded=await QuestCinematicTests.Fixture.Create("npc-tcp");await NpcPurchaseTests.Seed(seeded,catalog,DateTimeOffset.UtcNow,12);
            var offer=NpcPurchaseTests.Offer(catalog,seeded.Account.Selected!);
            await seeded.Store.ReleaseOwnerAsync(seeded.Account.OwnerGuid,default);
            string folder=Path.Combine(Program.Work,"npc-purchase-tcp-"+limited);Directory.CreateDirectory(folder);
            File.Copy(seeded.File,Path.Combine(folder,"commerce.db"));
            byte[] request=Convert.FromHexString("0A00000002000000020000000100000000");
            byte[] counts=Convert.FromHexString(limited?"01010000000A00000002000000000000000000000000000000":"0100000000000000000000000000000000");
            Guid item;
            await using(var fixture=await Fixture.Create(folder,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
            {
                using var socket=await fixture.Open();await Enter(socket,commonInventory:true);
                await Send(socket,21,request,30);var ack=(await Expected(socket,1,21,30)).Body;
                Check.Equal(171,ack.Length);Check.Equal((byte)1,ack[0]);Check.Equal(490u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(1)));
                Check.Equal(10u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(19)));Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(ack.AsSpan(23)));
                if(limited)Check.Bytes(counts,(await Expected(socket,1,707,30)).Body);
                Check.Equal((byte)45,(await Expected(socket,0,13,30)).Body[0]);Check.Equal((byte)0,(await Expected(socket,0,13,30)).Body[0]);
                await Send(socket,707,[1,0,0,0],31);Check.Bytes(counts,(await Expected(socket,1,707,31)).Body);
                var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);var product=saved.Items.Single(r=>r.Template.TemplateId==10);item=product.InstanceId;
                Check.Equal(8u,saved.Items.Single(r=>r.Location==45).Count);Check.True(product.Attributes.ExpiresAt>DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if(limited)
                {
                    long revision=saved.Revision;await Send(socket,21,request,32);Check.Bytes([0,0,0],(await Expected(socket,1,21,32)).Body);
                    Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("购买失败：该商品已达到限购数量。"),(await Expected(socket,0,488,32)).Body);
                    Check.Equal(revision,(await fixture.Store.ReadAssetsAsync(fixture.Account,default)).Revision);
                }
            }
            await using(var restarted=await Fixture.Create(folder,commerce:catalog,items:new NpcPurchaseTests.Items(offer)))
            {
                using var socket=await restarted.Open();await Enter(socket,commonInventory:true);
                await Send(socket,707,[1,0,0,0],33);Check.Bytes(counts,(await Expected(socket,1,707,33)).Body);
                var saved=await restarted.Store.ReadAssetsAsync(restarted.Account,default);
                Check.Equal(item,saved.Items.Single(r=>r.Template.TemplateId==10).InstanceId);Check.Equal(490L,saved.Gold);
            }
        }
    }
}
