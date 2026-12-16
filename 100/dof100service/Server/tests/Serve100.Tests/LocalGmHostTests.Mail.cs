using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task LauncherMail()
    {
        string root = Path.Combine(Program.Work, "gm-mail-pipe"); Directory.CreateDirectory(root);
        using var resources = new PvfResourceProvider(GmItemCatalogTests.Write("gm-mail-resource"));
        var items = new LocalPvfItemTemplates(resources);
        var policy = new LocalGmPolicy(["local"]);
        var executor = new DelegatingExecutor();
        await using var owner = new GameSession(8, executor);
        var fixture = await LocalGmGameTests.New("launcher-mail", owner.Id);
        executor.Fixture = fixture;
        executor.Inner = new LocalCommerceExecutor(fixture.Store, new LocalCommerceCatalog(resources), items,
            new LocalGmExecutor(fixture.Store, new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, policy, new FoundationExecutor()));
        await owner.SubmitAsync(new BootstrapSeed());
        using var service = new LocalGmOperatorService(root, policy, NullLogger<LocalGmOperatorService>.Instance, items);
        service.Register(owner);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await service.StartAsync(deadline.Token);
        try
        {
            var intent = new LocalGmMailGrantCommand("local", fixture.Account.Selected!.Id, 110, 3, Guid.NewGuid(), "Launcher mail test");
            var wrong = await LocalGmOperatorService.CallMailAsync(root, intent with { Character = checked((ushort)(intent.Character + 1)), OperationId = Guid.NewGuid() }, deadline.Token);
            Check.Equal("Queued", wrong.Status); // Another/offline target must never be delivered to the selected owner.
            Check.Equal(0, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            var sent = await LocalGmOperatorService.CallMailAsync(root, intent, deadline.Token);
            Check.True(sent.Status == "Granted", sent.Status + ": " + sent.Reason); Check.True(sent.ReadBack);
            Check.Equal(110U, sent.MailGrant!.TemplateId); Check.Equal(3U, sent.MailGrant.Count);
            var replay = await LocalGmOperatorService.CallMailAsync(root, intent, deadline.Token);
            Check.Equal("Replay", replay.Status); Check.True(replay.ReadBack); Check.Equal(sent.MailGrant, replay.MailGrant);
            var conflict = await LocalGmOperatorService.CallMailAsync(root, intent with { Count = 4 }, deadline.Token);
            Check.Equal("Rejected", conflict.Status);
            var current = owner.Snapshot.Get<LocalAccountSnapshot>()!;
            var stored = await fixture.Store.ReadLocalEntryAsync(owner.Id, current.Epoch, deadline.Token);
            var mail = stored.Selected!.Gameplay.Mailbox.Mails.Single();
            Check.Equal(sent.MailGrant.MailId, mail.MailId);
            var attachment = mail.Attachments.Single().Asset;
            Check.True(attachment.InstanceId != Guid.Empty); Check.Equal(110U, attachment.Template.TemplateId); Check.Equal(3U, attachment.Count);
            var assets = await fixture.Store.ReadAssetsAsync(stored, deadline.Token);
            Check.True(assets.Receipts.ContainsKey($"gm-mail:{intent.OperationId:N}"));
            var claimed = (await owner.SubmitAsync(new LocalMailClaimCommand(1, [mail.Attachments.Single().ClaimId]), deadline.Token)).Outcome as LocalCommerceOutcome;
            Check.True(claimed?.Result == LocalCommerceStatus.MailClaimed, claimed?.Reason ?? "Mail claim failed");
            current = await fixture.Store.ReadLocalEntryAsync(owner.Id, current.Epoch, deadline.Token);
            assets = await fixture.Store.ReadAssetsAsync(current, deadline.Token);
            var received = LocalItemRules.All(assets).Single(i => i.InstanceId == attachment.InstanceId);
            Check.Equal(3U, received.Count);
            Check.True(current.Selected!.Gameplay.Mailbox.Mails.Single().Attachments.Single().Claimed);
            Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, deadline.Token)).Status);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            // A GM web request runs outside the target session, so the ambient account is not the target account.
            using (LocalAccountContext.Use("other"))
            {
                var ambient = await service.GrantMailAsync(new LocalGmMailGrantCommand("local", fixture.Account.Selected!.Id,
                    110, 1, Guid.NewGuid(), "Ambient account test"), deadline.Token);
                Check.Equal("Granted", ambient.Status);
                Check.True(ambient.ReadBack);
            }
            Check.Equal(2, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        finally { await service.StopAsync(CancellationToken.None); }
    }
}
