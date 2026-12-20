using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class WisdomTests
{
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
