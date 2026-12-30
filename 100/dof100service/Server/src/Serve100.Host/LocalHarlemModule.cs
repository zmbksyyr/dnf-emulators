using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal sealed class LocalHarlemModule(ILocalDungeonCatalog catalog,ILocalAssetsStore store):IFrameHandler
{
    internal static KeyValuePair<RouteKey,IFrameHandler> Route(ILocalDungeonCatalog catalog,ILocalAssetsStore store)=>
        new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1539),new LocalHarlemModule(catalog,store));

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var snapshot=context.Session.Snapshot;
        uint mission=0;
        if(packet.Body.Length==4&&snapshot.Get<LocalAccountSnapshot>() is {Phase:LocalEntryPhase.TownReady,
                Selected:{Town:54,Area:2,Level:>=95} character} account
            &&snapshot.Get<LocalDungeonState>()?.Phase is null or LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)
        {
            uint parent=BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            var assets=await store.ReadAssetsAsync(account,token);
            var daily=LocalHarlemDaily.Read(assets,DateTimeOffset.UtcNow);
            uint chosen=daily.Choose(parent,Random.Shared.Next(5));
            if(chosen!=0&&catalog.AvailableForCharacter(49,character).Contains(chosen))mission=chosen;
        }
        byte[] body=mission==0?[0,1,0]:new PacketWriter(9).U8(1).U32(mission).U32(0).Bytes();
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1539,packet.Sequence,body),token);
        return new(mission==0?"AssaultUnavailable":"AssaultSelected");
    }

    internal static async ValueTask PublishAsync(RouteContext context,ushort sequence,LocalAssetsSnapshot assets,CancellationToken token)
    {
        var daily=LocalHarlemDaily.Read(assets,DateTimeOffset.UtcNow);
        ValueTask Notice(ushort opcode,byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(
            PacketDirection.ServerToClient,0,opcode,sequence,body),token);
        await Notice(1524,[(byte)Math.Min(3,daily.Assault),(byte)Math.Min(1,daily.Hidden),(byte)daily.Weekday,0,0]);
        await Notice(1533,Dawn(daily));
        foreach(var (id,left) in daily.Remaining())await Notice(537,LocalEvildomWarPackets.Remaining(id,left,0));
    }

    internal static byte[] Dawn(LocalHarlemDaily daily)
    {
        var packet=new byte[8+0x104];
        BinaryPrimitives.WriteInt32LittleEndian(packet,2+daily.Extra);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(4),0x104);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(12),530);
        BinaryPrimitives.WriteInt32LittleEndian(packet.AsSpan(16),Math.Min(daily.Dawn,2+daily.Extra));
        return packet;
    }
}
