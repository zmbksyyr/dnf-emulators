using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static class BurningFatigueTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("BurningFatigue EV115 open ack state duplicate invalid and reconnect persistence",Run);
    }
    private sealed class CharacterTemplates : ILocalCharacterTemplates
    {
        public LocalCharacterTemplate? Get(byte job)
        {
            var stats=ImmutableDictionary.CreateBuilder<string,long>();
            foreach(string key in new[]{"strength","vitality","intelligence","spirit","fire_resistance","water_resistance","dark_resistance","light_resistance","inventory_limit","hp_regen_speed","mp_regen_speed","move_speed","attack_speed","cast_speed","hit_recovery","jump_power","weight"})stats[key]=0;
            stats["hp_max"]=200;stats["mp_max"]=90;return new(job,new(stats.ToImmutable()),new string('A',64));
        }
    }
    private static readonly byte[] CapturedOpen=Convert.FromHexString("0100000000000000");
    private static readonly byte[] EnabledState=Convert.FromHexString("00000100000000000000000000000000");
    private static readonly byte[] OffState=new byte[16];

    // The native bootstrap also asks the support-guide and adventure owners for
    // their login projections. This fixture only needs those unrelated commands
    // to be acknowledged; the producers fall back to their documented defaults.
    private sealed class PushStub(ICommandExecutor inner):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is LocalSupportCommand or LocalAdventureCommand
                ?ValueTask.FromResult(new CommandEffect("BurningFatigueTestPushStub"))
                :inner.ExecuteAsync(command,context,token);
    }
    private static GameSession Create(SqliteStateStore store)=>
        new(8,new LocalBurningFatigueExecutor(store,new LocalAssetsExecutor(store,
            new PushStub(new LocalEntryExecutor(store,new CharacterTemplates())))));
    private static async Task Enter(GameSession session,bool create,string name)
    {
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalListCommand());
        if(create)await session.SubmitAsync(new LocalCreateCommand(0,name));
        var selected=await session.SubmitAsync(new LocalSelectCommand(0));
        Check.True(selected.Status=="Selected",selected.Status);
        await session.SubmitAsync(new LocalTownSyncCommand());
        await session.SubmitAsync(new LocalTownSyncCommand());
        var read=await session.SubmitAsync(new LocalAssetsReadCommand());
        Check.Equal("Projected",read.Status);
        Check.Equal(LocalEntryPhase.TownReady,session.Snapshot.Get<LocalAccountSnapshot>()!.Phase);
    }
    private static WirePacket Request(ushort opcode,byte[] body,ushort seq)=>
        PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,seq,body),
            TransportKind.Game,PacketDirection.ClientToServer);
    private static RouteContext Collector(GameSession session,List<WirePacket> frames)=>
        new(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);

    private static async Task Run()
    {
        Check.Bytes(CapturedOpen,LocalBurningFatigueModule.Acknowledge());
        Check.Bytes(EnabledState,LocalBurningFatigueModule.State(true));
        Check.Bytes(OffState,LocalBurningFatigueModule.State(false));
        Check.True(LocalBurningFatigueRules.IsOpenRequest(CapturedOpen));
        Check.True(!LocalBurningFatigueRules.IsOpenRequest(new byte[8]));
        Check.True(!LocalBurningFatigueRules.IsOpenRequest(new byte[7]));

        string path=Path.Combine(Program.Work,"burning-fatigue-"+Guid.NewGuid().ToString("N")+".sqlite");
        var store=new SqliteStateStore(path);await store.InitializeLocalEntryAsync(default);
        bool previous=NativeGameCodec.Enabled;
        long committedRevision;int receiptCount;
        try
        {
            NativeGameCodec.Enabled=true;
            await using(var session=Create(store))
            {
                await Enter(session,true,"燃烧验收");
                using var module=new LocalEntryModule(store,[],()=>10019);
                var handlers=NativeFinishedModule.Routes(module.Routes().Where(r=>r.Key.Opcode==143))
                    .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
                var frames=new List<WirePacket>();
                var context=Collector(session,frames);
                ushort seq=0;

                // The first town bootstrap projects the persisted off state at the
                // captured position: right after N1863.
                await handlers[143].HandleAsync(Request(143,[0,31,0,0,0,1],++seq),context,default);
                int after1863=frames.FindIndex(p=>p.Opcode==1863);
                Check.True(after1863>=0);
                Check.Equal((ushort)476,frames[after1863+1].Opcode);
                Check.Equal((byte)0,frames[after1863+1].Class);
                Check.Equal(seq,frames[after1863+1].Sequence);
                Check.Bytes(OffState,frames[after1863+1].Body);
                Check.True(!LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));

                // Malformed and unsupported bodies must not open the toggle or
                // produce the success ACK/state pair.
                foreach(byte[] invalid in new[]{new byte[7],new byte[]{1,0,0,0,0,0,0,0,0},new byte[8],[]})
                {
                    frames.Clear();
                    var rejected=await handlers[554].HandleAsync(Request(554,invalid,++seq),context,default);
                    Check.Equal("LocalBurningFatigueInvalid",rejected.Outcome);
                    Check.Equal(0,frames.Count);
                    Check.True(!LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));
                }

                // Captured C1/554 01 00.. -> S1/554 same bytes -> S0/476 byte2=01.
                frames.Clear();
                var changed=await handlers[554].HandleAsync(Request(554,CapturedOpen,++seq),context,default);
                Check.Equal("LocalBurningFatigueChanged",changed.Outcome);
                Check.Equal(2,frames.Count);
                Check.Equal((byte)1,frames[0].Class);Check.Equal((ushort)554,frames[0].Opcode);
                Check.Equal(seq,frames[0].Sequence);Check.Bytes(CapturedOpen,frames[0].Body);
                Check.Equal((byte)0,frames[1].Class);Check.Equal((ushort)476,frames[1].Opcode);
                Check.Equal(seq,frames[1].Sequence);Check.Bytes(EnabledState,frames[1].Body);

                var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=session.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.True(assets.Current(account));
                Check.True(LocalBurningFatigueRules.IsEnabled(assets));
                var receipt=assets.Receipts[LocalBurningFatigueRules.ReceiptKey];
                Check.Equal(LocalBurningFatigueRules.ReceiptInput,receipt.Input);
                Check.Equal(LocalBurningFatigueRules.ReceiptResult,receipt.Result);
                committedRevision=account.Selected!.Revision;
                receiptCount=assets.Receipts.Count;

                // A new sequence repeating the enable request is an idempotent
                // replay: same ACK and state, no new receipt or revision.
                frames.Clear();
                var replay=await handlers[554].HandleAsync(Request(554,CapturedOpen,++seq),context,default);
                Check.Equal("LocalBurningFatigueReplay",replay.Outcome);
                Check.Equal(2,frames.Count);
                Check.Bytes(CapturedOpen,frames[0].Body);Check.Bytes(EnabledState,frames[1].Body);
                Check.Equal(committedRevision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
                Check.Equal(receiptCount,session.Snapshot.Get<LocalAssetsSnapshot>()!.Receipts.Count);

                // After the committed enable, unsupported bodies (including the
                // uncaptured all-zero close shape) neither close nor re-open.
                foreach(byte[] invalid in new[]{new byte[7],new byte[]{1,0,0,0,0,0,0,0,0},new byte[8],[]})
                {
                    frames.Clear();
                    var rejected=await handlers[554].HandleAsync(Request(554,invalid,++seq),context,default);
                    Check.Equal("LocalBurningFatigueInvalid",rejected.Outcome);
                    Check.Equal(0,frames.Count);
                    Check.True(LocalBurningFatigueRules.IsEnabled(session.Snapshot.Get<LocalAssetsSnapshot>()));
                    Check.Equal(committedRevision,session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Revision);
                }

                var persisted=await store.ReadAssetsAsync(account,default);
                Check.True(LocalBurningFatigueRules.IsEnabled(persisted));
                Check.Equal(receiptCount,persisted.Receipts.Count);
            }

            // Reopen the same SQLite file in a brand new store and session. The
            // receipt survives and the next native bootstrap projects N476 on.
            var reopened=new SqliteStateStore(path);await reopened.InitializeLocalEntryAsync(default);
            await using(var restored=Create(reopened))
            {
                await Enter(restored,false,"");
                var account=restored.Snapshot.Get<LocalAccountSnapshot>()!;
                var assets=restored.Snapshot.Get<LocalAssetsSnapshot>()!;
                Check.True(assets.Current(account));
                Check.True(LocalBurningFatigueRules.IsEnabled(assets));
                Check.True(assets.Receipts.ContainsKey(LocalBurningFatigueRules.ReceiptKey));
                Check.Equal(receiptCount,assets.Receipts.Count);
                Check.True(account.Selected!.Revision>=committedRevision);
                using var module=new LocalEntryModule(reopened,[],()=>10019);
                var handlers=NativeFinishedModule.Routes(module.Routes().Where(r=>r.Key.Opcode==143))
                    .ToDictionary(r=>r.Key.Opcode,r=>r.Value);
                var frames=new List<WirePacket>();
                var context=Collector(restored,frames);
                ushort seq=1;
                await handlers[143].HandleAsync(Request(143,[0,31,0,0,0,1],seq),context,default);
                int after1863=frames.FindIndex(p=>p.Opcode==1863);
                Check.True(after1863>=0);
                Check.Equal((ushort)476,frames[after1863+1].Opcode);
                Check.Bytes(EnabledState,frames[after1863+1].Body);
            }
        }
        finally{NativeGameCodec.Enabled=previous;}
    }
}
