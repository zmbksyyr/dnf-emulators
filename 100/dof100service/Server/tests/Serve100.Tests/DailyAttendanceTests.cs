using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class DailyAttendanceTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("DailyAttendance event 2586 captured first-day claim persists without reward and replays",Run);
    }
    private sealed class CharacterTemplates:ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    // Bootstrap also asks the support-gift and adventure modules for their
    // projections. Those features are unrelated here; leave them at defaults
    // and persist nothing.
    private sealed class AuxiliaryFixtures(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalSupportCommand or LocalAdventureCommand
                ?ValueTask.FromResult(new CommandEffect("AuxiliaryFixture"))
                :inner.ExecuteAsync(command,context,token);
    }
    private static GameSession NewSession(SqliteStateStore store)
        =>new(8,new AuxiliaryFixtures(new LocalDailyAttendanceExecutor(store,
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new CharacterTemplates())))));
    private static async Task Enter(GameSession session,bool create)
    {
        IEnumerable<SessionCommand> commands=new SessionCommand[]{new LocalLoginCommand(),new LocalListCommand()};
        if(create)commands=commands.Append(new LocalCreateCommand(0,"签到验收"));
        commands=commands.Concat(new SessionCommand[]{new LocalSelectCommand(0),new LocalTownSyncCommand(),new LocalTownSyncCommand()});
        foreach(SessionCommand command in commands)
        {
            var result=await session.SubmitAsync(command);
            Check.True(result.Status is not ("Invalid" or "Rejected"),$"{command.GetType().Name} returned {result.Status}");
        }
    }
    private static WirePacket ClientPacket(byte[] body,ushort sequence=33)
        =>new(TransportKind.Game,PacketDirection.ClientToServer,1,1877,sequence,false,body,[]);
    private sealed class EntryReply:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>ValueTask.FromResult(new RouteResult("LocalEntryAlreadyTownReady"));
    }
    private static async Task<List<WirePacket>> BootstrapPushes(GameSession session)
    {
        bool previous=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var handler=NativeFinishedModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,143),new EntryReply())])
                .Single(p=>p.Key.Opcode==143).Value;
            await handler.HandleAsync(new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,143,55,false,[],[]),context,default);
            return frames;
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
    private static void CheckStatusPush(List<WirePacket> frames,byte[] expected)
    {
        int at=frames.FindIndex(p=>p.Opcode==2047);
        Check.True(at>=0,"bootstrap omitted S0/2047");
        Check.Equal(1,frames.Count(p=>p.Opcode==2047));
        Check.True(at+1<frames.Count);
        Check.Equal(((byte)0,(ushort)2047),(frames[at].Class,frames[at].Opcode));
        Check.Bytes(expected,frames[at].Body);
        Check.Equal((ushort)36,frames[at+1].Opcode);
    }
    private static void NoInventoryDelta(LocalAssetsSnapshot before,LocalAssetsSnapshot after)
    {
        Check.Equal(before.Items.Length,after.Items.Length);
        for(int i=0;i<before.Items.Length;i++)Check.True(LocalItemRules.Same(before.Items[i],after.Items[i]),"attendance invented an item or changed an existing one");
        Check.Equal(before.Gold,after.Gold);Check.Equal(before.Coin,after.Coin);Check.Equal(before.Cera,after.Cera);
        Check.Equal(before.Weapons.Length,after.Weapons.Length);
        Check.Equal(before.Cera,after.Cera);Check.Equal(before.Mileage,after.Mileage);
    }
    private static async Task Run()
    {
        // Frozen decoded bodies from the successful EV2586 capture, excluding its raw wire envelope.
        byte[] claim=Convert.FromHexString("00000000000000000D000000000000000000000000000000");
        byte[] ack=Convert.FromHexString("0100000000000000");
        byte[] initial=Convert.FromHexString("605B246B0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000");
        byte[] claimed=Convert.FromHexString("605B246B0000000001000000010000000000000000000000000000000000000000000000000000000000000000000000");
        Check.Equal(24,claim.Length);Check.Equal(48,initial.Length);Check.Equal(48,claimed.Length);
        Check.Equal(13u,LocalDailyAttendancePackets.ReadRequest(claim).Action);
        Check.Bytes(ack,LocalDailyAttendancePackets.ClaimAck());
        Check.Bytes(initial,LocalDailyAttendanceModule.State(false));
        Check.Bytes(claimed,LocalDailyAttendanceModule.State(true));

        string path=Path.Combine(Program.Work,"daily-attendance-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        var session=NewSession(store);
        try
        {
            await Enter(session,true);
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            var before=await store.ReadAssetsAsync(account,default);
            Check.True(account.Selected is not null);
            Check.True(!LocalDailyAttendanceRules.FirstDayClaimed(before));
            CheckStatusPush(await BootstrapPushes(session),initial);

            var frames=new List<WirePacket>();
            var context=new RouteContext(session,(bytes,_)=>
            {
                frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var handler=LocalDailyAttendanceModule.Routes([]).Single(p=>p.Key.Opcode==1877&&p.Key.Class==1
                &&p.Key.Direction==PacketDirection.ClientToServer).Value;
            async Task<RouteResult> Send(byte[] body,ushort sequence=33)
            {
                frames.Clear();
                return await handler.HandleAsync(ClientPacket(body,sequence),context,default);
            }
            async Task AssertProtocolRejected(byte[] body)
            {
                bool rejected=false;
                try{await Send(body);}
                catch(ProtocolException){rejected=true;}
                Check.True(rejected,"invalid attendance body was accepted");
                Check.Equal(0,frames.Count);
                var current=session.Snapshot.Get<LocalAssetsSnapshot>()??await store.ReadAssetsAsync(account,default);
                Check.True(!LocalDailyAttendanceRules.FirstDayClaimed(current));
                Check.Equal(before.Revision,current.Revision);
            }
            await AssertProtocolRejected(claim[..23]);
            await AssertProtocolRejected([..claim,0]);
            await AssertProtocolRejected(new byte[24]);
            var changedAction=claim.ToArray();changedAction[8]=14;
            await AssertProtocolRejected(changedAction);
            var dirtyTail=claim.ToArray();dirtyTail[23]=1;
            await AssertProtocolRejected(dirtyTail);
            Check.Throws<ProtocolException>(()=>LocalDailyAttendancePackets.ReadRequest(new byte[23]));
            Check.Throws<ProtocolException>(()=>LocalDailyAttendancePackets.ReadRequest(new byte[25]));

            var first=await Send(claim);
            Check.Equal("LocalDailyAttendance",first.Outcome);
            Check.Equal(2,frames.Count);
            Check.Equal(((byte)1,(ushort)1877),(frames[0].Class,frames[0].Opcode));
            Check.Bytes(ack,frames[0].Body);Check.Equal((ushort)33,frames[0].Sequence);
            Check.Equal(((byte)0,(ushort)2047),(frames[1].Class,frames[1].Opcode));
            Check.Bytes(claimed,frames[1].Body);Check.Equal((ushort)33,frames[1].Sequence);
            Check.True(frames.All(p=>p.Opcode!=99),"attendance forged an unread-mail alarm without a mail");

            var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var updated=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(before.Revision+1,assets.Revision);
            Check.Equal(account.Selected!.Revision+1,updated.Selected!.Revision);
            Check.Equal(before.Receipts.Count+1,assets.Receipts.Count);
            Check.True(assets.Receipts.ContainsKey(LocalDailyAttendanceRules.FirstDayKey));
            Check.Equal("event:2586:first-day",assets.Receipts[LocalDailyAttendanceRules.FirstDayKey].Input);
            Check.Equal(0,assets.Receipts[LocalDailyAttendanceRules.FirstDayKey].Grants.Length);
            NoInventoryDelta(before,assets);
            var persisted=await store.ReadAssetsAsync(updated,default);
            Check.True(LocalDailyAttendanceRules.FirstDayClaimed(persisted));
            Check.Equal(assets.Revision,persisted.Revision);
            NoInventoryDelta(before,persisted);

            var replay=await Send(claim);
            Check.Equal("LocalDailyAttendance",replay.Outcome);
            Check.Equal(2,frames.Count);
            Check.Equal(((byte)1,(ushort)1877),(frames[0].Class,frames[0].Opcode));
            Check.Bytes(ack,frames[0].Body);
            Check.Equal(((byte)0,(ushort)2047),(frames[1].Class,frames[1].Opcode));
            Check.Bytes(claimed,frames[1].Body);
            Check.True(frames.All(p=>p.Opcode!=99));
            var afterReplay=session.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.True(ReferenceEquals(assets,afterReplay),"replay rewrote the committed snapshot");
            Check.Equal(assets.Revision,afterReplay.Revision);
            Check.Equal(assets.Receipts.Count,afterReplay.Receipts.Count);
            NoInventoryDelta(before,afterReplay);
        }
        finally{await session.DisposeAsync();}

        await using var relogin=NewSession(store);
        await Enter(relogin,false);
        var reloginFrames=await BootstrapPushes(relogin);
        var reloaded=relogin.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.True(LocalDailyAttendanceRules.FirstDayClaimed(reloaded));
        Check.Equal("claimed",reloaded.Receipts[LocalDailyAttendanceRules.FirstDayKey].Result);
        CheckStatusPush(reloginFrames,claimed);
    }
}
