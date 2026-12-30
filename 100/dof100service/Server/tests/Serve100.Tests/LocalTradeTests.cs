using System.Collections.Immutable;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalTradeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Guild cargo C265 shared cubes, points, replay and durable recovery",CargoUpgrade);
        yield return("Guild cargo two accounts share atomic storage, reject stale revisions and reload",GuildCargo);
        yield return("Two account trade refuses, cancels, splits a stack, transfers gold and survives relogin",Exchange);
        yield return("Upgrade room C572 debits spectator gold and shared cubes once and clears unused gifts on close",()=>UpgradeRoomGift(false));
        yield return("Upgrade room C80 consumes room gifts before personal assets and replays without a second debit",()=>UpgradeRoomGift(true));
    }

    private sealed class Policy : ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==110?new(id,new string('A',64),LocalMailAttachmentRule.Free,false):null;
    }

    internal static async Task Seed(SqliteStateStore store,string name,bool seller,uint stackId=110,LocalItemTemplate? upgradeWeapon=null,uint quantity=10,long gold=1000)
    {
        using var scope=LocalAccountContext.Use(name);
        LocalAccountSnapshot account;
        using(var w=await store.PrepareLoginAsync(Guid.NewGuid(),default)){w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
        {w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareCreateAsync(account,name,
            new(0,new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",10000)),new string('A',64)),1,default))
        {w.Commit();account=w.Proposed;}
        using(var w=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
        {w.Commit();account=w.Proposed;}
        var stack=new LocalItemTemplate(stackId,LocalItemKind.Stackable,121,176,ushort.MaxValue,quantity,0,1,ushort.MaxValue,new string('A',64));
        var character=account.Selected!;
        ImmutableArray<LocalAssetGrant> grants=seller?[new(stack,quantity,new(0,0))]:[];
        if(upgradeWeapon!=null)
        {
            character=character with {Area=0,Revision=character.Revision+1};
            using var move=await store.PrepareSaveAsync(account,account with {Selected=character,Characters=[character]},false,default);
            move.Commit();account=move.Proposed;
            character=account.Selected! with {Gameplay=character.Gameplay with {Initialized=true,Progression=character.Gameplay.Progression with {Hp=100,Mp=80}}};
            grants=grants.Add(new(upgradeWeapon,1,new(123456,45)));
        }
        var before=await store.ReadAssetsAsync(account,default);
        var next=LocalAssetsRules.PlanChange(account,before,[],grants,new(Gold:gold));
        using(var w=await store.PrepareGameplayChangeAsync(account,before,character,next,default))w.Commit();
        await store.ReleaseOwnerAsync(account.OwnerGuid,default);
    }

    private static GameSession Session(SqliteStateStore store,string name)=>new(8,new LocalTradeExecutor(store,
        new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())))){Account=name};

    internal static async Task<LocalCharacter> Login(GameSession session)
    {
        await session.SubmitAsync(new LocalLoginCommand());
        await session.SubmitAsync(new LocalSelectCommand(0));
        await session.SubmitAsync(new LocalTownSyncCommand());await session.SubmitAsync(new LocalTownSyncCommand());
        await session.SubmitAsync(new LocalAssetsReadCommand());
        var account=session.Snapshot.Get<LocalAccountSnapshot>()!;
        Check.True(account.Phase==LocalEntryPhase.TownReady&&Assets(session).Current(account));
        return account.Selected!;
    }
    private static LocalAssetsSnapshot Assets(GameSession session)=>session.Snapshot.Get<LocalAssetsSnapshot>()!;

    private static async Task CargoUpgrade()
    {
        string root=Path.Combine(Program.Work,"guild-upgrade-"+Guid.NewGuid().ToString("N"));
        var store=SqliteStateStore.OpenPlayers(Path.Combine(root,"players.sqlite3"),root,new Policy());
        await store.InitializeLocalEntryAsync(default);
        await Seed(store,"chestgold",true,3037,quantity:9000,gold:6_000_000);
        await using var actor=new GameSession(8,new LocalGuildCargoExecutor(store,
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())))){Account="chestgold"};
        var hero=await Login(actor);
        var file=new LocalGuildFileStore(root);
        var reg=new LocalGuildRegistry(new());
        var guild=reg.Create(new(hero.Id,hero.Name,actor.Account,0,0,100),"Vault","",null,123).Guild!;
        guild.GuildPoints=10000;
        file.Save(reg.State);
        LocalGuildService Open()=>new(file,null,NullLogger.Instance){CargoStore=store,CargoTransfersEnabled=true};
        var service=Open();
        async Task Send(ushort opcode,ushort sequence,bool ok)
        {
            var frames=new List<WirePacket>();
            var ctx=new RouteContext(actor,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            await service.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,sequence,false,[],[]),ctx,default);
            Check.Equal(ok,frames.Single(x=>x.Class==1&&x.Opcode==opcode).Body[0]==1);
            if(ok&&opcode==265)Check.True(frames.Any(x=>x.Opcode==13)&&frames.Any(x=>x.Opcode==237));
        }
        void Verify(int capacity,uint points,long gold,uint cubes)
        {
            var saved=file.Load().Guilds.Single();
            Check.Equal((capacity,points,gold,cubes),((int)saved.CargoCapacity,saved.GuildPoints,Assets(actor).Gold,
                LocalUpgradeFunds.Crystal(Assets(actor))!.Count));
        }
        await Send(265,1,false);Verify(8,10000,6000000,9000);
        await Send(261,2,true);
        var before=file.Load();
        await Send(265,3,true);Verify(16,8000,5000000,7200);
        await Send(265,3,false);Verify(16,8000,5000000,7200);
        // 模拟玩家库扣款已提交、公会文件仍是前一版。重新读仓库必须自动补记且不能再扣背包。
        file.Save(before);service=Open();
        await Send(261,4,true);Verify(16,8000,5000000,7200);
        Check.True((await actor.SubmitAsync(new LocalGuildUpgradeCommand(hero.Id,
            new(guild.Id,123,8,hero.Name,123)))).Outcome is LocalGuildCargoOutcome {Status:"Rejected"});
        Verify(16,8000,5000000,7200);
        await Send(265,5,true);Verify(32,5000,3500000,4500);
        await Send(265,6,true);Verify(48,1000,1200000,500);
        await Send(265,7,false);Verify(48,1000,1200000,500);
        service=Open();await Send(261,8,true);Verify(48,1000,1200000,500);
        Check.True(file.Load().Guilds.Single().PointHistory.Select(x=>x.Delta).SequenceEqual([-4000,-3000,-2000]));
    }

    private static async Task GuildCargo()
    {
        string root=Path.Combine(Program.Work,"guild-shared-"+Guid.NewGuid().ToString("N"));
        var store=SqliteStateStore.OpenPlayers(Path.Combine(root,"players.sqlite3"),root,new Policy());
        await store.InitializeLocalEntryAsync(default);
        await Seed(store,"chestone",true);await Seed(store,"chesttwo",false);
        GameSession Member(string name)=>new(8,new LocalGuildCargoExecutor(store,
            new LocalAssetsExecutor(store,new LocalEntryExecutor(store,new LocalEntryTests.SyntheticTemplates())))){Account=name};
        await using var seller=Member("chestone");await using var buyer=Member("chesttwo");
        var a=await Login(seller);var b=await Login(buyer);
        var file=new LocalGuildFileStore(root);
        var reg=new LocalGuildRegistry(new());
        var guild=reg.Create(new(a.Id,a.Name,seller.Account,0,0,100),"First","",
            new(b.Id,b.Name,buyer.Account,0,0,100),123).Guild!;
        file.Save(reg.State);
        var service=new LocalGuildService(file,null,NullLogger.Instance){CargoStore=store,CargoTransfersEnabled=true};
        async Task<byte[]> Send(GameSession who,ushort op,byte[] body,ushort seq,bool ok)
        {
            var frames=new List<WirePacket>();
            var ctx=new RouteContext(who,(raw,_)=>
            {
                frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_)=>ValueTask.CompletedTask);
            var req=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,seq,body),
                TransportKind.Game,PacketDirection.ClientToServer);
            await service.HandleAsync(req,ctx,default);
            var ack=frames.Single(p=>p.Class==1&&p.Opcode==op&&p.Sequence==seq).Body;
            Check.Equal(ok,(ack[0]==1));
            if(ok&&op is 247 or 248)Check.True(frames.Any(p=>p.Opcode==13)&&frames.Any(p=>p.Opcode==237));
            return ack;
        }
        var slot=Assets(seller).Items.Single().Slot;
        byte[] push=new PacketWriter().U8(0).U16(slot).U32(110).U32(3).U16(0).Bytes();
        Check.Bytes([1,0,0,0,0],await Send(seller,262,[],1,true));
        await Send(seller,247,push,1,false);
        await Send(seller,261,[],2,true);
        await Send(seller,247,[..push,1],3,false);
        Check.Bytes(new PacketWriter().U8(1).U8(0).U16(slot).U32(3).U16(0).Bytes(),await Send(seller,247,push,4,true));
        await Send(seller,247,push,4,false);
        Check.Equal(7u,Assets(seller).Items.Single().Count);
        var stale=new LocalGuildCargoCommand(5,a.Id,new(guild.Id,123,0,[]),8,new(true,slot,0,110,3));
        Check.Equal("Rejected",((LocalGuildCargoOutcome)(await seller.SubmitAsync(stale)).Outcome!).Status);
        Check.Equal(7u,Assets(seller).Items.Single().Count);
        Check.True(file.Load().Guilds.Single().Cargo.Count==0);
        Check.Equal(3u,(await store.ReadGuildStorageAsync(guild.Id,123,default))!.Items.Single().Count);
        service=new LocalGuildService(file,null,NullLogger.Instance){CargoStore=store,CargoTransfersEnabled=true};
        var earlier=await Send(buyer,262,[],6,true);
        Check.Equal(62,earlier.Length);
        Check.Bytes([1,1,0,0,0],earlier[..5]);
        Check.Equal(a.Name,LocalGuildPackets.Decode(earlier.AsSpan(5,30)));
        Check.Equal((byte)1,earlier[35]);
        Check.Bytes([110,0,0,0,3,0,0,0],earlier[40..48]);
        Check.Equal(0,(await store.ReadGuildCargoHistoryAsync(guild.Id,124,default)).Count);
        await Send(buyer,261,[],6,true);
        await Send(buyer,249,new PacketWriter().U16(0).U32(110).U16(2).U32(0).Bytes(),7,true);
        Check.Equal((ushort)2,(await store.ReadGuildStorageAsync(guild.Id,123,default))!.Items.Single().Slot);
        byte[] pop=new PacketWriter().U16(2).U32(110).U32(3).U8(0).Bytes();
        var received=await Send(buyer,248,pop,8,true);
        Check.Bytes(new PacketWriter().U8(1).U16(2).U8(0).U16(Assets(buyer).Items.Single().Slot).U32(3).Bytes(),received);
        await Send(buyer,248,pop,9,false);
        service=new LocalGuildService(file,null,NullLogger.Instance){CargoStore=store,CargoTransfersEnabled=true};
        var log=await Send(seller,262,[],10,true);
        Check.Equal(119,log.Length);
        Check.Bytes([1,2,0,0,0],log[..5]);
        Check.Equal(b.Name,LocalGuildPackets.Decode(log.AsSpan(5,30)));
        Check.Equal((byte)2,log[35]);
        Check.Bytes(earlier[5..],log[62..]);
        Check.Equal(3u,Assets(buyer).Items.Single().Count);
        Check.True((await store.ReadGuildStorageAsync(guild.Id,123,default))!.Items.IsEmpty);
        using var scope=LocalAccountContext.Use(seller.Account);
        Check.Equal(7u,(await store.ReadAssetsAsync(seller.Snapshot.Get<LocalAccountSnapshot>()!,default)).Items.Single().Count);
    }

    private static async Task Exchange()
    {
        string root=Path.Combine(Program.Work,"trade-"+Guid.NewGuid().ToString("N")),path=Path.Combine(root,"players.sqlite3");
        var policy=new Policy();var store=SqliteStateStore.OpenPlayers(path,root,policy);
        await store.InitializeLocalEntryAsync(default);
        await Seed(store,"tradeone",true);await Seed(store,"tradetwo",false);
        await using var seller=Session(store,"tradeone");await using var buyer=Session(store,"tradetwo");
        var a=await Login(seller);var b=await Login(buyer);
        var source=Assets(seller).Items.Single();
        var catalog=LocalChannelCatalog.Read(Path.Combine(Program.Root,"Data","channel_info.etc"),publishAll:true);
        await using var world=new LocalPartyWorld(new LocalPartyOptions{EnableUdp=false},new ServerOptions(),NullLogger.Instance,catalog)
            {TradePolicy=policy,TradeStore=store};
        var routes=LocalPartyWorldModule.Routes(LocalAssetsModule.Routes([]),world).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        var frames=new List<(GameSession Target,WirePacket Packet)>();
        RouteContext Context(GameSession target)=>new(target,(raw,_)=>
        {
            frames.Add((target,PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient)));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask){ChannelId=34};
        foreach(var (session,c) in new[]{(seller,a),(buyer,b)})
        {
            await world.RegisterAsync(session,Context(session).SendAsync,null,34,session.Account,c.Id,default);
            var view=new LocalCharacterView(c.Id,c.Name,c.Job,c.Level,0,1,new byte[92],true,38,session==seller?(byte)1:(byte)0,450,234,5,3){Channel=34};
            await world.EnterTownAsync(session,view,LocalEntryPackets.Mode0(view),default);
        }
        ushort sequence=0;
        async Task Send(GameSession who,ushort op,byte[] body)
        {
            frames.Clear();
            var frame=PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,op,++sequence,body);
            var packet=PacketCodec.Decode(frame,TransportKind.Game,PacketDirection.ClientToServer);
            if(BodyProbes.For(op) is {} probe)Check.True(probe.Accepts(packet));
            await routes[op].HandleAsync(packet,Context(who),default);
        }
        byte[] Received(GameSession who,byte cls,ushort op)=>frames.Single(f=>f.Target==who&&f.Packet.Class==cls&&f.Packet.Opcode==op).Packet.Body;
        async Task Open(bool refuse=false)
        {
            await Send(seller,10,new PacketWriter().U16(b.Id).U8(1).U32(1000).U32(0).Bytes());
            Check.Bytes(LocalTradePackets.Invite(a.Id,1000,a.Created),Received(buyer,0,7));
            if(refuse)
            {
                Check.Equal((byte)0,Received(buyer,0,2)[0]);
                Check.True(frames.FindIndex(f=>f.Packet.Opcode==2)<frames.FindIndex(f=>f.Packet.Opcode==7));
            }
            Check.True(!frames.Any(f=>f.Packet.Opcode==23));
            var reply=new PacketWriter().U16(a.Id).U8(1).U32(1100);
            if(refuse)reply.U16(0x85);
            await Send(buyer,11,reply.Bytes());
            if(refuse)Check.Bytes([0,0x85,0,1],Received(seller,1,11));
            else
            {
                Check.Bytes(LocalTradePackets.Accepted(b.Id,1100,1,b.Created),Received(seller,0,8));
                Check.Bytes(LocalTradePackets.AnswerAccepted(a.Id,1),Received(buyer,1,11));
            }
            Check.True((await world.InTradeAsync(seller,default))!=refuse);
            Check.True((await world.InTradeAsync(buyer,default))!=refuse);
        }
        byte[] Offer(ushort slot,uint template,uint count,ushort dest)=>new PacketWriter()
            .U8(0).U16(slot).U32(template).U32(count).U8(4).U16(dest).U32(0).U32(0).U32(0).U8(0).U8(0).Bytes();
        async Task State(GameSession who,byte state)
        {
            await Send(who,24,[state]);Check.Bytes([1],Received(who,1,24));
        }
        // 卖方在赛丽亚房间，买方在公共区域。右键先登记买方，邀请再向买方登记卖方，都不落地。
        await world.InviteAsync(seller,new(b.Id,15,0,0,0),++sequence,default);
        Check.Equal((byte)0,Received(seller,0,2)[0]);
        Check.True(frames.FindIndex(f=>f.Packet.Opcode==2)<frames.FindIndex(f=>f.Packet.Opcode==7));
        Check.True(!frames.Any(f=>f.Packet.Opcode==23));
        await Open(refuse:true);
        bool blocked=false;
        world.BlockedBy=(actor,_)=>Task.FromResult<IReadOnlyList<ushort>>(blocked&&actor==a.Id?[b.Id]:[]);
        await Send(seller,10,new PacketWriter().U16(b.Id).U8(1).U32(1000).U32(0).Bytes());
        Check.Bytes(LocalTradePackets.Invite(a.Id,1000,a.Created),Received(buyer,0,7));
        blocked=true;
        byte[] accept=new PacketWriter().U16(a.Id).U8(1).U32(1100).Bytes();
        await Send(buyer,11,accept);
        Check.Bytes([0,0x13,0,1],Received(buyer,1,11));
        Check.Bytes([0,0x85,0,1],Received(seller,1,11));
        Check.True(!await world.InTradeAsync(seller,default)&&!await world.InTradeAsync(buyer,default));
        blocked=false;
        await Send(buyer,11,accept);
        Check.Bytes([0,3,0,1],Received(buyer,1,11));
        await Open();
        await Send(seller,19,Offer(121,110,4,3));
        Check.Bytes(LocalAssetsPackets.MoveAccepted(0,121,4,4,3),Received(seller,1,19));
        Check.Bytes([3,0,110,0,0,0,4,0,0,0],Received(buyer,0,15)[..10]);
        await State(buyer,2);
        foreach(var side in new[]{seller,buyer})Check.Bytes([0,0],Received(side,0,16));
        Check.Equal(10u,Assets(seller).Items.Single().Count);Check.True(Assets(buyer).Items.IsEmpty);
        await Open();
        // 带整理锁的物品也能交易；锁留在原主人剩下的那一堆上，不跟着走。
        await seller.SubmitAsync(new LocalItemProtectionCommand(0,121,LocalItemProtectionKind.PositionLock));
        Check.True(Assets(seller).Items.Single().Attributes.NativeSortLocked);
        await Send(seller,19,Offer(121,110,4,3));
        // 走路保存坐标只推进角色修订号，背包快照仍是旧修订号；准备和成交都不能因此失败。
        async Task Walk(GameSession who,ushort x)
        {
            await who.SubmitAsync(new LocalPositionCommand(x,240,5));
            Check.True(!Assets(who).Current(who.Snapshot.Get<LocalAccountSnapshot>()!));
        }
        await Walk(seller,460);await Walk(buyer,470);
        await State(seller,5);
        await Send(seller,19,Offer(121,110,1,4));Check.Bytes(LocalAssetsPackets.MoveRejected(0,4),Received(seller,1,19));
        await Send(buyer,19,Offer(0,0,250,0));Check.Bytes(LocalTradePackets.Gold(250),Received(seller,0,15));
        bool Notice(GameSession who,ushort op,byte[] body)=>frames.Any(f=>f.Target==who&&f.Packet.Class==0&&f.Packet.Opcode==op
            &&f.Packet.Body.AsSpan(0,body.Length).SequenceEqual(body));
        // 改报价会解除双方的准备；只有一侧准备时不能揭示物品，也不能点“交易”。
        await State(buyer,5);
        Check.True(Notice(seller,17,LocalTradePackets.State(b.Id,5))&&!Notice(seller,642,[])&&!Notice(buyer,642,[]));
        await State(buyer,5);Check.True(!Notice(buyer,642,[]));
        await Send(buyer,24,[1]);Check.Bytes([0,7,0],Received(buyer,1,24));
        await State(seller,5);Check.True(Notice(seller,642,[])&&Notice(buyer,642,[]));
        // 重复准备不算确认；一侧点“交易”后仍未成交，解锁会让对方退回准备。
        await State(seller,5);await State(seller,1);
        Check.True(Notice(buyer,17,LocalTradePackets.State(a.Id,1)));Check.Equal(1000L,Assets(seller).Gold);
        await State(buyer,0);Check.True(Notice(seller,17,LocalTradePackets.State(a.Id,5)));
        await State(buyer,5);Check.True(Notice(buyer,642,[]));
        await State(buyer,1);Check.True(await world.InTradeAsync(seller,default));Check.Equal(1000L,Assets(seller).Gold);
        await Walk(seller,480);await Walk(buyer,490);
        await State(seller,1);
        foreach(var side in new[]{seller,buyer})
        {
            Check.True(!await world.InTradeAsync(side,default));
            // 买方收到的物品从 3 号交易格落到背包格；卖方只收金币，没有行。
            Check.Bytes(LocalTradePackets.Finished(side==buyer?[(3,Assets(buyer).Items.Single().Slot)]:[]),Received(side,0,18));
            Check.Bytes(LocalAssetsModule.BagPacket(Assets(side)),Received(side,0,13));
        }
        void Verify(GameSession left,GameSession right)
        {
            Check.Equal(1250L,Assets(left).Gold);Check.Equal(750L,Assets(right).Gold);
            var kept=Assets(left).Items.Single();var got=Assets(right).Items.Single();
            Check.Equal(6u,kept.Count);Check.Equal(4u,got.Count);Check.Equal(source.InstanceId,kept.InstanceId);
            Check.True(got.InstanceId!=kept.InstanceId&&got.Template.TemplateId==110);
            Check.True(kept.Attributes.NativeSortLocked&&!got.Attributes.NativeSortLocked);
        }
        Verify(seller,buyer);
        await Send(buyer,24,[5]);Check.Bytes([0,17,0],Received(buyer,1,24));
        foreach(var session in new[]{seller,buyer})
        {
            await world.DisconnectAsync(session,default);
            using var scope=LocalAccountContext.Use(session.Account);
            await store.ReleaseOwnerAsync(session.Id,default);
        }
        var cold=SqliteStateStore.OpenPlayers(path,root,policy);await cold.InitializeLocalEntryAsync(default);
        await using var left=Session(cold,seller.Account);await using var right=Session(cold,buyer.Account);
        await Login(left);await Login(right);Verify(left,right);
    }
}
