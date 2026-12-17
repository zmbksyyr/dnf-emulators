using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;

namespace Serve100.Tests;

internal static class GmWebMailDeleteTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("GM web mail deletion preserves 63-bit IDs and requires complete claim flags",Input);
        yield return("GM web mail deletion uses the town owner, rejects pending or saved mail and commits only once",Online);
    }

    private static Task Input()
    {
        var requestId=Guid.NewGuid();
        var input=new {requestId,mailId="9223372036854775807",revision="17"};
        Check.True(GmWebService.ParseMailDelete(JsonSerializer.SerializeToElement(input),out long id,out long revision));
        Check.Equal(long.MaxValue,id);
        Check.Equal(17L,revision);
        foreach(var bad in new object[]{input with {requestId=Guid.Empty},input with {mailId="0"},input with {revision="-1"},
            new {requestId,mailId=long.MaxValue,revision="17"},new {requestId,mailId="1",revision="17",discardMailAttachments=true},
            new {requestId,mailIds=new[]{"1","2"},revision="17"}})
            Check.True(!GmWebService.ParseMailDelete(JsonSerializer.SerializeToElement(bad),out _,out _));
        Check.True(!GmWebService.KnownMailState(JsonSerializer.SerializeToElement(
            new {Gold=0,GoldClaimed=true,Deleted=false,Attachments=Array.Empty<int>()})));
        Check.True(!GmWebService.KnownMailState(JsonSerializer.SerializeToElement(
            new {Gold=0,GoldClaimed=true,Deleted=false,Saved=false,Attachments=new[]{new {Asset=new {}}}})));
        return Task.CompletedTask;
    }

    private sealed record Seed(LocalGmGameTests.Fixture Fixture):SessionCommand;
    private sealed class Bootstrap:ICommandExecutor
    {
        private ICommandExecutor? inner;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not Seed seed)return inner!.ExecuteAsync(command,context,token);
            var f=seed.Fixture;
            inner=new LocalMailboxPresentationExecutor(new LocalCommerceExecutor(f.Store,CommerceTests.FixtureCatalog(),
                new CommerceIntegrationTests.Items(),new FoundationExecutor()));
            return ValueTask.FromResult(new CommandEffect("Seed",new LocalGmOutcome(LocalGmStatus.Granted,f.Account,f.Assets,Apply:true)));
        }
    }

    private static async Task Online()
    {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token=timeout.Token;
        await using var owner=new GameSession(8,new Bootstrap());
        var f=await LocalGmGameTests.New("web-delete-mail",owner.Id);
        await owner.SubmitAsync(new Seed(f),token);
        using var service=new LocalGmOperatorService(Program.Work,new(["local"]),NullLogger<LocalGmOperatorService>.Instance);
        service.Register(owner);
        LocalCharacter Current()=>owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
        async Task<LocalCommerceOutcome> Run(SessionCommand intent,LocalCommerceStatus expected)
        {
            var outcome=(LocalCommerceOutcome)(await owner.SubmitAsync(intent,token)).Outcome!;
            Check.True(outcome.Result==expected,$"Expected {expected}, received {outcome.Status} {outcome.Reason}");
            return outcome;
        }
        var stack=new CommerceIntegrationTests.Items().Get(10)!;
        var sent=await Run(new LocalSystemMailCommand("web-delete-mail",new("GM","Test","Test",25,
            [new(stack,1,new(0,0))]),1234),LocalCommerceStatus.MailDelivered);
        var mail=Current().Gameplay.Mailbox.Mails.Single();
        Check.Equal(sent.MailId,mail.MailId);
        Check.True(GmWebService.KnownMailState(JsonSerializer.SerializeToElement(mail)));
        LocalGmDeleteMailCommand Edit()=>new("local",Current().Id,Current().Revision,mail.MailId);
        var pending=Edit();
        Check.True(!(await service.DeleteWebMailAsync(pending,token)).Deleted);
        Check.Equal(pending.Revision,Current().Revision);
        await Run(new LocalMailClaimCommand(1,[mail.Attachments.Single().ClaimId]),LocalCommerceStatus.MailClaimed);
        var claimed=Current().Gameplay.Mailbox.Mails.Single();
        var page=LocalMailboxRules.Project(Current().Gameplay.Mailbox);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed,page)==null);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed with {GoldClaimed=false},page)!=null);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed with {Attachments=mail.Attachments},page)!=null);
        Check.True(LocalGmDeleteMailRules.Refusal(claimed with {Saved=true},page)!=null);
        var edit=Edit();
        using var disabled=new LocalGmOperatorService(Program.Work,new([]),NullLogger<LocalGmOperatorService>.Instance);
        disabled.Register(owner);
        Check.True(!(await disabled.DeleteWebMailAsync(edit,token)).Deleted);
        foreach(var bad in new[]{pending,edit with {Character=2},edit with {Account="other"},edit with {MailId=0}})
            Check.True(!(await service.DeleteWebMailAsync(bad,token)).Deleted);
        Check.Equal(edit.Revision,Current().Revision);
        var before=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        var result=await service.DeleteWebMailAsync(edit,token);
        Check.True(result.Deleted&&!result.Pushed);
        Check.True(!(await service.DeleteWebMailAsync(edit,token)).Deleted);
        Check.True(!(await service.DeleteWebMailAsync(Edit(),token)).Deleted);
        var cold=await f.Store.ReadLocalEntryAsync(owner.Id,f.Account.Epoch,token);
        Check.Equal(edit.Revision+1,cold.Selected!.Revision);
        Check.True(cold.Selected.Gameplay.Mailbox.Mails.Single() is {Deleted:true,FullyClaimed:true});
        Check.True(LocalItemRules.SameAssets(before,await f.Store.ReadAssetsAsync(cold,token)));
    }
}
