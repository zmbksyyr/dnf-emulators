using System.Collections.Immutable;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>拾取奖励：在副本拾取成功后发放点券和/或系统邮件道具，不要求角色回到城镇。</summary>
public sealed record LocalPickupRewardCommand(string Account, ushort Character, string Key, long Cera,
    ImmutableArray<LocalGiftMailItem> Items, string Title, string Body) : SessionCommand,ILocalGmTarget;

public sealed record LocalPickupRewardAudit(long Cera, bool Mailed);

internal static class LocalPickupRewardExecution
{
    public static async ValueTask<CommandEffect> ExecuteAsync(ILocalAssetsStore store, Func<uint, LocalItemTemplate?> items,
        LocalPickupRewardCommand command, CommandContext context, CancellationToken token)
    {
        var account = context.Snapshot.Get<LocalAccountSnapshot>() ?? LocalAccountSnapshot.Empty(context.SessionId);
        var assets = context.Snapshot.Get<LocalAssetsSnapshot>();
        CommandEffect Result(LocalGmStatus status, string? reason = null, LocalAccountSnapshot? nextAccount = null,
            LocalAssetsSnapshot? nextAssets = null, bool apply = false)
            => new("LocalGm", new LocalGmOutcome(status, nextAccount ?? account, nextAssets ?? assets,
                LocalGmOperation.Item, 0, 0, reason, apply));
        if (!LocalEntryRules.Owns(account, context.SessionId, command.Account)) return Result(LocalGmStatus.LeaseLost, "角色会话已切换");
        if (command.Account != account.Account || account.Selected is not { Gameplay.Initialized: true } character
            || character.Id != command.Character) return Result(LocalGmStatus.Rejected, "拾取奖励目标角色已变化");
        if (string.IsNullOrWhiteSpace(command.Key) || command.Key.Length > 120 || command.Key.Any(char.IsControl)
            || command.Cera is < 0 or > int.MaxValue || command.Cera == 0 && command.Items.IsDefaultOrEmpty)
            return Result(LocalGmStatus.Rejected, "拾取奖励内容无效");
        try
        {
            assets = await store.ReadAssetsAsync(account, token);
            LocalAssetsRules.Validate(assets, account);
            string key = "pickup-reward:" + command.Key;
            string input = JsonSerializer.Serialize(command);
            if (assets.Receipts.TryGetValue(key, out var prior))
            {
                if (prior.Key != key || prior.Input != input) throw new InvalidDataException("拾取奖励记录冲突");
                return Result(LocalGmStatus.Replay, apply: true, nextAccount: account, nextAssets: assets);
            }
            var now = DateTimeOffset.UtcNow;
            var nextCharacter = character;
            bool mailed = false;
            if (!command.Items.IsDefaultOrEmpty)
            {
                var grants = ImmutableArray.CreateBuilder<LocalAssetGrant>();
                foreach (var item in command.Items)
                {
                    if (item.Count == 0 || string.IsNullOrWhiteSpace(command.Title) || string.IsNullOrWhiteSpace(command.Body))
                        throw new InvalidDataException("拾取奖励物品或邮件内容无效");
                    var template = items(item.Template) ?? throw new InvalidDataException("拾取奖励物品不可用：" + item.Template);
                    uint? quality = template.Kind == LocalItemKind.Stackable ? null : (uint)Random.Shared.Next(1, 999_999_999);
                    grants.AddRange(LocalMailboxRules.GmMailAttachments(LocalGiftBoxRules.Grant(template, item.Count, now, quality)));
                }
                var delivery = LocalMailboxRules.DeliverGift(character.Id, character.Gameplay.Mailbox, key,
                    new("系统公告", command.Title, command.Body, 0, grants.ToImmutable()), checked((uint)now.ToUnixTimeSeconds()));
                nextCharacter = character with { Gameplay = character.Gameplay with { Mailbox = delivery.Next } };
                mailed = true;
            }
            long cera = checked(assets.Cera + command.Cera);
            if (cera > int.MaxValue) throw new InvalidDataException("点券余额超过上限");
            string result = JsonSerializer.Serialize(new LocalPickupRewardAudit(command.Cera, mailed));
            var planned = LocalAssetMutations.PlanChange(account, assets, [], [], new(Cera: command.Cera), new(key, input, result), nextCharacter);
            var write = await store.PrepareGameplayChangeAsync(account, assets, nextCharacter, planned, token);
            try
            {
                // 与 GM 赠送邮件走同一套校验：SQLite 会为新邮件附件分配实例 ID，
                // LocalPreparedGameplayProof 不知道这种物化，必须用 ValidatePrepared。
                LocalCommerceExecutor.ValidatePrepared(account, assets, nextCharacter, planned, write.ProposedAccount, write.ProposedAssets);
                var success = new CommandEffect("LocalGm", new LocalGmOutcome(LocalGmStatus.Granted, write.ProposedAccount, write.ProposedAssets,
                    LocalGmOperation.Item, 0, 0, Apply: true));
                return new("LocalGm", Prepared: new LocalDungeonPreparedEffect(write, success, Result(LocalGmStatus.PersistenceFailure, "奖励提交回滚")));
            }
            catch { write.Dispose(); throw; }
        }
        catch (LocalEntryLeaseException) { return Result(LocalGmStatus.LeaseLost); }
        catch (LocalEntryPersistenceException error) { return Result(LocalGmStatus.PersistenceFailure, error.Phase); }
        catch (InvalidDataException error) { return Result(LocalGmStatus.Rejected, error.Message); }
        catch (OverflowException) { return Result(LocalGmStatus.Rejected, "奖励数值超过上限"); }
    }
}
