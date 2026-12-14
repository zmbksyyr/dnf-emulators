using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

// GM 操作服务：发放邮件（服务端处理、跨进程调用与命令行客户端）。
public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> GrantMailAsync(LocalGmMailGrantCommand intent, CancellationToken token)
    {
        await mailGate.WaitAsync(token);
        try { return await GrantMailCoreAsync(intent, token); }
        finally { mailGate.Release(); }
    }
    private async Task<LocalGmOperatorReply> GrantMailCoreAsync(LocalGmMailGrantCommand intent, CancellationToken token)
    {
        if (!policy.CanUse(intent.Account))
            return new("Forbidden", intent.OperationId, "Account is not authorized for operator mail grants");
        if (mailOutbox.Read(intent.OperationId) is { } pending && pending.Intent != intent)
            return new("Rejected", intent.OperationId, "Mail operation conflicts with its saved intent");
        if (items is null)
            return new("Rejected", intent.OperationId, "PVF item catalog is unavailable");
        try
        {
            items.PrepareGm(intent.TemplateId);
            if (items.GetGm(intent.TemplateId) is null)
                return new("Rejected", intent.OperationId, "PVF item or equipment ID is unknown or unsupported");
            if (mailOutbox.Read(intent.OperationId) is { } queued && queued.ResourceHash != items.GetGm(intent.TemplateId)!.ResourceHash)
                return new("Rejected", intent.OperationId, "物品资源已变化，原离线投递未执行，请重新选择物品发送。");
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            return new("Rejected", intent.OperationId, error.Message);
        }
        var candidates = _sessions.Values.Where(session => session.Snapshot.Active
            && session.Snapshot.Get<LocalAccountSnapshot>() is { } account
            && LocalEntryRules.Owns(account, session.Id)
            && account.Account == intent.Account
            && account.Selected?.Id == intent.Character).ToArray();
        if (candidates.Length == 0 || candidates.Length == 1 && candidates[0].Snapshot.Get<LocalAccountSnapshot>()!.Phase != LocalEntryPhase.TownReady)
            return QueueMail(intent);
        if (candidates.Length != 1) return new("Rejected", intent.OperationId, "目标角色存在多个在线会话，未执行发放。");
        var session = candidates[0];
        var first = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected mail owner result");
        if (first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return new(first.Status, intent.OperationId, first.Reason);
        var read = (await session.SubmitAsync(intent, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected mail readback result");
        if (read.Result != LocalGmStatus.Replay || read.Assets is not { } assets)
            return new(first.Status, intent.OperationId, "Mail grant completed but cold readback was not confirmed");
        if (!assets.Receipts.TryGetValue($"gm-mail:{intent.OperationId:N}", out var receipt))
            throw new InvalidDataException("Committed mail receipt is absent");
        var result = JsonSerializer.Deserialize<LocalGmMailAuditResult>(receipt.Result)
            ?? throw new InvalidDataException("Committed mail result is absent");
        log.LogInformation("OperatorMailResult {OperationId} {Account} {Character} {TemplateId} {Count} {MailId} {Status}",
            intent.OperationId, intent.Account, intent.Character, intent.TemplateId, intent.Count, result.MailId, first.Status);
        return new(first.Status, intent.OperationId, CurrentCera: assets.Cera,
            CharacterRevision: assets.Revision, AccountRevision: assets.AccountRevision, ReadBack: true,
            CurrentGold: assets.Gold, MailGrant: result);
    }

    public static async Task<LocalGmOperatorReply> CallMailAsync(string root, LocalGmMailGrantCommand intent, CancellationToken token)
    {
        using var pipe = new NamedPipeClientStream(".", PipeName(root), PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await pipe.ConnectAsync(1000, token); }
        catch (Exception error) when (error is TimeoutException or IOException or UnauthorizedAccessException)
        { return new("NotConnected", intent.OperationId, "未连接到服务端；请求尚未发送。"); }
        await WriteFrameAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(intent, Json), token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe, token), Json)
            ?? throw new InvalidDataException("Mail response is absent");
    }

    public static async Task<int> RunMailClientAsync(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int at = 0; at < args.Length; at += 2)
            if (at + 1 >= args.Length || args[at] is not ("--root" or "--gm-mail" or "--template" or "--count" or "--account" or "--character" or "--reason")
                || !values.TryAdd(args[at], args[at + 1]))
                throw new ArgumentException("Mail arguments require --gm-mail <operation-id> --template --count --account --character --reason and optional --root");
        string Value(string key) => values.TryGetValue(key, out var value) ? value : throw new ArgumentException("Missing " + key);
        if (!uint.TryParse(Value("--template"), NumberStyles.None, CultureInfo.InvariantCulture, out var template)
            || !uint.TryParse(Value("--count"), NumberStyles.None, CultureInfo.InvariantCulture, out var count)
            || !ushort.TryParse(Value("--character"), NumberStyles.None, CultureInfo.InvariantCulture, out var character)
            || !Guid.TryParse(Value("--gm-mail"), out var operation)
            || template == 0 || count == 0 || character == 0)
            throw new ArgumentException("Invalid mail arguments");
        var intent = new LocalGmMailGrantCommand(Value("--account"), character, template, count, operation, Value("--reason"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        string root = values.GetValueOrDefault("--root", Directory.GetCurrentDirectory());
        var result = await CallMailAsync(root, intent, timeout.Token);
        if (result.Status == "NotConnected")
        {
            try { result = QueueDisconnectedMail(root, intent); }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
            { result = new("NotSent", operation, "离线投递未保存：" + error.Message); }
        }
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay" or "Queued") && result.ReadBack ? 0 : 1;
    }
}
