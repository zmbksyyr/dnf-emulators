using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public Task<LocalGmOperatorReply> GrantMailAsync(LocalGmMailGrantCommand intent, CancellationToken token)
        => GrantMailAsync(intent, token, webOperator: false);
    internal Task<LocalGmOperatorReply> GrantWebMailAsync(LocalGmMailGrantCommand intent, CancellationToken token)
        => GrantMailAsync(intent, token, webOperator: true);
    private async Task<LocalGmOperatorReply> GrantMailAsync(LocalGmMailGrantCommand intent, CancellationToken token, bool webOperator)
    {
        await mailGate.WaitAsync(token);
        try { return await GrantMailCoreAsync(intent, token, webOperator); }
        finally { mailGate.Release(); }
    }
    private static bool MailReady(SessionSnapshot snapshot)
        => snapshot.Active && snapshot.Get<LocalAccountSnapshot>() is { Selected.Gameplay.Initialized: true } account
            && LocalAssetsRules.CanMove(account, snapshot.Get<LocalDungeonState>(), snapshot.Get<LocalTownRecovery>());
    internal string? AmplificationRefusal(LocalItemTemplate? template,byte type,out ushort value)
    {
        value=0;
        if(type is <1 or >4 || template is null || template.Kind==LocalItemKind.Stackable
            ||template.PvfGiftItem||template.CashPackage||template.CashPackageReward||craft is null)
            return "该物品不支持指定增幅。";
        try { value=craft.InitialAmplificationValue(template,type);return null; }
        catch(InvalidDataException error) { return error.Message; }
    }
    private async Task<LocalGmOperatorReply> GrantMailCoreAsync(LocalGmMailGrantCommand intent, CancellationToken token, bool webOperator)
    {
        if (!policy.CanUse(webOperator ? LocalAccountSnapshot.LocalAccount : intent.Account))
            return new("Forbidden", intent.OperationId, "Account is not authorized for operator mail grants");
        var pending = mailOutbox.Read(intent.OperationId);
        if (pending is not null && (pending.Intent != intent || pending.WebOperator != webOperator))
            return new("Rejected", intent.OperationId, "Mail operation conflicts with its saved intent");
        if (items is null)
            return new("Rejected", intent.OperationId, "PVF item catalog is unavailable");
        ushort amplificationValue=0;
        try
        {
            items.PrepareGm(intent.TemplateId);
            if (items.GetGm(intent.TemplateId) is not { } template)
                return new("Rejected", intent.OperationId, "PVF item or equipment ID is unknown or unsupported");
            if (intent.Count == 0 || intent.Count > LocalMailboxRules.GmMailMaximumCount(template))
                return new("Rejected", intent.OperationId, "每封邮件最多发送十组可堆叠物品，装备每封只能发送一件。");
            if (intent.AmplificationType != 0 && AmplificationRefusal(template,intent.AmplificationType,out amplificationValue) is {} refusal)
                return new("Rejected", intent.OperationId, refusal);
            if (intent.Reinforcement > 31 || intent.Forge > 8 || intent.Forge != 0 && template.Kind != LocalItemKind.Weapon
                || (intent.Reinforcement != 0 || intent.Forge != 0) && (template.Kind == LocalItemKind.Stackable || template.PvfGiftItem || template.CashPackage || template.CashPackageReward))
                return new("Rejected", intent.OperationId, "该物品不支持所选强化或锻造属性。");
            if (pending is not null && pending.ResourceHash != template.ResourceHash)
                return new("Rejected", intent.OperationId, "物品资源已变化，原离线投递未执行，请重新选择物品发送。");
        }
        catch (Exception error) when (error is InvalidDataException or IOException)
        {
            return new("Rejected", intent.OperationId, error.Message);
        }
        var candidates = _sessions.Values.Where(session => session.Snapshot.Active
            && session.Snapshot.Get<LocalAccountSnapshot>() is { } account
            && LocalEntryRules.Owns(account, session.Id, intent.Account)
            && account.Account == intent.Account
            && account.Selected?.Id == intent.Character).ToArray();
        if (candidates.Length == 0 || candidates.Length == 1 && !MailReady(candidates[0].Snapshot))
            return QueueMail(intent, webOperator);
        if (candidates.Length != 1) return new("Rejected", intent.OperationId, "目标角色存在多个在线会话，未执行发放。");
        var session = candidates[0];
        var prepared=intent with {AmplificationValue=amplificationValue};
        SessionCommand command = webOperator ? new LocalGmWebMailCommand(prepared) : prepared;
        var first = (await session.SubmitAsync(command, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected mail owner result");
        if (first.Result is LocalGmStatus.LeaseLost || first.Result == LocalGmStatus.Rejected && !MailReady(session.Snapshot))
            return QueueMail(intent, webOperator);
        if (first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))
            return new(first.Status, intent.OperationId, first.Reason);
        var read = (await session.SubmitAsync(command, token)).Outcome as LocalGmOutcome
            ?? throw new InvalidDataException("Unexpected mail readback result");
        if (read.Result != LocalGmStatus.Replay || read.Assets is not { } assets)
            return new(first.Status, intent.OperationId, "Mail grant completed but cold readback was not confirmed");
        if (!assets.Receipts.TryGetValue($"gm-mail:{intent.OperationId:N}", out var receipt))
            throw new InvalidDataException("Committed mail receipt is absent");
        var result = JsonSerializer.Deserialize<LocalGmMailAuditResult>(receipt.Result)
            ?? throw new InvalidDataException("Committed mail result is absent");
        if (first.Result == LocalGmStatus.Granted)
            await NotifyCommittedAsync(read.Account, (ctx, ct) => LocalCommerceModule.ProjectMailboxAsync(ctx, 0, read.Account, ct), token);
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
