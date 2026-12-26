using Serve100.Game;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private sealed class SaleMaterialItems:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint id)=>id==10?new(10,LocalItemKind.Stackable,121,176,ushort.MaxValue,5,0,1,ushort.MaxValue,Hash):null;
    }
    private static async Task SaleBluePinsTcp()
    {
        string folder=Path.Combine(Program.Work,"commerce-blue-pins");Directory.CreateDirectory(folder);
        // Blue locks are persisted in native_item_protection, not the legacy commerce.db.
        string seed=Path.Combine(folder,"commerce.db"),players=Path.Combine(folder,"players.sqlite3");
        await Seed(seed);await SqliteStateStore.CreatePlayersAsync(players,seed,null,default);
        await using var fixture=await Fixture.Create(folder,items:new SaleMaterialItems(),acquisitionProjection:true,
            nativeStore:SqliteStateStore.OpenPlayers(players,folder));
        using var socket=await fixture.Open();await Enter(socket);
        var buy=await Run(fixture.Sessions.Last(),new LocalNpcBuyCommand(30,10,13,1,2));
        Check.Equal(LocalCommerceStatus.Bought,buy.Result);
        byte[] Request(byte slot)=>[0,slot,0,0,0,0,0,0];
        byte[] Ack(byte slot)=>[1,0,slot,0,0,0,0,0];
        foreach(byte slot in new byte[]{122,123})
        {
            await Send(socket,705,Request(slot),slot);
            Check.Bytes(Ack(slot),(await Expected(socket,1,705,slot)).Body);
        }
        var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
        // Sell an unrelated stack, then a blue-pinned stack. The second pin must stay on its original UID.
        foreach(byte slot in new byte[]{121,122})
        {
            ushort seq=(ushort)(slot+100);
            byte[] request=new PacketWriter().U32(1).U32(2).U8(1).U8(0).U16(slot).U32(5).U32(2u*(slot+5u)).Bytes();
            await Send(socket,22,request,seq);
            uint gold=slot==121?445u:455u;
            Check.Bytes(new PacketWriter().U8(1).U32(gold).U32(1).U8(0).U16(slot).U32(5).Bytes(),
                (await Expected(socket,1,22,seq)).Body);
            AssertBag((await Expected(socket,0,13,seq)).Body,gold,slot==121?8u:3u);
            var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
            var remaining=before.Items.Where(row=>row.Slot>slot).OrderBy(row=>row.Slot).ToArray();
            Check.Equal(remaining.Length,saved.Items.Length);
            foreach(var row in remaining)
            {
                Check.True(row.Attributes.NativeSortLocked&&LocalItemRules.Same(row,saved.Items.Single(i=>i.Slot==row.Slot)));
                Check.Bytes(Ack((byte)row.Slot),(await Expected(socket,1,705,seq)).Body);
            }
        }
        // Also catches any stale lock replay after the sole surviving pin.
        await Send(socket,706,Request(123),300);
        Check.Bytes(Ack(123),(await Expected(socket,1,706,300)).Body);
    }
    private static async Task TownShopTcp()
    {
        string folder=Path.Combine(Program.Work,"town-commerce-tcp");Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"commerce.db");await Seed(path);
        Sql(path,"UPDATE local_entry_characters SET town=40,area=4,revision=revision+1");
        var catalog=TownCommerceTests.Fixture((texts,_)=>
        {
            texts["town/region.twn"]=texts["town/region.twn"].Replace(TownCommerceTests.Permission,"[need level]\n1\n");
            texts["itemshop/local.shp"]=texts["itemshop/local.shp"].Replace("[NPC]\n1","[NPC]\n2");
        });
        await using(var fixture=await Fixture.Create(folder,commerce:catalog))
        {
            using var socket=await fixture.Open();await Enter(socket);
            await Send(socket,21,Convert.FromHexString("0A00000008000000020000000200000000"),30);
            await Expected(socket,1,21,30);await Expected(socket,0,14,30);AssertBag((await Expected(socket,0,13,30)).Body,460,8);
            await Send(socket,22,Convert.FromHexString("0200000002000000010003000100000008000000"),31);
            Check.Bytes(Convert.FromHexString("01CE0100000100000000030001000000"),(await Expected(socket,1,22,31)).Body);
            AssertBag((await Expected(socket,0,13,31)).Body,462,7);long revision=fixture.Account.Selected!.Revision;
            await Send(socket,22,Convert.FromHexString("0200000004000000010003000100000008000000"),32);
            Check.Bytes([0,4,0],(await Expected(socket,1,22,32)).Body);Check.Equal(revision,fixture.Account.Selected!.Revision);
            Check.Bytes(Serve100.Protocol.LocalServerNoticePackets.Announcement("出售失败：当前商店不可用，请重新打开可交易的NPC商店。"),(await Expected(socket,0,488,32)).Body);
            byte[] batch=Convert.FromHexString("0200000002000000020003000100000008000000000400020000000C000000");
            await Send(socket,22,batch,33);var ack=await Expected(socket,1,22,33);
            Check.Bytes(Convert.FromHexString("01D4010000020000000003000100000000040002000000"),ack.Body);
            AssertBag((await Expected(socket,0,13,33)).Body,468,4);revision=fixture.Account.Selected!.Revision;
            await Send(socket,22,batch,33);Check.Bytes(ack.Body,(await Expected(socket,1,22,33)).Body);
            AssertBag((await Expected(socket,0,13,33)).Body,468,4);Check.Equal(revision,fixture.Account.Selected!.Revision);
        }
        await using(var restarted=await Fixture.Create(folder,commerce:catalog))
        {using var socket=await restarted.Open();AssertBag((await Enter(socket)).Body,468,4);}
    }
}
