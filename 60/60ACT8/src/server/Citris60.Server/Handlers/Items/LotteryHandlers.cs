namespace Citris60.Server;

/// <summary>
/// 袖珍罐摇奖与封印之锁多倍魔盒抽奖处理器
/// （1:1 对应 C++ handlers/lottery.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>金币奖励弹窗展示物品（PVF stackable 7743「200万金币」，仅作客户端公告弹窗载体，不发放到背包）。</summary>
    private const uint GoldDisplayItemId = 7743;

    private static bool MakeLotteryGrant(
        GameServices services,
        LotteryChoice reward,
        out QuestItemGrant grant,
        out string equipmentType)
        => ItemRewardGrantRules.MakeItemRewardGrant(services, reward.Item, reward.Count, out grant, out equipmentType);

    private static bool MakeLotteryGrant(
        GameServices services,
        LotteryChoice reward,
        out QuestItemGrant grant)
        => ItemRewardGrantRules.MakeItemRewardGrant(services, reward.Item, reward.Count, out grant);

    internal DispatchResult Handle_LOTTERY(WireFrame frame)
    {
        byte[] raw = frame.Body;
        bool sized = (raw.Length == 2 || raw.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(raw.AsSpan(2));
        ushort slot = sized ? BinaryHelpers.RdU16(raw.AsSpan(0, 2)) : ushort.MaxValue;

        byte error = 17;
        bool opened = false;
        uint balance = 0;
        uint source = 0;
        bool sourceIsUpgrade = false;
        LotteryChoice reward = default;
        var pickedRewards = new List<LotteryChoice>();
        int appliedExtraRolls = 0;
        var trade = new AccountTrade { AccountId = accountId };
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        if (sized &&
            character.selectedCharacterValid &&
            services.Pvf is not null &&
            !character.dungeon.dungeonLoadingPending &&
            !character.dungeon.characterDead)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? item = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Space == 0 && items[i].SlotIndex == slot)
                {
                    item = items[i];
                    break;
                }
            }

            if (item is not null)
            {
                source = item.ItemKey;
                if (services.StackableList.TryGetValue(source, out string? path))
                {
                    LotteryRule rule = LotteryRules.ReadLotteryRule(services.Pvf.ReadText("stackable/" + path));
                    if (rule.Valid && character.selectedCharacter.Level < rule.MinimumLevel)
                    {
                        error = 14;
                    }
                    else if (rule.Valid && PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(source), slot))
                    {
                        sourceIsUpgrade = rule.Upgrade;
                        // s199：id=12「土罐改版」—— 开启名称命中 GM 关键词（dnf_event_pot_keywords，按名称子串匹配）的随机开启类消耗品
                        // （袖珍罐 / 魔盒 / 随机盒 … 一切有随机性开启的消耗品）时，额外多抽 BoxExtraRolls 次（只扣 1 个道具）：
                        // 第 1 份（主奖励）照旧直接进背包 + 弹窗；多抽出来的奖励（第 2 份起）全部由 GM 邮件发送。
                        int extraRolls = 0;
                        string sourceName = string.Empty;
                        if (services.ActiveEventEffects(out EventEffects potEvents) && potEvents.BoxExtraRolls > 0)
                        {
                            sourceName = ItemNameResolver.ResolveStackableName(services.Pvf, path, $"道具#{source}");
                            if (EventPotKeywordRules.Matches(potEvents.PotKeywords, potEvents.PotItems, source, sourceName))
                                extraRolls = potEvents.BoxExtraRolls;
                        }

                        int rollCount = 1 + extraRolls;
                        for (int r = 0; r < rollCount; r++)
                        {
                            // s206：宇宙之眼的庇佑袖珍罐（7751）走服务端 10^10 精确权重表
                            // （PVF [int data] 只能写 100000 整数权重，表示不了 0.000001% 档）
                            // s207：宇宙之眼的源助力袖珍罐（7750）改为随机抽取：288 件均等 1/288（QolCosmoBoxRules.Roll）
#if VANILLA
                            pickedRewards.Add(LotteryRules.SelectLotteryReward(rule, (uint)Random.Shared.Next(100001)));
#else
                            pickedRewards.Add(source == QolBlessPotRules.BoxId
                                ? QolBlessPotRules.Roll()
                                : source == QolCosmoBoxRules.BoxId
                                    ? QolCosmoBoxRules.Roll()
                                    : LotteryRules.SelectLotteryReward(rule, (uint)Random.Shared.Next(100001)));
#endif
                        }

                        var grants = new List<QuestItemGrant>();
                        var extraMails = new List<EventExtraRewardMail>(); // s199：多抽出来的额外奖励（改由 GM 邮件发送）
                        bool valid = true;
                        ulong goldTotal = 0;
                        List<LotteryUpgradeBand>? upgradeBands = null;
                        for (int r = 0; r < pickedRewards.Count; r++)
                        {
                            LotteryChoice pick = pickedRewards[r];
                            if (pick.Count == 0)
                            {
                                valid = false;
                                break;
                            }

                            SpecialRewardResult special = pick.Item != 0
                                ? SpecialRewardGrantRules.AppendSpecialReward(services, pick.Item, pick.Count, 0, trade)
                                : SpecialRewardResult.Item;
                            if (special == SpecialRewardResult.Invalid)
                            {
                                valid = false;
                                break;
                            }

                            if (pick.Item == 0)
                            {
                                // s199：主奖励金币照旧直接入账；多抽出来的金币奖励改由 GM 邮件附件发放
                                if (r == 0) goldTotal += pick.Count;
                                else extraMails.Add(new EventExtraRewardMail { Gold = pick.Count });
                                continue;
                            }

                            if (special != SpecialRewardResult.Item)
                                continue; // 特殊奖励（Applied）：走 trade.RewardPremiums，不发明细 grant

                            if (!MakeLotteryGrant(services, pick, out QuestItemGrant grant, out string equipmentType))
                            {
                                valid = false;
                                break;
                            }

                            // s174：随机强化只给可强化的主装备（武器/防具/首饰）；称号、宠物、装扮不写 ItemAttr。
                            if (rule.Upgrade && !grant.Stackable && LotteryRules.CanRollLegacyUpgrade(equipmentType))
                            {
                                upgradeBands ??= LotteryRules.ReadLotteryUpgradeBands(
                                    services.Pvf.ReadText("etc/serverparameter.etc"));
                                if (upgradeBands.Count == 0)
                                {
                                    valid = false;
                                    break;
                                }

                                uint roll = (uint)Random.Shared.Next(10000);
                                for (int i = 0; i < upgradeBands.Count; i++)
                                {
                                    LotteryUpgradeBand band = upgradeBands[i];
                                    if (roll < band.Weight)
                                    {
                                        grant.Item.ItemAttr = (byte)Random.Shared.Next((int)band.Minimum, (int)band.Maximum + 1);
                                        break;
                                    }
                                    roll -= band.Weight;
                                }
                            }

                            // s199：第 1 份（主奖励）进背包 + 弹窗；第 2 份起（多抽）不直接进背包，改由 GM 邮件发送。
                            if (r == 0) grants.Add(grant);
                            else extraMails.Add(new EventExtraRewardMail { Item = grant.Item });
                        }

                        if (goldTotal > int.MaxValue)
                            valid = false;

                        // 弹窗主奖励：第 1 次（主奖励）抽到的结果（主奖励是金币时 reward.Item == 0 → 走 7743 金币展示弹窗）。
                        reward = pickedRewards.Count > 0 ? pickedRewards[0] : default;

                        if (valid)
                        {
                            StoreItemResult result = services.Characters.TradeItems(
                                character.selectedCharacter.CharacterId,
                                [item],
                                [1u],
                                [],
                                0,
                                (uint)goldTotal,
                                grants,
                                delivered,
                                consumed,
                                out balance,
                                trade);

                            opened = result == StoreItemResult.Ok;
                            error = result == StoreItemResult.Full ? (byte)4 : (byte)17;
                        }

                        if (opened && extraRolls > 0)
                        {
                            appliedExtraRolls = extraRolls;
                            int mailed = 0, mailFails = 0;
                            if (extraMails.Count > 0)
                                SendEventExtraRewardMails(character.selectedCharacter.CharacterId, sourceName, extraRolls, extraMails, out mailed, out mailFails);
                            DnfLog.Info(
                                "event",
                                $"pot extra roll event applied character={character.selectedCharacter.CharacterId} extraRolls={extraRolls} source={source} name={sourceName} rolls={rollCount} delivered={delivered.Count} gold={goldTotal} extraRewards={extraMails.Count} mailed={mailed} mailFails={mailFails}");
                        }
                    }
                }
            }
        }

        var body = new ByteBuffer(20);
        body.U8(opened ? (byte)1 : (byte)0);
        if (!opened)
        {
            body.U8(error);
        }
        else
        {
            character.selectedCharacter.Gold = balance;
            // 金币罐中奖结果项写入本次抽中的金币增量而非角色总金币余额（总余额由后续 syncTradeInventory 同步 slot=0）
            var result = new CharacterItem
            {
                ItemKey = 0,
                ItemCount = reward.Count,
            };

            if (reward.Item != 0 && delivered.Count == 0)
            {
                result.SlotIndex = ushort.MaxValue;
                result.ItemKey = reward.Item;
                result.ItemCount = reward.Count;
            }

            if (delivered.Count > 0)
            {
                // s197：多抽时优先在弹窗里展示主奖励（reward）对应的那一格；找不到再退回第一格。
                CharacterItem shown = delivered[0];
                for (int d = 0; d < delivered.Count; d++)
                {
                    if (delivered[d].ItemKey == reward.Item)
                    {
                        shown = delivered[d];
                        break;
                    }
                }

                CharacterItem firstDelivered = shown;
                List<CharacterItem> current = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                CharacterItem? row = null;
                for (int i = 0; i < current.Count; i++)
                {
                    if (current[i].Space == firstDelivered.Space && current[i].SlotIndex == firstDelivered.SlotIndex)
                    {
                        row = current[i];
                        break;
                    }
                }

                if (row is null)
                    return DispatchResult.Disconnect;

                result = row;
            }

            // 金币奖励（s141）：原本回包 ItemKey=0，客户端构造不出物品 → 「从袖珍罐中获得此物品」公告弹窗不出现。
            // 改用 PVF 展示物品 7743「200万金币」（只用来让客户端弹窗显示金币图标+名称，不入背包）；
            // 金币本身照旧通过 TradeItems / syncTradeInventory 入账。
            if (reward.Item == 0 && delivered.Count == 0)
            {
                result.SlotIndex = ushort.MaxValue;
                result.ItemKey = GoldDisplayItemId;
                result.ItemCount = 1;
            }

            body.U16(slot);
            body.U16((ushort)result.SlotIndex);
            body.U32(result.ItemKey);
            body.U32(result.ItemCount);
            body.U16((ushort)result.Durability);
            body.U8(result.ItemAttr);
            body.U8((byte)result.EnhanceType);
            body.U16((ushort)result.EnhanceValue);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.LOTTERY,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (opened && trade.RewardPremiums.Count > 0 && !syncPremiums(true))
            return DispatchResult.Disconnect;

        if (opened && trade.CargoCapacity != 0)
        {
            var capBody = new ByteBuffer(4);
            capBody.U16(7);
            capBody.U16(trade.CargoCapacity);
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.PREMIUM,
                Body = capBody.Raw(),
            };
            byte[] packet = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, packet))
                return DispatchResult.Disconnect;

            character.syncedCargoCapacity = trade.CargoCapacity;
        }

        if (opened)
            character.selectedCharacter.RevivalCoins = trade.RevivalBalance;

        if (opened)
        {
            var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
            affected.AddRange(consumed);
            affected.AddRange(delivered);
            affected.RemoveAll(row => row.SlotIndex == ushort.MaxValue);

            if (!syncTradeInventory(affected, balance))
                return DispatchResult.Disconnect;

            if (trade.RevivalCredit != 0)
            {
                var coin = new CharacterItem
                {
                    SlotIndex = 1,
                    ItemKey = 1,
                    ItemCount = trade.RevivalBalance,
                };
                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, [coin]),
                };
                byte[] packet = codec.EncodeServer(notice);
                if (!TcpServer.SendAll(client, packet))
                    return DispatchResult.Disconnect;
            }
        }

        if (opened &&
            source != 0 &&
            delivered.Count > 0 &&
            sourceIsUpgrade &&
            character.actorConnection is not null &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null)
        {
            // s197：多抽时逐份奖励检查是否值得公告；s199：多抽出的奖励改走 GM 邮件（不在 delivered 里），公告只看第 1 份主奖励。
            int announceRolls = appliedExtraRolls > 0 ? 1 : pickedRewards.Count;
            string legacyParameters = services.Pvf.ReadText("etc/serverparameter.etc");
            for (int r = 0; r < announceRolls; r++)
            {
                LotteryChoice announceReward = pickedRewards[r];
                if (announceReward.Item == 0)
                    continue;

                CharacterItem? granted = null;
                for (int d = 0; d < delivered.Count; d++)
                {
                    if (delivered[d].ItemKey == announceReward.Item)
                    {
                        granted = delivered[d];
                        break;
                    }
                }
                if (granted is null)
                    continue;

                string rewardScript = services.EquipmentList.TryGetValue(announceReward.Item, out string? eqPath)
                    ? services.Pvf.ReadText("equipment/" + eqPath)
                    : services.StackableList.TryGetValue(announceReward.Item, out string? stPath)
                        ? services.Pvf.ReadText("stackable/" + stPath)
                        : string.Empty;

                if (LotteryRules.ShouldAnnounceLegacy(legacyParameters, rewardScript, granted.ItemAttr))
                {
                    var notice = new ByteBuffer(9);
                    notice.U8(2);
                    notice.U8(1);
                    notice.U16(character.selectedActorId);
                    notice.U32(announceReward.Item);
                    notice.U8(granted.ItemAttr);

                    var announcement = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 86,
                        Body = notice.Raw(),
                    };
                    services.Town.BroadcastOnline(announcement, channelId);

                    DnfLog.Info(
                        "server",
                        $"Citris lottery notice channel={channelId} actor={character.selectedActorId} item={announceReward.Item} upgrade={granted.ItemAttr}");
                }
            }
        }

        string pickedText = string.Empty;
        if (appliedExtraRolls > 0)
        {
            var parts = new List<string>(pickedRewards.Count);
            for (int r = 0; r < pickedRewards.Count; r++)
                parts.Add($"{pickedRewards[r].Item}x{pickedRewards[r].Count}");
            pickedText = $" extraRolls={appliedExtraRolls} rolls={pickedRewards.Count} rewards=[{string.Join(",", parts)}] extraViaMail={pickedRewards.Count - 1}";
        }

        DnfLog.Info(
            "server",
            $"Citris lottery slot={slot} source={source} reward={reward.Item} count={reward.Count} committed={(opened ? 1u : 0u)} error={(opened ? (byte)0 : error)}" +
            (opened && reward.Item == 0 ? $" display={GoldDisplayItemId}" : string.Empty) + (opened ? pickedText : string.Empty));

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_MULTI_BOX_LOTTERY(WireFrame frame) =>
        Handle_MULTI_BOX_LOTTERY(frame, (ushort)ClientCommand.MULTI_BOX_LOTTERY);

    /// <param name="replyProtocolId">回包协议号：221 原路(MULTI_BOX_LOTTERY)；60ACT8 的「魔锤开盒确认」发的是 223（见 IsAct8BoxOpen223），回包按 223 原样回。</param>
    internal DispatchResult Handle_MULTI_BOX_LOTTERY(WireFrame frame, ushort replyProtocolId)
    {
        byte[] raw = frame.Body;
        // ACT8 客户端：16 字节定长包 = u16 boxSlot + u16 keySlot + 12 字节零（无 kind 字节；
        // 对官方 CUser::multibox_lottery_item(int boxSlot, int keySlot) 与客户端 op221 handler 的读取顺序）。
        // 旧 A66 布局（5 字节）：u8 kind + u16 boxSlot + u16 keySlot，仅作兼容回退。
        bool act8Layout = raw.Length == 16 && ItemScriptSectionHelpers.AllZero(raw.AsSpan(4));
        bool a66Layout = !act8Layout && raw.Length == 5;
        bool sized = act8Layout || a66Layout;
        byte kind = a66Layout ? raw[0] : byte.MaxValue;
        ushort boxSlot = sized ? BinaryHelpers.RdU16(raw.AsSpan(act8Layout ? 0 : 1, 2)) : ushort.MaxValue;
        ushort keySlot = sized ? BinaryHelpers.RdU16(raw.AsSpan(act8Layout ? 2 : 3, 2)) : ushort.MaxValue;
        MultiLotteryCategory category = a66Layout ? LotteryRules.GetMultiLotteryCategory(kind) : default;
        const uint a66CompatibilityDenominator = 1_000_000u;

        bool opened = false;
        byte error = 17;
        uint balance = 0;
        uint source = 0;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        var rewards = new List<LotteryChoice>();
        int boxAppliedExtraRolls = 0;     // s199：本次开盒命中的活动 12 额外多抽次数（0 = 未命中）
        int boxExtraMailCount = 0;        // s199：多抽出来改走 GM 邮件的奖励份数
        int boxExtraMailFails = 0;        // s199：GM 邮件写入失败份数
        string boxSourceName = string.Empty;
        var trade = new AccountTrade { AccountId = accountId };
        var premiumResults = new List<CharacterItem>();

        if (sized &&
            (act8Layout || (category.Type is not null && category.Section is not null)) &&
            boxSlot != keySlot &&
            character.selectedCharacterValid &&
            services.Pvf is not null &&
            !character.dungeon.dungeonLoadingPending &&
            !character.dungeon.characterDead)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? box = null;
            CharacterItem? key = null;
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem row = items[i];
                if (box is null && row.Space == 0 && row.SlotIndex == boxSlot)
                    box = row;
                if (key is null && row.Space == 0 && row.SlotIndex == keySlot)
                    key = row;
            }

            if (box is not null && key is not null)
            {
                source = box.ItemKey;
                if (services.StackableList.TryGetValue(source, out string? path))
                {
                    string script = services.Pvf.ReadText("stackable/" + path);
                    var tags = ItemScriptSectionHelpers.ReadDropSections(script);
                    if (act8Layout)
                    {
                        string? boxType = tags.TryGetValue("[stackable type]", out List<string>? boxTypes) && boxTypes.Count > 0
                            ? boxTypes[0]
                            : null;
                        category = LotteryRules.GetMultiLotteryCategoryByType(boxType);
                    }

                    MultiLotteryRule rule = LotteryRules.ReadMultiLotteryRule(script, category.Section ?? string.Empty);

                    bool valid = rule.Valid &&
                                 rule.Costs.Count == 2 &&
                                 tags.TryGetValue("[stackable type]", out List<string>? stType) &&
                                 stType.Count > 0 &&
                                 stType[0] == category.Type &&
                                 PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(source), boxSlot) &&
                                 PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(key.ItemKey), keySlot);

                    uint minimumLevel = 1;
                    uint boxCost = 0;
                    uint keyCost = 0;

                    if (tags.TryGetValue("[minimum level]", out List<string>? levelTokens))
                    {
                        valid = valid &&
                                levelTokens.Count == 1 &&
                                PvfScriptHelpers.CommerceNumber(levelTokens[0], out minimumLevel);
                    }

                    if (character.selectedCharacter.Level < minimumLevel)
                        valid = false;

                    for (int i = 0; i < rule.Costs.Count; i++)
                    {
                        var cost = rule.Costs[i];
                        if (cost.Item == source)
                            boxCost = cost.Count;
                        else if (cost.Item == key.ItemKey)
                            keyCost = cost.Count;
                        else
                            valid = false;
                    }

                    valid = valid &&
                            boxCost != 0 &&
                            keyCost != 0 &&
                            box.ItemCount >= boxCost &&
                            key.ItemCount >= keyCost;

                    for (int g = 0; g < rule.Groups.Count; g++)
                    {
                        LotteryRule group = rule.Groups[g];
                        valid = MakeLotteryGrant(services, group.Default, out _) && valid;
                        ulong weight = 0;
                        for (int c = 0; c < group.Choices.Count; c++)
                        {
                            LotteryChoice choice = group.Choices[c];
                            valid = MakeLotteryGrant(services, choice, out _) && valid;
                            weight += choice.Weight;
                        }
                        valid = valid && weight <= a66CompatibilityDenominator;
                    }

                    if (valid)
                    {
                        // s199：id=12「土罐改版」—— 开启名称命中 GM 关键词（dnf_event_pot_keywords，按名称子串匹配）的魔盒 / 随机盒
                        // 等随机开启类消耗品时：每组第 1 份（主奖励）照旧直接进背包；每组额外多抽 BoxExtraRolls 次，
                        // 多抽出来的奖励全部由 GM 邮件发送（只扣 1 个盒 + 1 个魔锤）。
                        int extraRolls = 0;
                        string sourceName = string.Empty;
                        if (services.ActiveEventEffects(out EventEffects boxEvents) && boxEvents.BoxExtraRolls > 0)
                        {
                            sourceName = ItemNameResolver.ResolveStackableName(services.Pvf, path, $"道具#{source}");
                            if (EventPotKeywordRules.Matches(boxEvents.PotKeywords, boxEvents.PotItems, source, sourceName))
                                extraRolls = boxEvents.BoxExtraRolls;
                        }

                        var grants = new List<QuestItemGrant>();
                        var extraMails = new List<EventExtraRewardMail>();
                        for (int g = 0; g < rule.Groups.Count && valid; g++)
                        {
                            LotteryRule group = rule.Groups[g];
                            for (int roll = 0; roll <= extraRolls; roll++)
                            {
                                LotteryChoice picked = LotteryRules.SelectLotteryReward(
                                    group,
                                    (uint)Random.Shared.Next((int)a66CompatibilityDenominator));

                                SpecialRewardResult special = SpecialRewardGrantRules.AppendSpecialReward(
                                    services,
                                    picked.Item,
                                    picked.Count,
                                    0,
                                    trade);

                                if (special == SpecialRewardResult.Invalid)
                                {
                                    valid = false;
                                    break;
                                }

                                if (special == SpecialRewardResult.Applied)
                                {
                                    if (roll == 0)
                                    {
                                        premiumResults.Add(new CharacterItem
                                        {
                                            SlotIndex = ushort.MaxValue,
                                            ItemKey = picked.Item,
                                            ItemCount = picked.Count,
                                        });
                                        rewards.Add(picked);
                                    }
                                    // s199：多抽出来的特殊奖励（复活币 / 金库券 / 契约）已通过 trade 直充，不再另发邮件
                                    continue;
                                }

                                if (!MakeLotteryGrant(services, picked, out QuestItemGrant grant))
                                {
                                    valid = false;
                                    break;
                                }

                                if (roll == 0)
                                {
                                    grants.Add(grant);
                                    rewards.Add(picked);
                                }
                                else
                                {
                                    extraMails.Add(new EventExtraRewardMail { Item = grant.Item });
                                }
                            }
                        }

                        if (valid)
                        {
                            StoreItemResult result = services.Characters.TradeItems(
                                character.selectedCharacter.CharacterId,
                                [box, key],
                                [boxCost, keyCost],
                                [],
                                0,
                                0,
                                grants,
                                delivered,
                                consumed,
                                out balance,
                                trade);

                            opened = result == StoreItemResult.Ok;
                            if (opened)
                            {
                                delivered.AddRange(premiumResults);
                                // s264：活动 52「炽星魔盒的挑衅」—— 魔锤开盒成功实际扣锤后累计（仅活动生效期间才计数）。
                                if (key.ItemKey == EventAmazingBoxRules.HammerItemId)
                                    services.TickAmazingBoxHammers(character.selectedCharacter.CharacterId, (int)Math.Min(int.MaxValue, keyCost));
                                if (extraRolls > 0)
                                {
                                    boxAppliedExtraRolls = extraRolls;
                                    boxSourceName = sourceName;
                                    boxExtraMailCount = extraMails.Count;
                                    int mailed = 0, mailFails = 0;
                                    if (extraMails.Count > 0)
                                        SendEventExtraRewardMails(character.selectedCharacter.CharacterId, sourceName, extraRolls, extraMails, out mailed, out mailFails);
                                    boxExtraMailFails = mailFails;
                                    DnfLog.Info(
                                        "event",
                                        $"box extra roll event applied character={character.selectedCharacter.CharacterId} extraRolls={extraRolls} source={source} name={sourceName} groups={rule.Groups.Count} extraRewards={extraMails.Count} mailed={mailed} mailFails={mailFails}");
                                }
                            }
                            error = result == StoreItemResult.Full ? (byte)4 : (byte)17;
                        }
                    }
                }
            }
        }

        var body = new ByteBuffer(12 + delivered.Count * 13);
        body.U8(opened ? (byte)1 : (byte)0);
        if (!opened)
        {
            body.U8(error);
        }
        else
        {
            character.selectedCharacter.Gold = balance;
            // ACT8 回包 = [u8 ok][u16 boxSlot][u16 keySlot][u16 count][13B entry × count]，无 kind 字节
            // （与客户端 op221 handler 0x42139c 的读取顺序一致；A66 旧布局才带 kind）。
            if (!act8Layout)
                body.U8(kind);
            body.U16(boxSlot);
            body.U16(keySlot);
            body.U16((ushort)delivered.Count);
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                byte notice = 0;
                for (int r = 0; r < rewards.Count; r++)
                {
                    if (rewards[r].Item == item.ItemKey && rewards[r].Notice != 0)
                        notice = 2;
                }

                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
                body.U16((ushort)item.Durability);
                body.U8(notice);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = replyProtocolId,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);

        // A66 ProcessSpecialItem 在多倍魔盒回复包之前先发送 PREMIUM 通知。
        if (opened && trade.RewardPremiums.Count > 0 && !syncPremiums(true))
            return DispatchResult.Disconnect;

        if (opened && trade.CargoCapacity != 0)
        {
            var capBody = new ByteBuffer(4);
            capBody.U16(7);
            capBody.U16(trade.CargoCapacity);
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.PREMIUM,
                Body = capBody.Raw(),
            };
            byte[] packet = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, packet))
                return DispatchResult.Disconnect;

            character.syncedCargoCapacity = trade.CargoCapacity;
        }

        if (opened)
            character.selectedCharacter.RevivalCoins = trade.RevivalBalance;

        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (opened)
        {
            var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
            affected.AddRange(consumed);
            affected.AddRange(delivered);
            affected.RemoveAll(row => row.SlotIndex == ushort.MaxValue);

            if (!syncTradeInventory(affected, balance))
                return DispatchResult.Disconnect;

            if (trade.RevivalCredit != 0)
            {
                var coin = new CharacterItem
                {
                    SlotIndex = 1,
                    ItemKey = 1,
                    ItemCount = trade.RevivalBalance,
                };
                var notice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, [coin]),
                };
                byte[] packet = codec.EncodeServer(notice);
                if (!TcpServer.SendAll(client, packet))
                    return DispatchResult.Disconnect;
            }
        }

        if (opened && character.actorConnection is not null)
        {
            // Citris subtype 4 全频道公告省略了 A66 的来源魔盒 U32（经 case 86 校验确认）。
            for (int r = 0; r < rewards.Count; r++)
            {
                LotteryChoice reward = rewards[r];
                if (reward.Notice == 0)
                    continue;

                CharacterItem? granted = null;
                for (int d = 0; d < delivered.Count; d++)
                {
                    if (delivered[d].ItemKey == reward.Item)
                    {
                        granted = delivered[d];
                        break;
                    }
                }

                if (granted is null)
                    continue;

                var notice = new ByteBuffer(9);
                notice.U8(4);
                notice.U8(1);
                notice.U16(character.selectedActorId);
                notice.U32(reward.Item);
                notice.U8(granted.ItemAttr);

                var announcement = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 86,
                    Body = notice.Raw(),
                };
                services.Town.BroadcastOnline(announcement, channelId);

                DnfLog.Info(
                    "server",
                    $"Citris multibox notice channel={channelId} actor={character.selectedActorId} source={source} item={reward.Item}");
            }
        }

        DnfLog.Info(
            "server",
            $"Citris multibox layout={(act8Layout ? "act8" : "a66")} source={source} kind={kind} boxSlot={boxSlot} keySlot={keySlot} groups={rewards.Count} delivered={delivered.Count} probability=A66-compat denominator={a66CompatibilityDenominator} committed={(opened ? 1u : 0u)} error={(opened ? (byte)0 : error)}" +
            (boxAppliedExtraRolls > 0 ? $" extraRolls={boxAppliedExtraRolls} name={boxSourceName} extraRewards={boxExtraMailCount} extraMailFails={boxExtraMailFails}" : string.Empty) +
            $" body={BinaryHelpers.HexPrefix(reply.Body, 512)}");

        return DispatchResult.Continue;
    }

    /// <summary>
    /// s199：GM 活动 12「土罐改版」多抽出来的额外奖励 —— 逐份以 GM 邮件发送（发件人 GM）。
    /// 邮件标题：{道具名}额外多抽{N}次活动；正文：感谢参与{道具名}额外多抽{N}次活动，这是你抽取到的奖品，请查收！
    /// 道具奖励挂 Item 附件（含随机 ItemAttr / QualitySeed），金币奖励挂 Gold 附件。
    /// </summary>
    private bool SendEventExtraRewardMails(long characterId, string sourceName, int extraRolls, List<EventExtraRewardMail> mails, out int mailed, out int mailFails)
    {
        mailed = 0;
        mailFails = 0;
        if (mails.Count == 0)
            return true;

        string displayName = sourceName.Length > 0 ? sourceName : "道具";
        string subject = EventPotKeywordRules.MailSubject(displayName, extraRolls);
        string body = EventPotKeywordRules.MailBody(displayName, extraRolls);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        for (int i = 0; i < mails.Count; i++)
        {
            EventExtraRewardMail extra = mails[i];
            var mail = new MailAttachment
            {
                Sender = EventPotKeywordRules.MailSender,
                Subject = subject,
                Body = body,
                Item = extra.Item?.Clone() ?? new CharacterItem(),
                Gold = extra.Gold,
            };
            string sourceKey = $"ev12extra:{characterId}:{nowMs}:{i}:{Guid.NewGuid().ToString("N")[..8]}";
            if (services.Characters.CreateSystemMail(characterId, sourceKey, mail))
            {
                mailed++;
            }
            else
            {
                mailFails++;
                DnfLog.Warn(
                    "event",
                    $"pot extra roll mail failed character={characterId} sourceName={displayName} idx={i} item={extra.Item?.ItemKey ?? 0}x{extra.Item?.ItemCount ?? 0} gold={extra.Gold}");
            }
        }
        return mailFails == 0;
    }
}
