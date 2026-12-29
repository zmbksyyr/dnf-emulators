using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

// 活动用例共用：玩家库、可拨动的时钟，以及只认活动命令的会话。
internal sealed class ActivityFixture:IAsyncDisposable
{
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalChannelKind Channel=LocalChannelKind.Town):SessionCommand,IModuleOutcome
    {
        public string Status=>"Seed";
        public ImmutableArray<IModuleState> StateChanges=>[Account,Assets,new LocalChannelState(Channel)];
    }
    private sealed class Bootstrap(ICommandExecutor executor):ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is Seed seed?ValueTask.FromResult(new CommandEffect("Seed",seed)):executor.ExecuteAsync(command,context,token);
    }
    internal sealed class Clock:TimeProvider
    {
        // 2026-12-22 12:00（UTC+8），周二。
        internal DateTimeOffset Now=new(2026,12,22,12,0,0,TimeSpan.FromHours(8));
        public override long TimestampFrequency=>1;
        public override long GetTimestamp()=>Now.ToUnixTimeSeconds();
        public override DateTimeOffset GetUtcNow()=>Now.ToUniversalTime();
    }
    internal sealed class Templates(Func<uint,bool> common):ILocalItemTemplates
    {
        public LocalItemTemplate? Get(uint template)=>new(template,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,
            ushort.MaxValue,new string('A',64)){PvfGiftItem=true,ResourceExpiration=int.MaxValue,AccountCommonInventory=common(template)};
    }
    internal required string Path;
    internal required SqliteStateStore Store;
    internal required Clock Time;
    internal required GameSession Session;
    internal readonly List<WirePacket> Frames=[];
    internal RouteContext Context=>new(Session,(raw,_)=>{Frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
        return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
    internal LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
    internal LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;

    internal static async Task<ActivityFixture> New(string name,Func<SqliteStateStore,ICommandExecutor,Clock,ICommandExecutor> executor,
        bool reuseConnections=false)
    {
        var source=await LocalGmGameTests.New(name);
        string path=System.IO.Path.Combine(Program.Work,name+"-"+Guid.NewGuid().ToString("N"),"players.sqlite3");
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var clock=new Clock();
        var store=SqliteStateStore.OpenPlayers(path,System.IO.Path.GetDirectoryName(path)!,clock:clock,reuseConnections:reuseConnections);
        await store.InitializeLocalEntryAsync(default);
        var session=new GameSession(8,new Bootstrap(executor(store,new FoundationExecutor(),clock)));
        var fixture=new ActivityFixture{Path=path,Store=store,Time=clock,Session=session};
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(session.Id,default)){login.Commit();account=login.Proposed;}
        using(var write=await store.PrepareSaveAsync(account,account with{Selected=account.Characters.Single(),Phase=LocalEntryPhase.TownReady},false,default))
        {write.Commit();account=write.Proposed;}
        await session.SubmitAsync(new Seed(account,await store.ReadAssetsAsync(account,default)));
        return fixture;
    }
    internal async Task Reseed(LocalAccountSnapshot account)=>await Session.SubmitAsync(new Seed(account,await Store.ReadAssetsAsync(account,default)));
    internal async Task Seat(LocalAccountSnapshot account,LocalChannelKind channel=LocalChannelKind.Town)=>await Session.SubmitAsync(new Seed(account,Assets,channel));
    internal string? Document(string domain)
    {
        using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path};Pooling=False");db.Open();
        using var command=db.CreateCommand();command.CommandText="SELECT payload FROM native_account_doc WHERE domain=@d";
        command.Parameters.AddWithValue("@d",domain);return command.ExecuteScalar() as string;
    }
    internal void Write(string domain,string payload)
    {
        using var db=new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path};Pooling=False");db.Open();
        using var command=db.CreateCommand();command.CommandText="UPDATE native_account_doc SET payload=@p WHERE domain=@d";
        command.Parameters.AddWithValue("@d",domain);command.Parameters.AddWithValue("@p",payload);Check.Equal(1,command.ExecuteNonQuery());
    }
    public ValueTask DisposeAsync()=>Session.DisposeAsync();
}
