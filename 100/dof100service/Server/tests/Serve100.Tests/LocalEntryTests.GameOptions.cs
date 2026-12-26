using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalEntryTests
{
    private static byte[] GameOptionRequest(bool repeat)
    {
        // Independent synthetic native block: 186 U16 values; rapid attack is index52.
        var body=new byte[376];body[0]=0x74;body[1]=1;body[4]=1;
        body[4+52*2]=(byte)(repeat?1:0);body[^2]=0x34;body[^1]=0x12;
        return body;
    }
    private static Task GameOptionVectors()
    {
        var request=GameOptionRequest(true);var data=LocalGameOptionPackets.ReadSave(request);
        Check.Equal((ushort)197,LocalGameOptionPackets.SaveOpcode);Check.Equal((ushort)173,LocalGameOptionPackets.NotificationOpcode);
        Check.Bytes(request[4..],data.ToArray());
        var restored=LocalGameOptionPackets.Restore(data.AsSpan());
        Check.Bytes(restored,LocalGameOptionPackets.ChangedRestore([],data.AsSpan())!);
        Check.True(LocalGameOptionPackets.ChangedRestore(data.AsSpan(),data.ToArray()) is null);
        var changed=data.ToArray();changed[^2]++;
        Check.Bytes(LocalGameOptionPackets.Restore(changed),LocalGameOptionPackets.ChangedRestore(data.AsSpan(),changed)!);
        Check.Equal(384,restored.Length);Check.Bytes(request,restored[..376]);Check.Bytes(new byte[8],restored[376..]);
        foreach(var body in new[]{Array.Empty<byte>(),request[..^1],request.Concat(new byte[]{0}).ToArray(),new byte[376]})
            Check.Throws<ProtocolException>(()=>LocalGameOptionPackets.ReadSave(body));
        Check.Throws<ArgumentException>(()=>LocalGameOptionPackets.Restore(new byte[371]));
        // 成品服抓包：选项 1=0、55=0、74=1 时 N2 Mode0 的标志为 08。
        static byte Flags(byte effect,byte common,byte awakening)
        {var options=new byte[372];options[2]=effect;options[110]=common;options[148]=awakening;return LocalGameOptionPackets.DisplayFlags(options);}
        Check.Equal((byte)0x08,Flags(0,0,1));Check.Equal((byte)0x18,Flags(0,0,0));Check.Equal((byte)0x00,Flags(0,1,1));
        Check.Equal((byte)0x0A,Flags(1,0,1));Check.Equal((byte)0x28,Flags(2,0,1));Check.Equal((byte)0x48,Flags(3,0,1));
        Check.Equal((byte)0x08,LocalGameOptionPackets.DisplayFlags([]));
        Check.Bytes([0x34,0x12,0x18],LocalGameOptionPackets.Display(0x1234,0x18));
        return Task.CompletedTask;
    }
    private static async Task GameOptionRoundTrip()
    {
        LeaseReadGateStore? observed=null;
        await using var f=await Fixture.Create(storeFactory:s=>observed=new(s));
        using(var client=await Open(f))
        {
            await List(client);var id=await Create(client,"OPTIONA",2);await EnterTown(client,3,id);
            var owner=f.GameSessions.Last();var before=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var request=GameOptionRequest(true);
            await Send(client,197,request,40);await SaveBarrier(client,41);
            var saved=owner.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Bytes(request[4..],saved.GameOptions.ToArray());Check.Equal(System.Text.Json.JsonSerializer.Serialize(before.Selected),System.Text.Json.JsonSerializer.Serialize(saved.Selected));
            Check.Equal(before.Phase,saved.Phase);Check.Equal(before.AssetRevision,saved.AssetRevision);
            int writes=observed!.PreparedWrites;
            await Send(client,197,request,42);await SaveBarrier(client,43);Check.Equal(writes,observed.PreparedWrites);
            Check.True(!f.Sink.Traces.Any(t=>t.Opcode==197 && t.Outcome=="Sent"));
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using(var next=await Open(f))
        {
            var packet=await ReadExpected(next,0,173,0);Check.Bytes(GameOptionRequest(true),packet.Body[..376]);
            Check.Bytes(new byte[8],packet.Body[376..]);
            await Send(next,197,GameOptionRequest(false),44);await SaveBarrier(next,45);
        }
        await Check.Eventually(()=>f.Server.ActiveConnections==0);
        using var final=await Open(f);Check.Bytes(GameOptionRequest(false),(await ReadExpected(final,0,173,0)).Body[..376]);
        // A heartbeat is ordered after the save and has no character/phase mutation.
        static async Task SaveBarrier(System.Net.Sockets.Socket socket,ushort sequence)
        {
            await Send(socket,1715,new byte[17],sequence);await ReadExpected(socket,1,1715,sequence);
        }
    }
    private static async Task GameOptionRollback()
    {
        await using var f=await Fixture.Create();using var client=await Open(f);
        var session=f.GameSessions.Last();var before=session.Snapshot.Get<LocalAccountSnapshot>()!;
        var data=ImmutableArray.CreateRange(GameOptionRequest(true)[4..]);
        using(var canceled=await f.Store.PrepareSaveAsync(before,before with {GameOptions=data},false,default)){}
        Check.Equal(0,(await f.Store.ReadLocalEntryAsync(session.Id,before.Epoch,default)).GameOptions.Length);
        Sql(f.Database,"CREATE TRIGGER fail_options BEFORE UPDATE OF game_options ON local_entry_accounts BEGIN SELECT RAISE(ABORT,'options prepare failure'); END;");
        var failed=await session.SubmitAsync(new LocalSaveGameOptionsCommand(data));
        Check.Equal(LocalEntryStatus.PersistenceFailure,((LocalEntryOutcome)failed.Outcome!).Status);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Sql(f.Database,"DROP TRIGGER fail_options; CREATE TABLE option_parent(id INTEGER PRIMARY KEY); CREATE TABLE option_child(id INTEGER REFERENCES option_parent(id) DEFERRABLE INITIALLY DEFERRED); CREATE TRIGGER fail_options AFTER UPDATE OF game_options ON local_entry_accounts BEGIN INSERT INTO option_child VALUES(999); END;");
        failed=await session.SubmitAsync(new LocalSaveGameOptionsCommand(data));
        Check.Equal("Commit",((LocalEntryOutcome)failed.Outcome!).FailurePhase);
        Check.Equal(before,session.Snapshot.Get<LocalAccountSnapshot>());
        Check.Equal(0L,Scalar(f.Database,"SELECT length(game_options) FROM local_entry_accounts"));
        Sql(f.Database,"DROP TRIGGER fail_options;");
        using var replacement=await Open(f);
        try{using var stale=await f.Store.PrepareSaveAsync(before,before with {GameOptions=data},false,default);throw new Exception("Retired owner saved options");}
        catch(LocalEntryLeaseException){}
        Check.Equal(0L,Scalar(f.Database,"SELECT length(game_options) FROM local_entry_accounts"));
    }
}
