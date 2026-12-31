using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGmMailAttributeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM mail preserves bounded reinforcement and forging through claim",AttributesAndClaim);
        yield return("GM mail computes gift lifespan once and leaves ordinary delivery strict",TimedGift);
        yield return("GM mail splits ten legal stacks and rejects excess without partial delivery",StackedMail);
        yield return("GM mail defaults enchant beads to the highest level and validates the selected level",EnchantBead);
    }

    private static async Task EnchantBead()
    {
        var f=await LocalGmGameTests.New("gm-mail-bead");
        var bead=new LocalItemTemplate(700010,LocalItemKind.Stackable,65,120,ushort.MaxValue,1000,0,1,ushort.MaxValue,
            new string('B',64));
        static ImmutableArray<byte>? Levels(uint id)=>id==700010?ImmutableArray.Create<byte>(0,1,2):null;
        var executor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==700010?bead:null,
            new(["local"]),new FoundationExecutor(),enchantLevels:Levels);
        async Task<LocalGmOutcome> Send(LocalGmMailGrantCommand request)=>
            (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
        var command=new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,700010,2,Guid.NewGuid(),"Highest beads");
        Check.Equal(LocalGmStatus.Granted,(await Send(command)).Result);
        Check.Equal(LocalGmStatus.Replay,(await Send(command)).Result);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        Check.Equal(2,mail.Attachments.Length);
        foreach(var attachment in mail.Attachments)
        {
            var asset=attachment.Asset;
            Check.Equal(1u,asset.Count);
            Check.Equal(1u,asset.Template.StackLimit);
            Check.Equal((byte)2,asset.Template.EnchantStageLimit);
            Check.Equal((byte)2,asset.Attributes.EnchantUpgradeCount);
            Check.Equal((byte)2,asset.Raw119[18]);
        }
        Check.Equal(LocalGmStatus.Rejected,(await Send(new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,
            700010,1,Guid.NewGuid(),"Invalid bead level",EnchantLevel:5))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Send(new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,
            700010,101,Guid.NewGuid(),"Too many ranked beads"))).Result);
        var low=new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,700010,1,Guid.NewGuid(),"Lowest bead",EnchantLevel:1);
        Check.Equal(LocalGmStatus.Granted,(await Send(low)).Result);
        var claimed=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.Attachments.Any(a=>a.Asset.Attributes.EnchantUpgradeCount==1));
        var lower=claimed.Attachments.Single();
        Check.Equal((byte)1,lower.Asset.Attributes.EnchantUpgradeCount);
        Check.Equal((byte)1,lower.Asset.Raw119[18]);
        var claim=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,[lower.ClaimId]);
        var received=LocalItemRules.All(claim.Assets).Single(a=>a.InstanceId==lower.Asset.InstanceId);
        Check.Equal((byte)1,received.Attributes.EnchantUpgradeCount);
        Check.Equal((byte)1,received.Raw119[18]);
        Check.Equal(1u,received.Template.StackLimit);
        Check.Equal((byte)2,received.Template.EnchantStageLimit);
        var zero=new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,700010,2,Guid.NewGuid(),"Level zero",EnchantLevel:0);
        Check.Equal(LocalGmStatus.Granted,(await Send(zero)).Result);
        var plain=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.Attachments.Any(a=>a.Asset.Attributes.EnchantUpgradeCount==0));
        Check.Equal(1,plain.Attachments.Length);
        Check.Equal(2u,plain.Attachments[0].Asset.Count);
        Check.Equal((uint)1000,plain.Attachments[0].Asset.Template.StackLimit);
        Check.True(LocalItemRules.SupportedNew(lower.Asset));
        // 真实 PVF 宝珠是 PvfGiftItem：走赠礼路径时同样按等级拆分并写核心。
        var giftBead=bead with {TemplateId=700011,PvfGiftItem=true};
        var giftExecutor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==700011?giftBead:null,
            new(["local"]),new FoundationExecutor(),enchantLevels:id=>id==700011?ImmutableArray.Create<byte>(0,1,2):null);
        async Task<LocalGmOutcome> SendGift(LocalGmMailGrantCommand request)=>
            (LocalGmOutcome)f.Apply(await giftExecutor.ExecuteAsync(request,f.Context,default)).Outcome!;
        var gift=new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,700011,2,Guid.NewGuid(),"Gift beads");
        Check.Equal(LocalGmStatus.Granted,(await SendGift(gift)).Result);
        var giftMail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single(m=>m.Attachments.All(a=>a.Asset.Template.TemplateId==700011));
        Check.Equal(2,giftMail.Attachments.Length);
        Check.True(giftMail.Attachments.All(a=>a.Asset.Attributes.EnchantUpgradeCount==2&&a.Asset.Raw119[18]==2
            &&a.Asset.Template.StackLimit==1&&a.Asset.Template.EnchantStageLimit==2&&a.Asset.Count==1));
        Check.Equal(LocalGmStatus.Rejected,(await SendGift(gift with {OperationId=Guid.NewGuid(),EnchantLevel=5})).Result);
        var giftClaim=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,[giftMail.Attachments[0].ClaimId]);
        var giftReceived=LocalItemRules.All(giftClaim.Assets).Single(a=>a.InstanceId==giftMail.Attachments[0].Asset.InstanceId);
        Check.Equal((byte)2,giftReceived.Attributes.EnchantUpgradeCount);
        Check.Equal((byte)2,giftReceived.Raw119[18]);
        Check.Equal(1u,giftReceived.Template.StackLimit);
        Check.True(LocalItemRules.SupportedNew(giftReceived));
    }

    private static async Task StackedMail()
    {
        var f=await LocalGmGameTests.New("gm-split-mail");
        var template=new LocalItemTemplate(700002,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,
            new string('C',64));
        Check.Equal(100u,LocalMailboxRules.GmMailMaximumCount(template));
        Check.Equal(1_000_000u,LocalMailboxRules.GmMailMaximumCount(template with {StackLimit=uint.MaxValue}));
        var executor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==template.TemplateId?template:null,
            new(["local"]),new FoundationExecutor());
        var command=new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,template.TemplateId,91,Guid.NewGuid(),"Ten stacks");
        async Task<LocalGmOutcome> Send(LocalGmMailGrantCommand request)=>
            (LocalGmOutcome)f.Apply(await executor.ExecuteAsync(request,f.Context,default)).Outcome!;
        Check.Equal(LocalGmStatus.Rejected,(await Send(command with {Count=101})).Result);
        Check.True(f.Account.Selected!.Gameplay.Mailbox.Mails.IsEmpty);
        Check.Equal(LocalGmStatus.Granted,(await Send(command)).Result);
        Check.Equal(LocalGmStatus.Replay,(await Send(command)).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Send(command with {Count=90})).Result);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        Check.Equal(10,mail.Attachments.Length);
        Check.True(mail.Attachments.Take(9).All(a=>a.Asset.Count==10));
        Check.Equal(1u,mail.Attachments[^1].Asset.Count);
        Check.Equal(10,mail.Attachments.Select(a=>a.Asset.InstanceId).Distinct().Count());
        Check.Equal(10,mail.Attachments.Select(a=>a.ClaimId).Distinct().Count());
        await f.ColdUnchanged(f.Assets);
    }

    private static async Task TimedGift()
    {
        var f=await LocalGmGameTests.New("gm-timed-mail");
        var template=new LocalItemTemplate(700001,LocalItemKind.Stackable,65,120,ushort.MaxValue,10,0,1,ushort.MaxValue,
            new string('A',64)){PvfGiftItem=true,RelativeLifetimeSeconds=3600};
        var executor=new LocalGmExecutor(f.Store,new LocalGameplayRulesTests.QuestCatalog(),id=>id==template.TemplateId?template:null,
            new(["local"]),new FoundationExecutor());
        var command=new LocalGmWebCommand(new LocalGmMailGrantCommand("local",f.Account.Selected!.Id,template.TemplateId,3,Guid.NewGuid(),"Timed gift"));
        async Task<LocalGmOutcome> Send()=>(LocalGmOutcome)f.Apply(await executor.ExecuteAsync(command,f.Context,default)).Outcome!;
        Check.Equal(LocalGmStatus.Granted,(await Send()).Result);
        Check.Equal(LocalGmStatus.Replay,(await Send()).Result);
        var mail=f.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        var item=mail.Attachments.Single();
        long deadline=(long)mail.Created+3600;
        Check.Equal((long?)deadline,item.Asset.Attributes.ExpiresAt);
        var grant=LocalGiftBoxRules.Grant(template,3,DateTimeOffset.FromUnixTimeSeconds(mail.Created));
        Check.Throws<InvalidDataException>(()=>LocalMailboxRules.Deliver(1,LocalMailboxState.Empty,"ordinary",
            new("Sender","Title","Body",0,[grant]),mail.Created));
        var claim=LocalMailboxRules.ClaimIntoInventory(f.Account,f.Assets,[item.ClaimId]);
        var received=LocalItemRules.All(claim.Assets).Single(asset=>asset.InstanceId==item.Asset.InstanceId);
        Check.Equal((long?)deadline,received.Attributes.ExpiresAt);Check.Equal(3u,received.Count);
    }

    private static async Task AttributesAndClaim()
    {
        var fixture=await LocalGmGameTests.New("gm-mail-attributes");
        var executor=fixture.Executor();
        async Task<LocalGmOutcome> Run(SessionCommand command)
            =>(LocalGmOutcome)fixture.Apply(await executor.ExecuteAsync(command,fixture.Context,default)).Outcome!;
        var command=new LocalGmMailGrantCommand("local",1,120,1,Guid.NewGuid(),"test equipment attributes",5,3);
        Check.Equal(LocalGmStatus.Granted,(await Run(command)).Result);
        var mail=fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single();
        var attachment=mail.Attachments.Single();
        var asset=attachment.Asset;
        Check.Equal((byte)5,asset.Attributes.Reinforcement);
        Check.Equal((byte)3,asset.Attributes.Forge);
        Check.Equal((byte)5,asset.Raw119[10]);
        Check.Equal((byte)3,asset.Raw119[0x57]);
        Check.Equal((byte)45,asset.Attributes.Durability);
        var committed=fixture.Assets;
        var mailId=mail.MailId;
        Check.Equal(LocalGmStatus.Replay,(await Run(command)).Result);
        await fixture.ColdUnchanged(committed);
        Check.Equal(mailId,fixture.Account.Selected!.Gameplay.Mailbox.Mails.Single().MailId);
        var claim=LocalMailboxRules.ClaimIntoInventory(fixture.Account,fixture.Assets,[attachment.ClaimId]);
        var moved=LocalItemRules.All(claim.Assets).Single(item=>item.InstanceId==asset.InstanceId);
        Check.Equal((byte)5,moved.Attributes.Reinforcement);
        Check.Equal((byte)3,moved.Attributes.Forge);
        Check.Equal((byte)5,moved.Raw119[10]);
        Check.Equal((byte)3,moved.Raw119[0x57]);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmMailGrantCommand("local",1,120,1,Guid.NewGuid(),"too much forging",0,9))).Result);
        Check.Equal(LocalGmStatus.Rejected,(await Run(new LocalGmMailGrantCommand("local",1,110,1,Guid.NewGuid(),"stackable upgrade",1,0))).Result);
    }
}
