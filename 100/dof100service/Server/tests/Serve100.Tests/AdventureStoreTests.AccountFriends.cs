using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Protocol.Native;

namespace Serve100.Tests;

internal static partial class AdventureStoreTests
{
    private sealed class PassItems:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    private static async Task AccountFriends()
    {
        var setup=await Create("friends");var store=setup.Fixture.Store;
        await store.ReleaseOwnerAsync(setup.Fixture.Account.OwnerGuid,default);
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        await using var world=new LocalPartyWorld(new LocalPartyOptions{EnableUdp=false},new ServerOptions(),NullLogger.Instance,catalog);
        var routes=LocalBlacklistModule.Routes(LocalSocialModule.Routes([],world,store),world,store).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var changes=new SemaphoreSlim(0);
        var presence=world.PresenceChanged!;
        world.PresenceChanged=async(actor,name,online,token)=>
        {
            await presence(actor,name,online,token);changes.Release();
        };
        var notices=new ConcurrentQueue<(string Account,WirePacket Frame)>();
        var templates=new LocalEntryTests.SyntheticTemplates();
        var pass=new LocalBattlePassDefinition(new string('B',64),1,2,3,
            System.Collections.Immutable.ImmutableDictionary<int,System.Collections.Immutable.ImmutableArray<LocalBattlePassReward>>.Empty,
            [..Enumerable.Repeat(1000,100)]){Schedule=new(1,int.MaxValue)};
        await using var a=new GameSession(8,new LocalBattlePassExecutor(store,pass,new PassItems(),new LocalEntryExecutor(store,templates))){Account="social01"};
        await using var b=new GameSession(8,new LocalAdventureExecutor(store,null,new LocalEntryExecutor(store,templates))){Account="social02"};
        async Task<LocalCharacter> Enter(GameSession session,string name,string group,byte channel)
        {
            await session.SubmitAsync(new LocalLoginCommand());
            await session.SubmitAsync(new LocalListCommand());
            await session.SubmitAsync(new LocalCreateCommand(0,name));
            await session.SubmitAsync(new LocalSelectCommand(0));
            await session.SubmitAsync(new LocalTownSyncCommand());await session.SubmitAsync(new LocalTownSyncCommand());
            var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
            Check.Equal(LocalEntryPhase.TownReady,account.Phase);
            using(LocalAccountContext.Use(session.Account))
                Check.True(await store.NameAdventureAsync(account,group,false,DateTimeOffset.UtcNow,default));
            var c=account.Selected!;
            await world.RegisterAsync(session,(raw,_)=>
            {
                notices.Enqueue((session.Account,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
                return ValueTask.CompletedTask;
            },null,channel,session.Account,c.Id,default);
            var actorView=new LocalCharacterView(c.Id,c.Name,c.Job,c.Level,0,1,new byte[92],true,38,1,450,234,5,3){Channel=channel};
            await world.EnterTownAsync(session,actorView,LocalEntryPackets.Mode0(actorView,true),default);
            Check.True(await changes.WaitAsync(5000));
            return c;
        }
        var alice=await Enter(a,"阿尔法","甲方",19);
        var bob=await Enter(b,"贝塔","乙方",34);
        var gb=Encoding.GetEncoding(54936);
        byte[] Text(string s)=>gb.GetBytes(s);
        byte[] Block(string s)=>new PacketWriter().Block(Text(s)).Bytes();
        bool native=NativeGameCodec.Enabled;
        try
        {
            NativeGameCodec.Enabled=true;
            await LocalAdventureModule.PrepareLevelAsync(b,default);
            var scene=new RouteContext(b,(_,_)=>ValueTask.CompletedTask,(_,_)=>ValueTask.CompletedTask)
                {ChannelId=35,NativeChannelInformation=true};
            var look=LocalActorProjection.Mode0(scene,LocalEntryModule.View(bob));
            Check.Bytes([..Text("乙方"),..new byte[13]],look.AsSpan(5+0x32,17).ToArray());
            var exact=LocalEntryPackets.Mode0(LocalEntryModule.View(bob) with {AdventureName="甲乙丙丁戊己庚辛"});
            Check.Bytes([..Text("甲乙丙丁戊己庚辛"),0,0],exact.AsSpan(5+0x32,18).ToArray());
        }
        finally{NativeGameCodec.Enabled=native;}
        async Task<WirePacket[]> Send(GameSession session,ushort opcode,byte[] body)
        {
            notices.Clear();
            var frames=new List<WirePacket>();
            var ctx=new RouteContext(session,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var request=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,22,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            if(BodyProbes.For(opcode) is {} probe)Check.True(probe.Accepts(request));
            await routes[opcode].HandleAsync(request,ctx,default);
            if(opcode!=1676)Check.True(frames[0] is {Class:1,Sequence:22}&&frames[0].Opcode==opcode);
            return [..frames];
        }
        byte[] Peer(string account,ushort op)=>notices.Single(x=>x.Account==account&&x.Frame.Opcode==op).Frame.Body;
        async Task<byte[]> Follow(GameSession viewer,byte region,string name)
            =>(await Send(viewer,798,[region,..Block(name)])).Single().Body;
        // 尚无好友关系时，公会和角色菜单也用 C798。两端跨频道按请求区回显，频道取对方实时值。
        Check.Bytes([1,7,..Block(bob.Name),0,34],await Follow(a,7,bob.Name));
        Check.Bytes([1,0,..Block(alice.Name),0,19],await Follow(b,0,alice.Name));
        Check.Bytes([0,1,0],await Follow(a,0,alice.Name));
        Check.Bytes([0,1,0],await Follow(a,0,"不存在"));
        byte[] add=[..Block("乙方"),..Block("一起玩"),2,..Block("队友"),0,0];
        byte[] accept=[..Block("甲方"),1,..Block("同伴")];
        byte[] fromPlayer=[..Block(bob.Name),..Block("一起玩"),2,..Block("队友")];
        var added=await Send(a,1431,fromPlayer);
        Check.Bytes([1,..Block("乙方"),2,..Block("队友")],added[0].Body);
        Check.Bytes([1,1,..Block("乙方"),..Block("一起玩")],added[1].Body[..^4]);
        Check.Bytes([1,0,..Block("甲方"),..Block("一起玩")],Peer(b.Account,1365)[..^4]);
        Check.Bytes([0,20,0],(await Send(a,1431,add)).Single().Body);
        Check.Bytes([0,21,0],(await Send(a,1434,[4,..Block("乙方")])).Single().Body);
        await Send(b,1434,[4,..Block("甲方")]);Check.Bytes([0],Peer(a.Account,1365));
        await Send(a,1431,add);await Send(a,1434,[5,..Block("乙方")]);Check.Bytes([0],Peer(b.Account,1365));
        Check.Bytes([0,21,0],(await Send(b,1432,accept)).Single().Body);
        await Send(a,1431,add);var accepted=await Send(b,1432,accept);
        Check.Bytes([1,..accept],accepted[0].Body);
        Check.Bytes([0],Peer(a.Account,1365));
        Check.Bytes([1,0,0,0,..Block(bob.Name),bob.Level,bob.Job,0,34,0,..Block("乙方"),..Block("队友"),
            0,0,0,0,0,2,0,0,0,0,0],Peer(a.Account,1364));
        Check.Bytes([0,18,0],(await Send(a,1431,add)).Single().Body);
        byte[] update=[..Block("乙方"),..Block("备注"),3];
        Check.Bytes([1,..update],(await Send(a,1435,update))[0].Body);
        byte[] groups=new byte[61];groups[13]=2;Text("好友").CopyTo(groups,17);
        var changed=await Send(a,1675,groups);
        Check.Bytes([2,..Block("好友"),..new byte[15]],changed[1].Body);
        var aid=(LocalBattlePassOutcome)(await a.SubmitAsync(new LocalBattlePassSocialReadCommand(0))).Outcome!;
        Check.Equal("SocialApplied",aid.Status);
        Check.Equal(50,aid.Account.Premium.BattlePass.Experience);
        Check.Bytes([1,0,0,0,0,0,0,0],await LocalBattlePassModule.SocialBootstrap(a,pass,default));
        var repeat=(LocalBattlePassOutcome)(await a.SubmitAsync(new LocalBattlePassSocialReadCommand(0))).Outcome!;
        Check.Equal("SocialRead",repeat.Status);
        var cold=SqliteStateStore.OpenPlayers(setup.Fixture.Path,Path.GetDirectoryName(setup.Fixture.Path)!);
        using(LocalAccountContext.Use(b.Account))
        {
            var received=await cold.ReadBattlePassSocialAsync(b.Snapshot.Get<LocalAccountSnapshot>()!,pass.ResourceHash,aid.Social!.Day,default);
            Check.Equal(1,received.Received);
        }
        await cold.InitializeLocalEntryAsync(default);
        var view=(await cold.ReadAccountFriendsAsync(alice.Id,false,default))!;
        Check.Equal("好友",view.Groups[0].Name);Check.Equal("备注",view.Rows.Single().Contact.Memo);
        Check.Equal("同伴",(await cold.ReadAccountFriendsAsync(bob.Id,false,default))!.Rows.Single().Contact.Memo);
        var friend=await Send(a,290,[255,255,1,..Block(bob.Name)]);
        Check.Bytes([1],friend[0].Body);Check.Bytes([0,34,0],friend[1].Body[8..11]);
        Check.True(!notices.Any(x=>x.Frame.Opcode is 2 or 23));
        var open=await Send(a,1676,[]);
        Check.True(open.Select(f=>f.Opcode).SequenceEqual(new ushort[]{273,1690,1364,1365}));
        // 客户端 0x141F874C3 和 0x141F874D7 只按频道和末六字节的隐藏位选取好友行文案。
        Check.Bytes([0,34,0],open[0].Body[8..11]);
        Check.Equal((byte)0,open[0].Body[^6]);
        Check.Bytes([1,..Block("乙方")],(await Send(a,1433,Block("乙方")))[0].Body);
        Check.Bytes(Block("甲方"),Peer(b.Account,1366));
        Check.Equal(0,(await cold.ReadAccountFriendsAsync(bob.Id,false,default))!.Rows.Length);
        Check.Equal(0,(await cold.ReadAccountFriendsAsync(alice.Id,false,default))!.Rows.Length);
        Check.Equal("Added",(await store.BlockAsync(bob.Id,alice.Name,"",default)).Status);
        Check.Bytes([0,3,0],(await Send(a,1431,add)).Single().Body);
        Check.Bytes([0,3,0],(await Send(a,1431,fromPlayer)).Single().Body);
        Check.Bytes([0,21,0],(await Send(a,290,[255,255,1,..Block(bob.Name)])).Single().Body);
        Check.Bytes([0,21,0],(await Send(b,290,[255,255,1,..Block(alice.Name)])).Single().Body);
        Check.Equal(0,(await cold.ListAsync(bob.Id,LocalSocialKind.Friend,default)).Count);
        Check.Equal(0,notices.Count);
        await store.UnblockAsync(bob.Id,alice.Name,"",default);
        await Send(a,1431,add);
        Check.Equal("Added",(await store.BlockAsync(alice.Id,bob.Name,"",default)).Status);
        Check.Bytes([0,3,0],(await Send(b,1432,accept)).Single().Body);
        Check.Equal(LocalAccountFriendState.Incoming,(await cold.ReadAccountFriendsAsync(bob.Id,false,default))!.Rows.Single().Contact.State);
        await store.UnblockAsync(alice.Id,bob.Name,"",default);
        await Send(b,1432,accept);
        notices.Clear();await world.DisconnectAsync(b,default);Check.True(await changes.WaitAsync(5000));
        Check.Bytes([0,0,0,..Block(bob.Name),..new byte[6]],Peer(a.Account,274));
        Check.Bytes([0,0],Peer(a.Account,1364).AsSpan(11+Text(bob.Name).Length,2).ToArray());
        Check.Bytes([0,0,0],(await Send(a,1676,[])).Single(f=>f.Opcode==273).Body[8..11]);
        Check.Bytes([0,1,0],await Follow(a,7,bob.Name));
        // 角色好友跨频道只显示频道。回到同一频道异区，N274 前须先在查看者侧登记资料。
        notices.Clear();
        await world.RegisterAsync(b,(raw,_)=>
        {
            notices.Enqueue((b.Account,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
            return ValueTask.CompletedTask;
        },null,19,b.Account,bob.Id,default);
        var remote=new LocalCharacterView(bob.Id,bob.Name,bob.Job,bob.Level,0,1,new byte[92],true,38,2,450,234,5,3){Channel=19};
        var binding=new byte[40];BitConverter.GetBytes(bob.Id).CopyTo(binding,26);
        await world.EnterTownAsync(b,remote,LocalEntryPackets.Mode0(remote,true),default,binding);
        Check.True(await changes.WaitAsync(5000));
        ushort[] Identity()=>notices.Where(x=>x.Account==a.Account&&x.Frame.Class==0&&x.Frame.Opcode is 2 or 6 or 23 or 274)
            .Select(x=>x.Frame.Opcode).ToArray();
        Check.True(Identity().SequenceEqual(new ushort[]{2,2,274}));
        Check.Bytes([19,0,0,..Block(bob.Name),..new byte[6]],Peer(a.Account,274));
        // B 没添加单向角色好友，但已接受冒险团好友。两份名单有交集时每个方向仅登记一次。
        Check.Equal(1,notices.Count(x=>x.Account==b.Account&&x.Frame.Opcode==2));
        Check.True(!notices.Any(x=>x.Frame.Opcode==23));
        Check.Bytes([1,7,..Block(bob.Name),0,19],await Follow(a,7,bob.Name));
        await Send(a,1676,[]);
        await world.UpdateTownAsync(b,remote with {Area=3},default);
        await world.InviteAsync(a,new(bob.Id,15,42,0,0),17,default);
        Check.Bytes(LocalPartyWorldPackets.MenuNotice(bob.Id,42,null),Peer(a.Account,7));
        notices.Clear();
        await world.InviteAsync(b,new(alice.Id,0,0,0,0),18,default);
        Check.Equal((byte)0,Peer(a.Account,7)[2]);
        await world.AnswerAsync(a,new(bob.Id,0,true),19,default);
        Check.Equal(0,Identity().Length);
        await world.SetInDungeonAsync(b,true,default);
        Check.True(await world.ReturnToTownAsync(b,remote,default));
        Check.True(Identity().SequenceEqual(new ushort[]{6,2,2}));
        foreach(var (viewer,name) in new[]{(a,bob.Name),(b,alice.Name)})
        {
            byte[] block=[..Block(name),0,..Block("")];
            await Send(viewer,118,block);
            Check.True(Identity().SequenceEqual(new ushort[]{6}));
            Check.Bytes([0,1,0],await Follow(a,7,bob.Name));
            await Send(a,1676,[]);Check.Equal(0,Identity().Length);
            await Send(viewer,119,block);
            Check.True(Identity().SequenceEqual(new ushort[]{2,2}));
            Check.Bytes([1,7,..Block(bob.Name),0,19],await Follow(a,7,bob.Name));
        }
        Check.Bytes([1],(await Send(a,291,[1,..Block(bob.Name)]))[0].Body);
        Check.Equal(0,Identity().Length);
        await Send(a,1433,Block("乙方"));
        Check.True(Identity().SequenceEqual(new ushort[]{6}));
        Check.Bytes(BitConverter.GetBytes(alice.Id),Peer(b.Account,6));
        // 仅有申请时不登记。双方同意后补资料，删掉冒险团好友仍保留另一方单向关注。
        await Send(a,1431,add);
        Check.True(!notices.Any(x=>x.Frame.Opcode is 2 or 23));
        await Send(b,1432,accept);
        Check.True(Identity().SequenceEqual(new ushort[]{2,2}));
        Check.Equal(1,notices.Count(x=>x.Account==b.Account&&x.Frame.Opcode==2));
        Check.True(!notices.Any(x=>x.Frame.Opcode==23));
        await Send(a,290,[255,255,1,..Block(bob.Name)]);
        Check.Equal(0,Identity().Length);
        await Send(b,1433,Block("甲方"));
        Check.Equal(0,Identity().Length);
        Check.Bytes(BitConverter.GetBytes(alice.Id),Peer(b.Account,6));
        await Send(a,291,[1,..Block(bob.Name)]);
        Check.True(Identity().SequenceEqual(new ushort[]{6}));
        await Send(a,290,[255,255,1,..Block(bob.Name)]);
        Check.True(Identity().SequenceEqual(new ushort[]{2,2}));
        await Send(a,291,[1,..Block(bob.Name)]);
        Check.Equal(0,(await cold.ListAsync(alice.Id,LocalSocialKind.Friend,default)).Count);
        // 直接预置 63 条关系，验证本版第 64 个可加，再加才返回已满。
        Sql(setup,$"""
            WITH RECURSIVE ids(n) AS (VALUES(60000) UNION ALL SELECT n+1 FROM ids WHERE n<60062)
            INSERT INTO s9a1_local_character_social(owner_id,kind,target_id,created)
            SELECT {alice.Id},0,n,0 FROM ids
            """);
        Check.Bytes([1],(await Send(a,290,[255,255,1,..Block(bob.Name)]))[0].Body);
        Check.Bytes([0,4,0],(await Send(a,290,[255,255,1,..Block(setup.Fixture.Account.Selected!.Name)])).Single().Body);
        Check.Throws<ProtocolException>(()=>LocalAccountFriendPackets.Read(1431,[..add,1]));
        Check.Throws<ProtocolException>(()=>LocalAccountFriendPackets.Read(1675,new byte[59]));
    }
}
