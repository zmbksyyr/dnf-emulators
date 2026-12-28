using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGmMailAttributeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM mail preserves bounded reinforcement and forging through claim",AttributesAndClaim);
        yield return("GM mail computes gift lifespan once and leaves ordinary delivery strict",TimedGift);
        yield return("GM mail splits ten legal stacks and rejects excess without partial delivery",StackedMail);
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
