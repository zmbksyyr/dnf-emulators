using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

/// <summary>拾取奖励：点券 + 系统邮件在同一个游戏内事务提交（不走城镇限制）。</summary>
internal static class LocalPickupRewardTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Pickup reward grants cera and mails items through prepared gameplay write",Run);
    }

    private sealed class Policy:ILocalPlayerMailPolicy
    {
        public long GoldCarryLimit(byte level)=>10000000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint id)=>id==110
            ?new(id,new string('A',64),LocalMailAttachmentRule.Free,false):null;
    }

    private static async Task Run()
    {
        string folder=Path.Combine(Program.Work,"pickup-reward-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string path=Path.Combine(folder,"players.sqlite3");
        var policy=new Policy();
        var store=new SqliteStateStore(path,policy);
        await store.InitializeLocalEntryAsync(default);
        var template=new LocalItemTemplate(110,LocalItemKind.Stackable,121,176,ushort.MaxValue,10,0,1,ushort.MaxValue,new string('A',64));
        LocalRaidAdmission seeded;
        using(var scope=LocalAccountContext.Use("rewardpick"))
        {
            LocalAccountSnapshot account;
            using(var write=await store.PrepareLoginAsync(Guid.NewGuid(),default)){write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,default))
            {write.Commit();account=write.Proposed;}
            var hero=new LocalEntryTests.SyntheticTemplates().Get(0)!;
            hero=hero with {Stats=new(hero.Stats.Values.SetItem("inventory_limit",10000)),
                Gameplay=new([new(12,1,0)],new(0,13,0,0,144,156,LocalProgressionRules.DayKey(DateTimeOffset.UtcNow),100,80),LocalQuestState.Empty,true)};
            using(var write=await store.PrepareCreateAsync(account,"rewardpick",hero,1,default))
            {write.Commit();account=write.Proposed;}
            using(var write=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=account.Characters[0]},false,default))
            {write.Commit();account=write.Proposed;}
            var before=await store.ReadAssetsAsync(account,default);
            var next=LocalAssetsRules.PlanChange(account,before,[],[],new(Cera:1000));
            using var init=await store.PrepareGameplayChangeAsync(account,before,account.Selected!,next,default);
            init.Commit();seeded=new(init.ProposedAccount,init.ProposedAssets);
        }
        // 与 LocalPickupRewardExecution 完全一致：点券 + 系统邮件（DeliverGift）+ receipt，然后用 ValidatePrepared 校验。
        var accountSnapshot=seeded.Account;var assets=seeded.Assets;
        var character=accountSnapshot.Selected!;
        string key="pickup-reward:run-test:0:7";
        string input=JsonSerializer.Serialize(new { Account=accountSnapshot.Account, Key=key, Cera=10000 });
        string result=JsonSerializer.Serialize(new LocalPickupRewardAudit(10000,true));
        var now=DateTimeOffset.UtcNow;
        // DeliverGift/GmMailAttachments 是程序集内部方法；测试用公开的 Deliver + 单附件等价验证 Cera+邮件能通过 ValidatePrepared。
        var delivery=LocalMailboxRules.Deliver(character.Id,character.Gameplay.Mailbox,key,
            new("系统公告","拾取奖励","测试奖励邮件",0,[LocalGiftBoxRules.Grant(template,10,now,null)]),checked((uint)now.ToUnixTimeSeconds()));
        var nextCharacter=character with {Gameplay=character.Gameplay with {Mailbox=delivery.Next}};
        var planned=LocalAssetMutations.PlanChange(accountSnapshot,assets,[],[],new(Cera:10000),new(key,input,result),nextCharacter);
        using var rewardScope=LocalAccountContext.Use(accountSnapshot.Account);
        using var write2=await store.PrepareGameplayChangeAsync(accountSnapshot,assets,nextCharacter,planned,default);
        LocalCommerceExecutor.ValidatePrepared(accountSnapshot,assets,nextCharacter,planned,write2.ProposedAccount,write2.ProposedAssets);
        write2.Commit();
        Check.Equal(assets.Cera+10000,write2.ProposedAssets.Cera);
        var mailbox=write2.ProposedAccount.Selected!.Gameplay.Mailbox;
        var mail=mailbox.Mails.Single(m=>m.DeliveryKey==key);
        Check.Equal("拾取奖励",mail.Title);
        Check.Equal(1,mail.Attachments.Length);
        Check.Equal(110u,mail.Attachments[0].Asset.Template.TemplateId);
        Check.Equal(10u,mail.Attachments[0].Asset.Count);
        Check.True(mail.Attachments[0].Asset.InstanceId!=Guid.Empty);
        var reserved=write2.ProposedAccount.Selected.Gameplay.ReservedAssets();
        Check.Equal(1,reserved.Length);
        Check.True(write2.ProposedAssets.Receipts.ContainsKey(key));
    }
}
