using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class StatusRecoveryPotionTests
{
    private static string Text(string cure="`any` 999 `myself`",string extra="")=>
        PotionTests.Text("[active status recovery]\n"+cure+"\n"+extra,"[cooltime group]\n2\n")
            .Replace("`[waste]` 4","`[waste]` 0",StringComparison.Ordinal);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Self any-status potion complete effect grammar refuses partial effects and lifetime loss",Resources);
        yield return("Self any-status potion SQLite debit cooldown replay rollback and reconnect without invented status state",Storage);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Self any-status potion matching PVF eleven definitions and unsupported mall variants",ActualResources);
    }
    private static Task Resources()
    {
        var template=PotionTests.Template(2660671);
        var pure=LocalPvfPotionCatalog.Parse(template,Text());
        Check.Equal(999u,pure.NativeAnyStatusRecoveryLevel!.Value);Check.True(pure.Hp is null&&pure.Mp is null);
        Check.Equal(2u,pure.CooldownGroup!.Value);Check.Equal(10000u,pure.CooldownMilliseconds);
        var mixed=LocalPvfPotionCatalog.Parse(template,Text(extra:"[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`%` 30 500 `myself`\n"));
        Check.Equal(999u,mixed.NativeAnyStatusRecoveryLevel!.Value);Check.Equal(30m,mixed.Hp!.Amount);
        Check.Equal(30m,mixed.Mp!.Amount);Check.Equal(500u,mixed.Hp.DurationMilliseconds);
        foreach(string cure in new[]{"`any` -1 `myself`","`all` 999 `myself`","`any` 999 `party`","`poison` 999 `myself`",
            "`any` 2147483648 `myself`","`any` 999 `myself` 1",""})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(cure)));
        foreach(string extra in new[]{"[stat change]\n`+` 1000 `all activestatus resistance`\n[/stat change]\n",
            "[except status recovery]\n`poison`\n","[active status recovery]\n`any` 65 `myself`\n",
            "[action usable dungeon]\n1\n[/action usable dungeon]\n","[need material]\n3033 1\n[/need material]\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,Text(extra:extra)));
        foreach(int subtype in new[]{1,3,4,5,6})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,
                Text().Replace("`[waste]` 0","`[waste]` "+subtype,StringComparison.Ordinal)));
        Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(PotionTests.Template(8),Text()));
        string daily=Text(extra:"[daily delete item]\n1\n");
        Check.Throws<InvalidDataException>(()=>LocalPvfItemTemplates.Parse(2660671,false,daily,PotionTests.Hash));
        var complete=LocalPvfGiftItemTemplates.Parse(2660671,false,daily,PotionTests.Hash);
        Check.True(complete.PvfGiftItem&&complete.DailyDeletion);
        Check.Equal(complete,LocalPvfPotionCatalog.Parse(complete,daily).AcquisitionTemplate!);
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        var f=await QuestCinematicTests.Fixture.Create("status-recovery-potion");
        var template=PotionTests.Template(2660671);var before=f.Account.Selected!;
        var granted=LocalAssetsRules.PlanGrant(f.Account,f.Assets,[new LocalAssetGrant(template,2,new(0,0))]);
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,before,granted,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        var request=new LocalPotionUseCommand(710,source.Slot,0,0x01020304,template.TemplateId);
        var catalog=new LocalPvfPotionCatalog();Check.True(catalog.Prepare(template,Text()));
        long now=1_000_000;var executor=new LocalPotionExecutor(f.Store,catalog,new FoundationExecutor(),()=>now);
        string facts=f.Facts();var old=f.Assets;
        f.Sql("CREATE TRIGGER reject_status_cure BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'cure rollback'); END");
        try
        {
            var rejected=await executor.ExecuteAsync(request,f.Context(),default);
            using var prepared=rejected.Prepared;
            var result=(LocalPotionOutcome)(prepared is null?rejected:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(LocalPotionStatus.PersistenceFailure,result.Result);Check.Equal(facts,f.Facts());
            Check.True(LocalItemRules.SameAssets(old,await f.Store.ReadAssetsAsync(f.Account,default)));
        }
        finally{f.Sql("DROP TRIGGER reject_status_cure");}
        var effect=await executor.ExecuteAsync(request,f.Context(),default);Check.True(effect.Prepared is not null);
        LocalPotionOutcome used;using(var prepared=effect.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);f.Account=used.Account;f.Assets=used.Assets!;
        Check.Equal(before.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);Check.Equal(before.Stats,f.Account.Selected.Stats);
        Check.Equal(before.Gameplay.Quests,f.Account.Selected.Gameplay.Quests);
        Check.Equal(1_010_000L,f.Account.Selected.Gameplay.PotionCooldowns["group:2"]);
        var left=LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId);
        Check.Equal(source.InstanceId,left.InstanceId);Check.Equal(1u,left.Count);Check.True(f.Assets.Receipts.IsEmpty);
        var context=f.Context();context=context with {Snapshot=context.Snapshot with
            {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalPotionReplay),used.Replay!)}};
        var replay=await executor.ExecuteAsync(request,context,default);
        Check.True(replay.Prepared is null);Check.Equal(LocalPotionStatus.Replay,((LocalPotionOutcome)replay.Outcome!).Result);
        await f.Reconnect(Guid.NewGuid());
        Check.Equal(before.Gameplay.Progression,f.Account.Selected!.Gameplay.Progression);
        Check.Equal(1u,LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==template.TemplateId).Count);
        var blocked=await executor.ExecuteAsync(request with {Sequence=711},f.Context(),default);
        Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)blocked.Outcome!).Result);
        now=1_010_000;
        var last=await executor.ExecuteAsync(request with {Sequence=712},f.Context(),default);
        using(var prepared=last.Prepared!)used=(LocalPotionOutcome)(prepared.Commit()??prepared.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);Check.True(!LocalItemRules.All(used.Assets!).Any(i=>i.InstanceId==source.InstanceId));
    }
    private static Task ActualResources()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var index=provider.ReadIndex("stackable",1024*1024);var items=new LocalPvfItemTemplates(provider);
        uint[] ids=[2660671,7431,7690,2682609,2682610,2682611,10007420,10007455,10008496,10149134,10304297];
        foreach(uint id in ids)
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            LocalItemTemplate template;
            try{template=LocalPvfItemTemplates.Parse(id,false,text,hash);}
            catch(InvalidDataException){template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);}
            if(template.PvfGiftItem)items.RegisterGiftTemplates([template]);else items.Prepare([id]);
            var definition=items.GetPotion(id);Check.True(definition is not null,$"Actual status recovery not registered: {id}");
            Check.Equal(hash,definition!.ResourceHash);Check.Equal(id,definition.TemplateId);
            Check.True(definition.NativeAnyStatusRecoveryLevel is not null);Check.Equal(template,definition.AcquisitionTemplate!);
            if(id==2660671){Check.Equal(30m,definition.Hp!.Amount);Check.Equal(30m,definition.Mp!.Amount);Check.Equal(999u,definition.NativeAnyStatusRecoveryLevel!.Value);}
        }
        foreach(uint id in new uint[]{2660672,1005,1009,1089,490700370,490016721,490018316,490020759})
        {
            string path=index.Entries[id],text=provider.ReadText(path,1024*1024),hash=provider.Probe(path).Sha256;
            // Unqualified acquisition or additional effect both remain fail-closed.
            try{var template=LocalPvfGiftItemTemplates.Parse(id,false,text,hash);Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,text));}
            catch(InvalidDataException){ }
        }
        return Task.CompletedTask;
    }
}
