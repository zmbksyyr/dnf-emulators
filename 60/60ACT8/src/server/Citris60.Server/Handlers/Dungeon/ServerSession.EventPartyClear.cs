namespace Citris60.Server;

/// <summary>
/// s256：GM 活动 16「一个人怕孤单」—— 通关结算时判定：与不少于 N 名好友/公会成员组队、地区匹配、活动生效时段内，
/// 才累计次数并发每次奖励；累计达到目标次数时一次性系统邮件赠送物品。单人 / 条件不符不计数。
/// </summary>
public sealed partial class ServerSession
{
    internal bool AwardEventPartyClear(PartyDungeonRun? run)
    {
        EventPartyClearConfig? cfg = EventPartyClearRules.Current;
        if (cfg is null || !cfg.IsUsable || run is null)
            return true;

        long characterId = character.selectedCharacter.CharacterId;
        if (characterId <= 0)
            return true;

        string region = EventVaultRules.ResolveDungeonRegion(services.Pvf, character.dungeon.activeDungeonId);
        if (!EventPartyClearRules.MatchesRegion(cfg, region))
            return true;

        var others = new List<long>(3);
        for (int i = 0; i < run.Members.Length; i++)
        {
            PartyDungeonMember m = run.Members[i];
            if (!m.Active || m.Character <= 0 || m.Character == characterId)
                continue;
            if (!others.Contains(m.Character))
                others.Add(m.Character);
        }
        if (others.Count < cfg.MinCompanions)
            return true;

        if (!services.Characters.CountFriendOrGuildCompanions(characterId, others, out int companions))
        {
            DnfLog.Warn("event", $"event 16 party companion check failed character={characterId}");
            return true;
        }
        if (companions < cfg.MinCompanions)
        {
            DnfLog.Info("event",
                $"event 16 party skip character={characterId} dungeon={character.dungeon.activeDungeonId} region={region} companions={companions}/{cfg.MinCompanions}");
            return true;
        }

        if (!services.Characters.BumpEventPartyClearProgress(characterId, cfg.Stamp, cfg.TargetClears, out int clears, out bool claimReady))
        {
            DnfLog.Warn("event", $"event 16 progress bump failed character={characterId} stamp={cfg.Stamp}");
            return true;
        }

        if (cfg.GoldPerClear > 0)
        {
            if (!services.Characters.AddGold(characterId, cfg.GoldPerClear, out uint goldBalance, true))
            {
                DnfLog.Warn("event", $"event 16 gold reward failed character={characterId} amount={cfg.GoldPerClear}");
            }
            else if (!syncTradeInventory(Array.Empty<CharacterItem>(), goldBalance))
            {
                return false;
            }
        }

        if (cfg.CeraPerClear > 0)
        {
            if (!services.Characters.AddCera(accountId, cfg.CeraPerClear, out uint ceraBalance))
            {
                DnfLog.Warn("event", $"event 16 cera reward failed account={accountId} amount={cfg.CeraPerClear}");
            }
            else if (!sendCeraBalanceNotice(ceraBalance))
            {
                return false;
            }
        }

        bool mailedNow = false;
        if (claimReady && cfg.HasOneTimeReward)
        {
            ItemDefinition rule = services.ResolveItemDefinition(cfg.RewardItemId);
            if (rule.Valid && (rule.Space == 0 || rule.Space == 1 || rule.Space == 7))
            {
                uint finalCount = rule.Stackable ? (uint)cfg.RewardItemCount : 1u;
                if (rule.Stackable && rule.StackLimit > 0 && finalCount > rule.StackLimit)
                    finalCount = rule.StackLimit;
                ItemCommerce commerce = services.ResolveItemCommerce(cfg.RewardItemId);
                var mail = new MailAttachment
                {
                    Sender = "活动奖励",
                    Subject = "一个人怕孤单活动奖励",
                    Body = $"恭喜您与好友/公会成员累计组队通关 {clears} 次，这是您的组队通关奖励，请查收！",
                    Item = new CharacterItem
                    {
                        ItemKey = cfg.RewardItemId,
                        ItemCount = finalCount,
                        SlotIndex = ushort.MaxValue,
                        Space = rule.Space,
                        Durability = commerce.Valid ? commerce.Durability : 0u,
                    },
                };
                string key = $"ev16party:{characterId}:{cfg.Stamp}";
                if (services.Characters.CreateSystemMail(characterId, key, mail))
                {
                    services.Characters.MarkEventPartyClearClaimed(characterId, cfg.Stamp, clears);
                    mailedNow = true;
                    DnfLog.Info("event",
                        $"event 16 target reward mailed character={characterId} item={cfg.RewardItemId} count={finalCount} clears={clears} stamp={cfg.Stamp}");
                }
                else
                {
                    DnfLog.Warn("event", $"event 16 target reward mail failed character={characterId} item={cfg.RewardItemId} clears={clears}");
                }
            }
            else
            {
                DnfLog.Warn("event",
                    $"event 16 target reward item invalid character={characterId} item={cfg.RewardItemId} valid={(rule.Valid ? 1u : 0u)} space={rule.Space}");
            }
        }

        var parts = new List<string>();
        if (cfg.GoldPerClear > 0) parts.Add($"{cfg.GoldPerClear} 金币");
        if (cfg.CeraPerClear > 0) parts.Add($"{cfg.CeraPerClear} 点券");
        string notice = $"【一个人怕孤单】与好友/公会成员组队通关（{region}），累计 {clears}/{cfg.TargetClears} 次";
        if (parts.Count > 0)
            notice += $"，本次奖励 {string.Join(" + ", parts)}";
        if (mailedNow)
            notice += "；目标达成，奖励物品已通过邮件发放";
        notice += "。";
        sendChat(0, notice);

        DnfLog.Info("event",
            $"event 16 counted character={characterId} dungeon={character.dungeon.activeDungeonId} region={region} " +
            $"companions={companions} clears={clears}/{cfg.TargetClears} gold={cfg.GoldPerClear} cera={cfg.CeraPerClear} mailed={(mailedNow ? 1u : 0u)} stamp={cfg.Stamp}");
        return true;
    }
}