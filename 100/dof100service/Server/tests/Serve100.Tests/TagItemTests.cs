using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class TagItemTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Tag items are recognized by PVF action tags only",Tags);
        yield return("Roster background voucher unlocks one account image which C1724 can then select",Background);
        yield return("Town firework C251 spends one item and shows N219",Firework);
        yield return("Read-only inquiries always answer the client",Inquiry);
        yield return("C375 persists both sides of a duel and limits other character replies to wins",DuelRecords);
        yield return("Quick chat pages and option switches survive a reload and reach N173",Menu);
        yield return("Oculus time item lowers ritual progress by its PVF percent and never below zero",OculusTime);
        yield return("Pet seal C988 turns one bag pet into its capsule and keeps the rest",Seal);
        yield return("Mood C254 saves per character, checks the title page and projects into the town profile",Mood);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("PC room gifts, weapon rental and privilege sets follow the tier, daily limits and PVF tables",Rentals);
        yield return("Battle pass, creation and account cargo tag items apply their PVF amounts and keep refused items",Effects);
    }

    private static LocalTagItem? Parse(string action)=>LocalTagItemCatalog.Parse($"[action type]\n{action}\n[/action type]\n");
    private static Task Tags()
    {
        Check.Equal(new LocalTagItem(LocalTagItemKind.RosterImage,1,5),Parse("`[change bg select character]` 1 5"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.BattlePassExperience,18000),Parse("`[battle pass exp up]` 18000"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.Creation,2000),Parse("`[book of genesis add piece of creation]` 2000"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.AccountCargo),Parse("`[upgrade account cargo]`"));
        LocalTagItem? Firework(string rest)=>LocalTagItemCatalog.Parse("[shared effect]\n1\n"+rest);
        Check.Equal(new LocalTagItem(LocalTagItemKind.TownEffect),Firework("[string data]\n`A/5Colored_Firecracker.ani` `SOUND`\n[/string data]\n"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.TownEffect),Firework("[chn random image percent]\n0 50000 0 `a.ani` `b.ani`\n[/chn random image percent]\n"));
        Check.True(Firework("[chn random image percent]\n0 100000 10002868 `a.ani`\n[/chn random image percent]\n") is null);
        Check.True(Parse("`[rent point]` 1") is null);Check.True(LocalTagItemCatalog.Parse("[name]\n`x`") is null);
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalTagItemCatalog
    {
        public uint Capsule(uint pet)=>pet==63027?10002396u:0;
        public LocalTagItem? Get(uint item)=>item switch
        {
            2680401=>new(LocalTagItemKind.TownEffect),490023515=>new(LocalTagItemKind.RosterImage,1,5),490705740=>new(LocalTagItemKind.BattlePassExperience,50),
            490707650=>new(LocalTagItemKind.BattlePassExperience,18000),490023114=>new(LocalTagItemKind.Creation,2000),
            490705134=>new(LocalTagItemKind.AccountCargo),_=>null
        };
    }
    private sealed class Inner(string outcome):IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)=>ValueTask.FromResult(new RouteResult(outcome));
    }
    private static async Task<(ActivityFixture Fixture,Func<ushort,byte[],Task<RouteResult>> Send,Func<uint,byte[]> Body)> Open(string name,
        LocalBattlePassDefinition? pass=null,LocalAccountCargoDefinition? cargo=null)
    {
        var templates=new ActivityFixture.Templates(_=>false);ILocalTagItemCatalog catalog=new Catalog();
        var f=await ActivityFixture.New(name,(store,inner,clock)=>new LocalTagItemExecutor(store,catalog,()=>pass,()=>cargo,templates,inner,clock));
        var routes=LocalTagItemModule.Routes(new ushort[]{8,44,507}.Select(op=>new KeyValuePair<RouteKey,IFrameHandler>(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op),new Inner(op==8?"LocalEntryList":"Inner"))),catalog).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task<RouteResult> Send(ushort opcode,byte[] body)
        {
            f.Frames.Clear();
            return await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
        }
        return (f,Send,item=>new PacketWriter().U16(LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==item).Slot)
            .U8(0).U32(77).U32(item).U32(0).Bytes());
    }
    private static async Task Give(ActivityFixture f,Func<LocalAssetsSnapshot,LocalAssetsSnapshot>? edit,params (uint Id,uint Count)[] items)
    {
        var templates=new ActivityFixture.Templates(_=>false);
        var hero=f.Account.Selected! with {Level=100};
        var plan=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[..items.Select(i=>LocalGiftBoxRules.Grant(templates.Get(i.Id)!,i.Count,f.Time.Now))],new(),null,hero);
        using var save=await f.Store.PrepareTagItemAsync(f.Account,f.Assets,new(hero,edit?.Invoke(plan)??plan,[]),default);
        save.Commit();await f.Reseed(save.ProposedAccount);
    }
    private static uint Held(ActivityFixture f,uint id)=>(uint)LocalItemRules.All(f.Assets).Where(i=>i.Template.TemplateId==id).Sum(i=>i.Count);

    private static async Task Menu()
    {
        var f=await ActivityFixture.New("menu",(store,inner,clock)=>inner);await using var _=f;
        var routes=LocalMenuModule.Routes(f.Store,null).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Send(ushort opcode,byte[] body)=>await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
        var page=new byte[300];"hi\0stale"u8.CopyTo(page);"end"u8.CopyTo(page.AsSpan(240));
        await Send(368,[1,44,1,0,0,..page]);await Send(1932,[1,1]);await Send(1932,[0,0]);await Send(469,[]);
        Check.Equal((ushort)402,f.Frames.Single().Opcode);
        var saved=LocalQuickPhrases.Read(await f.Store.ReadDocumentAsync(f.Account,true,LocalQuickPhrases.Domain,default))!;
        Check.Equal(0x30002u,saved.Flags);Check.Equal(0,saved.First.Length);
        Check.Bytes("hi\0\0\0\0"u8.ToArray(),saved.Second[..6]);Check.Bytes("end"u8.ToArray(),saved.Second[240..243]);
        var restored=LocalGameOptionPackets.Restore([],saved.First,saved.Second,saved.Flags);
        Check.Equal(12+300+4,restored.Length);Check.Bytes([0,0,0,0,0,0,0,0,44,1,0,0,(byte)'h'],restored[..13]);
        Check.Throws<ProtocolException>(()=>LocalGameOptionPackets.ReadPhrases(new byte[305]));
    }

    private static async Task Background()
    {
        var (f,send,body)=await Open("roster-image");await using var _=f;
        await Give(f,null,(490023515,2),(555,1));
        Check.Equal("Inner",(await send(44,body(555))).Outcome);
        Check.Equal("LocalTagItemUsed",(await send(44,body(490023515))).Outcome);
        Check.Equal((byte)1,f.Frames[0].Body[0]);Check.Equal((ushort)13,f.Frames[1].Opcode);
        Check.Equal(1u,Held(f,490023515));
        var again=await send(44,body(490023515));
        Check.Equal("LocalTagItemRejected",again.Outcome);Check.True(again.Detail!.Contains("已经拥有",StringComparison.Ordinal),again.Detail);
        Check.Equal(1u,Held(f,490023515));
        // 城镇里不能换；回到选角界面后可选自带的 0–5 和已学习的背景。
        await send(1724,[1,5,0]);
        Check.Equal((ushort)1767,f.Frames.Single().Opcode);Check.Bytes([0,0,0,1,1,5,0,255,255,255,127],f.Frames.Single().Body);
        using(var back=await f.Store.PrepareSaveAsync(f.Account,f.Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default))
        {back.Commit();await f.Seat(back.Proposed);}
        await send(1724,[1,4,0]);Check.Bytes([0,0,0,1],f.Frames.Single().Body[..4]);
        await send(1724,[1,5,0]);Check.Bytes([1,5,0,1],f.Frames.Single().Body[..4]);
        Check.Equal("LocalEntryList",(await send(8,[])).Outcome);Check.Bytes([1,5,0,1],f.Frames.Single().Body[..4]);
        await send(1724,[0,3,0]);Check.Bytes([0,3,0,1],f.Frames.Single().Body[..4]);
    }

    private static async Task Firework()
    {
        var (f,send,body)=await Open("firework");await using var _=f;
        await Give(f,null,(2680401,2),(555,1));
        ushort slot=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==2680401).Slot;
        // 普通使用通道不扣烟火。
        Check.Equal("Inner",(await send(44,body(2680401))).Outcome);
        byte[] use=new PacketWriter().U32(2680401).U16(slot).Bytes();
        Check.Equal("LocalTownEffectUsed",(await send(251,use)).Outcome);
        Check.Bytes(new PacketWriter().U8(1).U16(slot).U8(0).Bytes(),f.Frames[0].Body);
        Check.Equal((ushort)219,f.Frames[1].Opcode);
        Check.Bytes(new PacketWriter().U16((ushort)f.Account.Selected!.Id).U32(2680401).U8(0).Bytes(),f.Frames[1].Body);
        Check.Equal(1u,Held(f,2680401));
        Check.Equal("LocalTownEffectRejected",(await send(251,new PacketWriter().U32(555).U16(slot).Bytes())).Outcome);
        Check.Bytes([0,22],f.Frames[0].Body[..2]);
    }

    private static Task OculusTime()
    {
        var parsed=LocalTagItemCatalog.Parse("[action type]\n`[oculus time bonus]` 2\n[/action type]\n[action usable dungeon]\n100000007 100002669\n[/action usable dungeon]\n");
        Check.Equal(new LocalTagItem(LocalTagItemKind.OculusTime,2){Dungeons="100000007 100002669"},parsed);
        // 1000 秒，每秒 10 刻度。
        var party=new LocalOculusState(default,1,1,1,default,1,0,LocalOculusPhase.Running,0,[],0,"") with {Ritual=new(0,10,1000,[])};
        var used=LocalOculusRitualRules.UseItem(party,10313638,"a",2,1000);
        Check.Equal(920_000L,LocalOculusRitualRules.Remaining(used.Ritual!,1000));Check.Equal((byte)8,used.PrayerProgress);
        used=LocalOculusRitualRules.UseItem(used,10313638,"b",50,1000);
        Check.Equal((byte)0,used.PrayerProgress);
        try{LocalOculusRitualRules.UseItem(party,10313638,"a",2,10_000);Check.True(false,"expired ritual accepted");}
        catch(InvalidDataException ex){Check.True(ex.Message.Contains("已经完成",StringComparison.Ordinal),ex.Message);}
        return Task.CompletedTask;
    }

    private static async Task Seal()
    {
        var (f,send,_)=await Open("pet-seal");await using var owner=f;
        await Give(f,null,(LocalTagItemRules.SealCapsule,2));
        LocalSpecialAssetGrant Pet(uint id)
        {
            var row=SpecialAssetsTests.Asset(LocalSpecialItemKind.Pet,0,id);
            return new(row.Template,new(0,0),row.Core153,Pet:new(Guid.Empty,0,"PET",1,0,100,0,0,0,0,0));
        }
        var hero=f.Account.Selected!;
        hero=hero with {Revision=hero.Revision+1,Gameplay=LocalSpecialAssetsRules.PlanGrant(hero.Gameplay,[Pet(63027),Pet(64000)])};
        using(var save=await f.Store.PrepareTagItemAsync(f.Account,f.Assets,new(hero,f.Assets,[]),default)){save.Commit();await f.Reseed(save.ProposedAccount);}
        ushort Slot(uint id)=>f.Account.Selected!.Gameplay.SpecialAssets.Items.Single(x=>x.Template.TemplateId==id).Slot;
        ushort source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==LocalTagItemRules.SealCapsule).Slot;
        Check.Equal("LocalPetSealRejected",(await send(988,new PacketWriter().U16(source).U16(Slot(64000)).Bytes())).Outcome);
        byte[] body=new PacketWriter().U16(source).U16(Slot(63027)).Bytes();
        var done=await send(988,body);Check.True(done.Outcome=="LocalPetSealed",done.Detail??"");
        Check.Bytes([1,..body],f.Frames[0].Body);
        Check.Equal(1u,Held(f,10002396));Check.Equal(1u,Held(f,LocalTagItemRules.SealCapsule));
        Check.Equal(64000u,f.Account.Selected!.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }

    private static async Task Inquiry()
    {
        var (f,_,_)=await Open("inquiry");await using var owner=f;
        var routes=LocalInquiryModule.Routes(null,(_,_,_)=>[],f.Store).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Send(ushort opcode,params byte[] body)
        {
            f.Frames.Clear();
            await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
        }
        byte[] area=new byte[17];await Send(745,area);Check.Bytes([0,19],f.Frames.Single().Body[..2]);
        area[16]=3;await Send(745,area);Check.Bytes([1],f.Frames.Single().Body);
        await Send(863,7,1,0,0);Check.Equal((ushort)589,f.Frames.Single().Opcode);
        Check.Bytes([7,1,0,0,0,0,0,0,0,1,0,0,0,0,0,0,0],f.Frames.Single().Body);
        await Send(1361);Check.True(f.Frames.Select(p=>p.Opcode).SequenceEqual(new ushort[]{1361,1434}));
        ushort me=(ushort)f.Account.Selected!.Id;
        await Send(375,0,0,1,2);Check.Equal(63,f.Frames.Single().Body.Length);
        Check.Bytes(new PacketWriter().U8(1).U16(me).U8(2).U8(1).Bytes(),f.Frames.Single().Body[..5]);
        await Send(375,99,0,0,1);Check.Bytes([0],f.Frames.Single().Body);
    }

    private static async Task DuelRecords()
    {
        await using var f=await ActivityFixture.New("duel-records",(_,inner,_)=>inner);
        var first=f.Account;
        ushort me=first.Selected!.Id;
        var previous=await f.Store.ReadDocumentAsync(first,false,"pvp_profile",default);
        await f.Store.SaveDocumentAsync(first,new(false,"pvp_profile",previous,"""{"Matches":7,"Wins":4,"RankPoints":321}"""),default);
        LocalAccountSnapshot other;
        using(LocalAccountContext.Use("duelpeer"))
        {
            using(var login=await f.Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();other=login.Proposed;}
            using(var list=await f.Store.PrepareSaveAsync(other,other with{Phase=LocalEntryPhase.CharacterList},false,default))
            {list.Commit();other=list.Proposed;}
            using(var create=await f.Store.PrepareCreateAsync(other,"DuelAlt",new LocalEntryTests.SyntheticTemplates().Get(0)!,1,default))
            {create.Commit();other=create.Proposed;}
            other=other with{Selected=other.Characters.Single()};
            await f.Store.ReleaseOwnerAsync(other.OwnerGuid,default);
        }
        ushort alt=other.Selected!.Id;
        var wrong=other with{Account="different"};
        await Check.ThrowsAsync<LocalEntryLeaseException>(()=>f.Store.RecordDuelAsync([new(first,true),new(wrong,false)],default));
        Check.Equal(new LocalDuelRecord(4,3),(await f.Store.ReadDuelRecordAsync(me,default))!.Value);
        await f.Store.RecordDuelAsync([new(first,false),new(other,true)],default);
        await f.Store.RecordDuelAsync([new(first,true),new(other,false)],default);
        var reopened=Serve100.Infrastructure.Storage.SqliteStateStore.OpenPlayers(f.Path,System.IO.Path.GetDirectoryName(f.Path)!);
        var handler=LocalInquiryModule.Routes(null,(_,_,_)=>[],reopened).Single(p=>p.Key.Opcode==375).Value;
        async Task<byte[]> Query(ushort actor,byte self)
        {
            f.Frames.Clear();
            var body=new PacketWriter().U16(actor).U8(self).U8(2).U32(0).Bytes();
            await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,375,1,false,body,[]),f.Context,default);
            return f.Frames.Single().Body;
        }
        byte[] mine=await Query(alt,1);
        Check.Bytes(new PacketWriter().U8(1).U16(me).U8(2).U8(1).U16(0).U32(5).Raw(new byte[23]).U32(4).Raw(new byte[25]).Bytes(),mine);
        Check.Bytes(mine,await Query(me,0));
        Check.Bytes(new PacketWriter().U8(1).U16(alt).U8(2).U8(0).U16(0).U32(1).Raw(new byte[23]).Bytes(),await Query(alt,0));
        Check.Equal(new LocalDuelRecord(1,1),(await reopened.ReadDuelRecordAsync(alt,default))!.Value);
        var profile=await reopened.ReadDocumentAsync(first,false,"pvp_profile",default);
        Check.Equal(321,(int)System.Text.Json.Nodes.JsonNode.Parse(profile!)!["RankPoints"]!);
    }

    private static async Task Rentals()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalRentalCatalog(pvf);
        Check.Equal(new LocalRentalPiece(401000096,7,3),catalog.Weapons(0)[0]);
        for(byte job=0;job<16;job++){Check.True(catalog.Weapons(job).Length is 4 or 5,$"job {job}");}
        var templates=new LocalPvfItemTemplates(pvf);
        Check.Equal(new DateTimeOffset(2026,12,23,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds(),
            LocalRentalRules.Deadline(new(2026,12,22,12,0,0,TimeSpan.FromHours(8))));
        await using var f=await ActivityFixture.New("rentals",(store,inner,clock)=>new LocalRentalExecutor(store,catalog,templates,inner,clock));
        // 资产规则按当前时间检查期限。
        f.Time.Now=DateTimeOffset.UtcNow;
        var routes=LocalRentalModule.Routes([],catalog,id=>templates.Prepare([id])).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task<RouteResult> Send(ushort opcode,params byte[] body)
        {
            f.Frames.Clear();
            return await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
        }
        void Sql(string text)
        {
            using var db=new Microsoft.Data.Sqlite.SqliteConnection("Data Source="+f.Path);db.Open();
            using var command=db.CreateCommand();command.CommandText=text;command.ExecuteNonQuery();
        }
        Check.Equal("LocalRentalRejected",(await Send(485,1,1,0,0)).Outcome);
        Sql("INSERT INTO native_event_center_config(id,document,version) VALUES(1,'{\"PcRoomTier\":1}',1)");
        // 换租收回上一把，强化、锻造和 6 点到期来自资源表。
        byte job1=f.Account.Selected!.Job;var weapons=catalog.Weapons(job1);
        {var r=await Send(485,1,1,0,0);Check.True(r.Outcome=="LocalRentalSaved",r.Detail!);}
        var row=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==weapons[0].Item);
        Check.Equal((7,3,true),(row.Attributes.Reinforcement,row.Attributes.Forge,row.Attributes.DisjointRestricted));
        Check.Equal(LocalRentalRules.Deadline(f.Time.Now),row.Attributes.ExpiresAt!.Value);
        {var r=await Send(485,1,1,0,1);Check.True(r.Outcome=="LocalRentalSaved",r.Detail!);}
        Check.Equal(0u,Held(f,weapons[0].Item));Check.Equal(1u,Held(f,weapons[1].Item));
        Check.Equal("LocalRentalRejected",(await Send(485,1,1,0,9)).Outcome);
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }

    private static async Task Mood()
    {
        ImmutableArray<LocalTitleRule> titles=[new(6592,1,100,1,1,1,"hunt",[],false),new(6593,1,101,2,1,1,"hunt",[],false),new(6594,1,102,3,1,1,"hunt",[],false)];
        await using var f=await ActivityFixture.New("mood",(store,inner,clock)=>new LocalMoodExecutor(store,()=>titles,inner));
        var routes=LocalMoodModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,4),new Inner("LocalEntrySelected"))]).ToDictionary(r=>r.Key.Opcode,r=>r.Value);
        async Task Send(ushort opcode,params byte[] body)
        {
            f.Frames.Clear();
            await routes[opcode].HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,opcode,1,false,body,[]),f.Context,default);
        }
        await Send(4);Check.Equal((ushort)0,f.Session.Snapshot.Get<LocalMoodState>()!.Id);
        await Send(254,3,0);
        Check.Bytes([1,3,0],f.Frames[0].Body);Check.Equal((ushort)2,f.Frames[1].Opcode);
        await Send(254,33,0);Check.Bytes([0,1],f.Frames.Single().Body[..2]);
        await Send(254,15,0);Check.Equal((byte)0,f.Frames.Single().Body[0]);
        var hero=f.Account.Selected! with {Gameplay=f.Account.Selected!.Gameplay with {TitleQuestRemaining=ImmutableDictionary<uint,ushort>.Empty.Add(6592,0).Add(6593,0)}};
        Check.True(!LocalMoodRules.Selectable(hero,33,titles));
        hero=hero with {Gameplay=hero.Gameplay with {TitleQuestRemaining=hero.Gameplay.TitleQuestRemaining!.Add(6594,0)}};
        Check.True(LocalMoodRules.Selectable(hero,33,titles));
        // 重新登录后从存档恢复。
        await f.Session.SubmitAsync(new LocalMoodCommand(9));await Send(4);
        Check.Equal((ushort)9,f.Session.Snapshot.Get<LocalMoodState>()!.Id);
        foreach(string invalid in new[]{"15","33"})
        {
            const string domain="s9a1_mood";
            string? previous=await f.Store.ReadDocumentAsync(f.Account,false,domain,default);
            await f.Store.SaveDocumentAsync(f.Account,new(false,domain,previous,invalid),default);
            await Send(4);
            Check.Equal((ushort)0,f.Session.Snapshot.Get<LocalMoodState>()!.Id);
            Check.Equal(invalid,await f.Store.ReadDocumentAsync(f.Account,false,domain,default));
        }
        // 本版外观整包：两份只差心情 U16，后面紧跟技能页。
        if(Serve100.Protocol.Native.NativeGameCodec.Enabled)
        {
            var view=LocalEntryModule.View(f.Account.Selected!);
            byte[] plain=LocalEntryPackets.Mode0(view),marked=LocalEntryPackets.Mode0(view with {Mood=0x0201});
            int at=Enumerable.Range(0,plain.Length).First(i=>plain[i]!=marked[i]);
            Check.Equal(plain.Length,marked.Length);Check.Bytes([1,2,view.SkillStyle],marked[at..(at+3)]);
        }
    }

    private static async Task Effects()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);
        using var pvf=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var catalog=new LocalTagItemCatalog(pvf);
        // 蛋、孵化后和两次进化都装进同一种胶囊。
        foreach(uint pet in new uint[]{63027,63028,63029,63030})Check.Equal(10002396u,catalog.Capsule(pet));
        Check.Equal(10002422u,catalog.Capsule(63074));Check.Equal(0u,catalog.Capsule(64000));
        foreach(var (item,effect) in new (uint,LocalTagItem)[]{(490023515,new(LocalTagItemKind.RosterImage,1,5)),(490021586,new(LocalTagItemKind.RosterImage,1,2)),
            (490707105,new(LocalTagItemKind.BattlePassExperience,5000)),(490705545,new(LocalTagItemKind.BattlePassExperience,1000)),
            (490709375,new(LocalTagItemKind.Creation,5000)),(490705134,new(LocalTagItemKind.AccountCargo)),
            (10313638,new(LocalTagItemKind.OculusTime,2){Dungeons="100000007 100002669"}),(2680401,new(LocalTagItemKind.TownEffect)),(10002626,new(LocalTagItemKind.TownEffect))})
            Check.Equal(effect,catalog.Get(item));
        var pass=new LocalBattlePassDefinition(new string('A',64),1,2,3,ImmutableDictionary<int,ImmutableArray<LocalBattlePassReward>>.Empty,
            [..Enumerable.Repeat(100,100)]){Schedule=LocalBattlePassSchedule.Permanent};
        var cargo=new LocalAccountCargoDefinition(1,[new(0,8,0,0,0,0,-1),new(8,16,0,3037,10,5,-1),new(16,24,0,0,0,0,99)]);
        var (f,send,body)=await Open("tag-effects",pass,cargo);await using var _=f;
        await Give(f,null,(490705740,3),(490707650,2),(490023114,1),(490705134,4));
        Check.Equal("LocalTagItemUsed",(await send(44,body(490705740))).Outcome);
        Check.Equal((1,50),(f.Assets.Premium.BattlePass.Level,f.Assets.Premium.BattlePass.Experience));
        await send(44,body(490705740));Check.Equal((2,0),(f.Assets.Premium.BattlePass.Level,f.Assets.Premium.BattlePass.Experience));
        await send(44,body(490707650));Check.Equal(100,f.Assets.Premium.BattlePass.Level);
        Check.Equal("LocalTagItemRejected",(await send(44,body(490705740))).Outcome);Check.Equal(1u,Held(f,490705740));
        await send(44,body(490023114));Check.Equal(2000u,Held(f,LocalTagItemRules.Creation));Check.Equal(0u,Held(f,490023114));
        int uses=0;
        for(int i=0;i<4;i++)if((await send(44,body(490705134))).Outcome=="LocalTagItemUsed")uses++;
        Console.WriteLine($"cargo {uses} {f.Assets.AccountCargoCapacity}");
        Check.Equal(4u-(uint)uses,Held(f,490705134));
        Check.True(LocalItemRules.SameAssets(f.Assets,await f.Store.ReadAssetsAsync(f.Account,default)));
    }
}
