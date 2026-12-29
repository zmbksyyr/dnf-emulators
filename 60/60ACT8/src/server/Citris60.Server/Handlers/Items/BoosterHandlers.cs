namespace Citris60.Server;

/// <summary>
/// 福袋与徽章礼盒随机开启处理器
/// （1:1 对应 C++ handlers/booster.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>
    /// 登录后把背包里「客户端不发使用请求、右键打不开」的礼包自动展开成内容：
    /// ① 装扮随机礼包（[stackable type] [cera booster] 且带 [avatar]/[special avatar] 分组）；
    /// ② 点券礼包（[cera package]，官方只在购买时展开，落到背包里就打不开了）。
    /// 展开失败的礼包原样保留，不影响登录。
    /// </summary>
    internal bool AutoUnpackStuckPackages()
    {
        if (character.stuckPackagesUnpacked || !character.selectedCharacterValid || services.Pvf is null)
            return true;
        character.stuckPackagesUnpacked = true;

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> inventory = services.Characters.ListItems(charId);
        var boxes = new List<CharacterItem>();
        var amounts = new List<uint>();
        var grants = new List<QuestItemGrant>();
        var display = new List<(uint Item, uint Count)>();
        var trade = new AccountTrade { AccountId = accountId };
        long now = UnixNow();

        for (int i = 0; i < inventory.Count; i++)
        {
            CharacterItem row = inventory[i];
            if (row.Space != 0 || row.ItemCount == 0)
                continue;
            if (!services.StackableList.TryGetValue(row.ItemKey, out string? path))
                continue;

            string script = services.Pvf.ReadText("stackable/" + path);
            var fields = ItemScriptSectionHelpers.ReadQuestFields(script);
            var type = ItemScriptSectionHelpers.QuestValues(fields, "[stackable type]");
            if (type.Count == 0)
                continue;

            bool ceraPackage = type[0] == "`[cera package]`" && !fields.ContainsKey("[package data selection]");
            bool avatarBooster = type[0] == "`[cera booster]`" &&
                                 PackageRewardRules.ReadBoosterGroups(script, out List<BoosterGroup> groups) &&
                                 groups.Exists(g => g.Avatar);
            if (!ceraPackage && !avatarBooster)
                continue;

            int start = grants.Count;
            var ancestors = new HashSet<uint>();
            if (!CashPackageGrantRules.AppendCashPackageGrant(
                    services,
                    row.ItemKey,
                    row.ItemCount,
                    0,
                    now,
                    trade,
                    grants,
                    display,
                    ancestors,
                    null))
            {
                grants.RemoveRange(start, grants.Count - start);
                DnfLog.Warn(
                    "server",
                    $"Citris auto-unpack candidate not expandable character={charId} key={row.ItemKey} slot={row.SlotIndex} script={path}");
                continue;
            }

            DnfLog.Info(
                "server",
                $"Citris auto-unpack candidate character={charId} key={row.ItemKey} slot={row.SlotIndex} count={row.ItemCount} script={path}");
            boxes.Add(row);
            amounts.Add(row.ItemCount);
        }

        if (boxes.Count == 0)
        {
            DnfLog.Info("server", $"Citris auto-unpack nothing character={charId}");
            return true;
        }

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        applyPreferredAvatarOption(grants);
        StoreItemResult result = services.Characters.TradeItems(
            charId,
            boxes,
            amounts,
            [],
            0,
            0,
            grants,
            delivered,
            consumed,
            out uint gold,
            trade);
        if (result != StoreItemResult.Ok)
        {
            DnfLog.Warn(
                "server",
                $"Citris auto-unpack packages skipped character={charId} boxes={boxes.Count} result={(int)result}");
            sendChat(0, $"背包里有 {boxes.Count} 个礼包暂时无法展开（背包/装扮栏空间不足），腾出空位后重新登录即可自动开启。");
            return true;
        }

        var changed = new List<CharacterItem>(consumed.Count + delivered.Count);
        changed.AddRange(consumed);
        changed.AddRange(delivered);
        DnfLog.Info(
            "server",
            $"Citris auto-unpack packages character={charId} boxes={boxes.Count} delivered={delivered.Count} gold={gold}");
        sendChat(0, $"已自动开启背包中无法右键使用的礼包 {boxes.Count} 个，获得 {delivered.Count} 件物品。");
        return syncTradeInventory(changed, gold);
    }

    /// <summary>
    /// 登录时自动开掉背包里的封印之锁魔盒（国庆幸运魔盒等）。
    /// 实测这个客户端对这类盒子右键/「使用」根本不发包，服务端收不到任何请求，
    /// 所以只能由服务端在登录时用配套魔锤（[sealing removal item] 成本项）直接开掉。
    /// </summary>
    internal bool AutoOpenRandomBoxes()
    {
        if (character.randomBoxesOpened || !character.selectedCharacterValid || services.Pvf is null)
            return true;
        character.randomBoxesOpened = true;

        long charId = character.selectedCharacter.CharacterId;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        var rewards = new List<PackageReward>();
        var trade = new AccountTrade { AccountId = accountId };
        uint gold = 0;
        int opened = 0;

        // 每次成功开盒后都重新读取背包快照：TradeItems 对传入对象的 ItemCount 做乐观校验（DELETE/UPDATE
        // WHERE item_count=?4），沿用旧快照会导致同批次第 2 个魔盒扣锤时 Changes()!=1 失败。
        // 另外 TradeItems 会清空并重写 delivered/consumed（只保留本批），这里用 per-round 临时表累计。
        for (int round = 0; round < 64; round++)
        {
            List<CharacterItem> inventory = services.Characters.ListItems(charId);
            bool progressed = false;
            for (int i = 0; i < inventory.Count; i++)
            {
                CharacterItem row = inventory[i];
                if (row.Space != 0 || row.ItemCount == 0)
                    continue;
                if (!services.StackableList.TryGetValue(row.ItemKey, out string? path))
                    continue;

                string script = services.Pvf.ReadText("stackable/" + path);
                var roundDelivered = new List<CharacterItem>();
                var roundConsumed = new List<CharacterItem>();
                if (!TryOpenRandomBoxByUse(
                        row,
                        script,
                        inventory,
                        rewards,
                        roundDelivered,
                        roundConsumed,
                        trade,
                        ref gold,
                        out byte error,
                        out _))
                    continue;
                if (error == 0 && roundDelivered.Count > 0)
                {
                    opened++;
                    progressed = true;
                    delivered.AddRange(roundDelivered);
                    consumed.AddRange(roundConsumed);
                    break; // 快照已过期，重新读背包再找下一个魔盒
                }
            }
            if (!progressed)
                break;
        }

        if (opened == 0)
            return true;

        var changed = new List<CharacterItem>(consumed.Count + delivered.Count);
        changed.AddRange(consumed);
        changed.AddRange(delivered);
        DnfLog.Info(
            "server",
            $"Citris auto-open random boxes character={charId} boxes={opened} delivered={delivered.Count} gold={gold}");
        sendChat(0, $"已自动开启背包里的魔盒 {opened} 个（自动扣除了配套的魔锤），奖励已发放。");
        return syncTradeInventory(changed, gold);
    }

    /// <summary>
    /// 「国庆幸运魔盒」这类 <c>[random ... upgradable legacy]</c> 盒子：客户端点「使用」只会发 170，
    /// 不会走 multibox(221)。官方流程是拿魔锤点盒子；这里在 170 里自动从背包抓配套魔锤（脚本
    /// <c>[sealing removal item]</c> 的成本项）一起扣掉并把奖励发出去，等价于「右键盒子＝直接开」。
    /// 返回 true 表示这个物品确实是魔盒并且已经处理（无论成功失败），调用方无需再走福袋逻辑。
    /// </summary>
    private bool TryOpenRandomBoxByUse(
        CharacterItem box,
        string script,
        List<CharacterItem> inventory,
        List<PackageReward> rewards,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        AccountTrade trade,
        ref uint gold,
        out byte error,
        out uint remaining)
    {
        error = 17;
        remaining = box.ItemCount;
        var tags = ItemScriptSectionHelpers.ReadDropSections(script);
        if (!tags.TryGetValue("[stackable type]", out List<string>? types) || types.Count == 0)
            return false;

        MultiLotteryCategory category = LotteryRules.GetMultiLotteryCategoryByType(types[0]);
        if (category.Type is null || category.Section is null)
            return false;

        MultiLotteryRule rule = LotteryRules.ReadMultiLotteryRule(script, category.Section);
        if (!rule.Valid || rule.Costs.Count != 2)
        {
            DnfLog.Warn("server", $"Citris randombox invalid rule key={box.ItemKey} costs={rule.Costs.Count}");
            return true;
        }

        uint boxCost = 0;
        uint keyItem = 0;
        uint keyCost = 0;
        for (int i = 0; i < rule.Costs.Count; i++)
        {
            (uint Item, uint Count) cost = rule.Costs[i];
            if (cost.Item == box.ItemKey)
                boxCost = cost.Count;
            else
            {
                keyItem = cost.Item;
                keyCost = cost.Count;
            }
        }

        if (boxCost == 0 || keyItem == 0 || keyCost == 0 || box.ItemCount < boxCost)
        {
            DnfLog.Warn("server", $"Citris randombox bad cost key={box.ItemKey} boxCost={boxCost} key={keyItem}x{keyCost} have={box.ItemCount}");
            return true;
        }

        CharacterItem? key = null;
        for (int i = 0; i < inventory.Count; i++)
        {
            CharacterItem row = inventory[i];
            if (row.Space != 0 || row.ItemKey != keyItem || row.ItemCount < keyCost || row.SlotIndex == box.SlotIndex)
                continue;
            if (key is null || row.SlotIndex < key.SlotIndex)
                key = row;
        }

        if (key is null)
        {
            // 玩家未带魔锤属正常前置不足，降为 INFO 不刷 WARN（s281）
            DnfLog.Info("server", $"Citris randombox missing key box={box.ItemKey} key={keyItem} need={keyCost}");
            return true;
        }

        uint minimumLevel = 1;
        if (tags.TryGetValue("[minimum level]", out List<string>? levelTokens) &&
            levelTokens.Count == 1)
            PvfScriptHelpers.CommerceNumber(levelTokens[0], out minimumLevel);
        if (character.selectedCharacter.Level < minimumLevel)
        {
            DnfLog.Warn("server", $"Citris randombox level too low need={minimumLevel} have={character.selectedCharacter.Level}");
            return true;
        }

        var grants = new List<QuestItemGrant>();
        var extraMails = new List<EventExtraRewardMail>();
        // s203：id=12「土罐改版」—— 170「使用」/登录自动开盒（[random * upgradable legacy] 魔盒类）与 221「魔锤点盒」
        // 走同一套多抽规则：名称命中 GM 关键词时每组额外多抽 BoxExtraRolls 次（只扣 1 个盒 + 1 个魔锤），
        // 每组第 1 份（主奖励）照旧直接进背包，多抽出来的奖励（第 2 份起）由 GM 邮件发送。
        int extraRolls = 0;
        string sourceName = string.Empty;
        if (services.ActiveEventEffects(out EventEffects potEvents) && potEvents.BoxExtraRolls > 0 &&
            services.StackableList.TryGetValue(box.ItemKey, out string? boxPath))
        {
            sourceName = ItemNameResolver.ResolveStackableName(services.Pvf, boxPath, $"道具#{box.ItemKey}");
            if (EventPotKeywordRules.Matches(potEvents.PotKeywords, potEvents.PotItems, box.ItemKey, sourceName))
                extraRolls = potEvents.BoxExtraRolls;
        }

        const uint denominator = 1_000_000u;
        for (int g = 0; g < rule.Groups.Count; g++)
        {
            LotteryRule group = rule.Groups[g];
            for (int roll = 0; roll <= extraRolls; roll++)
            {
                LotteryChoice picked = LotteryRules.SelectLotteryReward(
                    group,
                    (uint)Random.Shared.Next((int)denominator));

                SpecialRewardResult special = SpecialRewardGrantRules.AppendSpecialReward(
                    services,
                    picked.Item,
                    picked.Count,
                    0,
                    trade);

                if (special == SpecialRewardResult.Invalid)
                {
                    DnfLog.Warn("server", $"Citris randombox grant failed item={picked.Item} count={picked.Count}");
                    return true;
                }

                if (special == SpecialRewardResult.Applied)
                {
                    // 多抽出来的特殊奖励（复活币 / 金库券 / 契约）已通过 trade 直充，不再另发邮件（同 221 路径）
                    if (roll == 0)
                        rewards.Add(new PackageReward(picked.Item, picked.Count, 0));
                    continue;
                }

                if (roll == 0)
                {
                    if (!ItemRewardGrantRules.AppendItemRewardGrants(services, picked.Item, picked.Count, grants))
                    {
                        DnfLog.Warn("server", $"Citris randombox grant failed item={picked.Item} count={picked.Count}");
                        return true;
                    }
                    rewards.Add(new PackageReward(picked.Item, picked.Count, 0));
                }
                else
                {
                    var extraGrants = new List<QuestItemGrant>();
                    if (!ItemRewardGrantRules.AppendItemRewardGrants(services, picked.Item, picked.Count, extraGrants))
                    {
                        DnfLog.Warn("server", $"Citris randombox extra grant failed item={picked.Item} count={picked.Count}");
                        return true;
                    }
                    for (int k = 0; k < extraGrants.Count; k++)
                        extraMails.Add(new EventExtraRewardMail { Item = extraGrants[k].Item });
                }
            }
        }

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
            out gold,
            trade);

        if (result != StoreItemResult.Ok)
        {
            DnfLog.Warn("server", $"Citris randombox trade failed key={box.ItemKey} result={(int)result}");
            error = result == StoreItemResult.Full ? (byte)4 : (byte)17;
            return true;
        }

        remaining = box.ItemCount - boxCost;
        error = 0;
        // s264：活动 52「炽星魔盒的挑衅」—— 170/登录自动开盒成功实际扣锤后累计（仅活动生效期间才计数）。
        if (key.ItemKey == EventAmazingBoxRules.HammerItemId)
            services.TickAmazingBoxHammers(character.selectedCharacter.CharacterId, (int)Math.Min(int.MaxValue, keyCost));
        if (extraRolls > 0)
        {
            int mailed = 0, mailFails = 0;
            if (extraMails.Count > 0)
                SendEventExtraRewardMails(character.selectedCharacter.CharacterId, sourceName, extraRolls, extraMails, out mailed, out mailFails);
            DnfLog.Info(
                "event",
                $"box extra roll event applied character={character.selectedCharacter.CharacterId} extraRolls={extraRolls} source={box.ItemKey} name={sourceName} via=use170 groups={rule.Groups.Count} extraRewards={extraMails.Count} mailed={mailed} mailFails={mailFails}");
        }
        DnfLog.Info(
            "server",
            $"Citris randombox via-use box={box.ItemKey} slot={box.SlotIndex} key={key.ItemKey} keySlot={key.SlotIndex} " +
            $"groups={rule.Groups.Count} delivered={delivered.Count}");
        return true;
    }

    /// <summary>
    /// 按玩家「定选装扮属性」（//avopt）改写本次发放的装扮属性序号。
    /// 玩家没设置（-1）或该装扮没有可选属性时保持原样。
    /// </summary>
    private void applyPreferredAvatarOption(List<QuestItemGrant> grants)
    {
        int option = character.avatarPreferredOption;
        if (option < 0 || services.Pvf is null || grants.Count == 0)
            return;

        for (int i = 0; i < grants.Count; i++)
        {
            QuestItemGrant grant = grants[i];
            if (grant.Item.Space != 1 || grant.Item.ItemKey == 0)
                continue;
            if (!services.EquipmentList.TryGetValue(grant.Item.ItemKey, out string? avatarPath))
                continue;
            if (!AvatarShopRules.ReadAvatarAbilityCount(
                    PvfScriptHelpers.ItemScriptTokens(services.Pvf.ReadText("equipment/" + avatarPath)),
                    out int abilities))
                continue;
            if (abilities <= 0)
                continue;

            grant.Item.Durability = option < abilities ? (uint)option : (uint)(abilities - 1);
        }
    }

    internal DispatchResult Handle_USE_BOOSTER_ITEM(WireFrame frame)
    {
        bool sized = (frame.Body.Length == 2 || frame.Body.Length == 16) &&
                     ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(2));
        ushort slot = sized ? BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)) : ushort.MaxValue;
        byte error = 17;
        uint source = 0;
        uint remaining = 0;
        uint gold = 0;
        bool opened = false;

        var trade = new AccountTrade { AccountId = accountId };
        var rewards = new List<PackageReward>();
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        if (sized &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            services.Pvf is not null &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.characterDead)
        {
            List<CharacterItem> inventory = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? item = null;
            for (int i = 0; i < inventory.Count; i++)
            {
                if (inventory[i].Space == 0 && inventory[i].SlotIndex == slot)
                {
                    item = inventory[i];
                    break;
                }
            }

            if (item is not null)
            {
                source = item.ItemKey;
                if (services.StackableList.TryGetValue(source, out string? path) &&
                    PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(source), slot))
                {
                    string script = services.Pvf.ReadText("stackable/" + path);

                    // 封印之锁魔盒（国庆幸运魔盒等）：客户端「使用」只发 170，这里直接抓着魔锤一起开。
                    if (TryOpenRandomBoxByUse(
                            item,
                            script,
                            inventory,
                            rewards,
                            delivered,
                            consumed,
                            trade,
                            ref gold,
                            out byte randomBoxError,
                            out uint randomBoxRemaining))
                    {
                        opened = randomBoxError == 0;
                        error = randomBoxError;
                        remaining = randomBoxRemaining;
                        goto FinishUse;
                    }

                    List<int> minimum = CharacterGrowthAndSkillRules.LearningNumbers(
                        CharacterGrowthAndSkillRules.LearningText(script),
                        "minimum level");

                    List<BoosterGroup> groups = [];
                    bool boosterOk = PackageRewardRules.ReadBoosterGroups(script, out groups);
                    // [cera package] 这类点券礼包原本只在购买时展开；若已作为道具落在背包（历史购买/补偿），
                    // 客户端同样会右键「打不开」，这里按 [package data] 直接发放内容。
                    var packageRewards = new List<PackageReward>();
                    bool packageOk = false;
                    if (!boosterOk)
                    {
                        var packageFields = ItemScriptSectionHelpers.ReadQuestFields(script);
                        var typeValues = ItemScriptSectionHelpers.QuestValues(packageFields, "[stackable type]");
                        packageOk = typeValues.Count > 0 &&
                                    typeValues[0] == "`[cera package]`" &&
                                    !packageFields.ContainsKey("[package data selection]") &&
                                    PackageRewardRules.ReadPackageRewards(script, out packageRewards);
                    }
                    bool valid = minimum.Count == 1 &&
                                 minimum[0] <= character.selectedCharacter.Level &&
                                 (boosterOk || packageOk);

                    // s203：id=12「土罐改版」—— [booster] / [booster random] 福袋随机开启（潘多拉魔盒 / 称号魔盒 /
                    // 勇士之魔盒 / TCG随机魔盒 等）同样算随机开启类消耗品：名称命中 GM 关键词时额外多抽
                    // BoxExtraRolls 轮（只扣 1 个道具），第 1 轮照旧进背包，多抽出来的奖励由 GM 邮件发送。
                    int extraRolls = 0;
                    string sourceName = string.Empty;
                    var extraMails = new List<EventExtraRewardMail>();
                    if (valid && boosterOk &&
                        services.ActiveEventEffects(out EventEffects potEvents) && potEvents.BoxExtraRolls > 0)
                    {
                        sourceName = ItemNameResolver.ResolveStackableName(services.Pvf, path, $"道具#{source}");
                        if (EventPotKeywordRules.Matches(potEvents.PotKeywords, potEvents.PotItems, source, sourceName))
                            extraRolls = potEvents.BoxExtraRolls;
                    }

                    if (valid)
                    {
                        rewards = boosterOk
                            ? PackageRewardRules.RollBoosterRewards(groups, Random.Shared)
                            : packageRewards;
                        var grants = new List<QuestItemGrant>();
                        for (int i = 0; i < rewards.Count; i++)
                        {
                            PackageReward reward = rewards[i];
                            SpecialRewardResult special = SpecialRewardGrantRules.AppendSpecialReward(
                                services,
                                reward.Item,
                                reward.Count,
                                0,
                                trade);

                            int grantStart = grants.Count;
                            if (special == SpecialRewardResult.Invalid ||
                                (special == SpecialRewardResult.Item &&
                                 !ItemRewardGrantRules.AppendItemRewardGrants(services, reward.Item, reward.Count, grants)))
                            {
                                valid = false;
                                break;
                            }

                            // [avatar]/[special avatar] 抽取行自带装扮属性序号：写到装扮道具的 Durability，
                            // 越界或非装扮道具则退化为随机属性（与 cash_package_grant.h 的装扮定选一致）。
                            if (special == SpecialRewardResult.Item && reward.Option != PackageReward.NoOption)
                            {
                                for (int g = grantStart; g < grants.Count; g++)
                                {
                                    if (grants[g].Item.Space != 1)
                                        continue;

                                    if (services.EquipmentList.TryGetValue(reward.Item, out string? avatarPath))
                                    {
                                        AvatarShopRules.ReadAvatarAbilityCount(
                                            PvfScriptHelpers.ItemScriptTokens(services.Pvf.ReadText("equipment/" + avatarPath)),
                                            out int abilities);
                                        grants[g].Item.Durability = abilities > 0 && reward.Option < abilities
                                            ? reward.Option
                                            : (uint)Random.Shared.Next(Math.Max(abilities, 1));
                                    }
                                }
                            }
                        }

                        // s203：多抽出来的额外奖励（第 2 轮起）不进背包，收集成邮件附件（只拾取道具类奖励；
                        // 特殊奖励已在 AppendSpecialReward 里通过 trade 直充，同 221 路径）。
                        if (valid && extraRolls > 0)
                        {
                            for (int r = 0; r < extraRolls && valid; r++)
                            {
                                List<PackageReward> rolled = PackageRewardRules.RollBoosterRewards(groups, Random.Shared);
                                for (int i = 0; i < rolled.Count; i++)
                                {
                                    PackageReward reward = rolled[i];
                                    SpecialRewardResult special = SpecialRewardGrantRules.AppendSpecialReward(
                                        services,
                                        reward.Item,
                                        reward.Count,
                                        0,
                                        trade);
                                    if (special == SpecialRewardResult.Invalid)
                                    {
                                        valid = false;
                                        break;
                                    }
                                    if (special != SpecialRewardResult.Item)
                                        continue;

                                    var extraGrants = new List<QuestItemGrant>();
                                    if (!ItemRewardGrantRules.AppendItemRewardGrants(services, reward.Item, reward.Count, extraGrants))
                                    {
                                        valid = false;
                                        break;
                                    }
                                    for (int k = 0; k < extraGrants.Count; k++)
                                        extraMails.Add(new EventExtraRewardMail { Item = extraGrants[k].Item });
                                }
                            }
                        }

                        if (valid)
                        {
                            applyPreferredAvatarOption(grants);
                            StoreItemResult result = services.Characters.TradeItems(
                                character.selectedCharacter.CharacterId,
                                [item],
                                [1u],
                                [],
                                0,
                                0,
                                grants,
                                delivered,
                                consumed,
                                out gold,
                                trade);

                            opened = result == StoreItemResult.Ok;
                            error = result == StoreItemResult.Full ? (byte)4 : (byte)17;
                            if (opened)
                            {
                                remaining = item.ItemCount - 1;
                                if (extraRolls > 0)
                                {
                                    int mailed = 0, mailFails = 0;
                                    if (extraMails.Count > 0)
                                        SendEventExtraRewardMails(character.selectedCharacter.CharacterId, sourceName, extraRolls, extraMails, out mailed, out mailFails);
                                    DnfLog.Info(
                                        "event",
                                        $"box extra roll event applied character={character.selectedCharacter.CharacterId} extraRolls={extraRolls} source={source} name={sourceName} via=booster groups={groups.Count} extraRewards={extraMails.Count} mailed={mailed} mailFails={mailFails}");
                                }
                            }
                        }
                    }
                }
            }
        }

    FinishUse:
        var body = new ByteBuffer(12 + rewards.Count * 8);
        body.U8(opened ? (byte)1 : (byte)0);
        if (!opened)
        {
            body.U8(error);
        }
        else
        {
            body.U16(slot);
            body.U32(remaining);
            body.U16((ushort)rewards.Count);
            for (int i = 0; i < rewards.Count; i++)
            {
                body.U32(rewards[i].Item);
                body.U32(rewards[i].Count);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.USE_BOOSTER_ITEM,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris booster character={character.selectedCharacter.CharacterId} source={source} slot={slot} rewards={rewards.Count} committed={(opened ? 1u : 0u)} error={(opened ? (byte)0 : error)}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (opened)
        {
            character.selectedCharacter.RevivalCoins = trade.RevivalBalance;
            if (trade.RewardPremiums.Count > 0 && !syncPremiums(true))
                return DispatchResult.Disconnect;

            if (trade.CargoCapacity != 0)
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

        // 先回复确认以释放客户端背包操作锁，随后同步增量变更槽位。
        if (opened)
        {
            var changed = new List<CharacterItem>(consumed.Count + delivered.Count);
            changed.AddRange(consumed);
            changed.AddRange(delivered);
            if (!syncTradeInventory(changed, gold))
                return DispatchResult.Disconnect;
        }

        if (opened && character.actorConnection is not null && services.Pvf is not null)
        {
            string rules = services.Pvf.ReadText("etc/broadcastitem.etc");
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                if (PackageRewardRules.ShouldAnnounceBooster(rules, source, item.ItemKey))
                {
                    var notice = new ByteBuffer(9);
                    notice.U8(2);
                    notice.U8(1);
                    notice.U16(character.selectedActorId);
                    notice.U32(item.ItemKey);
                    notice.U8(item.ItemAttr);

                    var announcement = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 86,
                        Body = notice.Raw(),
                    };
                    services.Town.BroadcastOnline(announcement, channelId);
                }
            }
        }

        return DispatchResult.Continue;
    }
}
