using System.Text.Json;
using System.Net.Http.Json;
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
    private static async Task EditOnlineGear(HttpClient http,Socket socket,GameSession owner,ushort character)
    {
        string api=$"/api/characters/{character}";
        var inventory=await http.GetFromJsonAsync<JsonElement[]>(api+"/inventory");
        var item=inventory!.Single(i=>i.TryGetProperty("canForge",out var can)&&can.GetBoolean());
        Check.True(item.GetProperty("upgradeEditable").GetBoolean());
        var edit=new {requestId=Guid.NewGuid(),revision=item.GetProperty("revision").GetString(),
            listType=item.GetProperty("listType").GetInt32(),slot=item.GetProperty("slot").GetInt32(),
            expectedItemId=item.GetProperty("itemId").GetInt32(),instanceId=item.GetProperty("instanceId").GetString(),
            upgradeLevel=7,forgingLevel=2};
        foreach(bool replay in new[]{false,true})
        {
            using var response=await http.PostAsJsonAsync(api+"/upgrade-item",edit);
            string result=await response.Content.ReadAsStringAsync();
            Check.True(response.IsSuccessStatusCode,result);
            var json=JsonSerializer.Deserialize<JsonElement>(result);
            Check.Equal(replay,json.GetProperty("replay").GetBoolean());
            Check.True(json.GetProperty("readBack").GetBoolean());
        }
        var current=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var packets=LocalAssetsModule.GameplayPackets(current,character:owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected);
        Check.True(packets.Take(3).Select(p=>p.Opcode).SequenceEqual(new ushort[]{13,14,53}));
        foreach(var packet in packets)
            Check.Bytes(packet.Body,(await LocalEntryTests.ReadExpected(socket,0,packet.Opcode,0)).Body);
        await NoReply(socket);
        var after=await http.GetFromJsonAsync<JsonElement[]>(api+"/inventory");
        var weapon=after!.Single(i=>i.TryGetProperty("instanceId",out var id)&&id.GetString()==edit.instanceId);
        Check.Equal(7,weapon.GetProperty("upgradeLevel").GetInt32());
        Check.Equal(2,weapon.GetProperty("forgingLevel").GetInt32());
    }

    private static async Task ImmediateWebMail()
    {
        string root=Path.Combine(Program.Work,"gm-mail-instant-"+Guid.NewGuid().ToString("N"));
        string path=Path.Combine(root,"players.sqlite3");
        using var pvf=new PvfResourceProvider(GmItemCatalogTests.Write("gm-mail-instant"));
        var items=new LocalPvfItemTemplates(pvf);
        var policy=new LocalGmPolicy([]);
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor){Account="player01"};
        using var scope=LocalAccountContext.Use(owner.Account);
        var source=await LocalGmGameTests.New("instant-mail-source",owner.Id);
        await SqliteStateStore.CreatePlayersAsync(path,source.Path,null,default);
        var store=SqliteStateStore.OpenPlayers(path,root);
        await store.InitializeLocalEntryAsync(default);
        LocalAccountSnapshot account;
        using(var login=await store.PrepareLoginAsync(owner.Id,default)){login.Commit();account=login.Proposed;}
        var recipient=account.Characters.Single();
        await store.ReleaseOwnerAsync(owner.Id,default);
        ICommandExecutor Gm()=>new LocalGmExecutor(store,new LocalGameplayRulesTests.QuestCatalog(),items.GetGm,policy,
            new LocalCommerceExecutor(store,CommerceTests.FixtureCatalog(),new CommerceIntegrationTests.Items(),new FoundationExecutor()));
        var frames=new List<WirePacket>();
        var route=new RouteContext(owner,(bytes,ct)=>
        {
            frames.Add(PacketCodec.Decode(bytes,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_)=>ValueTask.CompletedTask);
        var operations=new GmOperationsStore(path);
        using var service=new LocalGmOperatorService(root,policy,NullLogger<LocalGmOperatorService>.Instance,items,Gm,_=>route)
            {Operations=operations};
        var mail=new LocalGmMailGrantCommand(owner.Account,recipient.Id,110,3,Guid.NewGuid(),"网页 GM 发放");
        Check.Equal("Forbidden",(await service.GrantMailAsync(mail,default)).Status);
        var first=await service.GrantWebMailAsync(mail,default);
        Check.True(first.Status=="Granted"&&first.ReadBack&&first.MailGrant!=null,first.Status+" "+first.Reason);
        Check.Equal("Replay",(await service.GrantWebMailAsync(mail,default)).Status);
        Check.Equal("Forbidden",(await service.GrantMailAsync(mail,default)).Status);
        Check.Equal("Rejected",(await service.GrantWebMailAsync(mail with {Count=4},default)).Status);
        string code=operations.CreateCdk(110,7,"测试材料");
        await service.RedeemCdkAsync(owner.Account,recipient.Id,code,default);
        await service.RedeemCdkAsync(owner.Account,recipient.Id,code,default);
        Check.Equal("used",operations.ListCdks().Single().State);
        var extra=await service.GrantWebMailAsync(mail with {OperationId=Guid.NewGuid(),Count=1},default);
        Check.True(extra.Status=="Granted"&&extra.ReadBack,extra.Status+" "+extra.Reason);
        var discard=new LocalGmDeleteMailCommand(owner.Account,recipient.Id,extra.CharacterRevision,[extra.MailGrant!.MailId]);
        Check.True((await service.DeleteWebMailAsync(discard,default)).Deleted);
        Check.True(!(await service.DeleteWebMailAsync(discard,default)).Deleted);
        Check.True(!new LocalGmMailOutbox(root).Pending().Any()&&frames.Count==0);
        using(var login=await store.PrepareLoginAsync(owner.Id,default)){login.Commit();account=login.Proposed;}
        var saved=account.Characters.Single();
        var attachments=saved.Gameplay.Mailbox.Mails.Where(m=>!m.Deleted).SelectMany(m=>m.Attachments).ToArray();
        Check.True(attachments.Select(a=>a.Asset.Count).Order().SequenceEqual(new uint[]{3,7}));
        Check.True(attachments.All(a=>a.Asset.InstanceId!=Guid.Empty));
        using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=saved},false,default))
        {select.Commit();account=select.Proposed;}
        var run=new LocalDungeonState(owner.Id,account.Epoch,saved.Id,LocalDungeonPhase.Ready,2,[3u]){RunId=Guid.NewGuid()};
        executor.Fixture=new(){Path=path,Store=store,Account=account,Assets=await store.ReadAssetsAsync(account,default),Run=run};
        executor.Inner=new LocalMailboxPresentationExecutor(Gm());
        await owner.SubmitAsync(new BootstrapSeed());
        service.Register(owner);
        Check.True(!LocalAssetsRules.CanMove(account,run));
        var dungeon=mail with {OperationId=Guid.NewGuid(),Count=4};
        var sent=await service.GrantWebMailAsync(dungeon,default);
        Check.True(sent.Status=="Granted"&&sent.ReadBack,sent.Status+" "+sent.Reason);
        Check.Equal("Replay",(await service.GrantWebMailAsync(dungeon,default)).Status);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{99}));
        Check.Bytes([3,0],frames.Single().Body);
        var current=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        var messages=current.Gameplay.Mailbox.Mails.Where(m=>!m.Deleted).ToArray();
        Check.Equal(3,messages.Length);
        Check.True((await owner.SubmitAsync(new LocalMailClaimCommand(4,[messages[0].Attachments[0].ClaimId]))).Outcome
            is LocalCommerceOutcome {Result:LocalCommerceStatus.Rejected});
        var deleted=await service.DeleteWebMailAsync(new(owner.Account,current.Id,current.Revision,[..messages.Select(m=>m.MailId)]),default);
        Check.True(deleted.Deleted&&deleted.Pushed);
        Check.True(frames.Select(f=>f.Opcode).SequenceEqual(new ushort[]{99,99}));
        Check.Bytes([0,0],frames.Last().Body);
        var cold=await store.ReadLocalEntryAsync(owner.Id,account.Epoch,default);
        Check.True(cold.Selected!.Gameplay.Mailbox.Mails.All(m=>m.Deleted&&m.FullyClaimed));
        Check.True(owner.Snapshot.Get<LocalDungeonState>()==run);
    }

    private static async Task OnlineWebMail()
    {
        string root=Path.Combine(Program.Work,"gm-online-mail");
        string pvf=ResourceCacheTests.Write("gm-online-mail-resource",
            ("list/equipment.lst",Encoding.ASCII.GetBytes("120 `equipment/sword.equ`"),0),
            ("list/stackable.lst",Encoding.ASCII.GetBytes("110 `stackable/material.stk`"),0),
            ("equipment/sword.equ",Encoding.ASCII.GetBytes("[equipment type]\n`[weapon]`\n[usable job]\n`[all]`\n[minimum level]\n1\n[durability]\n45\n[weight]\n0\n"),0),
            ("stackable/material.stk",Encoding.ASCII.GetBytes("[stackable type]\n`[material]` 0\n[stack limit]\n20\n[weight]\n0\n"),0));
        using var resources=new PvfResourceProvider(pvf);
        var items=new LocalPvfItemTemplates(resources);
        var policy=new LocalGmPolicy([]);
        var executor=new DelegatingExecutor();
        await using var owner=new GameSession(8,executor){Account="player01"};
        using(LocalAccountContext.Use(owner.Account))
        {
            var source=await LocalGmGameTests.New("native-web-mail",owner.Id);
            var granted=await source.Executor(policy:new([owner.Account])).ExecuteAsync(
                new LocalGmCommand("//item 120",Guid.NewGuid().ToString("N")),source.Context,default);
            Check.Equal(LocalGmStatus.Granted,((LocalGmOutcome)source.Apply(granted).Outcome!).Result);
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
        using var service=new LocalGmOperatorService(root,policy,NullLogger<LocalGmOperatorService>.Instance,items,route:server.GameRoute)
            {Operations=new GmOperationsStore(fixture.Path)};
        var stack=new LocalGmMailGrantCommand(owner.Account,fixture.Account.Selected!.Id,110,3,Guid.NewGuid(),"网页 GM 发放");
        Check.Equal("Forbidden",(await service.GrantMailAsync(stack,default)).Status);
        Check.Equal("Queued",(await service.GrantWebMailAsync(stack,default)).Status);
        Check.True(new LocalGmMailOutbox(root).Read(stack.OperationId)!.WebOperator);
        service.Register(owner);
        Check.Equal("Rejected",(await service.GrantWebMailAsync(stack with {Count=4},default)).Status);
        var reply=await service.GrantWebMailAsync(stack,default);
        Check.True(reply.ReadBack&&reply.Status=="Granted",reply.Status+" "+reply.Reason);
        await LocalEntryTests.ReadExpected(socket,0,97,0);
        Check.Bytes([1,0],(await LocalEntryTests.ReadExpected(socket,0,99,0)).Body);
        var replay=await service.GrantWebMailAsync(stack,default);
        Check.Equal("Replay",replay.Status);Check.Equal(reply.MailGrant,replay.MailGrant);
        await NoReply(socket);
        var old=owner.Snapshot.Get<LocalAccountSnapshot>()!;
        var weapon=stack with {TemplateId=120,Count=1,Reinforcement=5,Forge=2,OperationId=Guid.NewGuid()};
        Directory.CreateDirectory(Path.Combine(root,"GmWeb"));
        Directory.CreateDirectory(Path.Combine(root,"runtime"));
        var web=new GmWebService(root,pvf,null,fixture.Path,service,items,new LocalGameplayRulesTests.QuestCatalog(),
            new CashAccountCargoTests.Catalog(),NullLogger<GmWebService>.Instance,fixture.Store);
        string? url=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_URL");
        string? expose=Environment.GetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC");
        try
        {
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL","http://127.0.0.1:0");
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC","0");
            await web.StartAsync(default);
            var uri=new Uri(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(root,"runtime","gm-web.json"))).GetProperty("url").GetString()!);
            Check.True(uri.IsLoopback);
            using var http=new HttpClient(new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false}){BaseAddress=uri,Timeout=TimeSpan.FromSeconds(5)};
            string endpoint=$"/api/characters/{weapon.Character}/equipment-mail";
            var intent=new {itemId=weapon.TemplateId,count=1,requestId=weapon.OperationId,equipment=new{upgradeLevel=5,forgingLevel=2,amplifyType=0}};
            using(var denied=await http.PostAsJsonAsync(endpoint,intent))Check.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
            http.DefaultRequestHeaders.Add("Origin",uri.GetLeftPart(UriPartial.Authority));
            http.DefaultRequestHeaders.Add("X-GM-Request","1");
            // 控制台生成并查询单次码。制码不是发信，不能给在线玩家推送邮件。
            using(var oversized=await http.PostAsJsonAsync("/api/cdk/create",new {itemId=110,count=201}))
                Check.Equal(HttpStatusCode.BadRequest,oversized.StatusCode);
            using(var created=await http.PostAsJsonAsync("/api/cdk/create",new {itemId=110,count=7}))
            {
                string body=await created.Content.ReadAsStringAsync();
                Check.True(created.IsSuccessStatusCode,body);
                string code=JsonSerializer.Deserialize<JsonElement>(body).GetProperty("code").GetString()!;
                Check.Equal(24,code.Length);
                var result=await http.GetFromJsonAsync<JsonElement>("/api/cdk/list");
                var entry=result.GetProperty("items").EnumerateArray().Single();
                Check.Equal(code,entry.GetProperty("code").GetString());
                Check.Equal("unused",entry.GetProperty("state").GetString());
                Check.Equal(7,entry.GetProperty("count").GetInt32());
                Check.Equal(110,entry.GetProperty("itemId").GetInt32());
            }
            await EditOnlineGear(http,socket,owner,weapon.Character);
            var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!.Cera;
            var credit=new {amount=50,requestId=Guid.NewGuid()};
            using(var response=await http.PostAsJsonAsync($"/api/characters/{weapon.Character}/cera",credit))
                Check.True(response.IsSuccessStatusCode,await response.Content.ReadAsStringAsync());
            var credited=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
            Check.Equal(before+credit.amount,credited.Cera);
            Check.Bytes(LocalEntryPackets.AccountWallet(credited.Cera,credited.EventCera),
                (await LocalEntryTests.ReadExpected(socket,0,53,0)).Body);
            foreach(string status in new[]{"Granted","Replay"})
            {
                using var response=await http.PostAsJsonAsync(endpoint,intent);
                string result=await response.Content.ReadAsStringAsync();
                Check.True(response.IsSuccessStatusCode,result);
                var json=JsonSerializer.Deserialize<JsonElement>(result);
                Check.Equal(status,json.GetProperty("status").GetString()!);
                Check.True(!json.GetProperty("queued").GetBoolean());
                var letter=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.MailId!=reply.MailGrant!.MailId);
                Check.Equal(letter.MailId.ToString(System.Globalization.CultureInfo.InvariantCulture),json.GetProperty("mailId").GetString());
            }
        }
        finally
        {
            await web.StopAsync(default);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_URL",url);
            Environment.SetEnvironmentVariable("SERVE100_GM_WEB_PUBLIC",expose);
        }
        var sent=await service.GrantWebMailAsync(weapon,default);
        Check.True(sent.ReadBack&&sent.Status=="Replay",sent.Status+" "+sent.Reason);
        await LocalEntryTests.ReadExpected(socket,0,97,0);
        Check.Bytes([2,0],(await LocalEntryTests.ReadExpected(socket,0,99,0)).Body);
        Check.True(!await service.NotifyCommittedAsync(old,(_,_)=>throw new Exception("stale projection"),default));
        using(LocalAccountContext.Use(owner.Account))
        {
            var cold=await fixture.Store.ReadLocalEntryAsync(owner.Id,old.Epoch,default);
            var mails=cold.Selected!.Gameplay.Mailbox.Mails;
            Check.Equal(2,mails.Length);
            var sword=mails.Single(m=>m.MailId==sent.MailGrant!.MailId).Attachments.Single().Asset;
            Check.Equal((byte)5,sword.Raw119[10]);Check.Equal((byte)2,sword.Raw119[0x57]);
            Check.Equal(3u,mails.Single(m=>m.MailId==reply.MailGrant!.MailId).Attachments.Single().Asset.Count);
        }
    }
}
