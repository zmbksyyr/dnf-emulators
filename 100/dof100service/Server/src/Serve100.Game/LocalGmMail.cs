using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>GM delivery through the character mailbox. The attachment is never placed in a bag slot.</summary>
public sealed record LocalGmMailGrantCommand(string Account, ushort Character, uint TemplateId, uint Count,
    Guid OperationId, string Reason, byte Reinforcement = 0, byte Forge = 0, byte AmplificationType = 0) : SessionCommand
{
    // Resolved from the current PVF before submission, never supplied by the caller or outbox.
    [System.Text.Json.Serialization.JsonIgnore] public ushort AmplificationValue {get;init;}
}
// The named pipe accepts only the plain command. Web grants are authorized by the local
// operator and still run on the recipient's own selected game session.
public sealed record LocalGmWebMailCommand(LocalGmMailGrantCommand Intent) : SessionCommand;
public sealed record LocalGmMailAuditResult(long MailId, uint TemplateId, uint Count, string ResourceHash);

internal static class LocalGmMailExecution
{
    private const string Source = "LocalOperator";
    private const string Version = "AuthorizedLocalGmMail/v1";
    public static async ValueTask<CommandEffect> ExecuteAsync(
        ILocalAssetsStore store, LocalGmPolicy policy, Func<uint, LocalItemTemplate?> items,
        LocalGmMailGrantCommand command, CommandContext context, CancellationToken token, bool webOperator = false)
    {
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status, string? reason = null) => new("LocalGm",
            new LocalGmOutcome(status, account, assets, LocalGmOperation.Item, command.TemplateId, command.Count, reason));
        if (!LocalEntryRules.Owns(account, context.SessionId)) return Result(LocalGmStatus.LeaseLost);
        if (!policy.CanUse(webOperator ? LocalAccountSnapshot.LocalAccount : account.Account))
            return Result(LocalGmStatus.Forbidden, "Account is not authorized for GM mail grants");
        if (command.Account != account.Account
            || account.Selected is not { Gameplay.Initialized: true } character || command.Character != character.Id)
            return Result(LocalGmStatus.Rejected, "Operator target is not the currently selected local account and character");
        if (command.TemplateId == 0 || command.Count == 0 || command.Count > 1_000_000
            || command.OperationId == Guid.Empty || string.IsNullOrWhiteSpace(command.Reason)
            || command.Reason.Length > 256 || command.Reason.Any(char.IsControl)
            || command.Reinforcement > 31 || command.Forge > 8 || command.AmplificationType > 4
            || !LocalItemAmplificationRules.Complete(command.AmplificationType,command.AmplificationValue))
            return Result(LocalGmStatus.Rejected, "Invalid bounded GM mail intent");
        if (account.Phase != LocalEntryPhase.TownReady
            || !LocalAssetsRules.CanMove(account, context.Snapshot.Get<LocalDungeonState>(), context.Snapshot.Get<LocalTownRecovery>()))
            return Result(LocalGmStatus.Rejected, "GM mail grants require a ready town owner");
        try
        {
            assets = await store.ReadAssetsAsync(account, token);
            token.ThrowIfCancellationRequested();
            LocalAssetsRules.Validate(assets, account);
            var template = items(command.TemplateId) ?? throw new InvalidDataException("PVF item or equipment ID is unknown or unsupported");
            if (template.TemplateId != command.TemplateId || !LocalItemRules.ValidTemplate(template))
                throw new InvalidDataException("Prepared PVF item template is invalid");
            if (command.Count > LocalMailboxRules.GmMailMaximumCount(template))
                throw new InvalidDataException("Mail quantity exceeds the PVF template limit");
            bool upgrades=command.Reinforcement != 0 || command.Forge != 0 || command.AmplificationType != 0;
            if (upgrades && (template.Kind == LocalItemKind.Stackable || template.PvfGiftItem || template.CashPackage || template.CashPackageReward))
                throw new InvalidDataException("仅普通装备邮件支持强化、增幅或锻造。");
            if (command.Forge != 0 && template.Kind != LocalItemKind.Weapon)
                throw new InvalidDataException("Only weapons support forging");
            string key = $"gm-mail:{command.OperationId:N}";
            byte[] seed = SHA256.HashData(Encoding.UTF8.GetBytes($"gm-mail:{command.OperationId:N}:{command.TemplateId}:{template.ResourceHash}"));
            uint quality = template.Kind == LocalItemKind.Stackable ? 0 : 1 + BinaryPrimitives.ReadUInt32LittleEndian(seed) % 999_999_997;
            // Keep existing non-amplified receipts byte-for-byte replayable.
            string input = command.AmplificationType == 0
                ? JsonSerializer.Serialize(new { Source, Version, command.Account, command.Character, command.TemplateId, command.Count,
                    command.OperationId, command.Reason, command.Reinforcement, command.Forge, ResourceHash = template.ResourceHash })
                : JsonSerializer.Serialize(new { Source, Version, command.Account, command.Character, command.TemplateId, command.Count,
                    command.OperationId, command.Reason, command.Reinforcement, command.Forge, command.AmplificationType, command.AmplificationValue, ResourceHash = template.ResourceHash });
            if (assets.Receipts.TryGetValue(key, out var prior))
            {
                if (prior.Key != key || prior.Input != input || prior.Revision <= 0 || prior.Revision > assets.Revision)
                    throw new InvalidDataException("GM mail operation conflicts with its committed intent");
                return new("LocalGm", new LocalGmOutcome(LocalGmStatus.Replay, account, assets,
                    LocalGmOperation.Item, command.TemplateId, command.Count));
            }
            uint created = checked((uint)DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var delivery = template.PvfGiftItem || template.CashPackage || template.CashPackageReward
                ? LocalMailboxRules.DeliverGmGift(character.Id, character.Gameplay.Mailbox, key, command.Reason,
                    template, command.Count, quality, created)
                : LocalMailboxRules.Deliver(character.Id, character.Gameplay.Mailbox, key,
                    new("S7 GM", "GM 发放", command.Reason, 0, LocalMailboxRules.GmMailAttachments(
                        new(template, command.Count, new(quality, template.MaximumDurability,
                            Reinforcement: command.Reinforcement, Forge: command.Forge, AmplificationType: command.AmplificationType,
                            AmplificationValue: command.AmplificationValue) {InitialAmplification=command.AmplificationType!=0}))), created, upgrades);
            var nextCharacter = character with { Gameplay = character.Gameplay with { Mailbox = delivery.Next } };
            string result = JsonSerializer.Serialize(new { MailId = delivery.MailId, command.TemplateId, command.Count, ResourceHash = template.ResourceHash });
            var planned = LocalAssetMutations.PlanChange(account, assets, [], [], new(), new(key, input, result), nextCharacter);
            var write = await store.PrepareGameplayChangeAsync(account, assets, nextCharacter, planned, token);
            try
            {
                // Mail attachments receive their durable instance IDs inside the prepared transaction.
                // Use the existing mailbox proof, which verifies those IDs and all unrelated facts.
                LocalCommerceExecutor.ValidatePrepared(account, assets, nextCharacter, planned, write.ProposedAccount, write.ProposedAssets);
                var success = new CommandEffect("LocalGm", new LocalGmOutcome(LocalGmStatus.Granted,
                    write.ProposedAccount, write.ProposedAssets, LocalGmOperation.Item, command.TemplateId, command.Count, Apply: true));
                return new("LocalGm", Prepared: new LocalDungeonPreparedEffect(write, success,
                    Result(LocalGmStatus.PersistenceFailure, "Commit rolled back")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Result(LocalGmStatus.LeaseLost); }
        catch (LocalEntryPersistenceException ex) { return Result(LocalGmStatus.PersistenceFailure, ex.Phase); }
        catch (InvalidDataException ex) { return Result(LocalGmStatus.Rejected, ex.Message); }
        catch (JsonException) { return Result(LocalGmStatus.Rejected, "GM mail receipt JSON is invalid"); }
        catch (OverflowException) { return Result(LocalGmStatus.Rejected, "GM mail quantity exceeds native limits"); }
    }
}
