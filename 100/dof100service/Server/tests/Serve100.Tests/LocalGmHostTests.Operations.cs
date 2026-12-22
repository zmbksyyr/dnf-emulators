using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    /// <summary>真实 TCP 会话：老角色收一次谢礼，通关后收到播报并写入记录，黑名单只记录不播报。</summary>
    private static async Task GiftsAndClears()
    {
        string root=Path.Combine(Program.Work,"gm-operations");
        string pvf=ResourceCacheTests.Write("gm-operations-resource",
            ("list/equipment.lst",Encoding.ASCII.GetBytes("120 `equipment/sword.equ`"),0),
            ("list/stackable.lst",Encoding.ASCII.GetBytes("110 `stackable/material.stk`"),0),
            ("equipment/sword.equ",Encoding.ASCII.GetBytes("[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n[weight]\n0\n"),0),
            ("stackable/material.stk",Encoding.ASCII.GetBytes("[stackable type]\n`[material]` 0\n[stack limit]\n20\n[weight]\n0\n"),0));
        using var resources=new PvfResourceProvider(pvf);
        var items=new LocalPvfItemTemplates(resources);
        var policy=new LocalGmPolicy(["local"]);
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor){Account="player01"};
        using(LocalAccountContext.Use(owner.Account))
        {
            var source=await LocalGmGameTests.New("native-gm-operations",owner.Id);
            var path=Path.Combine(root,"players.sqlite3");
            await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
            var native=SqliteStateStore.OpenPlayers(path,root);
            await native.InitializeLocalEntryAsync(default);
            LocalAccountSnapshot account;
            using(var write=await native.PrepareLoginAsync(owner.Id,default)){write.Commit();account=write.Proposed;}
            using(var write=await native.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters.Single()},false,default))
            {write.Commit();account=write.Proposed;}
            executor.Fixture=new(){Path=path,Store=native,Account=account,Assets=await native.ReadAssetsAsync(account,default)};
        }
        var fixture=executor.Fixture;
        executor.Inner=new LocalMailboxPresentationExecutor(new LocalGmExecutor(fixture.Store,
            new LocalGameplayRulesTests.QuestCatalog(),items.GetGm,policy,new FoundationExecutor()));
        await owner.SubmitAsync(new BootstrapSeed());
        var sink=new MemorySink();
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},new RouteRegistry([]),sink,NullLogger.Instance,()=>owner);
        await server.StartAsync();
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort);
        await Check.Eventually(()=>sink.Count("Connected")>0);
        var store=new GmOperationsStore(fixture.Path);
        using var service=new LocalGmOperatorService(root,policy,NullLogger<LocalGmOperatorService>.Instance,items,route:server.GameRoute)
            {Operations=store,DungeonName=_=>"幽暗密林"};
        service.Register(owner);
        var selected=fixture.Account.Selected!;

        var starts=DateTimeOffset.FromUnixTimeSeconds(selected.Created+60);
        var fresh=new GmGiftMail(true,"欢迎","欢迎加入",0,[]);
        var thanks=new GmGiftMail(true,"感谢信","感谢一路相伴",500,[new(110,3),new(120,1)]);
        long byCharacter=store.SaveCampaign(new(0,"按角色",true,false,starts,null,fresh,thanks));
        long byAccount=store.SaveCampaign(new(0,"按账号",true,true,starts,null,fresh,thanks with {Gold=0,Items=[]}));
        store.SaveCampaign(new(0,"停用",false,false,starts,null,fresh,thanks));
        store.SaveCampaign(new(0,"已结束",true,false,starts,starts.AddSeconds(1),fresh,thanks));
        var campaign=store.Campaigns().Single(row=>row.Id==byCharacter);
        Check.True(!LocalGmOperatorService.IsNew(campaign,fixture.Account,selected));
        var newcomer=selected with {Created=selected.Created+120};
        Check.True(LocalGmOperatorService.IsNew(campaign,fixture.Account,newcomer));
        Check.True(!LocalGmOperatorService.IsNew(campaign with {PerAccount=true},fixture.Account,newcomer),"老账号新建的角色，按账号算仍是老玩家");
        for(int pass=0;pass<3;pass++)await service.DeliverGiftsAsync(default);
        // 换一个服务实例等于重启：领取记录在库里，不会重发。
        var watch=owner.Published!;
        using(var restarted=new LocalGmOperatorService(root,policy,NullLogger<LocalGmOperatorService>.Instance,items,route:server.GameRoute){Operations=new(fixture.Path)})
        {restarted.Register(owner);await restarted.DeliverGiftsAsync(default);}
        foreach(long id in new[]{byCharacter,byAccount})
        {
            var claim=store.Claims(id,0,10).Items.Single();
            Check.Equal("delivered",claim.State);Check.True(!claim.New);Check.Equal(id==byAccount?"account:player01":"character:"+selected.Id,claim.Scope);
        }
        using(LocalAccountContext.Use(owner.Account))
        {
            var mails=(await fixture.Store.ReadLocalEntryAsync(owner.Id,owner.Snapshot.Get<LocalAccountSnapshot>()!.Epoch,default)).Selected!.Gameplay.Mailbox.Mails;
            Check.Equal(2,mails.Length);
            var gift=mails.Single(mail=>mail.Attachments.Length==2);
            Check.Equal(500u,gift.Gold);
            Check.True(gift.Attachments.Any(row=>row.Asset.Template.TemplateId==110&&row.Asset.Count==3)&&gift.Attachments.Any(row=>row.Asset.Template.TemplateId==120));
        }

        int published=0;
        owner.Published=(before,after)=>{published++;watch(before,after);};
        await owner.SubmitAsync(new BootstrapSeed());
        Check.True(published>0,"提交后要通知通关监听");
        await service.StartAsync(default);
        try
        {
            void Clear(uint milliseconds)
            {
                var run=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),CharacterId=selected.Id,ClearElapsedMilliseconds=milliseconds,
                    Definition=new(3,1,2,0,0,new LocalDungeonRoom(0,0,901,[])){Difficulty=2,ResourceHash=new('A',64)}};
                var before=owner.Snapshot with {Modules=owner.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)};
                var after=before with {Modules=before.Modules!.SetItem(typeof(LocalDungeonState),run with {DungeonCleared=true})};
                owner.Published!(before,after);
                owner.Published!(after,after);
            }
            Clear(3200);
            string text=$"{selected.Name} 通关 幽暗密林（勇士级），用时 3.2秒";
            WirePacket notice;
            do notice=await LocalEntryTests.Read(socket);while(notice.Opcode!=LocalMegaphonePackets.PlainNotice);
            Check.Equal(Convert.ToHexString(LocalMegaphonePackets.System(text,LocalPartyWorld.TownChannelId)),Convert.ToHexString(notice.Body));
            await Check.Eventually(()=>store.Clears(new()).Total==1);
            var row=store.Clears(new()).Items.Single();
            Check.Equal(3200u,row.ElapsedMilliseconds);Check.True(row.Broadcast);Check.Equal("player01",row.Account);
            Check.Equal(text,LocalGmOperatorService.ClearText(row,row.Members));
            store.SaveClearSettings(new(true,false,false,[new("character",selected.Id.ToString(),selected.Name,false)]));
            Clear(90500);
            await Check.Eventually(()=>store.Clears(new()).Total==2);
            Check.True(!store.Clears(new()).Items[0].Broadcast);
            Check.Equal(1,store.Clears(new(MaximumMilliseconds:5000)).Total);
            Check.Equal(3200u,store.Clears(new(Sort:"fast")).Items[0].ElapsedMilliseconds);
            Check.Equal(1,store.DeleteClears(new GmClearQuery(MaximumMilliseconds:5000)));
            Check.Equal(1,store.Clears(new()).Total);

            // 打死小怪后不打首领直接回城：同样上喇叭并记录；没打怪、已通关、保留进度的不算。
            store.SaveClearSettings(GmClearSettings.Default);
            var left=LocalDungeonState.Empty with {RunId=Guid.NewGuid(),CharacterId=selected.Id,StartedAtTimestamp=System.Diagnostics.Stopwatch.GetTimestamp(),
                DeadActors=[402],Definition=new(3,1,2,0,0,new LocalDungeonRoom(0,0,901,[])){Difficulty=2,ResourceHash=new('A',64)}};
            SessionSnapshot With(params IModuleState[] states)
                =>owner.Snapshot with {Modules=states.Aggregate(owner.Snapshot.Modules!,(all,state)=>all.SetItem(state.GetType(),state))};
            var town=With(LocalDungeonState.Empty);
            Check.True(LocalGmOperatorService.Abandoned(With(left with {DeadActors=[]}),town) is null);
            Check.True(LocalGmOperatorService.Abandoned(With(left with {DungeonCleared=true}),town) is null);
            Check.True(LocalGmOperatorService.Abandoned(With(left),With(left with {DeadActors=[402,403]})) is null);
            Check.True(LocalGmOperatorService.Abandoned(With(left),With(LocalDungeonState.Empty,
                new LocalBlackCrowState(owner.Id,1,selected.Id,0,LocalBlackCrowPhase.Running){Parked=left})) is null);
            owner.Published!(With(left),town);
            do notice=await LocalEntryTests.Read(socket);while(notice.Opcode!=LocalMegaphonePackets.PlainNotice);
            await Check.Eventually(()=>store.Clears(new(Abandoned:true)).Total==1);
            var gone=store.Clears(new(Abandoned:true)).Items.Single();
            Check.True(gone.Abandoned&&gone.Broadcast&&gone.ElapsedMilliseconds<60000);
            string leaving=LocalGmOperatorService.ClearText(gone,gone.Members);
            Check.True(leaving.StartsWith($"{selected.Name} 中途放弃 幽暗密林（勇士级），用时 ",StringComparison.Ordinal),leaving);
            Check.Equal(Convert.ToHexString(LocalMegaphonePackets.System(leaving,LocalPartyWorld.TownChannelId)),Convert.ToHexString(notice.Body));
            Check.Equal(1,store.Clears(new(Abandoned:false)).Total);
            Check.True(LocalMegaphonePackets.System(new string('测',400)+"<😀>",1).Length<330);
            _=LocalMegaphonePackets.System("<😀>\n",1);
        }
        finally{await service.StopAsync(default);}

        PartyRuns();
        var member=new GmClearMember("player01",selected.Id,selected.Name);
        var white=new GmClearSettings(true,true,true,[new("dungeon","3","",true),new("account","PLAYER01","",true)]);
        Check.Equal(1,white.Announced(3,[member]).Length);
        Check.Equal(0,white.Announced(4,[member]).Length);
        Check.Equal(0,white.Announced(3,[member with {Account="other"}]).Length);
        Check.Equal(0,(white with {Broadcast=false}).Announced(3,[member]).Length);
    }
    /// <summary>四人队：全队离开才播一条并列出四人；有人先走、其余打通则只播一条四人通关。</summary>
    private static void PartyRuns()
    {
        var team=Enumerable.Range(1,4).Select(id=>new GmClearMember("p"+id,(ushort)id,"队员"+id)).ToArray();
        LocalDungeonState Run(uint seed,params ushort[] actors)=>new LocalDungeonState(Guid.NewGuid(),1,1,LocalDungeonPhase.Ready,0,[3],
            new(3,1,2,0,0,new LocalDungeonRoom(0,0,901,[])){ResourceHash=new('A',64)},seed)
            {RunId=Guid.NewGuid(),PartyMemberCount=(byte)actors.Length,PartyActors=[..actors]};
        (GmClearMember,LocalDungeonState?)[] Online(LocalDungeonState run,params ushort[] inside)
            =>team.Select(row=>(row,inside.Contains(row.Character)?run:null)).ToArray();
        string Names(GmClearMember[]? rows)=>rows is null?"":string.Join(',',rows.Select(row=>row.Character));
        var now=DateTimeOffset.UtcNow;
        var log=new LocalPartyRunLog();
        var full=Run(7,1,2,3,4);
        Check.Equal("",Names(log.Take(full,team[0],true,Online(full,2,3,4),now)));
        Check.Equal("",Names(log.Take(Run(7,2,3,4),team[1],true,Online(full,3,4),now)));
        Check.Equal("",Names(log.Take(Run(7,3,4),team[2],true,Online(full,4),now)));
        Check.Equal("4,1,2,3",Names(log.Take(Run(7,4),team[3],true,Online(full),now)));
        var second=Run(8,1,2,3,4);
        Check.Equal("",Names(log.Take(second,team[0],true,Online(second,2,3,4),now)));
        Check.Equal("2,1,3,4",Names(log.Take(Run(8,2,3,4),team[1],false,Online(second,2,3,4),now)));
        Check.Equal("",Names(log.Take(Run(8,2,3,4),team[2],false,Online(second,2,3,4),now)));
        Check.Equal("",Names(log.Take(Run(8,4),team[3],true,Online(second),now)));
        Check.Equal("1",Names(log.Take(Run(9,1),team[0],true,Online(second),now)));
    }
}
