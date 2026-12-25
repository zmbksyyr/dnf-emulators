using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    public static IEnumerable<(string,Func<Task>)> BlacklistCases()
    {
        yield return("Blacklist persists by account with note, refuses self and duplicates, and survives a cold open",Blacklist);
        yield return("Account friends request, cancel, refuse, accept, groups, presence, persistence and removal",AccountFriends);
    }

    private static async Task Blacklist()
    {
        var s=await Create("blacklist");var store=s.Fixture.Store;var me=s.Fixture.Account.Selected!;
        async Task<LocalAccountSnapshot> Other(string account,params string[] names)
        {
            using var scope=LocalAccountContext.Use(account);
            LocalAccountSnapshot a;
            using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();a=w.Proposed;}
            using(var w=await store.PrepareSaveAsync(a,a with {Phase=LocalEntryPhase.CharacterList},false,default)){w.Commit();a=w.Proposed;}
            foreach(var name in names)
                using(var w=await store.PrepareCreateAsync(a,name,new LocalEntryTests.SyntheticTemplates().Get(0)!,(uint)a.Characters.Length+1,default)){w.Commit();a=w.Proposed;}
            await store.ReleaseOwnerAsync(a.OwnerGuid,default);
            return a;
        }
        var foe=await Other("foe01","坏人甲","坏人乙");
        Sql(s,"UPDATE native_adventure_account SET name='本地冒险团' WHERE account_id=(SELECT native_id FROM s9a1_accounts WHERE local_key='foe01')");
        ushort first=foe.Characters[0].Id,second=foe.Characters[1].Id;
        Check.Equal(0,(await store.ListBlockedAsync(me.Id,default)).Count);
        Check.Equal("Self",(await store.BlockAsync(me.Id,me.Name,"",default)).Status);
        Check.Equal("NotFound",(await store.BlockAsync(me.Id,"没有这个人","",default)).Status);
        var added=await store.BlockAsync(me.Id,"坏人甲","",default);
        Check.Equal("Added",added.Status);Check.Equal(first,added.Row!.Character.Id);
        Check.Equal("冒险团"+first,added.Row.Group);
        // 同账号的另一个角色已经一起屏蔽。
        Check.Equal("Present",(await store.BlockAsync(me.Id,"坏人乙","",default)).Status);
        foreach(ushort speaker in new[]{first,second})Check.True((await store.BlockedByAsync(speaker,default)).SequenceEqual([me.Id]));
        Check.Equal(0,(await store.BlockedByAsync(me.Id,default)).Count);
        Task<LocalSocialAddOutcome> Add(ushort from,ushort to)
            =>store.AddAsync(from,LocalSocialKind.Friend,to,ILocalSocialStore.MaximumFriends,default);
        Check.Equal(LocalSocialAddOutcome.Unavailable,await Add(first,second));
        Check.Equal(LocalSocialAddOutcome.Unavailable,await Add(second,me.Id));
        Check.Equal(LocalSocialAddOutcome.Unavailable,await Add(me.Id,second));
        Check.Equal(0,(await store.ListAsync(me.Id,LocalSocialKind.Friend,default)).Count);
        Check.Equal("Noted",(await store.NoteBlockedAsync(me.Id,added.Row.Group,"骗子",default)).Status);
        await store.ReleaseOwnerAsync(s.Fixture.Account.OwnerGuid,default);
        // 冷启动后仍能打开存档，名单和备注都在。
        var cold=SqliteStateStore.OpenPlayers(s.Fixture.Path,Path.GetDirectoryName(s.Fixture.Path)!);
        await cold.InitializeLocalEntryAsync(default);
        var row=(await cold.ListBlockedAsync(me.Id,default)).Single();
        Check.Equal("骗子",row.Note);Check.Equal(added.Row.Group,row.Group);

        // C120 空名单不改原应答；有名单时换成整表。
        await using var session=new GameSession(4,new LocalEntryExecutor(cold,new LocalEntryTests.SyntheticTemplates()));
        await session.SubmitAsync(new LocalLoginCommand());await session.SubmitAsync(new LocalSelectCommand(0));
        var frames=new List<WirePacket>();
        var context=new RouteContext(session,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
            (_,_)=>ValueTask.CompletedTask);
        var key=new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,120);
        var routes=LocalBlacklistModule.Routes([new(key,new TownReply())],null,cold).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task<WirePacket[]> Send(ushort op,byte[] body)
        {
            frames.Clear();
            await routes[op].HandleAsync(PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,7,body),
                TransportKind.Game,PacketDirection.ClientToServer),context,default);
            return [..frames];
        }
        byte[] list=(await Send(120,[]))[0].Body;
        Check.Bytes([1,1,0],list[..3]);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gbk=System.Text.Encoding.GetEncoding(54936);
        byte[] Edit(string name,string group)=>new PacketWriter().Block(gbk.GetBytes(name)).U8(3).Block(gbk.GetBytes(group)).Bytes();
        var duplicate=await Send(118,Edit("坏人甲",""));
        Check.Bytes([0,20,0],duplicate[0].Body);Check.Equal((ushort)LocalServerNoticePackets.Opcode,duplicate[1].Opcode);
        Check.Bytes(LocalBlacklistPackets.Removed(gbk.GetBytes(row.Group)),(await Send(119,Edit("坏人甲",row.Group))).Single().Body);
        Check.Bytes([0,0],(await Send(120,[]))[0].Body);
        Check.Equal(0,(await cold.BlockedByAsync(first,default)).Count);
        Check.Equal((byte)1,(await Send(118,Edit("坏人乙",""))).Single().Body[0]);
        // 移除后备注一起清掉，重新加入时不会带回旧备注。
        Check.Equal("",(await cold.ListBlockedAsync(me.Id,default)).Single().Note);
        // C119 右键同账号另一角色时只发角色名。应答要删除列表里的原冒险团标识。
        Check.Bytes(LocalBlacklistPackets.Removed(gbk.GetBytes("冒险团"+second)),(await Send(119,Edit("坏人甲",""))).Single().Body);
        Check.Equal(0,(await cold.BlockedByAsync(second,default)).Count);
        Check.Equal(LocalSocialAddOutcome.Added,await Add(second,me.Id));
        Check.Equal(LocalSocialAddOutcome.Added,await Add(me.Id,second));
    }
    private sealed class TownReply:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,120,packet.Sequence,[0,0]),token);
            return new("Town");
        }
    }
}
