using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using System.Text.Json;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    private readonly SemaphoreSlim mailGate = new(1, 1);
    private readonly LocalGmMailOutbox mailOutbox = new(root);
    private Queue<LocalGmMailOutbox.Entry> mailRound = new();
    private async Task PumpMailAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(token))
        {
            try { await DeliverPendingMailAsync(token); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception error) { log.LogWarning(error, "OperatorMailOutboxRetry"); }
        }
    }
    internal async Task DeliverPendingMailAsync(CancellationToken token)
    {
        // 每轮每封只尝试一次，待重试的邮件留到下一轮，避免长期占满每批的 16 个位置。
        if (mailRound.Count == 0)
            mailRound = new(mailOutbox.Pending().Where(e=>webExecutor!=null
                ||IsCharacterOnline(e.Intent.Account,e.Intent.Character)).OrderBy(e=>e.Created));
        for (int i = 0; i < 16 && mailRound.TryDequeue(out var entry); i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var reply = await GrantMailAsync(entry.Intent, token, entry.WebOperator);
                if (reply.ReadBack && reply.Status is "Granted" or "Replay" || reply.Status is "Rejected" or "Forbidden")
                    mailOutbox.Complete(entry.Intent, reply.ReadBack ? "Delivered" : "Rejected", JsonSerializer.Serialize(reply));
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            { log.LogWarning(error, "OperatorMailOutboxRetry {OperationId}", entry.Intent.OperationId); }
        }
    }
    private LocalGmOperatorReply QueueMail(LocalGmMailGrantCommand intent, bool webOperator)
    {
        var entry = mailOutbox.Enqueue(intent, items!.GetGm(intent.TemplateId)!.ResourceHash, webOperator);
        if (entry.Result is not null) return JsonSerializer.Deserialize<LocalGmOperatorReply>(entry.Result)!;
        return new("Queued", intent.OperationId, "投递请求已保存，服务端将自动重试。请勿重复发送。", ReadBack: true);
    }
    private static LocalGmOperatorReply QueueDisconnectedMail(string root, LocalGmMailGrantCommand intent)
    {
        using var effective = EffectiveConfiguration.Load(root);
        var policy = new LocalGmPolicy(effective.Settings.GetSection("Gameplay:GmAccounts").Get<string[]>() ?? []);
        if (!policy.CanUse(intent.Account)) return new("Forbidden", intent.OperationId, "本地账号未授权 GM。");
        using var resources = new PvfResourceProvider(effective.PvfPath, effective.ClientProfilePath);
        var items = new LocalPvfItemTemplates(resources); items.PrepareGm(intent.TemplateId);
        var template = items.GetGm(intent.TemplateId);
        if (template is null || intent.Count == 0 || intent.Count > LocalMailboxRules.GmMailMaximumCount(template))
            return new("Rejected", intent.OperationId, "物品不支持普通邮件附件，或数量超过 PVF 上限。");
        var entry = new LocalGmMailOutbox(root).Enqueue(intent, template.ResourceHash);
        return entry.Result is null ? new("Queued", intent.OperationId, "投递请求已保存，服务端启动后会自动处理。", ReadBack: true)
            : JsonSerializer.Deserialize<LocalGmOperatorReply>(entry.Result)!;
    }
}
