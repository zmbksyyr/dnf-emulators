using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Dnf100.Multiplayer;

internal static class SharedDungeonWorldTests
{
    internal static NativeDungeonRoom[] Fixture()
    {
        using var document=JsonDocument.Parse(typeof(SharedDungeonWorldTests).Assembly.GetManifestResourceStream("Dnf100.NativeDungeonFixture")!);
        return document.RootElement.GetProperty("members").EnumerateArray().Select(m=>new NativeDungeonRoom(Convert.FromHexString(m.GetProperty("roomHex").GetString()!))).ToArray();
    }
    internal static async Task Run()
    {
        var rooms=Fixture();var a=Guid.NewGuid();var b=Guid.NewGuid();
        void Check(bool condition,string label){if(!condition)throw new Exception(label);}
        void Reject(Action operation,string label){try{operation();}catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException){return;}throw new Exception(label);}
        Check(rooms[0].SameWorld(rooms[1])&&rooms[0].Seed!=rooms[1].Seed,"Native fixture must have one topology and different native seeds");
        var bytes=rooms[0].Project(123,0,rooms[0].Actors.ToDictionary(m=>m.NativeId,m=>m.NativeId));
        for(int cut=0;cut<bytes.Length;cut++){var partial=bytes.AsSpan(0,cut).ToArray();Reject(()=>new NativeDungeonRoom(partial),"Truncated room was admitted");}
        var malformed=bytes.Concat(new byte[]{1}).ToArray();Reject(()=>new NativeDungeonRoom(malformed),"Nonzero padding was admitted");
        var duplicate=bytes.ToArray();BinaryPrimitives.WriteUInt16LittleEndian(duplicate.AsSpan(19+22+6),rooms[0].Actors[0].NativeId);Reject(()=>new NativeDungeonRoom(duplicate),"Duplicate native actor was admitted");
        var wrongMap=bytes.ToArray();wrongMap[14]^=1;var wrong=new NativeDungeonRoom(wrongMap);
        using var privateStream=new MemoryStream();privateStream.Write(bytes.AsSpan(0,19+22*rooms[0].Actors.Length));privateStream.WriteByte(1);var obj=new byte[21];BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(1),32769);privateStream.Write(obj);privateStream.Write(bytes.AsSpan(19+22*rooms[0].Actors.Length+1));var withPrivate=new NativeDungeonRoom(privateStream.ToArray());
        Check(withPrivate.SameWorld(rooms[1]),"Private drop must not change shared topology");
        var world=new SharedDungeonWorld([new(a,32768,1),new(b,5,3)]);
        Reject(()=>world.Defeat(a,32770),"Preparing run accepted a kill");Check(!world.Prepare(a,withPrivate),"Published a partially prepared run");
        Reject(()=>world.Prepare(b,wrong),"Different native maps were admitted");Reject(()=>world.Projection(a),"Partial room projection leaked");
        Check(world.Prepare(b,rooms[1]),"Native preparation barrier failed");
        var x=new NativeDungeonRoom(world.Projection(a));var y=new NativeDungeonRoom(world.Projection(b));
        Check(x.Seed==y.Seed&&x.Seed==123&&x.Map==y.Map,"Shared seed/topology differs");
        Check(x.Actors.Select(m=>m.NativeId).SequenceEqual(y.Actors.Select(m=>m.NativeId))&&x.Actors[0].NativeId==32770,"World identities collide with an admitted actor or private object");
        Check(world.Projection(a)[x.SlotOffset]==1&&world.Projection(b)[y.SlotOffset]==3&&x.PrivateObjectKeys.SequenceEqual(new uint[]{32769})&&y.PrivateObjectKeys.Length==0,"Stable party slots or private object ownership changed");
        var shared=new SharedDungeonWorld([new(a,32768,1),new(b,5,3)],bindAllPartyMembers:true);
        shared.Prepare(a,withPrivate);shared.Prepare(b,rooms[1]);
        Check(new[]{a,b}.All(id=>new NativeDungeonRoom(shared.Projection(id)).PartySlot==NativeDungeonRoom.AllPartyMembers&&
            shared.CachedProjection(id)[15]==NativeDungeonRoom.AllPartyMembers),"Shared rooms must bind all actors on entry and revisit");
        Reject(()=>shared.MemberLocation(a,b),"Remote party slot was announced before the load barrier");
        shared.Loaded(a);shared.Loaded(b);
        var remote=shared.MemberLocation(a,b);
        Check(remote.Length==16&&remote[13]==0&&remote[14]==0&&remote[15]==3&&shared.MemberLocation(b,a)[15]==1&&
            BinaryPrimitives.ReadUInt32LittleEndian(remote.AsSpan(3))==x.Seed,"Remote slot used the wrong member, seed or load kind");
        Reject(()=>shared.MemberLocation(a,a),"Local scene was reloaded as a remote slot");
        shared.RemoveMember(b);
        Reject(()=>shared.MemberLocation(a,b),"Removed slot remained visible in the old room");
        shared.Retire();
        Reject(()=>world.Defeat(a,x.Actors[0].NativeId),"Kill accepted before everyone loaded");Check(!world.Loaded(a)&&!world.Loaded(a),"Duplicate receipt satisfied loading barrier");Check(world.Loaded(b)&&!world.Loaded(b),"Loading activation differs");
        Reject(()=>world.Defeat(Guid.NewGuid(),x.Actors[0].NativeId),"Unadmitted session changed shared state");Reject(()=>world.Defeat(a,999),"Unowned monster changed shared state");
        var facts=new ConcurrentBag<SharedDungeonWorld.DeathFact>();await Task.WhenAll(Enumerable.Range(0,64).Select(i=>Task.Run(()=>{var fact=world.Defeat(i%2==0?a:b,x.Actors[0].NativeId);if(fact is not null)facts.Add(fact);})));Check(facts.Count==1,"Concurrent deaths created duplicate facts");var first=facts.Single();
        Reject(()=>world.Applied(a,first.Id),"Unclaimed private effect was acknowledged");
        int claims=0;await Task.WhenAll(Enumerable.Range(0,32).Select(_=>Task.Run(()=>{if(world.Claim(a,first.Id))Interlocked.Increment(ref claims);})));Check(claims==1,"Private effect was dispatched more than once");
        Check(world.Applied(a,first.Id)&&!world.Applied(a,first.Id),"Private effect receipt is not idempotent");world.NativeCleared(a);world.NativeCleared(b);Reject(()=>world.BeginSettlement(),"Settlement ignored a pending private effect");
        Check(world.NativeActor(a,x.Actors[0].NativeId)==rooms[0].Actors[0].NativeId&&world.NativeActor(b,x.Actors[0].NativeId)==rooms[1].Actors[0].NativeId,"Native entity routing differs");
        Check(world.Claim(b,first.Id)&&world.Applied(b,first.Id),"Second member did not consume the shared fact");world.BeginSettlement();Check(world.CurrentPhase==SharedDungeonWorld.Phase.Settling,"Settlement barrier did not commit");world.Retire();Reject(()=>world.Projection(a),"Retired room projection remained visible");Reject(()=>world.NativeActor(a,x.Actors[0].NativeId),"Retired actor mapping remained valid");Reject(()=>world.Defeat(a,x.Actors[0].NativeId),"Retired run accepted a late kill");
        var uncleared=new SharedDungeonWorld([new(a,3,0),new(b,5,1)]);uncleared.Prepare(a,rooms[0]);uncleared.Prepare(b,rooms[1]);uncleared.Loaded(a);uncleared.Loaded(b);uncleared.NativeCleared(a);Reject(()=>uncleared.BeginSettlement(),"Settlement accepted a missing native clear receipt");
        for(int count=2;count<=4;count++){
            var roster=Enumerable.Range(0,count).Select(i=>new SharedDungeonWorld.Member(Guid.NewGuid(),(ushort)(100+i),(byte)i)).ToArray();var run=new SharedDungeonWorld(roster);
            foreach(var member in roster)run.Prepare(member.Session,rooms[0]);foreach(var member in roster)run.Loaded(member.Session);
            var entity=new NativeDungeonRoom(run.Projection(roster[0].Session)).Actors[0].NativeId;var death=run.Defeat(roster[0].Session,entity)!;
            foreach(var member in roster){Check(run.Claim(member.Session,death.Id)&&run.Applied(member.Session,death.Id),"Member effect bit differs");run.NativeCleared(member.Session);}run.BeginSettlement();run.Retire();
        }
        Console.WriteLine(JsonSerializer.Serialize(new{sharedDungeonWorldPassed=true,nativeFixtureRooms=2,memberCounts=new[]{2,3,4},truncationRejected=true,loadingBarrier=true,canonicalActors=true,privateObjectIsolation=true,concurrentDeathReports=64,createdDeathFacts=facts.Count,consumerClaimsExactlyOnce=true,nativeClearBarrier=true,retiredGenerationRejected=true,productionEnabled=false}));
    }
}
