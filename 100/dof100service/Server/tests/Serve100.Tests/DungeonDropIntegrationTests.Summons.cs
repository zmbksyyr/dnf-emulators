using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private static async Task SummonDeathTcp(bool loseCommit=false)
    {
        var template=PotionTests.Template(8008);var potions=new LocalPvfPotionCatalog();
        Check.True(potions.Prepare(template,NativeApcPotionTests.ResourceText));
        await using var f=await Fixture.Create(potions:potions);using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"SUMMONTCP",2);
        // Independent fixture seed before selection loads inventory into the owner.
        using(var db=Database(f.Database))using(var sql=db.CreateCommand())
        {
            sql.CommandText="INSERT INTO local_item_assets(character_id,instance_id,template_json,count,location,slot,attributes_json,raw119,detail) VALUES($id,$uid,$template,1,0,65,$attributes,zeroblob(119),X'')";
            sql.Parameters.AddWithValue("$id",id);sql.Parameters.AddWithValue("$uid",Guid.NewGuid().ToString("N"));
            sql.Parameters.AddWithValue("$template",JsonSerializer.Serialize(template));sql.Parameters.AddWithValue("$attributes",JsonSerializer.Serialize(new LocalItemAttributes(0,0)));
            Check.Equal(1,sql.ExecuteNonQuery());
        }
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] report=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(report,402);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(4),ushort.MaxValue);report[30]=1;
        Convert.FromHexString("11F1180055000000000000000100").CopyTo(report,31);
        await LocalEntryTests.Send(socket,39,report,20);
        Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(socket,1,39,20)).Body);
        var owner=f.Owner;var before=f.Account;
        f.Faults.LoseNextCommit=loseCommit;
        await LocalEntryTests.Send(socket,44,Convert.FromHexString("410000796C0000481F000000000000"),21);
        if(loseCommit)
        {
            using(var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try{Check.Equal(0,await socket.ReceiveAsync(new byte[1],SocketFlags.None,timeout.Token));}
                catch(SocketException){Check.True(true);}
            }
            await owner.Completion.WaitAsync(TimeSpan.FromSeconds(10));await Check.Eventually(()=>f.Server.ActiveConnections==0);
            Check.True(ReferenceEquals(f.Faults.Error,owner.UncertainCommit!.Cause));Check.True(!owner.Snapshot.Active);
            Check.Equal(before,owner.Snapshot.Get<LocalAccountSnapshot>()!);
            Check.True(owner.Snapshot.Get<LocalDungeonState>()!.NativeSummon is null);
            Check.True(!f.Sink.Traces.Any(t=>t.Outcome=="Sent"&&t.Opcode==44&&t.Payload?.Sequence==21));
            using var reconnect=await f.Open();await LocalEntryTests.List(reconnect,30);await SelectTown(f,reconnect,id,31);
            Check.True(f.Assets.Items.IsEmpty);Check.Equal(1,f.Assets.Receipts.Count);Check.True(f.Run.NativeSummon is null);
            await LocalEntryTests.Send(reconnect,39,report,50);
            Check.Bytes([0,0x92,1],(await LocalEntryTests.ReadExpected(reconnect,1,39,50)).Body);
            await Barrier(reconnect,51);Check.True(f.Run.DeadActors.IsEmpty);return;
        }
        Check.Bytes(Convert.FromHexString("01410000796C0000481F000000000000"),(await LocalEntryTests.ReadExpected(socket,1,44,21)).Body);
        Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[65]),(await LocalEntryTests.ReadExpected(socket,0,14,21)).Body);
        Check.True(f.Run.NativeSummon is {Actor:0});Check.True(f.Assets.Items.IsEmpty);Check.Equal(1,f.Assets.Receipts.Count);
        byte[] notice=await Kill(socket,report,22,10);AssertGroundNotice(notice,402,id,0x01920001,1,ItemReward);
        Check.Equal((ushort)24,f.Run.NativeSummon!.Actor);Check.Equal(2,f.Assets.Receipts.Count);
        long revision=f.Character.Revision;
        await LocalEntryTests.Send(socket,39,report,23);
        Check.Bytes(Convert.FromHexString("920100000000FF00"),(await LocalEntryTests.ReadExpected(socket,0,38,23)).Body);
        await Barrier(socket,24);Check.Equal(revision,f.Character.Revision);Check.Equal(1,f.Drops.Calls);
        BinaryPrimitives.WriteUInt32LittleEndian(report,403);report[33]=25;
        await LocalEntryTests.Send(socket,39,report,25);
        Check.Bytes([0,0x93,1],(await LocalEntryTests.ReadExpected(socket,1,39,25)).Body);
        report[33]=24;notice=await Kill(socket,report,26,20);AssertGroundNotice(notice,403,id,0x01930001,2,GoldReward);
        Check.True(f.Run.ClearedRooms.Contains((0,0)));Check.Equal(2,f.Drops.Calls);
    }
}
