using System.Buffers.Binary;
using System.Reflection;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class NativeGroundNoticeTests
{
    internal static byte[] Fixture(ushort actor,uint nativeKey)
    {
        var builder=Assembly.Load("DfoServer").GetType("DfoServer.Network.Builders.Client100MainItemListBodyBuilder",true)!;
        var row=(byte[])builder.GetMethod("A",BindingFlags.Static|BindingFlags.NonPublic,null,[typeof(short),typeof(int),typeof(int)],null)!.Invoke(null,[(short)0,0,17])!;
        var body=new byte[9+NativeGroundNotice.RowLength];BinaryPrimitives.WriteUInt16LittleEndian(body,actor);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),1);BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),nativeKey);row.CopyTo(body,8);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(161),ushort.MaxValue);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(163),actor);body[^3]=255;return body;
    }
    internal static byte[] Gold(ushort key,ushort actor,int amount,byte slot)
    {
        var builder=Assembly.Load("DfoServer").GetType("DfoServer.Network.Builders.Client100GroundItemBodyBuilder",true)!;
        return (byte[])builder.GetMethod("A",BindingFlags.Static|BindingFlags.NonPublic,null,[typeof(ushort),typeof(ushort),typeof(int),typeof(byte)],null)!.Invoke(null,[key,actor,amount,slot])!;
    }
    internal static byte[] ObservedGold(ushort key,ushort actor,int amount,byte slot){var result=new byte[55];BinaryPrimitives.WriteUInt32LittleEndian(result,key);BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(4),actor);int at=6+5*slot;result[at]=1;BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(at+1),(uint)amount);result[at+5]=1;return result;}
    internal static void Run()
    {
        void Check(bool valid,string message){if(!valid)throw new Exception(message);}
        void Reject(Action work,string message){try{work();}catch(InvalidDataException){return;}throw new Exception(message);}
        var fixture=Fixture(4,3);var source=fixture.Concat(new byte[2]).ToArray();var notice=new NativeGroundNotice(source);
        var space=new SceneKeySpace([3,5,32768,32769]);var a=new PrivateSceneKeys(space);var b=new PrivateSceneKeys(space);var projected=new NativeGroundNotice(notice.Project(32769,a));var second=new NativeGroundNotice(notice.Project(32769,b));uint key=projected.Keys.Single();uint other=second.Keys.Single();
        Check(projected.Actor==32769&&key==32770&&other==32771&&source.AsSpan(0,fixture.Length).SequenceEqual(fixture),"Private drop mapping collided with scene actors or changed native input");
        Reject(()=>b.BeginPickup(key),"A member could claim another member's private drop");Check(a.BeginPickup(key)==3,"Private drop did not reverse to its native key");Reject(()=>a.BeginPickup(key),"Pending private pickup could be submitted twice");a.Complete(key,3,false);Check(a.BeginPickup(key)==3,"Failed native pickup could not retry");a.Complete(key,3,true);Reject(()=>a.BeginPickup(key),"Consumed private pickup replayed");Reject(()=>a.Announce(3,fixture.AsSpan(8,157)),"A consumed native key was reused");
        for(int length=0;length<fixture.Length;length++)Reject(()=>new NativeGroundNotice(fixture.AsSpan(0,length).ToArray()),"Truncated item row was admitted");
        var corrupt=fixture.ToArray();corrupt[^3]=0;Reject(()=>new NativeGroundNotice(corrupt),"Malformed ground trailer was admitted");
        for(byte slot=0;slot<4;slot++){var native=Gold(3,5,17,0);var padded=new byte[48];native.CopyTo(padded,0);var mapped=NativeGroundNotice.PickupNotice(padded,3,32771,5,slot);Check(mapped.SequenceEqual(Gold(32771,5,17,slot)),"Currency notification differs from supplied native party-slot builder");}
        using var fixtureJson=JsonDocument.Parse(typeof(NativeGroundNoticeTests).Assembly.GetManifestResourceStream("Dnf100.NativeGoldFixture")!);var captured=Convert.FromHexString(fixtureJson.RootElement.GetProperty("nativeHex").GetString()!);Check(captured.Length==56&&captured.AsSpan(0,55).SequenceEqual(ObservedGold(1,3,43,0)),"Actual NativeAOT gold fixture differs");
        for(byte slot=0;slot<4;slot++){var mapped=NativeGroundNotice.PickupNotice(captured,1,32772,3,slot);Check(mapped.SequenceEqual(ObservedGold(32772,3,43,slot)),"Actual native gold component metadata or party slot changed");}
        var request=new byte[24];BinaryPrimitives.WriteUInt32LittleEndian(request,32771);request[6]=41;request[12]=15;var mappedRequest=NativeGroundNotice.PickupRequest(request,3);Check(BinaryPrimitives.ReadUInt32LittleEndian(mappedRequest)==3&&mappedRequest.AsSpan(4).SequenceEqual(request.AsSpan(4,16)),"Pickup mapping changed reach telemetry");
        corrupt=request.ToArray();corrupt[23]=1;Reject(()=>NativeGroundNotice.PickupRequest(corrupt,3),"Invalid pickup padding was admitted");
        var goldBody=new byte[48];Gold(3,5,17,0).CopyTo(goldBody,0);Reject(()=>NativeGroundNotice.PickupNotice(goldBody,4,32771,5,1),"Foreign native pickup receipt was accepted");
        var roomKeys=new PrivateSceneKeys(space);roomKeys.ActivateRoom(Guid.NewGuid());ushort oldRoom=roomKeys.Announce(6,[1,2,3]);roomKeys.ActivateRoom(Guid.NewGuid());Reject(()=>roomKeys.BeginPickup(oldRoom),"An earlier room's private drop remained claimable");ushort newRoom=roomKeys.Announce(6,[1,2,3]);Check(newRoom!=oldRoom&&roomKeys.BeginPickup(newRoom)==6,"Native room-local key reuse aliased a retired world identity");
        var stable=new PrivateSceneKeys(space);var firstRoom=Guid.NewGuid();var secondRoom=Guid.NewGuid();
        stable.ActivateRoom(firstRoom);ushort firstKey=stable.Announce(9,[4,5,6]);
        stable.ActivateRoom(secondRoom);ushort secondKey=stable.Announce(9,[7,8,9]);
        stable.ActivateRoom(firstRoom);Check(stable.Announce(9,[4,5,6])==firstKey,"Returning after room-local key reuse changed the original private key");
        Reject(()=>stable.Announce(9,[7,8,9]),"Another room's drop fingerprint replaced the original");
        Check(stable.BeginPickup(firstKey)==9,"Returning drop lost its native route");
        stable.ActivateRoom(secondRoom);Reject(()=>stable.Complete(firstKey,9,true),"A late receipt committed against another active room");
        Check(stable.Announce(9,[7,8,9])==secondKey,"A rejected old receipt changed the active room");
        stable.ActivateRoom(firstRoom);stable.Complete(firstKey,9,true);
        stable.ActivateRoom(secondRoom);stable.ActivateRoom(firstRoom);
        Reject(()=>stable.Announce(9,[4,5,6]),"Room revisits resurrected a consumed private drop");
        Reject(()=>stable.BeginPickup(firstKey),"Room revisits allowed a consumed pickup to replay");
        Console.WriteLine(JsonSerializer.Serialize(new{nativeGroundNoticePassed=true,supplied100ItemBuilderFixture=true,legacyGoldSlotComparison=true,actualNativeGoldFixture56Bytes=true,actual100ClientReaderChecked=true,goldComponentMetadataPreserved=true,privateMemberIsolation=true,worldIdentityCollisionPrevented=true,pickupReplaysRejected=true,roomLocalKeyReuseKeepsOriginalBinding=true,consumedRevisitRejected=true,lateForeignRoomReceiptRejected=true,nativeFailureRetry=true,telemetryPreserved=true,unsupportedExtendedRowsRejected=true}));
    }
}
