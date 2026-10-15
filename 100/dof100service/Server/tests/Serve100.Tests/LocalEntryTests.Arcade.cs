using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static async Task DuelArcadeEntrance()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(duelChannels:true,towns:new SyntheticDuelRoutes(),storeFactory:s=>observed=new(s));
        ushort id;
        using(var seed=await Open(f))
        {
            await List(seed);id=await Create(seed,"ARCADEENTRY",2);
            await Send(seed,3,[1],3);await ReadExpected(seed,1,3,3);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        Sql(f.Database,"UPDATE local_entry_characters SET level=100 WHERE id="+id);
        using var client=await Client(f.Server.GameChannelPort(252));
        await ReadExpected(client,1,1,0);
        await Send(client,4,[0,0],1);await ReadExpected(client,1,4,1);await ReadExpected(client,0,1378,1);
        // Native Arcade button: town10/area4/x550/y300/facing5, origin10/0,
        // zero ordinary-transition fields. Keep this vector independent of writers.
        byte[] request=Convert.FromHexString("0A0000000426022C01050A00000000000000000000");
        await Send(client,36,request,2);
        Check.Bytes([0,0,0,10,0,0,0,4],(await ReadExpected(client,1,36,2)).Body);
        await Send(client,120,[],3);await ReadDuelInitialization(client,3,id,0);
        var owner=f.GameSessions.Last();var account=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        string rows=DatabaseRows(f.Database);int writes=observed!.PreparedWrites;
        foreach(ushort sequence in new ushort[]{4,4})
        {
            await Send(client,36,request,sequence);
            var area=await ReadExpected(client,0,23,sequence);
            var town=await ReadExpected(client,0,24,sequence);
            Check.Equal((byte)10,town.Body[0]);Check.Equal((byte)4,town.Body[1]);
            Check.Equal(id,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(4)));
            Check.Equal((ushort)550,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(6)));
            Check.Equal((ushort)300,BinaryPrimitives.ReadUInt16LittleEndian(town.Body.AsSpan(8)));
            Check.Equal(LocalDuelEntryRules.ArcadeEntrance,owner.Snapshot.Get<LocalChannelState>()!.Position!);
        }
        foreach(var (offset,value) in new[]{(0,(byte)38),(4,(byte)0),(5,(byte)0),(9,(byte)7),(10,(byte)38),(14,(byte)2),(19,(byte)5)})
        {
            byte[] invalid=(byte[])request.Clone();invalid[offset]=value;
            await Send(client,36,invalid,5);
            var rejected=await ReadExpected(client,1,36,5);Check.Equal((byte)0,rejected.Body[0]);
            Check.Equal(LocalDuelEntryRules.ArcadeEntrance,owner.Snapshot.Get<LocalChannelState>()!.Position!);
        }
        await Send(client,120,[],6);await ReadExpected(client,1,120,6);await ReadExpected(client,0,2,6);
        Check.True(ReferenceEquals(account,owner.Snapshot.Get<LocalAccountSnapshot>()));
        Check.Equal(rows,DatabaseRows(f.Database));Check.Equal(writes,observed.PreparedWrites);
    }
}
