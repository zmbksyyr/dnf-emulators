using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using System.Text.Json;

namespace Serve100.Host;

// GM 操作服务：操作结果发件箱的写入与读取。
public sealed partial class LocalGmOperatorService
{
    private readonly SemaphoreSlim mailGate = new(1, 1);
    private readonly LocalGmMailOutbox mailOutbox = new(root);
    private async Task PumpMailAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            try
            {
                var targets = _sessions.Values.Select(s => s.Snapshot.Get<LocalAccountSnapshot>())
                    .Where(a => a is { Phase: LocalEntryPhase.TownReady, Selected.Gameplay.Initialized: true })
                    .Select(a => a!.Selected!.Id).ToHashSet();
                if (targets.Count == 0) continue;
                foreach (var entry in mailOutbox.Pending().Where(e => targets.Contains(e.Intent.Character)).Take(16))
                {
                    token.ThrowIfCancellationRequested();
                    var reply = await GrantMailAsync(entry.Intent, token);
                    if (reply.ReadBack && reply.Status is "Granted" or "Replay" || reply.Status is "Rejected" or "Forbidden")
                        mailOutbox.Complete(entry.Intent, reply.ReadBack ? "Delivered" : "Rejected", JsonSerializer.Serialize(reply));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error) { log.LogWarning(error, "OperatorMailOutboxRetry"); }
        }
    }
    private LocalGmOperatorReply QueueMail(LocalGmMailGrantCommand intent)
    {
        var entry = mailOutbox.Enqueue(intent, items!.GetGm(intent.TemplateId)!.ResourceHash);
        if (entry.Result is not null) return JsonSerializer.Deserialize<LocalGmOperatorReply>(entry.Result)!;
        return new("Queued", intent.OperationId, "离线投递已保存，目标角色进入城镇后自动送达邮箱。", ReadBack: true);
    }
    private static LocalGmOperatorReply QueueDisconnectedMail(string root, LocalGmMailGrantCommand intent)
    {
        using var effective = EffectiveConfiguration.Load(root);
        var policy = new LocalGmPolicy(effective.Settings.GetSection("Gameplay:GmAccounts").Get<string[]>() ?? []);
        if (!policy.CanUse(intent.Account)) return new("Forbidden", intent.OperationId, "本地账号未授权 GM。");
        using var resources = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var items = new LocalPvfItemTemplates(resources); items.PrepareGm(intent.TemplateId);
        var template = items.GetGm(intent.TemplateId);
        if (template is null || intent.Count == 0 || intent.Count > template.StackLimit || template.Kind != LocalItemKind.Stackable && intent.Count != 1)
            return new("Rejected", intent.OperationId, "物品不支持普通邮件附件，或数量超过 PVF 上限。");
        var entry = new LocalGmMailOutbox(root).Enqueue(intent, template.ResourceHash);
        return entry.Result is null ? new("Queued", intent.OperationId, "离线投递已保存，目标角色进入城镇后自动送达邮箱。", ReadBack: true)
            : JsonSerializer.Deserialize<LocalGmOperatorReply>(entry.Result)!;
    }
}
