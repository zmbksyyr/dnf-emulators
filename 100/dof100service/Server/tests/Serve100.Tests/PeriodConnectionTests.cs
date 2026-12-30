using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class PeriodConnectionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("PeriodConnection compact legacy receipts individually and preserve opaque fields",CompactHistory);
        yield return("PeriodConnection selected time and compressed histories survive switch and checkpoint",Online);
        yield return("PeriodConnection EV387 680 wire vectors and 1761 state projection",Wire);
        yield return("PeriodConnection EV387 five signs, four cumulative tiers, stale clicks and replay",Flow);
    }

    private static readonly string Hash=new('B',64);
    private const long Generation=1797623172;
    private static readonly LocalItemTemplate SignReward=
        new(LocalPeriodConnectionRules.SignRewardTemplate,LocalItemKind.Stackable,65,120,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash)
        {PvfGiftItem=true,ResourceExpiration=int.MaxValue};
    private static readonly LocalItemTemplate ClaimReward=
        new(LocalPeriodConnectionRules.ClaimFirstRewardTemplate,LocalItemKind.Stackable,65,120,ushort.MaxValue,10000,0,1,ushort.MaxValue,Hash)
        {PvfGiftItem=true,ResourceExpiration=int.MaxValue};
    private sealed class Templates:ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>template==SignReward.TemplateId?SignReward:template is >=490023631 and <=490023634?ClaimReward with {TemplateId=template}:null;
    }

    private static Task Wire()
    {
        var query=LocalPeriodConnectionPackets.ReadRequest(Convert.FromHexString("8301000001000000"));
        Check.Equal(new LocalPeriodConnectionRequest(387,1,0,0),query);
        var sign=LocalPeriodConnectionPackets.ReadRequest(Convert.FromHexString("83010000020000000100000000000000"));
        Check.Equal(new LocalPeriodConnectionRequest(387,2,1,0),sign);
        var claim=LocalPeriodConnectionPackets.ReadRequest(Convert.FromHexString("83010000020000006500000065000000"));
        Check.Equal(new LocalPeriodConnectionRequest(387,2,0x65,0x65),claim);
        // The 16-byte clicks end in zero block padding; the 8-byte prefix with
        // action 2 is not a valid query and must not be picked as the length.
        Check.Throws<ProtocolException>(()=>LocalPeriodConnectionPackets.ReadRequest(Convert.FromHexString("8301000002000000")));
        Check.Throws<ProtocolException>(()=>LocalPeriodConnectionPackets.ReadRequest(Convert.FromHexString("8301000001000000")[..4]));
        Check.Throws<ProtocolException>(()=>LocalPeriodConnectionPackets.ReadRequest(new byte[12]));
        Check.Bytes(Convert.FromHexString("018301000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
            LocalPeriodConnectionPackets.Reply(0,0,0));
        Check.Bytes(Convert.FromHexString("018301000001000000CE2A351D0100000000000000000000000000000000000000000000000000000000000000000000"),
            LocalPeriodConnectionPackets.Reply(1,LocalPeriodConnectionRules.SignRewardTemplate,1));
        Check.Bytes(Convert.FromHexString("018301000065000000CF2A351D0100000000000000000000000000000000000000000000000000000000000000000000"),
            LocalPeriodConnectionPackets.Reply(0x65,LocalPeriodConnectionRules.ClaimFirstRewardTemplate,1));

        var before=new LocalPeriodConnectionState(2,1,5500,31,0,0,Generation);
        Check.Bytes(Convert.FromHexString("3E000000017C150000000000000000000000000000000000"),LocalPeriodConnectionModule.State(before));
        var signed=LocalPeriodConnectionRules.Advance(before,LocalPeriodConnectionAction.Sign);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000000000000000000000000"),LocalPeriodConnectionModule.State(signed));
        var claimed=LocalPeriodConnectionRules.Advance(signed,LocalPeriodConnectionAction.ClaimFirst);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000200000000000000000000"),LocalPeriodConnectionModule.State(claimed));
        var zero=new LocalPeriodConnectionState(2,1,733,0,0,0,0);
        Check.Bytes(Convert.FromHexString("0000000001DD020000000000000000000000000000000000"),LocalPeriodConnectionModule.State(zero));
        Check.True(LocalPeriodConnectionRules.CanSign(before));
        Check.True(!LocalPeriodConnectionRules.CanSign(before with {OnlineSeconds=5399}));
        Check.True(!LocalPeriodConnectionRules.CanSign(before with {SignedCount=5}));
        Check.True(!LocalPeriodConnectionRules.CanClaimFirst(before));
        Check.True(LocalPeriodConnectionRules.CanClaimFirst(signed));
        Check.True(!LocalPeriodConnectionRules.CanClaimFirst(claimed));
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
    }
    private static void Exec(string path,string text,string json)
    {
        using var db=new SqliteConnection(new SqliteConnectionStringBuilder
            {DataSource=path,Mode=SqliteOpenMode.ReadWrite,Pooling=false,ForeignKeys=true}.ToString());
        db.Open();
        using var command=db.CreateCommand();command.CommandText=text;
        command.Parameters.AddWithValue("@json",json);
        command.ExecuteNonQuery();
    }

    private sealed class Clock:TimeProvider
    {
        internal long Seconds;
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Seconds;
    }

    private static Task CompactHistory()
    {
        const string name="dungeon-death:1";
        byte[] original=JsonSerializer.SerializeToUtf8Bytes(new {Key=name,Input=new string('界',512),Result="ok",Revision=5,Future=new {Flags=new[]{1,3}}});
        byte[] compact=StoredReceiptConverter.EncodeLegacy(name,original);
        Check.True(compact.Length<original.Length);
        using var document=JsonDocument.Parse(compact);
        byte[] packed=document.RootElement.GetBytesFromBase64();
        byte[] restored=new byte[original.Length];
        Check.True(BrotliDecoder.TryDecompress(packed.AsSpan(8),restored,out int written)&&written==restored.Length);
        Check.Bytes(original,restored);
        Check.Bytes(compact,StoredReceiptConverter.EncodeLegacy(name,compact));
        byte[] weekly=JsonSerializer.SerializeToUtf8Bytes(new {Key="weekly:1",Input=new string('界',512),Result="ok",Revision=5,Future=true});
        Check.Bytes(weekly,StoredReceiptConverter.EncodeLegacy("weekly:1",weekly));
        byte[] small=JsonSerializer.SerializeToUtf8Bytes(new LocalRewardReceipt("pet-short","input","ok",1));
        Check.Bytes(small,StoredReceiptConverter.EncodeLegacy("pet-short",small));
        Check.Throws<InvalidDataException>(()=>StoredReceiptConverter.EncodeLegacy("dungeon-mismatch",original));
        Check.Throws<JsonException>(()=>StoredReceiptConverter.EncodeLegacy(name,[..compact,(byte)'!']));
        Check.Throws<JsonException>(()=>StoredReceiptConverter.EncodeLegacy(name,"{"u8));
        return Task.CompletedTask;
    }

    private static async Task Online()
    {
        var source=await LocalGmGameTests.New("selected-time");
        string path=Path.Combine(Program.Work,"selected-time-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var clock=new Clock();
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!,clock:clock);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        async Task Select(bool active)
        {
            using var write=await store.PrepareSaveAsync(account,account with
                {Selected=active?account.Characters.Single():null,Phase=active?LocalEntryPhase.TownReady:LocalEntryPhase.CharacterList},false,default);
            write.Commit();account=write.Proposed;
        }
        await Select(true);clock.Seconds=5300;
        Check.Equal(5300L,(await store.ReadPeriodConnectionAsync(account,default)).OnlineSeconds);
        await Select(false);clock.Seconds+=9000;
        // C8 → C680(387,1) → C4。选角界面只读本账号，停留时长不计入签到。
        Check.Equal(5300L,(await store.ReadPeriodConnectionAsync(account,default)).OnlineSeconds);
        var oldList=account;
        await Select(true);clock.Seconds+=101;
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{await store.ReadPeriodConnectionAsync(oldList,default);});
        Check.Equal(5401L,(await store.ReadPeriodConnectionAsync(account,default)).OnlineSeconds);
        var history=Enumerable.Range(0,80).ToImmutableDictionary(i=>$"dungeon-death:{i}",
            i=>new LocalRewardReceipt($"dungeon-death:{i}",new string('界',2200),"week:"+i,1))
            .Add("weekly:material",new("weekly:material","2026-12","37",1));
        string legacy=JsonSerializer.Serialize(history);
        Exec(path,"UPDATE s9a1_local_character_receipts SET receipts_json=@json",JsonSerializer.Serialize(history,StoredReceiptConverter.Options));
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        string ReceiptState()
        {
            using var db=new SqliteConnection($"Data Source={path};Pooling=False");db.Open();
            using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT count(*) FROM s9a1_local_receipt_entries WHERE json_type(receipt_json)='text'";
            Check.Equal(80L,(long)cmd.ExecuteScalar()!);
            cmd.CommandText="SELECT length(receipts_json) FROM s9a1_local_character_receipts";
            Check.True(Convert.ToInt64(cmd.ExecuteScalar())<legacy.Length/4);
            cmd.CommandText="SELECT version||':'||hex(stamp) FROM s9a1_local_receipt_heads";
            return (string)cmd.ExecuteScalar()!;
        }
        string before=ReceiptState();
        await store.CheckpointPlayersAsync(default);
        Check.Equal(before,ReceiptState());
        clock.Seconds+=700;
        using(var login=await store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();account=login.Proposed;}
        await Select(true);
        Check.Equal(5401L,(await store.ReadPeriodConnectionAsync(account,default)).OnlineSeconds);
        Check.Equal(1u,(await store.ReadPeriodConnectionAsync(account,default)).ReachedMask);
        var restored=await store.ReadAssetsAsync(account,default);
        Check.Equal(history.Count,restored.Receipts.Count);
        foreach(var pair in history)Check.True(LocalItemRules.SameReceipt(pair.Value,restored.Receipts[pair.Key]));
        // Reopen with an executor-owned lease so the two real awards execute
        // against a previously compressed history.
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
        var executor=new LocalPeriodConnectionExecutor(store,store,new Templates(),new FoundationExecutor());
        await using var session=new GameSession(4,new Bootstrap(executor));
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        await Select(true);
        await session.SubmitAsync(new Seed(account,await store.ReadAssetsAsync(account,default)));
        var sign=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.Sign));
        Check.Equal("Changed",sign.Status);
        clock.Seconds+=27;
        var claim=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.ClaimFirst));
        Check.Equal("Changed",claim.Status);
        using(var db=new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            db.Open();using var cmd=db.CreateCommand();
            cmd.CommandText="SELECT json_extract(payload,'$.OnlineSeconds') FROM native_account_doc WHERE domain='period_connection'";
            Check.Equal(27L,Convert.ToInt64(cmd.ExecuteScalar()));
            cmd.CommandText="PRAGMA data_version";
            long version=Convert.ToInt64(cmd.ExecuteScalar());
            for(int i=1;i<=20;i++)
            {
                clock.Seconds+=60;
                var live=await store.ReadPeriodConnectionAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
                Check.Equal(27L+i*60,live.OnlineSeconds);
            }
            Check.Equal(version,Convert.ToInt64(cmd.ExecuteScalar()));
        }
        var retained=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.True(LocalItemRules.SameReceipt(history["weekly:material"],retained.Receipts["weekly:material"]));
    }

    private static async Task Flow()
    {
        var source=await LocalGmGameTests.New("period-connection");
        string path=Path.Combine(Program.Work,"period-connection-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var time=new ActivityFixture.Clock();
        var store=SqliteStateStore.OpenPlayers(path,Path.GetDirectoryName(path)!,clock:time);
        await store.InitializeLocalEntryAsync(default);
        var executor=new LocalPeriodConnectionExecutor(store,store,new Templates(),new FoundationExecutor());
        await using var session=new GameSession(4,new Bootstrap(executor));
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var select=await store.PrepareSaveAsync(account,account with
            {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {select.Commit();account=select.Proposed;}
        var baseline=await store.ReadAssetsAsync(account,default);
        string gm=$"{{\"Edition\":2,\"CurrentPeriod\":1,\"OnlineSeconds\":5500,\"ReachedMask\":31,\"ClaimedMask\":0,\"ObservedAt\":{Generation},\"ClearedRunIds\":null,\"Runs\":[]}}";
        Exec(path,"""
            INSERT OR REPLACE INTO native_account_doc(account_id,domain,payload,updated_utc)
            SELECT native_id,'period_connection',@json,'2026-12-19T03:46:11.0000000+08:00' FROM s9a1_accounts;
            """,gm);

        await session.SubmitAsync(new Seed(account,baseline));

        var queried=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.Query));
        Check.Equal("Unchanged",queried.Status);
        var queryOutcome=(LocalPeriodConnectionOutcome)queried.Outcome!;
        Check.Equal(5500L,queryOutcome.State.OnlineSeconds);
        Check.Equal(31u,queryOutcome.State.ReachedMask);
        Check.Equal(0u,queryOutcome.State.SignedCount);
        Check.Equal(0u,queryOutcome.State.ClaimedMask);
        Check.Bytes(Convert.FromHexString("3E000000017C150000000000000000000000000000000000"),LocalPeriodConnectionModule.State(queryOutcome.State));

        var premature=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.ClaimFirst));
        Check.Equal("Invalid",premature.Status);
        var unchanged=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(baseline.Revision,unchanged.Revision);
        Check.True(!LocalItemRules.All(unchanged).Any(x=>x.Template.TemplateId is 490023630 or 490023631));

        var signed=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.Sign));
        Check.True(signed.Status=="Changed",signed.Status+" "+((LocalPeriodConnectionOutcome?)signed.Outcome)?.Reason);
        var signedOutcome=(LocalPeriodConnectionOutcome)signed.Outcome!;
        Check.Equal(490023630u,signedOutcome.RewardTemplate);
        Check.Equal(1u,signedOutcome.RewardCount);
        Check.Equal(0L,signedOutcome.State.OnlineSeconds);
        Check.Equal(1u,signedOutcome.State.SignedCount);
        Check.Equal(0u,signedOutcome.State.ClaimedMask);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000000000000000000000000"),LocalPeriodConnectionModule.State(signedOutcome.State));
        var afterSign=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var signRows=LocalItemRules.All(afterSign).Where(x=>x.Template.TemplateId==490023630).ToArray();
        Check.Equal(1,signRows.Length);
        Check.Equal(1u,signRows[0].Count);
        Check.Equal((byte)0,signRows[0].Location);
        string signReceipt=$"event:387:{Generation}:sign:1";
        Check.True(afterSign.Receipts.ContainsKey(signReceipt));
        Check.Equal("490023630:1",afterSign.Receipts[signReceipt].Result);
        var persistedAfterSign=await store.ReadPeriodConnectionAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(0L,persistedAfterSign.OnlineSeconds);
        Check.Equal(1u,persistedAfterSign.SignedCount);
        Check.Equal(Generation,persistedAfterSign.ObservedAt);

        var repeatedSign=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.Sign));
        Check.Equal("Invalid",repeatedSign.Status);
        Check.Equal(afterSign.Revision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        Check.Equal(1,LocalItemRules.All(session.Snapshot.Get<LocalAssetsSnapshot>()!).Count(x=>x.Template.TemplateId==490023630));

        var claimed=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.ClaimFirst));
        Check.True(claimed.Status=="Changed",claimed.Status+" "+((LocalPeriodConnectionOutcome?)claimed.Outcome)?.Reason);
        var claimedOutcome=(LocalPeriodConnectionOutcome)claimed.Outcome!;
        Check.Equal(0x65u,claimedOutcome.Index);
        Check.Equal(490023631u,claimedOutcome.RewardTemplate);
        Check.Equal(1u,claimedOutcome.RewardCount);
        Check.Equal(2u,claimedOutcome.State.ClaimedMask);
        Check.Equal(1u,claimedOutcome.State.SignedCount);
        Check.Equal(0L,claimedOutcome.State.OnlineSeconds);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000200000000000000000000"),LocalPeriodConnectionModule.State(claimedOutcome.State));
        var afterClaim=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        var claimRows=LocalItemRules.All(afterClaim).Where(x=>x.Template.TemplateId==490023631).ToArray();
        Check.Equal(1,claimRows.Length);
        Check.Equal(1u,claimRows[0].Count);
        Check.Equal((byte)0,claimRows[0].Location);
        string claimReceipt=$"event:387:{Generation}:accu:1";
        Check.True(afterClaim.Receipts.ContainsKey(claimReceipt));
        Check.Equal("490023631:1",afterClaim.Receipts[claimReceipt].Result);

        var replay=await session.SubmitAsync(new LocalPeriodConnectionCommand(LocalPeriodConnectionAction.ClaimFirst));
        Check.Equal("Replay",replay.Status);
        var replayOutcome=(LocalPeriodConnectionOutcome)replay.Outcome!;
        Check.Equal(490023631u,replayOutcome.RewardTemplate);
        Check.Equal(2u,replayOutcome.State.ClaimedMask);
        var afterReplay=session.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(afterClaim.Revision,afterReplay.Revision);
        Check.Equal(1,LocalItemRules.All(afterReplay).Count(x=>x.Template.TemplateId==490023631));

        var persisted=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(1,LocalItemRules.All(persisted).Count(x=>x.Template.TemplateId==490023630));
        Check.Equal(1,LocalItemRules.All(persisted).Count(x=>x.Template.TemplateId==490023631));
        Check.Equal(2,persisted.Receipts.Values.Count(x=>x.Key.StartsWith("event:387:",StringComparison.Ordinal)));
        var finalState=await store.ReadPeriodConnectionAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(2u,finalState.ClaimedMask);
        Check.Equal(1u,finalState.SignedCount);
        Check.Equal(31u,finalState.ReachedMask);
        Check.Equal(0L,finalState.OnlineSeconds);

        // Host glue: S1/680 reply first, then the projected S0/1761. A GM-style
        // reset (new ObservedAt generation) can grant again without reusing receipts.
        var routes=LocalPeriodConnectionModule.Routes([]).ToDictionary(x=>x.Key.Opcode,x=>x.Value);
        var frames=new List<WirePacket>();
        var routeContext=new RouteContext(session,(raw,_)=>
        {
            frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        ushort sequence=100;
        async Task Dispatch(string bodyHex,string expected,params ushort[] order)
        {
            frames.Clear();
            var raw=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,680,++sequence,Convert.FromHexString(bodyHex));
            var packet=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ClientToServer);
            var result=await routes[680].HandleAsync(packet,routeContext,default);
            Check.True(result.Outcome==expected,result.Outcome+" "+result.Detail);
            Check.True(frames.Select(x=>x.Opcode).SequenceEqual(order));
        }
        await Dispatch("8301000001000000","LocalPeriodConnection",680,1761);
        Check.Bytes(Convert.FromHexString("018301000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),frames[0].Body);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000200000000000000000000"),frames[1].Body);

        string reset=$"{{\"Edition\":2,\"CurrentPeriod\":1,\"OnlineSeconds\":5500,\"ReachedMask\":31,\"ClaimedMask\":0,\"ObservedAt\":{Generation+1},\"ClearedRunIds\":null,\"Runs\":[]}}";
        Exec(path,"UPDATE native_account_doc SET payload=@json,updated_utc='2026-12-19T03:50:00Z' WHERE domain='period_connection'",reset);
        await Dispatch("8301000001000000","LocalPeriodConnection",680,1761);
        Check.Bytes(Convert.FromHexString("018301000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),frames[0].Body);
        Check.Bytes(Convert.FromHexString("3E000000017C150000000000000000000000000000000000"),frames[1].Body);
        await Dispatch("83010000020000000100000000000000","LocalPeriodConnection",680,1761);
        Check.Bytes(Convert.FromHexString("018301000001000000CE2A351D0100000000000000000000000000000000000000000000000000000000000000000000"),frames[0].Body);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000000000000000000000000"),frames[1].Body);
        await Dispatch("83010000020000006500000065000000","LocalPeriodConnection",680,1761);
        Check.Bytes(Convert.FromHexString("018301000065000000CF2A351D0100000000000000000000000000000000000000000000000000000000000000000000"),frames[0].Body);
        Check.Bytes(Convert.FromHexString("3E0000000200000000020000000200000000000000000000"),frames[1].Body);
        var afterReset=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(4,afterReset.Receipts.Values.Count(x=>x.Key.StartsWith("event:387:",StringComparison.Ordinal)));
        static string Click(uint index,uint value)=>Convert.ToHexString(new PacketWriter().U32(387).U32(2).U32(index).U32(value).Bytes());
        await Dispatch(Click(102,102),"LocalPeriodConnectionRejected");
        await Dispatch(Click(103,102),"LocalPeriodConnectionUnsupported");
        await Dispatch(Click(105,105),"LocalPeriodConnectionUnsupported");
        // GM 重置文档后重新建立当前会话的计时锚点，之后连续在线跨四个周四。
        var owner=session.Snapshot.Get<LocalAccountSnapshot>()!;
        string anchor=JsonSerializer.Serialize(new {Owner=owner.OwnerGuid.ToString("N"),owner.Epoch,From=time.GetTimestamp()});
        Exec(path,"UPDATE native_account_doc SET payload=json_set(payload,'$.S9Online',json(@json)) WHERE domain='period_connection'",anchor);
        time.Now=time.Now.AddSeconds(5400);
        await Dispatch(Click(2,0),"LocalPeriodConnectionRejected");
        for(uint next=2;next<=5;next++)
        {
            time.Now=new DateTimeOffset(2026,12,24,7,29,59,TimeSpan.FromHours(8)).AddDays(7*(next-2));
            await Dispatch(Click(next,0),"LocalPeriodConnectionRejected");
            time.Now=time.Now.AddSeconds(1);
            await Dispatch(Click(next-1,0),"LocalPeriodConnectionRejected");
            await Dispatch(Click(next,0),"LocalPeriodConnection",680,1761);
            Check.Bytes(LocalPeriodConnectionPackets.Reply(next,490023630,1),frames[0].Body);
        }
        await Dispatch(Click(6,0),"LocalPeriodConnectionUnsupported");
        foreach(uint tier in new uint[]{4,2,3})
        {
            await Dispatch(Click(100+tier,100+tier),"LocalPeriodConnection",680,1761);
            Check.Bytes(LocalPeriodConnectionPackets.Reply(100+tier,490023630+tier,1),frames[0].Body);
            var version=session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision;
            await Dispatch(Click(100+tier,100+tier),"LocalPeriodConnection",680,1761);
            Check.Equal(version,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        }
        var saved=await store.ReadPeriodConnectionAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(30u,saved.ClaimedMask);Check.Equal(5u,saved.SignedCount);
        var end=await store.ReadAssetsAsync(session.Snapshot.Get<LocalAccountSnapshot>()!,default);
        Check.Equal(9,end.Receipts.Keys.Count(k=>k.StartsWith($"event:387:{Generation+1}:")));
        for(uint i=2;i<=4;i++)Check.Equal(1u,end.Items.Single(r=>r.Template.TemplateId==490023630+i).Count);
    }
}
