using System.Globalization;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed partial class LocalGmOperatorService
{
    public async Task<LocalGmOperatorReply> GrantMailAsync(LocalGmMailGrantCommand intent, CancellationToken token)
    {
        if (!policy.CanUse(intent.Account))
            return new("Forbidden", intent.OperationId, "Account is not authorized for operator mail grants");
        if (items is null)
            return new("Rejected", intent.OperationId, "PVF item catalog is unavailable");
        try
        {
            items.PrepareGm(intent.TemplateId);
            if (items.GetGm(intent.TemplateId) is null)
                return new("Rejected", intent.OperationId, "PVF item or equipment ID is unknown or unsupported");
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
        if (candidates.Length != 1)
            return new("Rejected", intent.OperationId, "Exactly one selected online owner is required for the target");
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
        await pipe.ConnectAsync(5000, token);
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
        var result = await CallMailAsync(values.GetValueOrDefault("--root", Directory.GetCurrentDirectory()), intent, timeout.Token);
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay") && result.ReadBack ? 0 : 1;
    }
}
