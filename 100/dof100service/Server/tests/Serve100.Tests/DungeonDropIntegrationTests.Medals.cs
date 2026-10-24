using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net.Sockets;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class DungeonDropIntegrationTests
{
    private sealed class MedalDropsCatalog : ILocalDungeonDropCatalog
    {
        private readonly LocalIndependentDropCatalog _catalog=LocalIndependentDropCatalog.Parse("[independent drop]\n"
            +"0 101 100380021 100000000 100000000 100000000 100000000 100000000 1 1 1 1 1 0 0 -1 2\n[/independent drop]",[MedalDropTests.Template]);
        public string Hash=>_catalog.Hash;
        public ImmutableArray<LocalDungeonDropReward> Roll(LocalDungeonState run,ushort actor,LocalDungeonMonster monster)=>_catalog.Roll(run,actor,monster);
    }
    private static async Task MedalDrops()
    {
        await using var f=await Fixture.Create(dropCatalog:new MedalDropsCatalog());using var socket=await f.Open();
        await LocalEntryTests.List(socket);ushort id=await LocalEntryTests.Create(socket,"MEDALDROP",2);
        await SelectTown(f,socket,id,3);await Enter(f,socket,id,6);
        byte[] death=Death(402,id),notice=await Kill(socket,death,20,10);
        var drop=f.Run.GroundDrops[0x01920001];var reward=drop.Reward;
        Check.Equal(MedalDropTests.Template,reward.Template);Check.Equal((ushort)0,reward.Durability);
        AssertGroundNotice(notice,402,id,0x01920001,1,reward);Check.True(f.Assets.Items.IsEmpty);
        long revision=f.Character.Revision;SealFailure(f,true);
        await LocalEntryTests.Send(socket,43,ItemPickup,22);Check.Bytes([0,4,0],(await LocalEntryTests.ReadExpected(socket,1,43,22)).Body);
        await Barrier(socket,23);Check.Equal(revision,f.Character.Revision);Check.Equal(drop,f.Run.GroundDrops[drop.ObjectKey]);
        Check.True((await f.Store.ReadAssetsAsync(f.Account,f.Token)).Items.IsEmpty);SealFailure(f,false);
        byte[] core=Core(9,100380021,reward.QualitySeed,0);
        await PickOrdinaryGroundItem(socket,id,24,core,false);var item=f.Assets.Items.Single();var uid=item.InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal((ushort)0,item.Attributes.Durability);Check.Equal(MedalDropTests.Template,item.Template);
        Check.True(item.Detail.IsEmpty);revision=f.Character.Revision;
        await PickOrdinaryGroundItem(socket,id,26,core,true);Check.Equal(revision,f.Character.Revision);Check.Equal(uid,f.Assets.Items.Single().InstanceId);
        var durable=await f.Store.ReadAssetsAsync(f.Account,f.Token);Check.Equal(2,durable.Receipts.Count);
        socket.Dispose();await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var reconnect=await f.Open();await LocalEntryTests.List(reconnect);await SelectTown(f,reconnect,id,40);
        var restored=f.Assets.Items.Single();Check.Equal(uid,restored.InstanceId);Check.Equal(MedalDropTests.Template,restored.Template);
        Check.Equal(item.Attributes,restored.Attributes);Check.Bytes(item.Raw119.ToArray(),restored.Raw119.ToArray());
        Check.Equal(2,f.Assets.Receipts.Count);
    }
    private static async Task PickOrdinaryGroundItem(Socket socket,ushort id,ushort seq,byte[] core,bool replay)
    {
        await LocalEntryTests.Send(socket,43,ItemPickup,seq);Check.Bytes([1],(await LocalEntryTests.ReadExpected(socket,1,43,seq)).Body);
        if(!replay)
        {
            var expected=new byte[19];ItemPickup.AsSpan(0,4).CopyTo(expected);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(4),id);
            BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(14),id);BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(16),9);
            Check.Bytes(expected,(await LocalEntryTests.ReadExpected(socket,0,39,seq)).Body);
        }
        var update=(await LocalEntryTests.ReadExpected(socket,0,14,seq)).Body;
        Check.Equal(122,update.Length);Check.Bytes(new byte[]{0,1,0},update.AsSpan(0,3).ToArray());Check.Bytes(core,update.AsSpan(3).ToArray());
        var bag=(await LocalEntryTests.ReadExpected(socket,0,13,seq)).Body;
        Check.Equal((ushort)3,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));Check.Equal(362,bag.Length);
        Check.Bytes(core,bag.AsSpan(5+2*119,119).ToArray());
    }
}
