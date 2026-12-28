namespace Citris60.Server;

/// <summary>
/// 装备凯丽强化、克伦特增幅与异界气息净化/扭转赋予异次元属性处理器
/// （1:1 对应 C++ handlers/upgrade.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_UPGRADE_ITEM(WireFrame frame)
    {
        var codec = new WireCodec(services.Config.Mode);

        bool Send(byte type, ushort id, byte[] body)
        {
            var packet = new WireFrame
            {
                Type = type,
                ProtocolId = id,
                Body = body,
            };
            byte[] bytes = codec.EncodeServer(packet);
            return TcpServer.SendAll(client, bytes);
        }

        DispatchResult Fail(byte error)
        {
            DnfLog.Info("server", $"Citris upgrade fail code={error} len={frame.Body.Length} plain={Convert.ToHexString(frame.Body)}");
            return Send(1, (ushort)ClientCommand.UPGRADE_ITEM, [0, error])
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        byte[] raw = frame.Body;
        if ((raw.Length != 9 && raw.Length != 16) || !ItemScriptSectionHelpers.AllZero(raw.AsSpan(9)))
            return Fail(17);

        if (!character.selectedCharacterValid ||
            character.characterLease is not { IsActive: true } lease ||
            lease.CharacterId != character.selectedCharacter.CharacterId ||
            !character.areaInitialized ||
            character.dungeon.activeDungeonId != 0 ||
            services.Pvf is null)
        {
            return Fail(19);
        }

        byte mode = raw[0];
        if (mode > 1)
            return Fail(19);

        ushort slot = BinaryHelpers.RdU16(raw.AsSpan(1, 2));
        uint itemKey = BinaryHelpers.RdU32(raw.AsSpan(3, 4));
        ushort materialSlot = BinaryHelpers.RdU16(raw.AsSpan(7, 2));

        // A66 在强化参数校验前先检查装备锁。Citris reply 83 将 199 映射至原生锁定提示（含待解锁倒计时中）。
        var locks = new List<ItemLockState>();
        if (!services.Characters.ListItemLocks(character.selectedCharacter.CharacterId, locks))
            return Fail(17);

        for (int i = 0; i < locks.Count; i++)
        {
            if (locks[i].Space == 0 && locks[i].Slot == slot && locks[i].State != 0)
                return Fail(199);
        }

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? Find(ushort index)
        {
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Space == 0 && items[i].SlotIndex == index)
                    return items[i];
            }
            return null;
        }

        CharacterItem? item = Find(slot);
        CharacterItem? material = Find(materialSlot);
        if (item is null || item.ItemKey != itemKey || item.ItemCount != 1 || slot == materialSlot)
            return Fail(4);
        // s238：免金币免材料（仅普通强化 mode=0）—— 活动 60「装备强化乐翻天」开启时以活动复选框为准（管家已锁定），否则看管家模块4
        bool enhanceFreeEventActive = mode == 0 && services.IsEventActive(EventEnhanceRateRules.EventId);
        bool enhanceFree = false;
        if (mode == 0)
        {
            if (enhanceFreeEventActive)
            {
                if (services.ActiveEventEffects(out EventEffects freeEv))
                    enhanceFree = freeEv.EnhanceFreeCost;
            }
            else
            {
#if !VANILLA
                enhanceFree = services.Qol.PeakEnhanceFree(character.selectedCharacter.CharacterId);
#endif
            }
        }
        if (material is null && !enhanceFree)
            return Fail(22);

        byte ticketLevel = material is not null ? UpgradeTicketRules.UpgradeTicketLevel(material.ItemKey) : (byte)0;
        if (ticketLevel != 0 && mode != 0)
            return Fail(23);

        ItemDefinition definition = services.ResolveItemDefinition(itemKey);
        if (!definition.Valid ||
            definition.Stackable ||
            definition.Space != 0 ||
            !PvfScriptHelpers.FitsMainBagSlot(definition, slot) ||
            !services.EquipmentList.TryGetValue(itemKey, out string? filePath))
        {
            return Fail(4);
        }

        string text = services.Pvf.ReadText("equipment/" + filePath);
        EquipmentRule equipment = EquipmentRules.ReadEquipmentRule(text);
        ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(text);
        if (!equipment.Valid ||
            !policy.Valid ||
            equipment.Slot == 10 ||
            equipment.Slot < 9 ||
            equipment.Slot > 18 ||
            (mode == 0 && item.EnhanceType != 0) ||
            (mode == 1 && (item.EnhanceType < 1 || item.EnhanceType > 4)))
        {
            return Fail(23);
        }

        List<string> unavailable = ItemScriptSectionHelpers.QuestValues(
            ItemScriptSectionHelpers.ReadQuestFields(text),
            "[impossible contents]");
        for (int i = 0; i < unavailable.Count; i++)
        {
            string token = unavailable[i];
            if (token is "`upgrade`" or "`[upgrade]`" ||
                (mode == 1 && token is "`amplify`" or "`[amplify]`"))
            {
                return Fail(19);
            }
        }

        UpgradeRules rules = UpgradeRuleParser.ReadUpgradeRules(
            services.Pvf.ReadText(mode != 0 ? "etc/amplifyupgrade.etc" : "etc/upgrade.etc"));
        byte before = (byte)(item.ItemAttr & 31);
        if (before >= 31 ||
            !rules.Quote(policy.Grade, policy.Rarity, equipment.Slot, before, out uint cost, out UpgradeStep step) ||
            (rules.MaximumLevel[policy.Rarity] >= 0 && before >= rules.MaximumLevel[policy.Rarity]))
        {
            return Fail(13);
        }

        if (ticketLevel != 0 && material is not null)
        {
            // A66 ProcUpgrade 在通用校验前以强化券覆盖材料与费用；固定等级强化券直接替换原等级（即使原等级更高）。
            step.Material = material.ItemKey;
            step.MaterialCount = 1;
            cost = 0;
            if (item.Durability != policy.Durability)
                return Fail(7);
        }

        long nowSec = UnixNow();
        bool guaranteed = false;
        byte effect = (byte)(mode + 1);
        if (ticketLevel == 0 &&
            !services.Characters.GmEffectPending(accountId, character.selectedCharacter.CharacterId, effect, out guaranteed))
        {
            return DispatchResult.Disconnect;
        }
        // s238：免金币免材料仅对「普通强化 + 非强化券 + 非 GM 一次性必成」生效：cost 归零、不校验/不扣材料（材料槽可空）
        bool freeApply = enhanceFree && mode == 0 && ticketLevel == 0 && !guaranteed;
        if (freeApply)
            cost = 0;

        uint primaryTake = 0;
        var materialAndEquipInputs = new List<CharacterItem> { item };
        var materialAndEquipCounts = new List<uint> { 1u };
        var extraMaterialSlots = new List<CharacterItem>();
        if (!freeApply)
        {
            if (material is null)
                return Fail(22);
            ItemDefinition materialDefinition = services.ResolveItemDefinition(material.ItemKey);
            if (material.ItemKey != step.Material ||
                material.ItemCount == 0 ||
                (material.ExpiresAt != 0 && material.ExpiresAt <= nowSec) ||
                !materialDefinition.Valid ||
                !materialDefinition.Stackable ||
                !PvfScriptHelpers.FitsMainBagSlot(materialDefinition, materialSlot))
            {
                return Fail(22);
            }

            primaryTake = Math.Min(material.ItemCount, step.MaterialCount);
            materialAndEquipInputs = new List<CharacterItem> { item, material };
            materialAndEquipCounts = new List<uint> { 1u, primaryTake };

            if (ticketLevel == 0 && primaryTake < step.MaterialCount)
            {
                uint remaining = step.MaterialCount - primaryTake;
                var backupCandidates = new List<CharacterItem>();
                for (int i = 0; i < items.Count; i++)
                {
                    CharacterItem candidate = items[i];
                    if (candidate.Space != 0 ||
                        candidate.SlotIndex == slot ||
                        candidate.SlotIndex == materialSlot ||
                        candidate.ItemKey != step.Material ||
                        candidate.ItemCount == 0 ||
                        (candidate.ExpiresAt != 0 && candidate.ExpiresAt <= nowSec) ||
                        !PvfScriptHelpers.FitsMainBagSlot(materialDefinition, candidate.SlotIndex))
                    {
                        continue;
                    }

                    bool candidateLocked = false;
                    for (int j = 0; j < locks.Count; j++)
                    {
                        if (locks[j].Space == 0 && locks[j].Slot == candidate.SlotIndex && locks[j].State != 0)
                        {
                            candidateLocked = true;
                            break;
                        }
                    }
                    if (!candidateLocked)
                        backupCandidates.Add(candidate);
                }

                backupCandidates.Sort((a, b) => a.SlotIndex.CompareTo(b.SlotIndex));
                for (int i = 0; i < backupCandidates.Count && remaining > 0; i++)
                {
                    CharacterItem candidate = backupCandidates[i];
                    uint take = Math.Min(remaining, candidate.ItemCount);
                    materialAndEquipInputs.Add(candidate);
                    materialAndEquipCounts.Add(take);
                    extraMaterialSlots.Add(candidate);
                    remaining -= take;
                }

                if (remaining != 0)
                    return Fail(22);
            }
        }

        uint effectiveFailureProbability = step.FailureProbability;
        if (mode == 0 && ticketLevel == 0 && !guaranteed)
        {
            var activeEffects = new List<(uint ItemId, uint Remaining)>();
            if (services.Characters.LoadTimedItems(character.selectedCharacter.CharacterId, 1, UnixNow(), activeEffects))
            {
                for (int i = 0; i < activeEffects.Count; i++)
                {
                    if (activeEffects[i].ItemId == 2600025)
                    {
                        // 强化秘药（2600025）生效：降低强化失败率（十万分比量纲）
                        effectiveFailureProbability = (uint)Math.Max(0.0, step.FailureProbability * 0.95 - 5000.0);
                        break;
                    }
                }
            }
        }

        // s158：成功之幸运光环（7453，type 3，[int data] 3 10500 3600）：频道光环把强化成功率 ×1.05（10500/10000）
        if (mode == 0 && ticketLevel == 0 && !guaranteed &&
            services.TryGetChannelAura(channelId, 3, out ChannelAuraEntry successAura) && successAura.Value > 10000)
        {
            double boostedSuccess = Math.Clamp((100000.0 - effectiveFailureProbability) * successAura.Value / 10000.0, 0.0, 100000.0);
            effectiveFailureProbability = (uint)Math.Round(100000.0 - boostedSuccess);
        }

        bool forcedFail = false;
        if (mode == 0 && ticketLevel == 0 && !guaranteed && character.gmUpgradeForceFail)
        {
            forcedFail = true;
            character.gmUpgradeForceFail = false;
        }

        // 2026-12-22 s171 巅峰模式 · 模块4 强化必成：长期生效（勾选保存 → 之后每次装备强化 mode=0 且非必成券都 100% 成功；
        // 不再一次性消耗，直到内辅取消勾选并保存才关闭）
        // 2026-12-24 s226：peakPct = -1 关闭（不干预，走原概率）；0..100 = 字面成功率（0 = 0% 必定失败；100 = 必定成功）
        // 2026-12-24 s234：活动 60「装备强化乐翻天」开启期间管家模块4 锁定 —— 不采用管家百分比（强制 -1），全服只按活动 60 生效
        // （活动开启时管家修改本就无法保存）；活动 60 关闭后管家模块4 才重新可用。仅普通强化（mode=0 且非必成券，GM 必成 guaranteed 不受影响）
        bool enhanceEventActive = mode == 0 && ticketLevel == 0 && !guaranteed &&
                                  services.IsEventActive(EventEnhanceRateRules.EventId);
#if VANILLA
        int peakPct = -1;
#else
        int peakPct = mode == 0 && ticketLevel == 0 && !enhanceEventActive
                        ? services.Qol.PeakEnhancePercent(character.selectedCharacter.CharacterId)
                        : -1;
#endif

        // 2026-12-24 s229 活动 60「装备强化乐翻天」：全服装备强化成功率（0..100 字面成功率：0 = 必定失败，100 = 必定成功；-1 = 系统强化率不干预）
        int eventPct = -1;
        if (enhanceEventActive &&
            services.ActiveEventEffects(out EventEffects enhanceEvents) &&
            enhanceEvents.EnhanceSuccessPercent >= 0)
        {
            eventPct = enhanceEvents.EnhanceSuccessPercent;
        }

        int ratePct = peakPct >= 0 ? peakPct : eventPct;
        bool success;
        if (ratePct >= 0)
            success = ratePct >= 100 || Random.Shared.Next(100) < ratePct;
        else
            success = !forcedFail &&
                      (ticketLevel != 0 ||
                       guaranteed ||
                       (uint)Random.Shared.Next(100000) >= effectiveFailureProbability);

        byte result = success ? (byte)0 : rules.FailureResult(policy.Rarity, before, step);
        CharacterItem? protectionTicket = null;
        if (result == 3)
        {
            // 装备强化保护券（#8050）与装备增幅保护券（#10014791）：
            // 仅在失败且即将碎裂（result == 3）时自动检索并消耗主背包消耗品栏中首格未锁定对应保护券。
            uint protectionKey = UpgradeTicketRules.ProtectionTicketItemId(mode);
            ItemDefinition protectionDef = protectionKey != 0
                ? services.ResolveItemDefinition(protectionKey)
                : default;

            if (protectionKey != 0 && protectionDef.Valid && protectionDef.Stackable && protectionDef.Space == 0)
            {
                long now = UnixNow();
                for (int i = 0; i < items.Count; i++)
                {
                    CharacterItem candidate = items[i];
                    if (candidate.Space != 0 ||
                        candidate.ItemKey != protectionKey ||
                        candidate.ItemCount == 0 ||
                        candidate.SlotIndex == slot ||
                        candidate.SlotIndex == materialSlot ||
                        (candidate.ExpiresAt != 0 && candidate.ExpiresAt <= now) ||
                        !PvfScriptHelpers.FitsMainBagSlot(protectionDef, candidate.SlotIndex))
                    {
                        continue;
                    }

                    bool candidateLocked = false;
                    for (int j = 0; j < locks.Count; j++)
                    {
                        if (locks[j].Space == 0 && locks[j].Slot == candidate.SlotIndex && locks[j].State != 0)
                        {
                            candidateLocked = true;
                            break;
                        }
                    }
                    if (candidateLocked)
                        continue;

                    if (protectionTicket is null || candidate.SlotIndex < protectionTicket.SlotIndex)
                        protectionTicket = candidate;
                }
            }

            if (protectionTicket is not null)
            {
                // 保护券生效：保留原装备不碎裂，以原生 result=2 + after=0 归零处理（增幅红字异次元属性保留）。
                result = 2;
            }
        }

        byte after = success
            ? (ticketLevel != 0 ? ticketLevel : (byte)(before + 1))
            : protectionTicket is not null
                ? (byte)0
                : result == 3
                    ? (byte)0
                    : result == 2
                        ? (byte)(step.Downgrade >= before ? 0u : before - step.Downgrade)
                        : before;

        var grants = new List<QuestItemGrant>();
        if (result != 3)
        {
            CharacterItem updatedEquip = item.Clone();
            updatedEquip.ItemAttr = (byte)((item.ItemAttr & 0xE0) | after);
            grants.Add(new QuestItemGrant
            {
                Item = updatedEquip,
                Begin = slot,
                End = slot,
                StackLimit = 1,
            });
        }
        else
        {
            var rewards = new List<(uint ItemId, uint Count)>();
            if (!PvfScriptHelpers.ReadSellRate(services.Pvf.ReadText("equipment/pricetable.tbl"), out uint sellRate) ||
                !ItemDisjointRules.RollDisjoint(
                    ItemDisjointRules.ReadDisjointRules(services.Pvf.ReadText("etc/disjoint.etc")),
                    policy,
                    sellRate,
                    Random.Shared,
                    rewards))
            {
                return Fail(19);
            }

            void AddBonus(UpgradeRules table)
            {
                uint bonusCount = table.DestructionBonus(policy.Grade, policy.Rarity, before);
                if (bonusCount != 0)
                    rewards.Add((table.BonusItem, bonusCount));
            }

            AddBonus(rules);
            if (mode != 0)
                AddBonus(UpgradeRuleParser.ReadUpgradeRules(services.Pvf.ReadText("etc/upgrade.etc")));

            for (int i = 0; i < rewards.Count; i++)
            {
                var reward = rewards[i];
                ItemDefinition target = services.ResolveItemDefinition(reward.ItemId);
                if (!target.Valid || !target.Stackable || target.Space != 0)
                    return Fail(19);

                grants.Add(new QuestItemGrant
                {
                    Item = new CharacterItem
                    {
                        ItemKey = reward.ItemId,
                        ItemCount = reward.Count,
                    },
                    Begin = target.Begin,
                    End = target.End,
                    Stackable = true,
                    StackLimit = target.StackLimit,
                });
            }
        }

        var owner = new AccountTrade
        {
            AccountId = accountId,
            RequireGm = guaranteed,
            ConsumeGmEffect = guaranteed ? effect : (byte)0,
        };
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        var expectedInputList = new List<CharacterItem>(materialAndEquipInputs);
        var expectedCountList = new List<uint>(materialAndEquipCounts);
        if (protectionTicket is not null)
        {
            expectedInputList.Add(protectionTicket);
            expectedCountList.Add(1u);
        }

        bool mailedDestroyRewards = false;
        StoreItemResult committed = services.Characters.TradeItems(
            character.selectedCharacter.CharacterId,
            expectedInputList,
            expectedCountList,
            [],
            cost,
            0,
            grants,
            delivered,
            consumed,
            out uint balance,
            owner);

        // 修复满材料栏强化碎装防白嫖漏洞：当判定为装备损毁（result == 3）且因材料栏满入库失败时，
        // 严禁回滚强化！强制扣除原装备、炉岩炭与金币，并将损毁结晶通过系统邮件寄送至邮箱。
        if (result == 3 && committed == StoreItemResult.Full)
        {
            delivered.Clear();
            consumed.Clear();
            committed = services.Characters.TradeItems(
                character.selectedCharacter.CharacterId,
                materialAndEquipInputs,
                materialAndEquipCounts,
                [],
                cost,
                0,
                [],
                delivered,
                consumed,
                out balance,
                owner);

            if (committed == StoreItemResult.Ok)
            {
                string batchId = Guid.NewGuid().ToString("N");
                for (int i = 0; i < grants.Count; i++)
                {
                    var mail = new MailAttachment
                    {
                        Item = grants[i].Item.Clone(),
                        Sender = "凯丽",
                        Subject = "强化损毁结晶",
                        Body = "由于物品栏空间不足，强化损毁产生的结晶已通过邮件发送。",
                    };
                    services.Characters.CreateSystemMail(
                        character.selectedCharacter.CharacterId,
                        $"upgrade-destroy:{batchId}:{i}",
                        mail);
                }
                mailedDestroyRewards = grants.Count > 0;
            }
        }

        if (committed != StoreItemResult.Ok)
        {
            return Fail(owner.FundsFailure == TradeFundsFailure.Gold
                ? (byte)10
                : committed == StoreItemResult.Full
                    ? (byte)7
                    : (byte)17);
        }

        // s171：模块5 强化必成改为长期生效，强化成功后不再消耗标记（只有内辅取消勾选并保存才清除）

        // A66 854779C / 8546824：成功播报新等级，失败在扣减惩罚前按原等级播报（Citris case 86/1 展示失败冲击等级时自动 +1）。
        byte noticeLevel = success ? after : before;
        if (character.actorConnection is not null &&
            rules.NoticeLevel >= 0 &&
            noticeLevel >= rules.NoticeLevel)
        {
            var body = new ByteBuffer(9);
            body.U8(1);
            body.U8(success ? (byte)1 : (byte)0);
            body.U16(character.selectedActorId);
            body.U32(itemKey);
            body.U8(noticeLevel);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 86,
                Body = body.Raw(),
            };
            services.Town.BroadcastOnline(notice, channelId);

            DnfLog.Info(
                "server",
                $"Citris upgrade notice channel={channelId} actor={character.selectedActorId} mode={mode} item={itemKey} level={noticeLevel} success={(success ? 1u : 0u)}");
        }

        var reply = new ByteBuffer(20 + delivered.Count * 10);
        reply.U8(1);
        reply.U8(mode);
        reply.U16(materialSlot);
        reply.U32(material is not null ? material.ItemCount - primaryTake : 0u);
        reply.U8(ticketLevel != 0 ? (byte)1 : (byte)0);
        reply.U8(before);
        reply.U8(result);
        reply.U8(after);
        reply.U16(slot);

        if (result == 3)
        {
            reply.U8((byte)delivered.Count);
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem row = delivered[i];
                reply.U16((ushort)row.SlotIndex);
                reply.U32(row.ItemKey);
                reply.U32(row.ItemCount);
            }
        }

        if (!Send(1, (ushort)ClientCommand.UPGRADE_ITEM, reply.Raw()))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Citris upgrade character={character.selectedCharacter.CharacterId} mode={mode} slot={slot} item={itemKey} before={before} after={after} result={result} cost={cost} gm={(guaranteed ? 1u : 0u)} free={(freeApply ? 1 : 0)} material={(material is not null ? material.ItemKey : 0u)} ticketLevel={ticketLevel} protection={(protectionTicket is not null ? protectionTicket.ItemKey : 0u)} peakpct={peakPct} evpct={eventPct}");

        // Reply 83 就地修改材料与装备，弹窗 91 仍持有该装备指针；不可重建装备/主材料槽对象，
        // 仅同步金币余额、跨格补扣的额外材料槽位以及被消耗的保护券消耗品槽位。
        var syncAffected = new List<CharacterItem>(extraMaterialSlots.Count + (protectionTicket is not null ? 1 : 0));
        syncAffected.AddRange(extraMaterialSlots);
        if (protectionTicket is not null)
            syncAffected.Add(protectionTicket);
        if (!syncTradeInventory(syncAffected, balance))
            return DispatchResult.Disconnect;

        if (protectionTicket is not null)
        {
            string protectNotice = mode == 0
                ? "装备强化保护券已生效，已消耗1张保护券保护装备不被销毁，强化等级归零。"
                : "装备增幅保护券已生效，已消耗1张保护券保护装备不被销毁，增幅等级归零。";
            if (!sendChat(0, protectNotice))
                return DispatchResult.Disconnect;
        }

        if (mailedDestroyRewards)
        {
            nextMailPoll = 0;
            if (!syncMail())
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_INVEST_ITEM_AMPLIFY_OPTION(WireFrame frame)
    {
        DispatchResult Send(byte[] body)
        {
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = body,
            };
            byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
            return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        DispatchResult Fail(byte error) => Send([0, error]);

        byte[] raw = frame.Body;
        // Citris sub_494700: mode, equipment slot/key, material slot/key（13 字节，或 AES 零填充 16 字节）。
        if ((raw.Length != 13 && raw.Length != 16) || !ItemScriptSectionHelpers.AllZero(raw.AsSpan(13)))
            return Fail(17);

        if (!character.selectedCharacterValid ||
            character.characterLease is not { IsActive: true } lease ||
            lease.CharacterId != character.selectedCharacter.CharacterId ||
            !character.areaInitialized ||
            character.dungeon.activeDungeonId != 0 ||
            services.Pvf is null)
        {
            return Fail(19);
        }

        byte mode = raw[0];
        if (mode > 1)
            return Fail(17);

        byte channelType = services.Channels.ChannelType(channelId);
        if ((channelType >= 4 && channelType <= 10) || channelType == 13)
            return Fail(19);

        ushort slot = BinaryHelpers.RdU16(raw.AsSpan(1, 2));
        uint key = BinaryHelpers.RdU32(raw.AsSpan(3, 4));
        ushort materialSlot = BinaryHelpers.RdU16(raw.AsSpan(7, 2));
        uint materialKey = BinaryHelpers.RdU32(raw.AsSpan(9, 4));

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? Find(ushort index, uint id)
        {
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem row = items[i];
                if (row.Space == 0 && row.SlotIndex == index && row.ItemKey == id)
                    return row;
            }
            return null;
        }

        CharacterItem? item = Find(slot, key);
        CharacterItem? material = Find(materialSlot, materialKey);
        if (item is null || item.ItemCount != 1 || slot == materialSlot)
            return Fail(17);

        var locks = new List<ItemLockState>();
        if (!services.Characters.ListItemLocks(character.selectedCharacter.CharacterId, locks))
            return Fail(17);

        for (int i = 0; i < locks.Count; i++)
        {
            if (locks[i].Space == 0 && locks[i].Slot == slot && locks[i].State != 0)
                return Fail(199);
        }

        ItemDefinition definition = services.ResolveItemDefinition(key);
        ItemDefinition materialDefinition = services.ResolveItemDefinition(materialKey);
        if (!definition.Valid ||
            definition.Stackable ||
            definition.Space != 0 ||
            !PvfScriptHelpers.FitsMainBagSlot(definition, slot) ||
            !services.EquipmentList.TryGetValue(key, out string? path) ||
            item.ExpiresAt != 0 ||
            item.CreatureUid != 0)
        {
            return Fail(8);
        }

        string text = services.Pvf.ReadText("equipment/" + path);
        EquipmentRule equipment = EquipmentRules.ReadEquipmentRule(text);
        ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(text);
        AmplifyRules rules = ItemAmplifyRules.ReadAmplifyRules(services.Pvf.ReadText("etc/amplifyitem.etc"));
        if (!rules.Valid)
            return Fail(17);

        if (!equipment.Valid ||
            !policy.Valid ||
            equipment.Slot < 9 ||
            equipment.Slot > 18 ||
            equipment.Slot == 10 ||
            policy.Rarity < 2 ||
            equipment.MinimumLevel < 55 ||
            item.Durability < policy.Durability ||
            policy.Grade < rules.GradeCorrection[policy.Rarity] ||
            policy.Grade - rules.GradeCorrection[policy.Rarity] < rules.MinimumGrade)
        {
            return Fail(8);
        }

        if (material is null ||
            !rules.Materials[mode].TryGetValue(materialKey, out AmplifyMaterial option) ||
            !materialDefinition.Valid ||
            !materialDefinition.Stackable ||
            materialDefinition.Space != 0 ||
            !PvfScriptHelpers.FitsMainBagSlot(materialDefinition, materialSlot) ||
            material.ItemCount < option.Count)
        {
            return Fail(22);
        }

        if (mode == 0 && item.EnhanceType != 0)
            return Fail(20);
        if (mode == 1 && (item.EnhanceType < 1 || item.EnhanceType > 4))
            return Fail(21);
        if ((item.ItemAttr & 31) != 0)
            return Fail(18);
        if (item.EnhanceType == option.Type)
            return Fail(23);

        if (!rules.BaseValue.TryGetValue(option.Type, out uint baseVal))
            return Fail(17);

        float value = baseVal * rules.RarityWeight[policy.Rarity];
        if (!float.IsFinite(value) || value > ushort.MaxValue)
            return Fail(17);

        CharacterItem updatedEquip = item.Clone();
        updatedEquip.EnhanceType = option.Type;
        updatedEquip.EnhanceValue = (ushort)value;

        var grant = new QuestItemGrant
        {
            Item = updatedEquip,
            Begin = slot,
            End = slot,
            StackLimit = 1,
        };

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        if (services.Characters.TradeItems(
                character.selectedCharacter.CharacterId,
                [item, material],
                [1u, option.Count],
                [],
                0,
                0,
                [grant],
                delivered,
                consumed,
                out _) != StoreItemResult.Ok)
        {
            return Fail(17);
        }

        var replyBuf = new ByteBuffer(13);
        replyBuf.U8(1);
        replyBuf.U8(mode);
        replyBuf.U16(materialSlot);
        replyBuf.U32(material.ItemCount - option.Count);
        replyBuf.U16(slot);
        replyBuf.U8((byte)grant.Item.EnhanceType);
        replyBuf.U16((ushort)grant.Item.EnhanceValue);

        DnfLog.Info(
            "server",
            $"Citris invest-amplify character={character.selectedCharacter.CharacterId} mode={mode} slot={slot} item={key} material={materialKey} type={grant.Item.EnhanceType} value={grant.Item.EnhanceValue}");

        // Reply 218 直接原地修改两个客户端对象，无需重建背包。
        return Send(replyBuf.Raw());
    }
}
