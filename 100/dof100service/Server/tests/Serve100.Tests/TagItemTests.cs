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
        yield return("Mood C254 saves per character, checks the title page and projects into the town profile",Mood);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Battle pass, creation and account cargo tag items apply their PVF amounts and keep refused items",Effects);
    }

    private static LocalTagItem? Parse(string action)=>LocalTagItemCatalog.Parse($"[action type]\n{action}\n[/action type]\n");
    private static Task Tags()
    {
        Check.Equal(new LocalTagItem(LocalTagItemKind.RosterImage,1,5),Parse("`[change bg select character]` 1 5"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.BattlePassExperience,18000),Parse("`[battle pass exp up]` 18000"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.Creation,2000),Parse("`[book of genesis add piece of creation]` 2000"));
        Check.Equal(new LocalTagItem(LocalTagItemKind.AccountCargo),Parse("`[upgrade account cargo]`"));
        Check.True(Parse("`[rent point]` 1") is null);Check.True(LocalTagItemCatalog.Parse("[name]\n`x`") is null);
        return Task.CompletedTask;
    }

    private sealed class Catalog:ILocalTagItemCatalog
    {
        public LocalTagItem? Get(uint item)=>item switch
        {
            490023515=>new(LocalTagItemKind.RosterImage,1,5),490705740=>new(LocalTagItemKind.BattlePassExperience,50),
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
        var templates=new ActivityFixture.Templates(_=>false);var catalog=new Catalog();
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
        foreach(var (item,effect) in new (uint,LocalTagItem)[]{(490023515,new(LocalTagItemKind.RosterImage,1,5)),(490021586,new(LocalTagItemKind.RosterImage,1,2)),
            (490707105,new(LocalTagItemKind.BattlePassExperience,5000)),(490705545,new(LocalTagItemKind.BattlePassExperience,1000)),
            (490709375,new(LocalTagItemKind.Creation,5000)),(490705134,new(LocalTagItemKind.AccountCargo))})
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
