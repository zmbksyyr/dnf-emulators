using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class NativeApcPotionTests
{
    internal static string ResourceText=>Text;
    private static string Text=>PotionTests.Text("[summon apc]\n5409 60 60 900000 1\n[expert type]\n`[doll_controller]`\n[sub type]\n2\n[icon mark]\n`item/IconMark.img` 34\n[usable expired item]\n",
        "[cooltime group]\n100\n").Replace("`[waste]` 4","`[waste]` 0").Replace("10000\n","900000\n");
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Native APC potion complete No28 resource rejects mixed effects and unknown summon contracts",Resources);
        yield return("Native APC potion loaded dungeon SQL rollback debit cooldown replay and reconnect",Storage);
        yield return("Native APC summon committed source binds death attribution rollback expiry replay and room transitions",SummonCombat);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Native APC potion actual8008 registers summon5409 with complete fifteen minute resource",Actual);
    }
    private static Task Resources()
    {
        var template=PotionTests.Template(8008);var definition=LocalPvfPotionCatalog.Parse(template,Text);
        Check.Equal(new LocalPotionNativeApcSummon(5409,60,900000,1),definition.NativeApcSummon!);
        Check.Equal(900000u,definition.CooldownMilliseconds);Check.Equal(100u,definition.CooldownGroup!.Value);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text));Check.Equal(definition,catalog.GetPotion(8008)!);
        foreach(string bad in new[]{Text.Replace("5409 60 60 900000 1","5409 1 60 900000 1"),Text.Replace("5409","5410"),
            Text.Replace("900000 1","900000 0"),Text.Replace("900000 1","900000 2"),Text.Replace("900000 1","900000"),
            Text.Replace("[sub type]\n2","[sub type]\n1"),Text.Replace("`[doll_controller]`","`[alchemist]`"),
            Text.Replace("`[waste]` 0","`[waste]` 4"),Text.Replace("[cooltime group]\n100","[cooltime group]\n0"),
            Text+"[summon apc]\n5409 60 60 900000 1\n",Text+"[usable expired item]\n",
            Text+"[hp recovery]\n`+` 180 1000 `myself`\n",Text+"[need material]\n3033 1\n[/need material]\n",
            Text+"[action usable dungeon]\n31\n[/action usable dungeon]\n",Text.Replace("[usable expired item]\n","[usable expired item]\n1\n")})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template with {ResourceExpiration=1},Text));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,PotionTests.Text()+"[expert type]\n`[doll_controller]`\n"));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("native-apc-potion");var template=PotionTests.Template(8008);
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==8008);
        var request=new LocalPotionUseCommand(500,source.Slot,0,1234,8008);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text));
        long now=1_000_000;var executor=new LocalPotionExecutor(f.Store,catalog,new FoundationExecutor(),()=>now,true);
        var room=new LocalDungeonRoom(0,0,91311,[]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,11,[],new(31,1,0,0,0,room))
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=System.Collections.Immutable.ImmutableHashSet.Create(((byte)0,(byte)0))};
        CommandContext Context(LocalDungeonState? state)
        {
            var context=f.Context();return state is null?context:context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),state)}};
        }
        string facts=f.Facts();var before=f.Assets;
        foreach(var state in new LocalDungeonState?[]{null,run with {Phase=LocalDungeonPhase.Loading},run with {Owner=Guid.NewGuid()},
            run with {Epoch=run.Epoch+1},run with {InCinematicLayer=true},run with {Death=new(0,0,0,0,"")}})
        {
            var rejected=await executor.ExecuteAsync(request,Context(state),default);
            Check.True(rejected.Prepared is null);Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)rejected.Outcome!).Result);
            Check.Equal(facts,f.Facts());
        }
        var disabled=new LocalPotionExecutor(f.Store,catalog,new FoundationExecutor(),()=>now);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)(await disabled.ExecuteAsync(request,Context(run),default)).Outcome!).Result);
        var definition=catalog.GetPotion(8008)!;
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.Account,f.Assets,request,
            definition with {NativeApcSummon=definition.NativeApcSummon! with {ActorCode=1}},now));
        var discarded=await executor.ExecuteAsync(request,Context(run),default);Check.True(discarded.Prepared is not null);discarded.Prepared!.Dispose();
        Check.Equal(facts,f.Facts());
        f.Sql("CREATE TRIGGER reject_apc BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'apc rollback'); END");
        try
        {
            var effect=await executor.ExecuteAsync(request,Context(run),default);using var prepared=effect.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,result.Result);Check.Equal(facts,f.Facts());
            Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(f.Account,default)));
        }
        finally{f.Sql("DROP TRIGGER reject_apc");}
        var saved=await executor.ExecuteAsync(request,Context(run),default);LocalPotionOutcome used;
        using(var prepared=saved.Prepared!){Check.True(prepared is not null);used=(LocalPotionOutcome)(prepared!.Commit()??prepared.Success).Outcome!;}
        Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.InstanceId==source.InstanceId).Count);
        Check.Equal(1_900_000L,f.Account.Selected!.Gameplay.PotionCooldowns["group:100"]);
        var replay=Context(run);replay=replay with {Snapshot=replay.Snapshot with {Modules=replay.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)(await executor.ExecuteAsync(request,replay,default)).Outcome!).Result);
        var blocked=await executor.ExecuteAsync(request with {Sequence=501},Context(run),default);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)blocked.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());
        run=run with {Owner=f.Account.OwnerGuid,Epoch=f.Account.Epoch,RunId=Guid.NewGuid()};
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)(await executor.ExecuteAsync(request,Context(run),default)).Outcome!).Result);
        now=1_900_000;
        var last=await executor.ExecuteAsync(request with {Sequence=502},Context(run),default);
        using(var prepared=last.Prepared!){Check.True(prepared is not null);used=(LocalPotionOutcome)(prepared!.Commit()??prepared.Success).Outcome!;}
        Check.True(!LocalItemRules.All(used.Assets!).Any(i=>i.InstanceId==source.InstanceId));
    }
    private static async Task Actual()
    {
        using var config=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(config.PvfPath,config.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);items.Prepare([8008]);
        var definition=items.GetPotion(8008);Check.True(definition is not null);
        Check.Equal(new LocalPotionNativeApcSummon(5409,60,900000,1),definition!.NativeApcSummon!);
        Check.Equal(900000u,definition.CooldownMilliseconds);Check.Equal(100u,definition.CooldownGroup!.Value);
        Check.True(definition.AcquisitionTemplate!.ResourceExpiration is null);
        var aics=provider.ReadIndex("aicharacter",1024*1024);Check.True(aics.Entries.ContainsKey(5409));
        Check.True(provider.ReadText(aics.Entries[5409],1024*1024).Length>0);
        var rules=LocalTitleBookCatalog.Load(provider);
        using var scope=LocalTitleQuestRules.UseCatalog(rules);
        var dolls=rules.Where(r=>r.Quest is 6543 or 6544).SelectMany(r=>r.Data.Where((_,i)=>i%2==1)).Select(i=>(uint)i).ToArray();
        Check.Equal(43,dolls.Length);
        items.Prepare([..dolls,LocalMegaphone.MaterialHorn,LocalMegaphone.Material]);
        Check.True(items.GetPotion(2600154)?.NativeApcSummon is null);
        foreach(uint id in dolls.Where(id=>id!=2600154))
        {
            var potion=items.GetPotion(id);
            Check.True(potion?.NativeApcSummon is {} summon&&summon.Matches(id)&&!summon.Matches(8008)
                &&potion.CooldownMilliseconds==900000&&potion.CooldownGroup==100,$"Doll {id} was not registered");
        }
        var f=await QuestCinematicTests.Fixture.Create("actual-title-doll");
        await f.Save(f.Account.Selected! with {Level=70});
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[
            new(items.Get(2600261)!,1,new(0,0)),new(items.Get(2600265)!,1,new(0,0)),
            new(items.Get(LocalMegaphone.MaterialHorn)!,2,new(0,0)),new(items.Get(LocalMegaphone.Material)!,5,new(0,0))]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var room=new LocalDungeonRoom(0,0,91311,[]);
        var run=new LocalDungeonState(f.Account.OwnerGuid,f.Account.Epoch,f.Account.Selected!.Id,LocalDungeonPhase.Ready,11,[],new(31,1,0,0,0,room))
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=System.Collections.Immutable.ImmutableHashSet.Create(((byte)0,(byte)0))};
        long now=1_000_000;
        var executor=new LocalPotionExecutor(f.Store,items,new FoundationExecutor(),()=>now,true);
        foreach(var (id,quest) in new[]{(2600261u,6543u),(2600265u,6544u)})
        {
            var context=f.Context();
            var slot=f.Assets.Items.Single(x=>x.Template.TemplateId==id).Slot;
            var effect=await executor.ExecuteAsync(new LocalPotionUseCommand((ushort)quest,slot,0,1234,id),
                context with {Snapshot=context.Snapshot with {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonState),run)}},default);
            using var prepared=effect.Prepared;
            var used=(LocalPotionOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.True(used.Result==LocalPotionStatus.Used&&used.SummonRun?.NativeSummon is not null,used.Reason??"Missing doll receipt");
            f.Account=used.Account;f.Assets=used.Assets!;run=used.SummonRun!;
            Check.Equal((ushort)99,f.Account.Selected!.Gameplay.TitleQuestRemaining![quest]);
            Check.True(!f.Assets.Items.Any(row=>row.Template.TemplateId==id));
            now+=900000;
        }
        var assets=new LocalAssetsExecutor(f.Store,new FoundationExecutor());
        var horn=f.Assets.Items.Single(row=>row.Template.TemplateId==LocalMegaphone.MaterialHorn);
        var send=new LocalMegaphoneCommand(f.Account.Selected!.Id,horn.Slot,horn.InstanceId,11,61);
        var action=await assets.ExecuteAsync(send,f.Context(),default);
        using(var write=action.Prepared)
        {
            var outcome=(LocalAssetsOutcome)(write is null?action:write.Commit()??write.Success).Outcome!;
            Check.True(outcome.Megaphone?.SpentSlots.Length==2,outcome.Reason??"Missing horn receipt");
            f.Account=outcome.Account;f.Assets=outcome.Assets!;
        }
        var saved=f.Facts();
        var rejected=await assets.ExecuteAsync(send with {Sequence=12},f.Context(),default);
        Check.True(rejected.Prepared is null&&rejected.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.Rejected});
        Check.Equal(saved,f.Facts());
        await f.Reconnect(Guid.NewGuid());
        Check.Equal((ushort)99,f.Account.Selected!.Gameplay.TitleQuestRemaining![6598u]);
        Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==LocalMegaphone.Material).Count);
        Check.Equal(1u,f.Assets.Items.Single(row=>row.Template.TemplateId==LocalMegaphone.MaterialHorn).Count);
    }
}
