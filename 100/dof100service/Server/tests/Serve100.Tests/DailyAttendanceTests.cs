using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Nodes;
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
        yield return("DailyAttendance EV2586 account calendar, two buttons, mail, missed days, GM reset and expiry",AccountCalendar);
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
        Check.Equal(0u,LocalDailyAttendancePackets.ReadRequest(claim).Action);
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
            await AssertProtocolRejected(new byte[16]);
            var changedAction=claim.ToArray();changedAction[13]=2;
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

    private static async Task AccountCalendar()
    {
        await using var f=await ActivityFixture.New("daily-attendance-account",(store,inner,clock)=>
            new LocalDailyAttendanceExecutor(store,inner,new ActivityFixture.Templates(_=>false),clock.GetUtcNow));
        var handler=LocalDailyAttendanceModule.Routes([]).Single().Value;
        async Task<byte[]> Click(bool bonus,bool success=true)
        {
            var body=new byte[17];body.AsSpan(0,13).Fill(0xCD);
            body[13]=bonus?(byte)1:(byte)0;
            f.Frames.Clear();
            var result=await handler.HandleAsync(ClientPacket(body),f.Context,default);
            Check.True(success==(result.Outcome=="LocalDailyAttendance"),result.Detail??result.Outcome);
            if(!success){Check.Equal(0,f.Frames.Count);return [];}
            Check.Equal((ushort)1877,f.Frames[0].Opcode);
            Check.Equal((ushort)2047,f.Frames[1].Opcode);
            Check.Equal(48,f.Frames[1].Body.Length);
            return f.Frames[1].Body;
        }
        LocalMailboxState Mail()=>f.Account.Selected!.Gameplay.Mailbox;
        var start=f.Time.Now;
        var state=await f.Store.ReadDailyAttendanceAsync(f.Account,default);
        Check.True(state is {Day:0,Claimed:0,BonusStatus:0});
        var captured=LocalDailyAttendanceModule.State(new LocalDailyAttendanceState(new(2026,12,18),0,1,0,""));
        Check.Bytes(LocalDailyAttendanceModule.State(true),captured);
        await Click(true,false);
        var daily=await Click(false);
        Check.Equal((byte)1,daily[12]);Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(daily.AsSpan(8)));
        Check.Equal(490020531u,Mail().Mails.Single().Attachments.Single().Asset.Template.TemplateId);
        await Click(false);Check.Equal(1,Mail().Mails.Length);
        var extra=await Click(true);
        Check.Equal(2,BinaryPrimitives.ReadInt32LittleEndian(extra.AsSpan(8)));
        var tickets=Mail().Mails.SelectMany(m=>m.Attachments).Single(a=>a.Asset.Template.TemplateId==490020530);
        Check.Equal(10u,tickets.Asset.Count);
        await Click(true);Check.Equal(2,Mail().Mails.Length);

        var owner=f.Account;
        using(var list=await f.Store.PrepareSaveAsync(owner,owner with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {list.Commit();owner=list.Proposed;}
        using(var create=await f.Store.PrepareCreateAsync(owner,"DailyAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
        {create.Commit();owner=create.Proposed;}
        var alt=owner.Characters.Single(c=>c.Name=="DailyAlt");
        using(var select=await f.Store.PrepareSaveAsync(owner,owner with {Selected=alt,Phase=LocalEntryPhase.TownReady},false,default))
        {select.Commit();owner=select.Proposed;}
        await f.Reseed(owner);
        f.Time.Now=start.AddHours(18).AddSeconds(-1);
        Check.Bytes(extra,await Click(false));Check.True(Mail().Mails.IsEmpty);
        f.Time.Now=f.Time.Now.AddSeconds(1);
        var again=await Click(false);
        Check.Equal(1,BinaryPrimitives.ReadInt32LittleEndian(again.AsSpan(4)));
        Check.Equal(3,BinaryPrimitives.ReadInt32LittleEndian(again.AsSpan(8)));
        Check.Bytes([1,1],again[12..14]);
        Check.Equal(490020532u,Mail().Mails.Single().Attachments.Single().Asset.Template.TemplateId);
        await Click(true);Check.Equal(2,Mail().Mails.Length);
        f.Time.Now=start.AddDays(3);
        var missed=await Click(false);
        Check.Bytes([1,1,0,1],missed[12..16]);await Click(true,false);
        f.Time.Now=start.AddDays(27);
        var last=await Click(false);Check.Equal((byte)1,last[39]);
        Check.True(Mail().Mails.Any(m=>m.Attachments.Single().Asset.Template.TemplateId==490020537));
        f.Time.Now=start.AddDays(28);
        await Click(false,false);await Click(true,false);
        var doc=JsonNode.Parse(f.Document("daily_attendance")!)!;
        Check.Equal(0x800000bu,doc["ClaimedDaysMask"]!.GetValue<uint>());
        f.Write("daily_attendance","""{"Edition":2,"StartDay":"2027-01-19","ClaimedDaysMask":0,"ComeAgainClaimed":false,"ObservedAt":1,"untouched":42}""");
        var reset=await Click(false);
        Check.Bytes(daily[4..],reset[4..]);
        Check.Equal(42,JsonNode.Parse(f.Document("daily_attendance")!)!["untouched"]!.GetValue<int>());
        Check.Equal(5,Mail().Mails.Length);
    }
}
