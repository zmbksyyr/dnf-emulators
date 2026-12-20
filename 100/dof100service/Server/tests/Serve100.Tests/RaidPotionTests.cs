using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class RaidPotionTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Raid potion Ozma C44 guards, SQL rollback, 30 percent recovery, shared cooldown and replay",Use);
        yield return("Raid potion shared dungeon count commits once, ignores exempt uses and resets on new entry",Quota);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        yield return("Raid potion actual PVF acquisition, scopes, attack delegation and mode separation",Actual);
    }

    private static LocalDungeonState Run(LocalAccountSnapshot account,uint dungeon)
    {
        var room=new LocalDungeonRoom(0,0,1,[]);
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Ready,1,[],
            new(dungeon,1,0,0,0,room){ResourceHash=PotionTests.Hash})
            {RunId=Guid.NewGuid(),Room=room,InitializedRooms=ImmutableHashSet.Create(((byte)0,(byte)0))};
    }
    private sealed class LimitedCatalog : ILocalPotionCatalog
    {
        public LocalPotionDefinition? GetPotion(uint id)=>new PotionTests.Catalog().GetPotion(id);
        public uint DungeonLimit(uint template,uint dungeon)=>dungeon==100000592&&template is 10 or 11?2u:0;
    }
    private static async Task Quota()
    {
        var f=await PotionTests.Fixture.Create();f.PotionCatalog=new LimitedCatalog();
        f.Run=Run(f.F.Account,100000592);
        LocalDungeonPotionUses? quota=null;
        async Task UseOne(uint item,ushort sequence,LocalPotionStatus status)
        {
            var context=f.Context();
            if(quota is not null)context=context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.SetItem(typeof(LocalDungeonPotionUses),quota)}};
            var effect=await f.Executor.ExecuteAsync(f.Request(item,sequence),context,default);
            using var prepared=effect.Prepared;
            var outcome=(LocalPotionOutcome)(prepared is null?effect:prepared.Commit()??prepared.Success).Outcome!;
            Check.Equal(status,outcome.Result);
            if(status!=LocalPotionStatus.Used)Check.True(outcome.StateChanges.IsEmpty);
            foreach(var state in outcome.StateChanges)switch(state)
            {
                case LocalAccountSnapshot account:f.F.Account=account;break;
                case LocalAssetsSnapshot assets:f.F.Assets=assets;break;
                case LocalPotionReplay replay:f.Replay=replay;break;
                case LocalDungeonPotionUses current:quota=current;break;
            }
        }
        f.F.Sql("CREATE TRIGGER quota_rollback BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        try{await UseOne(10,1,LocalPotionStatus.PersistenceFailure);Check.True(quota is null);}
        finally{f.F.Sql("DROP TRIGGER quota_rollback");}
        await UseOne(10,2,LocalPotionStatus.Used);Check.Equal(1u,quota!.Used);
        await UseOne(10,2,LocalPotionStatus.Replay);Check.Equal(1u,quota.Used);
        f.Run=f.Run with {Room=new(1,0,2,[])};
        await UseOne(11,3,LocalPotionStatus.Used);Check.Equal(2u,quota.Used);
        await UseOne(13,4,LocalPotionStatus.Used);Check.Equal(2u,quota.Used);
        f.Now+=10000;
        await UseOne(10,5,LocalPotionStatus.Rejected);Check.Equal(2u,f.Count(10));
        f.Run=Run(f.F.Account,100000592);
        await UseOne(10,6,LocalPotionStatus.Used);Check.Equal(1u,quota.Used);Check.Equal(1u,f.Count(10));
    }
    private static async Task Grant(PotionTests.Fixture f,params LocalItemTemplate[] templates)
    {
        var now=DateTimeOffset.UtcNow.AddMinutes(2);
        f.Now=now.ToUnixTimeMilliseconds();
        var next=LocalAssetsRules.PlanGrant(f.F.Account,f.F.Assets,templates.Select(t=>LocalGiftBoxRules.Grant(t,2,now)).ToArray());
        using var write=await f.F.Store.PrepareGameplayChangeAsync(f.F.Account,f.F.Assets,f.F.Account.Selected!,next,default);
        write.Commit();f.F.Account=write.ProposedAccount;f.F.Assets=write.ProposedAssets;
    }
    private static async Task Use()
    {
        const uint ozma=490021208;
        var scope=string.Join(' ',Enumerable.Range(100000592,21).Concat(Enumerable.Range(400001551,10)));
        string text=PotionTests.Text("[hp recovery]\n`%` 30 500 `myself`\n[mp recovery]\n`%` 30 500 `myself`\n[active status recovery]\n`any` 999 `myself`\n",
            "[cooltime group]\n102\n").Replace("`[free]`","`[account]`").Replace("`[waste]` 4","`[waste]` 0")
            +"[weekly delete item]\n6\n[stack limit]\n5\n[impossible contents]\n`ban redeemitem`\n[/impossible contents]\n"
            +"[action usable place]\n`[dungeon]`\n[/action usable place]\n[action usable dungeon]\n"+scope+"\n[/action usable dungeon]\n";
        var template=LocalPvfGiftItemTemplates.Parse(ozma,false,text,PotionTests.Hash);
        var catalog=new LocalPvfPotionCatalog();
        Check.True(catalog.Prepare(template,text));Check.True(catalog.Prepare(template,text));
        var potion=catalog.GetPotion(ozma)!;Check.Equal(999u,potion.NativeAnyStatusRecoveryLevel!.Value);
        foreach(string bad in new[]{text.Replace("400001560","400001561"),text.Replace("400001560","400001559"),
            text.Replace("[/action usable dungeon]",""),text.Replace("`any` 999","`any` 0"),text.Replace("[dungeon]","[town]"),
            text.Replace("30 500","40 500"),text+"[sanity recovery]\n`+` 10 500 `myself`\n"})
            Check.Throws<InvalidDataException>(()=>LocalPvfPotionCatalog.Parse(template,bad));
        var f=await PotionTests.Fixture.Create();f.PotionCatalog=catalog;await Grant(f,template);
        var request=f.Request(ozma);var before=f.F.Assets;string facts=f.F.Facts();
        var run=Run(f.F.Account,100000592);
        foreach(var scene in new LocalDungeonState?[]{null,Run(f.F.Account,100000231),run with {Phase=LocalDungeonPhase.Loading},
            run with {DungeonCleared=true},run with {Death=new(0,0,0,0,"")},run with {InitializedRooms=[]}})
        {f.Run=scene;await f.Apply(LocalPotionStatus.Rejected,request);await f.Unchanged(facts,before);}
        f.Run=run;
        Check.Throws<InvalidDataException>(()=>LocalPotionRules.Plan(f.F.Account,before,request,potion with {Dungeons=[]},f.Now));
        f.F.Sql("CREATE TRIGGER reject_raid_potion BEFORE UPDATE OF gameplay_json ON local_entry_characters BEGIN SELECT RAISE(ABORT,'rollback'); END");
        try{await f.Apply(LocalPotionStatus.PersistenceFailure,request);await f.Unchanged(facts,before);}
        finally{f.F.Sql("DROP TRIGGER reject_raid_potion");}
        await f.Apply(LocalPotionStatus.Used,request);
        Check.Equal(1u,f.Count(ozma));Check.Equal(4000u,f.F.Account.Selected!.Gameplay.Progression.Hp);
        Check.Equal(2900u,f.F.Account.Selected.Gameplay.Progression.Mp);
        Check.Equal(f.Now+10000,f.F.Account.Selected.Gameplay.PotionCooldowns["group:102"]);
        await f.Apply(LocalPotionStatus.Replay,request);Check.Equal(1u,f.Count(ozma));
        await f.F.Reconnect(Guid.NewGuid());f.Run=Run(f.F.Account,400001560);
        await f.Apply(LocalPotionStatus.Rejected,request with {Sequence=322});Check.Equal(1u,f.Count(ozma));
        f.Now+=10000;await f.Apply(LocalPotionStatus.Used,request with {Sequence=323});Check.Equal(0u,f.Count(ozma));
    }
    private static async Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var items=new LocalPvfItemTemplates(provider);
        uint[] ids=[10316274,490021208,490021209,10308797,10308798,10308799,10312388,10312389,10312390,
            490007845,490007846,490008623,10312384,10312385,10312387,490011252,490011253,490011548,10319601,10315106,10316225];
        items.Prepare(ids);
        Check.Equal(10u,items.DungeonLimit(8,100000231));Check.Equal(5u,items.DungeonLimit(8,100000592));
        Check.Equal(0u,items.DungeonLimit(8,400001551));Check.Equal(0u,items.DungeonLimit(10316274,100000231));
        Check.Equal(10u,items.DungeonLimit(10312384,291100339));Check.Equal(0u,items.DungeonLimit(490007845,291100339));
        foreach(uint id in ids)
        {
            var def=items.GetPotion(id)??throw new InvalidDataException("Missing raid potion "+id);
            var template=items.Get(id)!;Check.True(template.PvfGiftItem);
            Check.True(template.DailyDeletion!=template.WeeklyDeletionDay.HasValue);
            Check.Equal(template,def.AcquisitionTemplate!);
            items.RegisterGiftTemplates([template]);Check.Equal(def,items.GetPotion(id)!);
        }
        var sirocco=items.GetPotion(10316274)!;
        Check.Equal(124,sirocco.Dungeons.Count);Check.True(!sirocco.Dungeons.Contains(100000373));
        Check.True(sirocco.Dungeons.Contains(100000374)&&sirocco.Dungeons.Contains(100000550));
        Check.Equal(102u,sirocco.CooldownGroup!.Value);Check.Equal(new LocalPotionRecovery(true,30,500),sirocco.Hp!);
        Check.Equal(999u,items.GetPotion(10312390)!.NativeAnyStatusRecoveryLevel!.Value);
        Check.Equal(1000,items.GetPotion(10312390)!.NativeSelfStatChanges!.Changes.Single().Amount);
        Check.True(!items.GetPotion(490007845)!.Dungeons.Overlaps(items.GetPotion(490011252)!.Dungeons));
        Check.Equal(new LocalRaidAttackBuff(0,30,30000),items.GetPotion(490021209)!.NativeRaidAttack!);
        Check.Equal(600000u,items.GetPotion(490021209)!.CooldownMilliseconds);
        var f=await PotionTests.Fixture.Create();f.PotionCatalog=items;
        await Grant(f,items.Get(10308798)!,items.Get(10312389)!);
        var request=f.Request(10308798);var character=f.F.Account.Selected!;
        f.Run=Run(f.F.Account,4988);
        await f.Apply(LocalPotionStatus.Rejected,request);Check.Equal(2u,f.Count(10308798));
        var executor=new LocalPotionExecutor(f.Store,items,new FoundationExecutor(),()=>f.Now,true);
        foreach(uint wrong in new uint[]{5000,291100383,100000592})
        {
            f.Run=Run(f.F.Account,wrong);
            var rejected=await executor.ExecuteAsync(request,f.Context(),default);
            Check.True(rejected.Prepared is null);Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)rejected.Outcome!).Result);
        }
        f.Run=Run(f.F.Account,291100382);
        var result=await executor.ExecuteAsync(request,f.Context(),default);
        using var write=result.Prepared??throw new InvalidDataException("Prey potion did not prepare");
        var used=(LocalPotionOutcome)(write.Commit()??write.Success).Outcome!;
        Check.Equal(LocalPotionStatus.Used,used.Result);f.F.Account=used.Account;f.F.Assets=used.Assets!;
        Check.Equal(1u,f.Count(10308798));Check.Equal(character.Stats,used.Account.Selected!.Stats);
        Check.Equal(character.Gameplay.Progression,used.Account.Selected.Gameplay.Progression);
        Check.Equal(new LocalRaidAttackBuff(175,12,60000),items.GetPotion(10308798)!.NativeRaidAttack!);
        Check.Equal(f.Now+60000,used.Account.Selected.Gameplay.PotionCooldowns["group:14"]);
        var cooldown=await executor.ExecuteAsync(f.Request(10312389,322),f.Context(),default);
        Check.True(cooldown.Prepared is null);Check.Equal(LocalPotionStatus.Rejected,((LocalPotionOutcome)cooldown.Outcome!).Result);
        Check.Equal(2u,f.Count(10312389));
    }
}
