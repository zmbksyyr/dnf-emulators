using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
    private static async Task PursuitPotion()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);
        (uint Item,uint Dungeon,byte Entries,uint Bonus,uint Buff)[] rows=
        [
            (490709559,LocalWisdomRules.Watcher,5,150000,1330),(490709690,LocalWisdomRules.Watcher,5,150000,1330),(490709751,LocalWisdomRules.Watcher,5,150000,1330),
            (490023474,LocalWisdomRules.EndGuide,1,10500,1331),(490023475,LocalWisdomRules.EndGuide,1,189500,1332)
        ];
        items.Prepare(rows.Select(row=>row.Item));
        foreach(var row in rows)
        {
            Check.True(items.Get(row.Item) is not null,"Template missing "+row.Item);
            var potion=items.GetPotion(row.Item);
            Check.True(potion is not null,"Pursuit potion missing "+row.Item);
            Check.Equal(new LocalWisdomPotion(row.Entries){Dungeon=row.Dungeon,Bonus=row.Bonus,Buff=row.Buff},potion!.Wisdom);
            Check.Equal((byte)100,potion.MinimumLevel);
        }
        var f=await QuestCinematicTests.Fixture.Create("pursuit-potion");
        await f.Save(f.Account.Selected! with {Level=100});
        var at=new DateTimeOffset(2026,12,20,12,0,0,TimeSpan.FromHours(8));long now=at.ToUnixTimeMilliseconds();
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(items.Get(490709559)!,2,at)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=f.Assets.Items.Single(x=>x.Template.TemplateId==490709559);
        var executor=new LocalPotionExecutor(f.Store,items,new FoundationExecutor(),()=>now);
        var use=new LocalPotionUseCommand(1,source.Slot,0,0,490709559);
        using(var write=(await executor.ExecuteAsync(use,f.Context(),default)).Prepared)
        {
            Check.True(write is not null&&write.Commit() is null);
            var used=(LocalPotionOutcome)write!.Success.Outcome!;Check.Equal(LocalPotionStatus.Used,used.Result);
            f.Account=used.Account;f.Assets=used.Assets!;
        }
        await f.Reconnect(Guid.NewGuid());
        var profile=f.Account.Selected!.Gameplay;
        Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==490709559).Count);
        Check.True(profile.WisdomPotion is null&&profile.EndGuidePotion is null);
        Check.Equal(150000u,LocalWisdomPotionRules.PursuitBonus(profile,LocalWisdomRules.Watcher,1,now));
        Check.Equal(0u,LocalWisdomPotionRules.PursuitBonus(profile,LocalWisdomRules.Watcher,2,now));
        Check.Equal(0u,LocalWisdomPotionRules.PursuitBonus(profile,LocalWisdomRules.EndGuide,1,now));
        Check.Equal(0u,LocalWisdomPotionRules.PursuitBonus(profile,LocalWisdomRules.Watcher,1,now+86400000));
        Check.True(LocalWisdomPotionRules.Icons(profile,now).SequenceEqual([new KeyValuePair<uint,uint>(1330,5)]));
        Check.True(LocalWisdomPotionRules.Icons(profile,now+86400000).IsEmpty);
        now+=61000;
        var repeated=await executor.ExecuteAsync(use with {Sequence=2},f.Context(),default);
        Check.True(repeated.Prepared is null&&repeated.Outcome is LocalPotionOutcome {Result:LocalPotionStatus.Rejected});
        // 两个副本的药水互不影响。
        profile=LocalWisdomPotionRules.Activate(profile,items.GetPotion(490023475)!.Wisdom!,now);
        for(int left=5;left>0;left--)
        {
            Check.Equal((byte)left,profile.WatcherPotion!.Remaining);
            profile=LocalWisdomPotionRules.SpendPursuit(profile,LocalWisdomRules.Watcher);
        }
        Check.True(profile.WatcherPotion is null&&profile.EndGuidePotion is {Remaining:1,Bonus:189500});
        Check.Equal("0115050000050000000000000000000000",Convert.ToHexString(Serve100.Host.LocalDropBuffIconModule.Show(1301,5)));
        Check.Equal("0115050000",Convert.ToHexString(Serve100.Host.LocalDropBuffIconModule.Hide(1301)));
    }
    private static async Task Potion()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.Root,"Data/Pvf/Script.pvf"),Path.Combine(Program.Root,"Data/Pvf/Client100Profile.json"));
        var items=new LocalPvfItemTemplates(provider);
        uint[] ids=[490707488,490707889,490708150,490708158,490708225,490708540,490708775,490709150,
            490022015,490022586,490022684,490021808,490709040,490022597,10320043,490703918];
        items.Prepare(ids);
        foreach(uint id in ids[..13])
        {
            var potion=items.GetPotion(id);
            Check.True(potion?.Wisdom?.Entries==(id==490021808?3:id==490709040?13:5),"Wisdom effect missing for "+id);
            Check.Equal(60000u,potion!.CooldownMilliseconds);
        }
        foreach(uint id in ids[13..])Check.True(items.GetPotion(id)?.Wisdom is null);
        var f=await QuestCinematicTests.Fixture.Create("wisdom-potion");
        await f.Save(f.Account.Selected! with {Level=96});
        var dto=LocalPotionPackets.Read(Convert.FromHexString("6D0000825F0000B69C3F1D00000000"));
        var template=items.Get(dto.TemplateId)!;
        var grantedAt=new DateTimeOffset(2026,12,20,5,58,0,TimeSpan.FromHours(8));
        var funded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[LocalGiftBoxRules.Grant(template,2,grantedAt)],new());
        using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,funded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var source=f.Assets.Items.Single(x=>x.Template.TemplateId==dto.TemplateId);
        long now=grantedAt.ToUnixTimeMilliseconds();
        var use=new LocalPotionUseCommand(1,source.Slot,dto.List,dto.NativeReference,dto.TemplateId);
        var executor=new LocalPotionExecutor(f.Store,items,new FoundationExecutor(),()=>now);
        var result=await executor.ExecuteAsync(use,f.Context(),default);
        using(var write=result.Prepared)
        {
            Check.True(write is not null,(result.Outcome as LocalPotionOutcome)?.Reason??"Wisdom potion was rejected");
            Check.True(write!.Commit() is null);
            var used=(LocalPotionOutcome)write.Success.Outcome!;
            Check.Equal(LocalPotionStatus.Used,used.Result);
            f.Account=used.Account;f.Assets=used.Assets!;
        }
        await f.Reconnect(Guid.NewGuid());
        var profile=f.Account.Selected!.Gameplay;
        Check.Equal((byte)5,profile.WisdomPotion!.Remaining);
        Check.Equal(now+120000,profile.WisdomPotion.ResetAtMilliseconds);
        Check.Equal(1u,f.Assets.Items.Single(x=>x.Template.TemplateId==dto.TemplateId).Count);
        Check.True(!LocalWisdomPotionRules.Applies(profile,LocalWisdomRules.Dungeon,2,now));
        Check.True(!LocalWisdomPotionRules.Applies(profile,1,1,now));
        Check.True(!LocalWisdomPotionRules.Applies(profile,LocalWisdomRules.Dungeon,1,now+120000));
        now+=61000;
        var repeated=await executor.ExecuteAsync(use with {Sequence=2},f.Context(),default);
        Check.True(repeated.Prepared is null&&repeated.Outcome is LocalPotionOutcome {Result:LocalPotionStatus.Rejected});
        for(int n=5;n>0;n--)
        {
            Check.True(LocalWisdomPotionRules.Applies(profile,LocalWisdomRules.Dungeon,1,now));
            profile=LocalWisdomPotionRules.SpendEntry(profile);
        }
        Check.True(profile.WisdomPotion is null);
    }
}
