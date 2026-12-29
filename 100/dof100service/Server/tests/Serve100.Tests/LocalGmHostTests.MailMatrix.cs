using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class LocalGmHostTests
{
    private static async Task MailOutboxRotation()
    {
        string root=Path.Combine(Program.Work,"mail-round-"+Guid.NewGuid().ToString("N"));
        using var resources=new PvfResourceProvider(GmItemCatalogTests.Write("mail-round-resource"));
        var items=new LocalPvfItemTemplates(resources);
        items.PrepareGm(110);
        var outbox=new LocalGmMailOutbox(root);
        string hash=items.GetGm(110)!.ResourceHash;
        var intent=new LocalGmMailGrantCommand("local",1,110,1,Guid.NewGuid(),"outbox");
        for(int i=0;i<16;i++)
            outbox.Enqueue(intent with {OperationId=Guid.NewGuid(),Account="busy"},hash);
        int attempts=0;
        using var service=new LocalGmOperatorService(root,new(["busy"]),NullLogger<LocalGmOperatorService>.Instance,
            items,webExecutor:()=>{attempts++;throw new InvalidOperationException("busy");});
        // 前 16 封无法投递，后续未获授权的请求仍要在两批之内收到拒绝回执。
        outbox.Enqueue(intent,hash);
        await service.DeliverPendingMailAsync(default);
        Check.True(attempts is 15 or 16);
        await service.DeliverPendingMailAsync(default);
        Check.Equal(16,attempts);
        Check.Equal("Rejected",outbox.Read(intent.OperationId)!.State);
        Check.Equal(16,outbox.Pending().Count());
        await service.DeliverPendingMailAsync(default);
        Check.Equal(32,attempts);
    }

    private static async Task OfflineMail()
    {
        string root = Path.Combine(Program.Work, "offline-mail-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "config"));
        string pvf = GmItemCatalogTests.Write("offline-mail-resource");
        await File.WriteAllTextAsync(Path.Combine(root, "config", "server.json"), JsonSerializer.Serialize(new
        { Gameplay = new { GmAccounts = new[] { "local" } }, Resources = new { Pvf = pvf } }));
        using var resources = new PvfResourceProvider(pvf);
        var items = new LocalPvfItemTemplates(resources);
        var executor = new DelegatingExecutor();
        await using var owner = new GameSession(8, executor);
        var f = await LocalGmGameTests.New("offline-mail", owner.Id);
        executor.Fixture = f;
        executor.Inner = new LocalGmExecutor(f.Store, new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, new(["local"]), new FoundationExecutor());
        await owner.SubmitAsync(new BootstrapSeed());
        var intent = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, 110, 3, Guid.NewGuid(), "Offline delivery test");
        var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { typeof(LocalGmOperatorService).Assembly.Location, "--root", root, "--gm-mail", intent.OperationId.ToString(),
            "--account", "local", "--character", intent.Character.ToString(), "--template", "110", "--count", "3", "--reason", intent.Reason }) start.ArgumentList.Add(arg);
        using (var process = Process.Start(start)!)
        {
            var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { if (!process.HasExited) process.Kill(true); await process.WaitForExitAsync(); throw; }
            Check.True(process.ExitCode == 0, await stderr + await stdout);
            var reply = JsonSerializer.Deserialize<LocalGmOperatorReply>(await stdout)!;
            Check.Equal("Queued", reply.Status); Check.True(reply.ReadBack);
        }
        var outbox = new LocalGmMailOutbox(root);
        string intentPath = Path.Combine(root, "runtime", "gm-mail-outbox", intent.OperationId.ToString("N") + ".json");
        string queuedBytes = await File.ReadAllTextAsync(intentPath);
        Check.Equal(intent, outbox.Pending().Single().Intent);
        string hash = outbox.Read(intent.OperationId)!.ResourceHash;
        Check.Equal("Queued", new LocalGmMailOutbox(root).Enqueue(intent, hash).State);
        Check.Throws<InvalidDataException>(() => outbox.Enqueue(intent with { Count = 4 }, hash));
        Check.Throws<InvalidDataException>(() => outbox.Enqueue(intent, new string('F',64)));
        Check.Equal(0, (await f.Store.ReadLocalEntryAsync(owner.Id, f.Account.Epoch, default)).Selected!.Gameplay.Mailbox.Mails.Length);
        using var service = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, items);
        service.Register(owner); await service.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (outbox.Read(intent.OperationId)?.State != "Delivered") await Task.Delay(100, timeout.Token);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            Check.Equal("Replay", (await LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token)).Status);
            Check.True(!outbox.Pending().Any());
        }
        finally { await service.StopAsync(default); }
        // Simulate a crash after player COMMIT and before the outbox completion rename.
        await File.WriteAllTextAsync(intentPath, queuedBytes);
        using var restarted = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, items);
        restarted.Register(owner); await restarted.StartAsync(default);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (new LocalGmMailOutbox(root).Read(intent.OperationId)?.State != "Delivered") await Task.Delay(100, timeout.Token);
            Check.Equal(1, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
        }
        finally { await restarted.StopAsync(default); }
    }

    private static async Task ActualMailMatrix()
    {
        using var effective = EffectiveConfiguration.Load(Program.Root);
        using var resources = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var items = new LocalPvfItemTemplates(resources);
        var carry = new LocalPlayerMailPolicy(resources, items); carry.Prepare([]);
        var executor = new DelegatingExecutor();
        await using var owner = new GameSession(16, executor);
        var f = await LocalGmGameTests.New("actual-mail-matrix", owner.Id, carry, 1_000_000_000);
        executor.Fixture = f;
        executor.Inner = new LocalCommerceExecutor(f.Store, new LocalCommerceCatalog(resources), items,
            new LocalGmExecutor(f.Store, new LocalGameplayRulesTests.QuestCatalog(), items.GetGm, new(["local"]), new FoundationExecutor()));
        await owner.SubmitAsync(new BootstrapSeed());
        string root = Path.Combine(Program.Work, "actual-mail-pipe");
        using var service = new LocalGmOperatorService(root, new(["local"]), NullLogger<LocalGmOperatorService>.Instance, items);
        service.Register(owner); await service.StartAsync(default);
        var shared = new uint[] { 3033, 3034, 3035, 3036, 3037, 3262, 10100115, 10100116, 10099773, 10099774, 10099775, 10158124 };
        var ordinary = new uint[] { 3330, 490701707, 607, 3600, 10600191, 90000, 2050, 26001, 33900, 24, 100380021, 90003 };
        var ids = new Dictionary<uint, Guid>(); ushort seq = 1;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            foreach (uint id in shared.Concat(shared).Concat(ordinary))
            {
                bool material = Array.IndexOf(shared, id) >= 0;
                uint count = material ? 2U : 1U;
                var intent = new LocalGmMailGrantCommand("local", f.Account.Selected!.Id, id, count, Guid.NewGuid(), "Actual PVF mail matrix");
                Task<LocalGmOperatorReply> Grant() => id is 100380021 or 90003
                    ? service.GrantWebMailAsync(intent, timeout.Token)
                    : LocalGmOperatorService.CallMailAsync(root, intent, timeout.Token);
                var sent = await Grant();
                Check.True(sent.Status == "Granted" && sent.ReadBack, $"Mail {id}: {sent.Status} {sent.Reason}");
                var mail = owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Single(m => m.MailId == sent.MailGrant!.MailId);
                var attachment = mail.Attachments.Single(); Check.Equal(id, attachment.Asset.Template.TemplateId);
                Check.Equal(count, attachment.Asset.Count); Check.True(attachment.Asset.InstanceId != Guid.Empty);
                Check.Equal("Replay", (await Grant()).Status);
                var claim = (await owner.SubmitAsync(new LocalMailClaimCommand(seq++, [attachment.ClaimId]), timeout.Token)).Outcome as LocalCommerceOutcome;
                Check.True(claim?.Result == LocalCommerceStatus.MailClaimed, $"Claim {id}: {claim?.Reason}");
                var account = owner.Snapshot.Get<LocalAccountSnapshot>()!;
                var cold = await f.Store.ReadLocalEntryAsync(owner.Id, account.Epoch, timeout.Token);
                var assets = await f.Store.ReadAssetsAsync(cold, timeout.Token);
                var row = LocalItemRules.All(assets).Single(r => r.Template.TemplateId == id);
                if (id == 100380021) Check.Equal((byte)38, row.Location);
                if (id is 90000 or 90003)
                {
                    Check.Equal((byte)38, row.Location);
                    Check.Equal(id==90000?(ushort)56:(ushort)57,row.Slot);
                    Check.Equal(1000U,row.Template.StackLimit);
                    Check.True(!assets.Items.Any(item=>item.Location==0 && item.Template.TemplateId==id));
                }
                if (material)
                {
                    Check.Equal((ushort)(363 + Array.IndexOf(shared, id)), row.Slot);
                    Check.Equal(ids.ContainsKey(id) ? 4U : 2U, row.Count);
                    if (ids.TryGetValue(id, out var prior)) Check.Equal(prior, row.InstanceId);
                    else { ids.Add(id, row.InstanceId); Check.Equal(attachment.Asset.InstanceId, row.InstanceId); }
                }
                else Check.Equal(attachment.Asset.InstanceId, row.InstanceId);
                Check.Equal("Replay", (await Grant()).Status);
                var remove = (await owner.SubmitAsync(new LocalMailChangeCommand(seq++, [mail.MailId], 0), timeout.Token)).Outcome as LocalCommerceOutcome;
                Check.Equal(LocalCommerceStatus.MailChanged, remove!.Result);
            }
            foreach (uint id in new uint[] { 106530427, 100330962, 400960001, 2147483647 })
            {
                int before = owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length;
                var rejected = await LocalGmOperatorService.CallMailAsync(root, new("local", f.Account.Selected!.Id, id, 1, Guid.NewGuid(), "Unsupported mail"), timeout.Token);
                Check.Equal("Rejected", rejected.Status);
                Check.Equal(before, owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
            }
            f.Account = owner.Snapshot.Get<LocalAccountSnapshot>()!; f.Assets = owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        }
        finally { await service.StopAsync(default); }
        await owner.DisposeAsync();
        using (var roster = await f.Store.PrepareSaveAsync(f.Account, f.Account with { Selected = null, Phase = LocalEntryPhase.CharacterList }, false, default))
        { roster.Commit(); f.Account = roster.Proposed; }
        var template = new LocalEntryTests.SyntheticTemplates().Get(0)!;
        using (var create = await f.Store.PrepareCreateAsync(f.Account, "MailBuddy", template, 1, default)) { create.Commit(); f.Account = create.Proposed; }
        using (var select = await f.Store.PrepareSaveAsync(f.Account, f.Account with { Selected = f.Account.Characters.Last(), Phase = LocalEntryPhase.TownReady }, false, default))
        { select.Commit(); f.Account = select.Proposed; }
        var other = await new SqliteStateStore(f.Path, carry).ReadAssetsAsync(f.Account, default);
        foreach (var pair in ids) { var row = other.Items.Single(r => r.Template.TemplateId == pair.Key); Check.Equal(pair.Value, row.InstanceId); Check.Equal(4U, row.Count); }
    }
}
