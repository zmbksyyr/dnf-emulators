using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalGmMailAttributeTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM mail preserves bounded reinforcement and forging through claim",AttributesAndClaim);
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
