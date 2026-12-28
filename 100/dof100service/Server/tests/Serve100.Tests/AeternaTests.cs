using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class AeternaTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Aeterna PVF field snapshot, normal and hard encounters, fatigue and persisted growth",World);
        yield return ("Aeterna channel login starts in its own town",FirstScene);
        yield return ("Aeterna PVF expedition tables, supplies, costumes and shops",Tables);
        yield return ("Aeterna expedition levels, missions, books and gear registration persist per account",Expedition);
        yield return ("Aeterna workshop start, catalyst, collect and refusals keep materials honest",Workshop);
        yield return ("Aeterna scrolls, capsules, essence, faces and disguise potions",Supplies);
    }

    private static Task FirstScene()
    {
        var hero=LocalTownResourceTests.ConnectionCharacter(100) with {Level=100,Town=38,Area=0};
        hero=hero with {Gameplay=hero.Gameplay with {Initialized=true,Quests=hero.Gameplay.Quests with
            {Cleared=hero.Gameplay.Quests.Cleared.SetItem(LocalAeternaEncounter.Quest,1)}}};
        Check.True(LocalSemiRaidLobbyModule.FirstScene(LocalChannelCatalog.AeternaId,hero) is {Town:47,Area:0});
        Check.True(LocalSemiRaidLobbyModule.FirstScene(LocalChannelCatalog.TownId,hero) is null);
        Check.True(LocalSemiRaidLobbyModule.FirstScene(LocalChannelCatalog.AeternaId,hero with {Level=99}) is null);
        return Task.CompletedTask;
    }

    private static Task World()
    {
        using var source=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),
            Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var world=new LocalAeternaWorld(source);
        Check.True(world.CanMove(0,1,1)&&world.CanMove(1,2,1)&&!world.CanMove(1,5,99));
        var field=world.Field(2);
        Check.True(field.Points.Length==25&&field.Points.Count(x=>x.Target is not null)==15);
        var point=field.Points.First(x=>x.Target is not null);
        var used=field.Consume(point.Id,1000);var snapshot=used.Snapshot();
        Check.True(used.Refresh(1029)==used&&used.Refresh(1060).Pending.IsEmpty&&used.Refresh(1060).Points.Count(x=>x.Target is not null)==15);
        Check.True(snapshot.Length==8+25*41&&BinaryPrimitives.ReadInt32LittleEndian(snapshot.AsSpan(16+41*point.Id))==0);
        var arena=world.Arena(2,point);
        Check.True(arena is {Id:400001053,EntryFatigueCost:4,RoomFatigueCost:0,Difficulty:1,Aeterna.Seconds:180});
        Check.True(arena.Start.MapId==400002160&&arena.Rooms.Single(arena.IsBossRoom).Monsters.Length==point.Target!.Monsters.Length
            &&point.Target!.Monsters.Length is 15 or 20);
        var guide=world.Field(4);var guideRow=guide.Snapshot().AsSpan(8+41*22);
        Check.True(guide.Points.Single(x=>x.Id==22).Npc==400001203&&BinaryPrimitives.ReadInt32LittleEndian(guideRow[8..])==2
            &&BinaryPrimitives.ReadInt32LittleEndian(guideRow[12..])==400001203);
        var bosses=world.Field(5);
        Check.True(bosses.HardNotice(1000) is {Length:16} notice&&BinaryPrimitives.ReadInt32LittleEndian(notice.AsSpan(8))==105);
        var normal=world.Arena(5,bosses.Points.Single(x=>x.Target?.Group==104));
        var hard=world.Arena(5,bosses.Points.Single(x=>x.Target?.Group==105));
        Check.True(normal is {Id:400001003,EntryFatigueCost:15,EntryMaterialId:490019298,EntryMaterialCount:50});
        Check.True(hard is {Id:400001010,EntryFatigueCost:30,EntryMaterialCount:1500});
        Check.True(normal.Rooms.Single(normal.IsBossRoom).Monsters is [{Code:407001422,Type:3}]);
        var run=LocalDungeonState.Empty with {Definition=normal,RunId=Guid.NewGuid(),DungeonCleared=true,ClearElapsedMilliseconds=60000};
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[],null);
        var after=normal.Aeterna!.Complete(assets,run,"kill");
        Check.True(after.Receipts.Values.Single().Result==normal.Aeterna.Experience+"|104");
        Check.Throws<InvalidDataException>(()=>normal.Aeterna.Complete(assets,run with {DungeonCleared=false},"kill"));
        Check.Throws<InvalidDataException>(()=>normal.Aeterna.Complete(assets,run with {ClearElapsedMilliseconds=481000},"kill"));
        return Task.CompletedTask;
    }

    private static PvfResourceProvider Pvf()=>new(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
    private const uint Coin=490019298;

    private static Task Tables()
    {
        using var pvf=Pvf();
        var world=new LocalAeternaWorld(pvf);var rules=world.Rules;var items=new LocalPvfItemTemplates(pvf);
        Check.Equal(99,(int)rules.MaximumLevel);
        Check.Equal((91,50,6,4),(rules.Recipes.Count,rules.MissionLevel,rules.Missions.Length,rules.SlotLevels.Length));
        Check.True(rules.Recipes.Values.All(r=>r.Products.Length>0&&r.Materials.Length>0&&r.Id is >0 and <=255));
        Check.True(rules.Recipes.Values.All(r=>r.Products.Sum(p=>(long)p.Weight)==1000000),"Recipe weights");
        Check.Equal((5,286),(rules.MonsterRewards.Length,rules.Pages.Count));
        Check.Equal((60,60),(rules.UniqueReward.Need,rules.SynergyReward.Need));
        Check.True(rules.Standard.All(x=>rules.Pages.ContainsKey(x.Value)));
        // 每一件会发出或扣除的物品都必须能生成模板。
        var ids=rules.LevelRewards.Values.SelectMany(x=>x).Concat(rules.Missions.SelectMany(x=>x.Rewards)).Concat(rules.Recipes.Values.SelectMany(x=>x.Materials)).Select(x=>x.Item)
            .Concat(rules.Recipes.Values.SelectMany(x=>x.Products).Select(x=>x.Item)).Concat(rules.MonsterRewards.Select(x=>x.Item))
            .Append(rules.UniqueReward.Item).Append(rules.SynergyReward.Item).Append(rules.Catalyst)
            .Concat(Enumerable.Range(490019558,11).Select(x=>(uint)x)).Concat(Enumerable.Range(490020245,7).Select(x=>(uint)x))
            .Concat(new uint[]{490019630,490019631,490019632,490019633,490019634,490019763,490019768,490019772,490019783,490019784,490019785}).Distinct().ToArray();
        var bad=new List<string>();
        foreach(uint id in ids)
        {
            try{items.PrepareGm(id);if(items.GetGm(id) is null)bad.Add(id+": special");}
            catch(InvalidDataException ex){bad.Add(id+": "+ex.Message);}
        }
        Check.True(bad.Count==0,string.Join("; ",bad));
        string Text(uint id)=>pvf.ReadCommerceText(pvf.ReadCommerceIndex("stackable").Entries[id]);
        var potions=new LocalPvfPotionCatalog();
        for(uint id=490019558;id<=490019564;id++)
        {Check.True(potions.Prepare(items.GetGm(id)!,Text(id)),Text(id));Check.True(potions.GetPotion(id) is {DungeonOnly:true,ClientEffect:true,CooldownMilliseconds:1000});}
        foreach(uint id in new uint[]{490019763,490019764,490019765,490019766,490019768,490019769,490019772})
        {items.PrepareGm(id);Check.True(potions.Prepare(items.GetGm(id)!,Text(id)),Text(id));}
        Check.True(world.Supply(490019636).Capsule==25000&&world.Supply(490019567).Waypoint.SequenceEqual([33,946,468])&&world.Supply(1).Capsule==0);
        for(uint id=490020245;id<=490020251;id++)Check.Equal(410000054+(int)(id-490020245),world.Action(id).Face);
        Check.True(world.Action(490019783).Upgrades[100051011]==100051020&&world.Action(490019784).Upgrades[100301425]==100301434&&world.Action(490019785).Upgrades.Count>0);
        var disguises=new LocalDisguiseCatalog(pvf);
        Check.True(Enumerable.Range(490019631,4).Select(id=>disguises.Find((uint)id)!.Forms.Length).SequenceEqual([4,4,6,8])
            &&disguises.Find(490019631)!.Forms[0]==new LocalDisguiseForm(2,407001438,300));
        var commerce=new LocalCommerceCatalog(pvf);bool strict=ResourcePins.Strict;
        try{ResourcePins.Strict=false;commerce.Prepare();}finally{ResourcePins.Strict=strict;}
        commerce.PrepareGiftBoxes([490019639,490019654,490019786],items);
        Check.True(commerce.FindGiftBox(490019639) is {SelectionCount:0,Categories.Length:2} costume&&costume.Materials.SequenceEqual([new(490019648,8)])
            &&costume.Categories.All(x=>x.Rewards.Length==9&&x.Rewards.All(r=>r.Available)));
        Check.True(commerce.FindGiftBox(490019786) is {Materials.IsEmpty:true,Categories.Length:24});
        var gaps=commerce.ProductGaps.Where(x=>x.Shop is 400000145 or 400000146 or 400000147 or 400000155).ToArray();
        Check.True(gaps.Length==0,string.Join("; ",gaps.Select(x=>x.ToString())));
        foreach(var (shop,item) in new (uint,uint)[]{(400000145,490019639),(400000155,490019763),(400000155,490019768)})
            _=commerce.ResolveNpc(LocalTownResourceTests.ConnectionCharacter(100),0,shop,item);
        return Task.CompletedTask;
    }

    private static async Task<(ActivityFixture F,LocalAeternaWorld World,LocalPvfItemTemplates Items,PvfResourceProvider Pvf)> Open(string name)
    {
        var pvf=Pvf();var world=new LocalAeternaWorld(pvf);var items=new LocalPvfItemTemplates(pvf);
        LocalItemTemplate? Prepare(uint id){items.PrepareGm(id);return items.GetGm(id);}
        var f=await ActivityFixture.New(name,(store,inner,clock)=>
        {
            store.BindAeterna(()=>world.Rules);
            return new LocalAeternaExecutor(store,store,()=>world.Rules,Prepare,items.GmItemName,inner,clock.GetUtcNow);
        });
        var c=f.Account.Selected!;
        c=c with {Level=100,Gameplay=c.Gameplay with {Initialized=true,Quests=c.Gameplay.Quests with {Cleared=c.Gameplay.Quests.Cleared.SetItem(8751,1)}}};
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,c,f.Assets,default)){write.Commit();await f.Reseed(write.ProposedAccount);}
        c=f.Account.Selected! with {Town=47,Area=0,Revision=f.Account.Selected.Revision+1};
        using(var move=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=c,Characters=[c]},false,default)){move.Commit();await f.Reseed(move.Proposed);}
        return (f,world,items,pvf);
    }
    private static async Task Give(ActivityFixture f,LocalPvfItemTemplates items,params (uint Item,uint Count)[] rows)
    {
        var next=f.Assets;
        foreach(var (item,count) in rows)
        {
            items.PrepareGm(item);
            next=LocalAssetsRules.PlanGrant(f.Account,next,LocalGiftBoxRules.Grant(items.GetGm(item)!,count,f.Time.Now,items.GetGm(item)!.Kind==LocalItemKind.Stackable?null:77u));
        }
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default);
        write.Commit();await f.Reseed(write.ProposedAccount);
    }
    private static async Task<LocalAeternaOutcome> Run(ActivityFixture f,SessionCommand command)=>(LocalAeternaOutcome)(await f.Session.SubmitAsync(command)).Outcome!;
    private static async Task<LocalAeternaProgress> Win(ActivityFixture f,int experience,int group,string id)
    {
        using var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,
            f.Assets with {Receipts=f.Assets.Receipts.Add(LocalAeternaEncounter.ClearPrefix+id,new(LocalAeternaEncounter.ClearPrefix+id,"kill",experience+"|"+group))},default);
        write.Commit();await f.Reseed(write.ProposedAccount);
        return (await Run(f,new LocalAeternaVisitCommand())).Progress!;
    }
    private static uint Count(ActivityFixture f,uint item)=>(uint)LocalItemRules.All(f.Assets).Where(x=>x.Template.TemplateId==item).Sum(x=>x.Count);

    private static async Task Expedition()
    {
        var (f,world,items,pvf)=await Open("aeterna-expedition");
        using var _=pvf;await using var __=f;var rules=world.Rules;
        var state=(await Run(f,new LocalAeternaVisitCommand())).Progress!;
        Check.True(state.Level==1&&state.Profile().Length==105&&f.Document("s9a1_aeterna") is not null);
        int field=rules.Groups.First(x=>!x.Value.Boss).Key,boss=rules.Groups.First(x=>x.Value.Boss).Key;
        state=await Win(f,rules.Required[2]+1,field,"a");
        Check.Equal((2,1,1,0),(state.Level,state.Experience,state.Groups[field],state.Field));
        // 同一收据只记一次；普通存档不增加进度。
        await Give(f,items,(Coin,1));
        state=(await Run(f,new LocalAeternaVisitCommand())).Progress!;Check.Equal((2,1),(state.Level,state.Groups[field]));
        int reward=rules.LevelRewards.Keys.Min();
        if(reward>2)Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Level,reward))).Ok);
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Mission,0))).Ok);
        state=await Win(f,rules.Required.Skip(3).Take(48).Sum(),field,"b");Check.Equal(50,(int)state.Level);
        var level=rules.LevelRewards[reward];var had=level.ToDictionary(x=>x.Item,x=>Count(f,x.Item));
        var claimed=await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Level,reward));
        Check.True(claimed.Ok,claimed.Reason??"");Check.True(level.All(x=>Count(f,x.Item)==had[x.Item]+x.Count));
        Check.Equal((byte)1,claimed.Progress!.Profile()[4+reward]);
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Level,reward))).Ok);
        // 委托：在线、野外、首领计数，按日清空。
        Check.True((await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Mission,0))).Ok);
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Mission,0))).Ok);
        state=(await Run(f,new LocalAeternaVisitCommand(rules.Missions[1].Goal))).Progress!;Check.Equal(rules.Missions[1].Goal,state.Online);
        Check.True((await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Mission,1))).Ok);
        for(int i=0;i<rules.Missions[4].Goal;i++)state=await Win(f,0,boss,"boss"+i);
        Check.Equal(rules.Missions[4].Goal,state.Boss);
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Mission,5))).Ok);
        Check.Equal(1+6*6,state.MissionBody(rules).Length);
        f.Time.Now=f.Time.Now.AddDays(1);
        state=(await Run(f,new LocalAeternaVisitCommand())).Progress!;Check.Equal((0,0,0),(state.Online,state.Boss,state.Missions));
        Check.True(state.Level>=50&&state.Claimed.Contains(reward));
        // 怪物图鉴按顺序领取。
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,0,3))).Ok);
        int serial=0;
        foreach(var (id,group) in rules.Groups.Take(rules.MonsterRewards[1].Need))
            while(state.Groups.GetValueOrDefault(id)<group.Need)state=await Win(f,0,id,"book"+serial++);
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,1,3))).Ok);
        Check.True((await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,0,3))).Ok);
        Check.True((await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,1,3))).Ok);
        // 装备图鉴：集齐一页才能领取。
        var unique=rules.Pages.Where(x=>x.Value==1).Select(x=>x.Key).ToImmutableArray();
        state=(await Run(f,new LocalAeternaVisitCommand(0,unique[..(rules.UniqueReward.Need-1)]))).Progress!;
        Check.True(state.Gear.Count==rules.UniqueReward.Need-1&&state.GearBook().Length==6+4*state.Gear.Count);
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,0,4))).Ok);
        await Run(f,new LocalAeternaVisitCommand(0,unique));
        var book=await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,0,4));
        Check.True(book.Ok&&Count(f,rules.UniqueReward.Item)>0,book.Reason??"");
        Check.True(!(await Run(f,new LocalAeternaClaimCommand(LocalAeternaClaimKind.Book,0,5))).Ok);
        var cold=await f.Store.ReadAeternaAsync(f.Account,default);
        Check.True(cold.GearClaims==1&&cold.MonsterClaims==3&&cold.Gear.SetEquals(unique));
    }

    private static async Task Workshop()
    {
        var (f,world,items,pvf)=await Open("aeterna-workshop");
        using var _=pvf;await using var __=f;var rules=world.Rules;
        await Run(f,new LocalAeternaVisitCommand());
        await Win(f,rules.Required.Skip(2).Sum(),rules.Groups.First().Key,"max");
        var recipe=rules.Recipes.Values.First(r=>r.WeeklyLimit>0&&r.Seconds>rules.CatalystSeconds);
        Check.True(!(await Run(f,new LocalAeternaCraftCommand(0,0,recipe.Id))).Ok);
        await Give(f,items,[..recipe.Materials.Select(x=>(x.Item,x.Count)),(rules.Catalyst,500)]);
        var before=recipe.Materials.ToDictionary(x=>x.Item,x=>Count(f,x.Item));
        var started=await Run(f,new LocalAeternaCraftCommand(0,0,recipe.Id));Check.True(started.Ok,started.Reason??"");
        Check.True(recipe.Materials.All(x=>Count(f,x.Item)==before[x.Item]-x.Count));
        Check.Equal((byte)recipe.Id,started.Progress!.WorkshopBody()[0]);Check.Equal((byte)recipe.Id,started.Progress.WorkshopBody()[36]);
        Check.True(!(await Run(f,new LocalAeternaCraftCommand(0,0,recipe.Id))).Ok&&!(await Run(f,new LocalAeternaCraftCommand(1,0,recipe.Id))).Ok);
        uint fuel=Count(f,rules.Catalyst);
        Check.True(!(await Run(f,new LocalAeternaCraftCommand(2,0,100000000))).Ok);Check.Equal(fuel,Count(f,rules.Catalyst));
        var faster=await Run(f,new LocalAeternaCraftCommand(2,0,1));
        Check.True(faster.Ok&&Count(f,rules.Catalyst)==fuel-1&&faster.Progress!.Slots[0]!.Finish==started.Progress.Slots[0]!.Finish-rules.CatalystSeconds);
        f.Time.Now=f.Time.Now.AddSeconds(recipe.Seconds);
        var line=faster.Progress!.Slots[0]!.Line;
        var done=await Run(f,new LocalAeternaCraftCommand(1,0,recipe.Id));
        Check.True(done.Ok&&done.Product!.Line==line&&Count(f,done.Product.Item)>=done.Product.Count&&done.Progress!.Slots[0] is null&&done.Progress.Crafted==1,done.Reason??"");
        Check.True(!(await Run(f,new LocalAeternaCraftCommand(1,0,recipe.Id))).Ok);
    }

    private sealed class Unhandled:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>throw new InvalidOperationException("C507 fell through");
    }
    private static async Task Supplies()
    {
        var (f,world,items,pvf)=await Open("aeterna-supplies");
        using var _=pvf;await using var __=f;var rules=world.Rules;
        await Give(f,items,(490019636,2),(490020245,2),(490019783,1),(100051011,1),(490019567,1));
        ushort Slot(uint item)=>LocalItemRules.All(f.Assets).First(x=>x.Location==0&&x.Template.TemplateId==item).Slot;
        var state=(await Run(f,new LocalAeternaCapsuleCommand(Slot(490019636),490019636,25000))).Progress!;
        Check.True(state.Level>1&&Count(f,490019636)==1);
        var face=await Run(f,new LocalAeternaFaceCommand(Slot(490020245),490020245,410000054));
        Check.True(face.Ok&&Count(f,490020245)==1&&!(await Run(f,new LocalAeternaFaceCommand(Slot(490020245),490020245,410000054))).Ok);
        Check.True(face.Progress!.FaceList().SequenceEqual((byte[])[3,0,0,1,0,..BitConverter.GetBytes(410000054),0,0,0,0]));
        Check.True(!(await Run(f,new LocalAeternaFaceChoiceCommand([410000055,0,0,0]))).Ok);
        var chosen=(await Run(f,new LocalAeternaFaceChoiceCommand([0,410000054,0,0]))).Progress!;
        Check.Equal(410000054,BinaryPrimitives.ReadInt32LittleEndian(chosen.FaceSelection(f.Account.Selected!.Id).AsSpan(5)));
        var body=new byte[44];body[0]=3;BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),410000054);
        Check.True(LocalAeternaModule.FaceChoice(body,out var ids)&&ids.SequenceEqual([0,410000054,0,0]));
        body[0]=4;Check.True(!LocalAeternaModule.FaceChoice(body,out ids));
        // 精髓：原格原件换成史诗，不登记图鉴。
        var gear=LocalItemRules.All(f.Assets).Single(x=>x.Template.TemplateId==100051011);
        var upgrades=world.Action(490019783).Upgrades;
        Check.True(!(await Run(f,new LocalAeternaEssenceCommand(Slot(490019783),490019783,gear.Slot+1,upgrades))).Ok&&Count(f,490019783)==1);
        var up=await Run(f,new LocalAeternaEssenceCommand(Slot(490019783),490019783,gear.Slot,upgrades));Check.True(up.Ok,up.Reason??"");
        var epic=LocalItemRules.All(f.Assets).Single(x=>x.InstanceId==gear.InstanceId);
        Check.True(epic.Template.TemplateId==100051020&&epic.Slot==gear.Slot&&epic.Attributes==gear.Attributes&&Count(f,490019783)==0);
        var saved=LocalItemRules.All(await f.Store.ReadAssetsAsync(f.Account,default)).Single(x=>x.Slot==gear.Slot&&x.Location==0);
        Check.Equal(100051020u,saved.Template.TemplateId);
        // 客户端对胶囊发 C507 动作 286，只带格子。
        await Give(f,items,(490019760,2));
        var route=LocalAeternaModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new Unhandled())],
            new LocalDungeonCatalog(pvf)).Single(r=>r.Key.Opcode==507).Value;
        var request=new byte[19];BinaryPrimitives.WriteUInt16LittleEndian(request,Slot(490019760));request[7]=286-256;request[8]=1;
        f.Frames.Clear();
        var eaten=await route.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,507,9,false,request,[]),f.Context with {ChannelId=LocalChannelCatalog.AeternaId},default);
        Check.Equal("LocalAeternaCapsule",eaten.Outcome);Check.Equal(1u,Count(f,490019760));
        Check.True(f.Frames[0].Opcode==507&&f.Frames[0].Body[0]==1&&f.Frames[1].Opcode==14);
        // 满级后卷轴仍可消耗，胶囊保留。
        await Win(f,rules.Required.Skip(2).Sum(),rules.Groups.First().Key,"max");
        Check.True(!(await Run(f,new LocalAeternaCapsuleCommand(Slot(490019636),490019636,25000))).Ok&&Count(f,490019636)==1);
        Check.True((await Run(f,new LocalAeternaCapsuleCommand(Slot(490019567),490019567,0))).Ok&&Count(f,490019567)==0);
        // 变身药水：城镇任意区域有效，精灵形态必须出自本瓶。
        await Give(f,items,(490019631,1));
        var catalog=new LocalDisguiseCatalog(pvf);
        var use=new LocalPotionUseCommand(44,Slot(490019631),0,1,490019631,0);
        LocalAssetsSnapshot spent=LocalDisguiseRules.Consume(f.Account,f.Assets,use,catalog.Find(490019631)!,1000);
        var c=f.Account.Selected!;
        var receipt=new LocalDisguiseState(f.Account.OwnerGuid,f.Account.Epoch,c.Id,use,1,1,1000,47,9);
        var shaped=LocalDisguiseRules.Apply(f.Account,spent,receipt,new(211,2,407001439,490019631),catalog.Find(490019631)!,1005);
        Check.True(shaped is {Form:407001439,EndsAt:1305});
        Check.Throws<InvalidDataException>(()=>LocalDisguiseRules.Apply(f.Account,spent,receipt,new(211,2,407001443,490019631),catalog.Find(490019631)!,1005));
        Check.True(LocalMegaphone.Matches(77,490019630)&&!LocalMegaphone.Matches(13,490019630)&&LocalMegaphonePackets.IsMode(77));
    }
}
