namespace Citris60.Server;

/// <summary>
/// 点券商城按钮探测与商品/装扮/礼包/契约/金库/复活币购买处理器
/// （1:1 对应 C++ handlers/cash_shop.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_CITRIS_CASH_BUTTON_PROBE(WireFrame frame)
    {
        if (accountId == 0 ||
            !character.selectedCharacterValid ||
            character.characterLease is not { IsActive: true } lease ||
            lease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return DispatchResult.Continue;
        }

        if (frame.Body.Length != 0)
            return DispatchResult.Continue;

        var body = new ByteBuffer(9);
        body.U8(1);
        body.U32(0);
        body.U32(0);

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.CITRIS_CASH_BUTTON_PROBE,
            Body = body.Raw(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);
        bool sent = TcpServer.SendAll(client, bytes);

        DnfLog.Info(
            "server",
            $"Citris native cash web reply account={accountId} request_bytes={frame.Body.Length} reply_bytes={reply.Body.Length} sent={(sent ? 1u : 0u)}");

        return sent ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_BUY_CERASHOP_ITEM(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            character.characterLease is not { IsActive: true } lease ||
            lease.CharacterId != character.selectedCharacter.CharacterId)
        {
            return DispatchResult.Continue;
        }

        if (frame.Body.Length > 0 && frame.Body[0] == 1)
        {
            // 60ACT8（CitrisCore 前端）每行商品不含 payment 字节，先按 ACT8 布局解析，再回退 CitrisCore 内部布局。
            string recipientRawName = string.Empty;
            List<CashSelection> giftSelections;
            bool giftParsed = _frontend.Profile == FrontendProfile.CitrisCore
                ? CashShopRules.ReadAct8CashGiftPurchases(frame.Body, out recipientRawName, out giftSelections) ||
                  CashShopRules.ReadCashGiftPurchases(frame.Body, out recipientRawName, out giftSelections)
                : CashShopRules.ReadCashGiftPurchases(frame.Body, out recipientRawName, out giftSelections);
            if (!giftParsed)
            {
                DnfLog.Warn("server", $"Citris cash gift request rejected malformed layout seq={frame.Sequence}");
                var badGiftReply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.BUY_CERASHOP_ITEM,
                    Body = CashShopRules.CashPurchaseReply(false, 1, uint.MaxValue, 0, [], mode: 1),
                };
                var badGiftCodec = new WireCodec(services.Config.Mode);
                byte[] badGiftBytes = badGiftCodec.EncodeServer(badGiftReply);
                return TcpServer.SendAll(client, badGiftBytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
            }

            for (int i = 0; i < giftSelections.Count; i++)
            {
                if (giftCashSelection(recipientRawName, giftSelections[i], (uint)(i + 1), (uint)giftSelections.Count) == DispatchResult.Disconnect)
                    return DispatchResult.Disconnect;
            }

            return DispatchResult.Continue;
        }

        // 60ACT8（CitrisCore 前端）实测 CMD 67 直购体为 16 字节：00 01 FF 00 <goods u32> 00*7（无 payment 字节）。
        // 先按 ACT8 布局解析，失败再回退 CitrisCore 内部（带 payment）布局。
        List<CashSelection> selections;
        bool parsed = _frontend.Profile == FrontendProfile.CitrisCore
            ? CashShopRules.ReadAct8CashPurchases(frame.Body, out selections) ||
              CashShopRules.ReadCashPurchases(frame.Body, out selections)
            : CashShopRules.ReadCashPurchases(frame.Body, out selections);
        if (!parsed)
        {
            DnfLog.Warn("server", $"Citris cash request rejected unsupported/malformed layout seq={frame.Sequence}");
            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.BUY_CERASHOP_ITEM,
                Body = CashShopRules.CashPurchaseReply(false, 1, uint.MaxValue, 0, []),
            };
            var codec = new WireCodec(services.Config.Mode);
            byte[] bytes = codec.EncodeServer(reply);
            return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        for (int i = 0; i < selections.Count; i++)
        {
            if (purchaseCashSelection(selections[i], (uint)(i + 1), (uint)selections.Count) == DispatchResult.Disconnect)
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult purchaseCashSelection(CashSelection selection, uint ordinal, uint total)
    {
        var catalog = services.CashShopGoods();
        catalog.TryGetValue(selection.Goods, out CashGoods? goods);

        bool countdown = goods is not null &&
                         goods.Category == 1 &&
                         character.dungeon.characterDead &&
                         selection.Period == 0;

        byte error = goods is not null ? (byte)1 : (byte)21;
        bool purchased = false;
        string? mallAdjustNote = null; // s255：活动 57 商城调价提示（购买成功后聊天栏说明实付）
        uint gold = 0;
        bool rareVoucherItem = false;    // s163：本次购买的是商城稀有装扮（用兑换券 2681594 兑换）
        bool rareVoucherMissing = false; // s163：稀有装扮但背包里没有兑换券 → 失败时聊天栏提示
        int highAvatarPieces = 0;        // s263：活动 49「开始注重打扮」本次成功购买的高级时装件数

        var trade = new AccountTrade { AccountId = accountId };
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        var paymentItems = new List<CharacterItem>();
        var paymentCounts = new List<uint>();
        var grants = new List<QuestItemGrant>();
        var packageDisplay = new List<(uint Item, uint Count)>();
        DungeonSessionState dungeon = character.dungeon;

        if (goods is not null && goods.Medal == 0)
        {
            bool valid = CashShopRules.IsCashShopPurchaseState(dungeon.characterDead, dungeon.dungeonLoadingPending) &&
                         (!goods.GiftOnly || services.Characters.GmEnabled(accountId)) &&
                         (selection.Payment == 0 || goods.Category == 0) &&
                         (goods.Category == 4 || (selection.ItemOptions.Count == 0 && selection.PackageChoices.Count == 0));

            uint goldCost = goods.Gold;
            if (countdown)
            {
                valid = goods.Category == 1 &&
                        goods.Item == 1 &&
                        goods.Count == 1 &&
                        dungeon.activeDungeonId != 0 &&
                        dungeon.characterDead &&
                        !dungeon.World().dungeonClearSent &&
                        !dungeon.dungeonLoadingPending &&
                        TickMs() < dungeon.deathReturnDeadline &&
                        dungeon.RevivalAllowed();
                trade.RequireEmptyRevival = true;
            }

            trade.CeraCost = goods.Cera;
            trade.LimitGroup = goods.LimitGroup;
            long now = UnixNow();

            // 含「可选属性装扮」的礼包（[item]/[package] 分类的 [cera booster]/[cera package]）：
            //  - [cera package] 固定礼包：60ACT8 客户端点购买会先弹「装扮套装属性设置」窗口，逐件选属性
            //    → 下一步 → 点券结算窗口 → 购买，CMD67 的 itemOptionCount 段随单上送每件装扮的 option
            //    （实测 100206 劳动节豪华礼包：8 件 → 服务端按 extras.ItemOptions 写 Durability，DB 与所选一致）。
            //  - [cera booster] 随机礼包（野生力量套装/福包等）：客户端不弹窗，按 PVF 权重随机（行内第 5 列
            //    option 序号）。玩家想指定属性时可在聊天框 avopt N 定选（applyPreferredAvatarOption 统一套用）。
            // 结论：绝不再因「未定选」拦截购买（曾导致客户端只弹固定文案「请求购买信息错误」）；
            // 这里只记录最近一次相关礼包，供 avopt list 输出属性表。
            if (valid && goods.Category != 0 && AvatarOptionGateRules.RequiresChoice(services, goods.Item))
                character.avatarOptionPromptGoods = goods.Item;

            if (goods.Category == 0)
            {
                ItemDefinition rule = services.ResolveItemDefinition(goods.Item);
                valid = valid &&
                        services.Pvf is not null &&
                        rule.Valid &&
                        !rule.Stackable &&
                        rule.Space == 1 &&
                        services.EquipmentList.TryGetValue(goods.Item, out string? equipPath);

                AvatarPurchase avatar = default;
                string equipScript = string.Empty;
                if (valid && services.EquipmentList.TryGetValue(goods.Item, out string? ep))
                {
                    equipScript = services.Pvf!.ReadText("equipment/" + ep);
                    valid = AvatarShopRules.ReadAvatarPurchase(equipScript, selection, goods.Period, now, out avatar);
                    // s164b：稀有装扮（兑换券 2681594 兑换）equ [avatar type select] 只保留 1 行无期限「0 0 0 0 0」，
                    // 商城 goods period 改成 3（对应 dnf.str 30215「无限制 : 稀有装扮兑换券」）→ 客户端期限下拉只出「无限制」一项；
                    // 这里按第 1 行（无期限）校验发放（ExpiresAt=0）。
                    if (!valid && goods.Period == 3 && selection.Period == 3 && QolRareVoucherRules.IsRareShopItem(goods.Item))
                    {
                        CashSelection unlimited = selection.Clone();
                        unlimited.Period = 1;
                        valid = AvatarShopRules.ReadAvatarPurchase(equipScript, unlimited, 1, now, out avatar);
                    }
                }

                if (valid)
                {
                    // s263：活动 49「开始注重打扮」—— 高级时装 = 装扮 [item commerce] Grade 2（普通 1 / 高级 2 / 稀有 3）
                    ItemCommerce avatarInfo = PvfScriptHelpers.ReadItemCommerce(equipScript);
                    if (avatarInfo.Valid && avatarInfo.Grade == 2)
                        highAvatarPieces = (int)Math.Min(int.MaxValue, Math.Max(1u, goods.Count));
                }

                if (valid)
                {
                    goldCost = avatar.Gold;
                    trade.CeraCost = avatar.Cera;

                    if (selection.Payment != 0)
                    {
                        ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(equipScript);
                        valid = info.Valid && info.Grade is >= 1 and <= 3 && goods.Period <= 3;
                        uint needed = (info.Grade - 1) * 3 + goods.Period;

                        if (valid)
                        {
                            List<CharacterItem> ownedList = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                            for (int i = 0; i < ownedList.Count; i++)
                            {
                                CharacterItem owned = ownedList[i];
                                if (owned.Space != 0 || owned.ItemCount == 0 || (owned.ExpiresAt != 0 && owned.ExpiresAt <= now))
                                    continue;

                                if (services.StackableList.TryGetValue(owned.ItemKey, out string? stPath) &&
                                    PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(owned.ItemKey), owned.SlotIndex) &&
                                    AvatarShopRules.AvatarVoucherType(services.Pvf!.ReadText("stackable/" + stPath)) == needed)
                                {
                                    paymentItems.Add(owned);
                                    paymentCounts.Add(1);
                                    break;
                                }
                            }
                        }

                        valid = valid && paymentItems.Count > 0;
                        goldCost = 0;
                        trade.CeraCost = 0;
                    }

                    // s163：稀有装扮（商城 [avatar] 段 goods 470000..470191）只能用「稀有装扮兑换券」2681594 兑换：
                    // 不扣点券/金币，校验并消耗 1 张券。ACT8 客户端 CMD67 无 payment 字节（固定 0），
                    // 所以不能依赖上面的 selection.Payment != 0 分支，改在这里按物品判定。
                    if (valid && QolRareVoucherRules.IsRareShopItem(goods.Item))
                    {
                        rareVoucherItem = true;
                        goldCost = 0;
                        trade.CeraCost = 0;
                        List<CharacterItem> ownedList = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                        for (int i = 0; i < ownedList.Count; i++)
                        {
                            CharacterItem owned = ownedList[i];
                            if (owned.Space != 0 || owned.ItemCount == 0 || owned.ItemKey != QolRareVoucherRules.VoucherId ||
                                (owned.ExpiresAt != 0 && owned.ExpiresAt <= now))
                                continue;
                            paymentItems.Add(owned);
                            paymentCounts.Add(1);
                            break;
                        }
                        valid = paymentItems.Count > 0;
                        rareVoucherMissing = !valid;
                    }

                    grants.Add(new QuestItemGrant
                    {
                        Item = new CharacterItem
                        {
                            // s167c：goods.Item 可能是商城「展示专用 id」（借用的空闲占位装扮 id，卡片名带（兑换券×1），
// 见 QolRareVoucherRules.s_displayToReal），发放进装扮栏必须映射回真实稀有装扮 id，背包/tooltip 才显示原名。
                            ItemKey = QolRareVoucherRules.ToRealShopItem(goods.Item),
                            Space = 1,
                            ItemCount = 1,
                            Durability = avatar.Option,
                            ExpiresAt = avatar.ExpiresAt,
                            AvatarSockets = avatar.Sockets is { Length: 30 }
                                ? (byte[])avatar.Sockets.Clone()
                                : new byte[30],
                        },
                        Begin = rule.Begin,
                        End = rule.End,
                        StackLimit = 1,
                    });
                }
            }
            else if (goods.Item == 50 || (goods.Item >= 57 && goods.Item <= 62))
            {
                valid = valid &&
                        goods.Count == 1 &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period);
                trade.CargoIncrease = 16;
                trade.CargoRequiredCapacity = goods.Item == 50
                    ? (ushort)8
                    : (ushort)(24 + (goods.Item - 57) * 16);
            }
            else if (SpecialRewardGrantRules.CargoRewardCapacity(goods.Item) != 0)
            {
                valid = valid &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                        SpecialRewardGrantRules.AppendSpecialReward(services, goods.Item, goods.Count, 0, trade) == SpecialRewardResult.Applied;
            }
            else if (goods.Item == 821)
            {
                valid = valid &&
                        goods.Count == 1 &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period);
                trade.UnlockSkillStyle = true;
            }
            else if (goods.Item == 195)
            {
                // 技能风格固定券（goods=100167）：仅可在遗忘之契约（service_id=33）有效期内购买，
                // 购买后保留当前加点为最终技能、清除快照并提前终止遗忘之契约。
                valid = valid &&
                        goods.Count == 1 &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period);
                trade.CommitLetheSkillDecision = true;
            }
            else if (goods.Category == 5 ||
                     PremiumRules.ResolvePremiumPurchase(goods.Item, goods.Count, services.PremiumDefinitions(), out _))
            {
                PremiumPurchase resolvedPremium = default;
                valid = valid &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                        PremiumRules.ResolvePremiumPurchase(goods.Item, goods.Count, services.PremiumDefinitions(), out resolvedPremium);
                if (valid)
                {
                    trade.Premium = resolvedPremium;
                    // 旧版三契约（18 勇猛 / 19 守护 / 20 祝福 → premium type 9/10/11）：
                    // 道具说明承诺「购买此道具还可以获赠 50 个魔力果汁」+「补充 2 个复活币」，随开通一并发放。
                    // 其余会员类道具（冒险家礼包 9/11、成员店礼品 22/23 等）按 premiumlist [items]/[coin] 随赠。
                    bool perksOk = PremiumRules.IsLegacyFighterContract(goods.Item)
                        ? PremiumRules.AppendLegacyContractPerks(services, grants, trade)
                        : PremiumRules.AppendPremiumTokenPerks(services, services.PremiumDefinitions(), resolvedPremium.Kind, grants, trade);
                    if (!perksOk)
                    {
                        valid = false;
                        trade.Premium = default;
                        trade.RevivalCredit = 0;
                    }
                }
            }
            else if (goods.Category == 1)
            {
                valid = valid &&
                        goods.Item == 1 &&
                        selection.Option == byte.MaxValue &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period);
                trade.RevivalCredit = goods.Count;
            }
            else if (goods.Category == 4)
            {
                var ancestors = new HashSet<uint>();
                CashSelection extras = selection.Clone();
                valid = valid &&
                        CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                        CashPackageGrantRules.AppendCashPackageGrant(
                            services,
                            goods.Item,
                            1,
                            0,
                            now,
                            trade,
                            grants,
                            packageDisplay,
                            ancestors,
                            extras) &&
                        extras.ItemOptions.Count == 0 &&
                        extras.PackageChoices.Count == 0;
            }
            else
            {
                QuestItemGrant grant = new();
                // 点券礼包（[cera package]）与装扮随机礼包（[cera booster] 带 avatar 分组）不论挂在哪个分类，
                // 购买时都必须当场展开内容——否则盒子落到背包，这个客户端右键根本不发包，玩家永远打不开。
                if (IsCashPackageItem(goods.Item))
                {
                    var ancestors = new HashSet<uint>();
                    CashSelection extras = selection.Clone();
                    valid = valid &&
                            CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                            CashPackageGrantRules.AppendCashPackageGrant(
                                services,
                                goods.Item,
                                goods.Count,
                                0,
                                now,
                                trade,
                                grants,
                                packageDisplay,
                                ancestors,
                                extras) &&
                            extras.ItemOptions.Count == 0 &&
                            extras.PackageChoices.Count == 0;
                }
                else
                {
                    // 宠物胶囊（creature 装备子类型 2）：描述写明“购买时随机获得一只宠物（蛋状态）”，
                    // 胶囊只是商城展示道具，购买时直接按 [int data] 权重抽成对应宠物蛋发放。
                    uint deliverItem = goods.Item;
                    uint capsuleEgg = ResolveCreatureCapsulePurchaseEgg(goods.Item);
                    if (capsuleEgg != 0)
                    {
                        deliverItem = capsuleEgg;
                        DnfLog.Info(
                            "server",
                            $"Citris cash creature capsule goods={selection.Goods} capsule={goods.Item} egg={capsuleEgg} count={goods.Count}");
                    }
                    valid = valid &&
                            CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                            ItemRewardGrantRules.MakeItemRewardGrant(services, deliverItem, goods.Count, out grant) &&
                            (grant.Item.Space == 0 || grant.Item.Space == 7);
                    if (valid)
                        grants.Add(grant);
                }
            }

            if (valid)
            {
                // s255：活动 57「消费陷阱与拍卖行的保护费」—— 商城中售商品按 GM 设置的「X 折」或「上涨 X%」结算（点券与金币均按比例调整，留空则原价）。
                // 仅改变服务端实际扣费；客户端商品面板标价来自本地 PVF，仍显示原价，购买后聊天栏会提示实付金额。
                if (services.ActiveEventEffects(out EventEffects mallEvents) &&
                    mallEvents.ProtectionFee is { HasMallAdjust: true } mallCfg)
                {
                    uint oldCera = trade.CeraCost;
                    uint oldGold = goldCost;
                    trade.CeraCost = mallCfg.AdjustCurrency(oldCera);
                    goldCost = mallCfg.AdjustCurrency(oldGold);
                    if (trade.CeraCost != oldCera || goldCost != oldGold)
                    {
                        mallAdjustNote = $"[拍卖行保护费] 活动期间商城在售商品 {mallCfg.MallAdjustText()}：本商品原价"
                            + (oldCera > 0 ? $" {oldCera} 点券" : "")
                            + (oldCera > 0 && oldGold > 0 ? " +" : "")
                            + (oldGold > 0 ? $" {oldGold} 金币" : "")
                            + "，本次实付"
                            + (trade.CeraCost > 0 ? $" {trade.CeraCost} 点券" : "")
                            + (trade.CeraCost > 0 && goldCost > 0 ? " +" : "")
                            + (goldCost > 0 ? $" {goldCost} 金币" : "")
                            + "。";
                        DnfLog.Info("event",
                            $"event 57 mall adjust goods={selection.Goods} item={goods?.Item ?? 0} cera={oldCera}->{trade.CeraCost} gold={oldGold}->{goldCost} mode={mallCfg.MallMode} discountTenths={mallCfg.MallDiscountTenths} increase={mallCfg.MallIncreasePercent}");
                    }
                }

                // s258：活动 29「层层阻力，寸步难行」—— 商城消费点券手续费：被拉黑按层数加收点券（原价 × 手续费%，向上取整）
                if (services.ActiveEventEffects(out EventEffects stubbornMallEvents) && stubbornMallEvents.StubbornLayers is not null &&
                    trade.CeraCost > 0)
                {
                    uint stacks = services.Characters.GetBlacklistPoints(character.selectedCharacter.CharacterId);
                    uint feeCera = EventStubbornRules.MallCeraWithFee(trade.CeraCost, stacks);
                    if (feeCera != trade.CeraCost)
                    {
                        mallAdjustNote = (mallAdjustNote ?? string.Empty) +
                                         $"[层层阻力] 活动期间商城消费点券手续费 +{EventStubbornRules.StackedFeePercent(stubbornMallEvents.StubbornLayers.MallCeraFeePercent, stacks)}%：原价 {trade.CeraCost} 点券，本次实付 {feeCera} 点券。";
                        DnfLog.Info("event", $"event 29 mall cera fee character={character.selectedCharacter.CharacterId} stacks={stacks} cera={trade.CeraCost}->{feeCera}");
                        trade.CeraCost = feeCera;
                    }
                }

                // 玩家在「装扮套装属性设置」窗口里逐件点选的属性（CMD67 itemOptionCount 段）优先；
                // 只有客户端没上送选项时（[cera booster] 随机礼包）才套用 avopt 定选。
                if (selection.ItemOptions.Count == 0 && !rareVoucherItem)
                    applyPreferredAvatarOption(grants);
                StoreItemResult result = services.Characters.TradeItems(
                    character.selectedCharacter.CharacterId,
                    paymentItems,
                    paymentCounts,
                    [],
                    goldCost,
                    0,
                    grants,
                    delivered,
                    consumed,
                    out gold,
                    trade);

                purchased = result == StoreItemResult.Ok;
                error = result == StoreItemResult.Full
                    ? (byte)4
                    : trade.FundsFailure == TradeFundsFailure.Cera
                        ? (byte)11
                        : trade.FundsFailure == TradeFundsFailure.Gold
                            ? (byte)10
                            : (byte)1;
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        bool Send(byte type, ushort opcode, byte[] body)
        {
            var outFrame = new WireFrame
            {
                Type = type,
                ProtocolId = opcode,
                Body = body,
            };
            byte[] bytes = codec.EncodeServer(outFrame);
            return TcpServer.SendAll(client, bytes);
        }

        if (purchased)
        {
            // s263：活动 49「开始注重打扮」—— 成功购买高级时装后累计，每 2 件随机赠 1 张装扮兑换券（系统邮件）
            if (highAvatarPieces > 0)
                services.NotifyHighAvatarPurchased(character.selectedCharacter.CharacterId, highAvatarPieces);

            if (trade.UnlockSkillStyle)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
                    return DispatchResult.Disconnect;
                refreshTownPresence(true);
            }

            if (consumed.Count > 0 && !syncTradeInventory(consumed, gold))
                return DispatchResult.Disconnect;

            if (trade.CargoCapacity != 0)
            {
                var capacity = new ByteBuffer(4);
                capacity.U16(7);
                capacity.U16(trade.CargoCapacity);
                if (!Send(0, (ushort)ServerNotification.PREMIUM, capacity.Raw()))
                    return DispatchResult.Disconnect;
                character.syncedCargoCapacity = trade.CargoCapacity;
            }

            if ((trade.Premium.Kind != 0 || trade.RewardPremiums.Count > 0 || trade.CommitLetheSkillDecision) && !syncPremiums(true))
                return DispatchResult.Disconnect;

            if (trade.LetheSnapshotCreated &&
                !Send(0, (ushort)ServerNotification.LETHE_CONTRACT_NOTICE, [2]))
            {
                return DispatchResult.Disconnect;
            }

            character.selectedCharacter.Gold = gold;
            character.selectedCharacter.RevivalCoins = trade.RevivalBalance;

            if (trade.Premium.Kind is (ushort)PremiumKind.AttackFighter or (ushort)PremiumKind.DefenseFighter or (ushort)PremiumKind.MagicDefenseFighter)
            {
                // 旧版三契约开通：重新读角色（SQL 计算列 InventoryLimitPremium 生效）并下发属性，
                // 让客户端「重量」条上限立刻 +50%、装备越级穿戴判定刷新。
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                    !sendUpdatedStats())
                {
                    return DispatchResult.Disconnect;
                }
            }

            // id=17「商城奖励」自定义模拟：点券商城消费按参数% 返还点券（直接入账并刷新余额）。
            if (trade.CeraCost > 0 && services.ActiveEventEffects(out EventEffects rebateEvents) && rebateEvents.ShopRebatePercent > 0)
            {
                uint rebate = (uint)Math.Min(uint.MaxValue, (ulong)trade.CeraCost * rebateEvents.ShopRebatePercent / 100);
                if (rebate > 0 && services.Characters.GrantGmCera(accountId, rebate, out uint rebateBalance))
                {
                    trade.CeraBalance = rebateBalance;
                    DnfLog.Info("event", $"shop rebate applied account={accountId} cost={trade.CeraCost} rebate={rebate} percent={rebateEvents.ShopRebatePercent}");
                }
            }

            var cera = new ByteBuffer(5);
            cera.U8(1);
            cera.U32(trade.CeraBalance);
            if (!Send(0, (ushort)ServerNotification.CERA, cera.Raw()))
                return DispatchResult.Disconnect;

            bool hasCreatureDelivered = false;
            for (int i = 0; i < delivered.Count; i++)
            {
                if (delivered[i].Space == 7)
                {
                    hasCreatureDelivered = true;
                    break;
                }
            }

            if (hasCreatureDelivered && !syncCreatureInventory())
                return DispatchResult.Disconnect;

            List<CharacterItem> inventory = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            ReadOnlySpan<byte> spaces = [0, 1, 7];
            foreach (byte space in spaces)
            {
                List<CharacterItem> updated = space == 0
                    ? InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)
                    : [];

                for (int i = 0; i < inventory.Count; i++)
                {
                    CharacterItem item = inventory[i];
                    if (item.Space != space)
                        continue;

                    bool matched = false;
                    for (int d = 0; d < delivered.Count; d++)
                    {
                        if (delivered[d].Space == item.Space && delivered[d].SlotIndex == item.SlotIndex)
                        {
                            matched = true;
                            break;
                        }
                    }

                    if (matched)
                        updated.Add(item);
                }

                if (updated.Count > 0 &&
                    !Send(0, (ushort)ServerNotification.UPDATE_ITEM_LIST, InventoryPackets.BuildInventorySync(space, updated)))
                {
                    return DispatchResult.Disconnect;
                }
            }
        }

        IReadOnlyList<(uint Item, uint Count)> rewards = purchased && goods is { Category: 4 }
            ? packageDisplay
            : [];

        byte[] reply = CashShopRules.CashPurchaseReply(
            purchased,
            error,
            goods?.Category ?? uint.MaxValue,
            selection.Goods,
            rewards,
            ordinal,
            total);

        DnfLog.Info(
            "server",
            $"Citris cash purchase account={accountId} character={character.selectedCharacter.CharacterId} goods={selection.Goods} category={(goods?.Category ?? uint.MaxValue)} option={selection.Option} period={selection.Period} rare={(rareVoucherItem ? 1u : 0u)} committed={(purchased ? 1u : 0u)} cera={trade.CeraCost} remaining={(purchased ? trade.CeraBalance : 0u)} countdown={(countdown ? 1u : 0u)} error={(purchased ? (byte)0 : error)} dungeon={dungeon.activeDungeonId} dead={(dungeon.characterDead ? 1u : 0u)} loading={(dungeon.dungeonLoadingPending ? 1u : 0u)}");

        if (purchased && goods is not null && goods.Category != 0 &&
            selection.ItemOptions.Count == 0 &&
            character.avatarPreferredOption < 0 &&
            AvatarOptionGateRules.RequiresChoice(services, goods.Item))
        {
            // 随机礼包（[cera booster]）没有客户端属性设置窗口：本次按礼包权重随机发了属性，
            // 提示玩家还可以先用 avopt 定选（绝不拦截交易本身）。
            if (!sendChat(0, $"已购买礼包（goods={selection.Goods}）：该随机礼包装扮属性已按礼包权重随机发放。如需指定属性：聊天框输入 avopt list 查看属性表 → avopt 序号 定选（如 avopt 3）→ 再购买；avopt random 恢复随机。"))
                return DispatchResult.Disconnect;
        }

        if (rareVoucherMissing && !purchased)
        {
            // s163：稀有装扮只能用兑换券兑换，但背包里没有 2681594 → 客户端只会弹通用「请求购买信息错误」，
            // 这里在聊天栏说明原因（本次不扣任何点券/金币）。
            if (!sendChat(0, "[稀有装扮兑换] 兑换稀有装扮需要 1 张「稀有装扮兑换券」（背包→消耗品），当前背包中没有；请先获取兑换券后再到商城购买。"))
                return DispatchResult.Disconnect;
        }
        else if (purchased && rareVoucherItem)
        {
            if (!sendChat(0, $"[稀有装扮兑换] 已消耗 1 张稀有装扮兑换券，兑换获得稀有装扮 1 件（已放入装扮栏，属性序号 {selection.Option}）。"))
                return DispatchResult.Disconnect;
        }
        else if (purchased && !string.IsNullOrEmpty(mallAdjustNote))
        {
            if (!sendChat(0, mallAdjustNote))
                return DispatchResult.Disconnect;
        }

        return Send(1, (ushort)ClientCommand.BUY_CERASHOP_ITEM, reply)
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }

    /// <summary>
    /// 宠物胶囊（creature / [sub type] 2）在商城购买时按 [int data] 权重抽奖励宠物蛋；
    /// 不是胶囊或抽奖失败返回 0（调用方保持原商品 itemId 发放）。
    /// </summary>
    /// <summary>
    /// 判断商品是否是「购买时必须当场展开」的点券礼包/装扮随机礼包：
    /// [cera package]（无 [package data selection]）或 [cera booster] 且带 [avatar]/[special avatar] 分组。
    /// 这类盒子一旦落进背包，客户端右键不发包，玩家就打不开了。
    /// </summary>
    private bool IsCashPackageItem(uint item)
    {
        if (services.Pvf is null || !services.StackableList.TryGetValue(item, out string? path))
            return false;

        string script = services.Pvf.ReadText("stackable/" + path);
        var fields = ItemScriptSectionHelpers.ReadQuestFields(script);
        var types = ItemScriptSectionHelpers.QuestValues(fields, "[stackable type]");
        if (types.Count == 0)
            return false;

        if (types[0] == "`[cera package]`" && !fields.ContainsKey("[package data selection]"))
            return true;

        return types[0] == "`[cera booster]`" &&
               PackageRewardRules.ReadBoosterGroups(script, out List<BoosterGroup> groups) &&
               groups.Exists(g => g.Avatar);
    }

    private uint ResolveCreatureCapsulePurchaseEgg(uint itemId)
    {
        if (services.Pvf is null || itemId == 0 || !services.EquipmentList.TryGetValue(itemId, out string? path))
            return 0;

        string text = services.Pvf.ReadText("equipment/" + path);
        CreatureEquipmentRule rule = CreatureRules.ReadCreatureEquipment(text);
        if (rule.Subtype != 2)
            return 0;

        List<(uint Item, uint Weight)> rewards = CreatureRules.ReadCreatureCapsuleRewards(text);
        if (rewards.Count == 0)
            return 0;

        uint total = 0;
        foreach ((uint _, uint weight) in rewards)
            total += weight;
        if (total == 0)
            return 0;

        uint roll = (uint)Random.Shared.NextInt64(0, total);
        foreach ((uint item, uint weight) in rewards)
        {
            if (roll < weight)
                return item != itemId && services.EquipmentList.ContainsKey(item) ? item : 0;
            roll -= weight;
        }
        return 0;
    }

    internal DispatchResult giftCashSelection(string recipientRawName, CashSelection selection, uint ordinal, uint total)
    {
        var catalog = services.CashShopGoods();
        catalog.TryGetValue(selection.Goods, out CashGoods? goods);

        byte error = goods is not null ? (byte)1 : (byte)21;
        bool gifted = false;
        var trade = new AccountTrade { AccountId = accountId };
        var giftItems = new List<CharacterItem>();
        DungeonSessionState dungeon = character.dungeon;

        bool isGm = services.Characters.GmEnabled(accountId);

        if (goods is not null &&
            goods.Medal == 0 &&
            goods.Gold == 0 &&
            (goods.Category == 0 || goods.Cera > 0) &&
            selection.Payment == 0 &&
            dungeon.activeDungeonId == 0 &&
            CashShopRules.IsCashShopPurchaseState(dungeon.characterDead, dungeon.dungeonLoadingPending) &&
            (isGm || (!goods.GiftDisallowed && goods.Sticker != 99 && goods.LimitGroup == 0)))
        {
            if (!services.Characters.FindMailRecipient(recipientRawName, out CharacterRecord recipient, out bool foundRecipient))
            {
                error = 1;
            }
            else if (!foundRecipient || recipient.Job >= 7)
            {
                error = 21;
            }
            else if (recipient.CharacterId == character.selectedCharacter.CharacterId)
            {
                error = 7;
            }
            else
            {
                bool valid = goods.Category == 4 || (selection.ItemOptions.Count == 0 && selection.PackageChoices.Count == 0);
                trade.CeraCost = goods.Cera;
                trade.LimitGroup = goods.LimitGroup;
                long now = UnixNow();

                if (goods.Category == 0)
                {
                    ItemDefinition rule = services.ResolveItemDefinition(goods.Item);
                    AvatarPurchase avatar = default;
                    valid = valid &&
                            services.Pvf is not null &&
                            rule.Valid &&
                            !rule.Stackable &&
                            rule.Space == 1 &&
                            services.EquipmentList.TryGetValue(goods.Item, out string? equipPath) &&
                            AvatarShopRules.ReadAvatarPurchase(
                                services.Pvf.ReadText("equipment/" + equipPath),
                                selection,
                                goods.Period,
                                now,
                                out avatar) &&
                            avatar.Gold == 0 &&
                            avatar.Cera > 0;

                    if (valid)
                    {
                        trade.CeraCost = avatar.Cera;
                        giftItems.Add(new CharacterItem
                        {
                            ItemKey = goods.Item,
                            Space = 1,
                            ItemCount = 1,
                            Durability = avatar.Option,
                            ExpiresAt = avatar.ExpiresAt,
                            AvatarSockets = avatar.Sockets is { Length: 30 }
                                ? (byte[])avatar.Sockets.Clone()
                                : new byte[30],
                        });
                    }
                }
                else if (goods.Category == 1)
                {
                    valid = valid &&
                            goods.Item == 1 &&
                            goods.Count > 0 &&
                            selection.Option == byte.MaxValue &&
                            CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period);
                    if (valid)
                    {
                        giftItems.Add(new CharacterItem
                        {
                            ItemKey = 1,
                            Space = 0,
                            ItemCount = goods.Count,
                        });
                    }
                }
                else if (goods.Category == 5 ||
                         PremiumRules.ResolvePremiumPurchase(goods.Item, goods.Count, services.PremiumDefinitions(), out _) ||
                         SpecialRewardGrantRules.CargoRewardCapacity(goods.Item) != 0)
                {
                    var probeTrade = new AccountTrade { AccountId = accountId };
                    valid = valid &&
                            CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                            SpecialRewardGrantRules.AppendSpecialReward(services, goods.Item, goods.Count, 0, probeTrade) == SpecialRewardResult.Applied;
                    if (valid)
                    {
                        giftItems.Add(new CharacterItem
                        {
                            ItemKey = goods.Item,
                            Space = 0,
                            ItemCount = goods.Count,
                        });
                    }
                }
                else if (goods.Category == 4)
                {
                    var ancestors = new HashSet<uint>();
                    var packageGrants = new List<QuestItemGrant>();
                    var packageDisplay = new List<(uint Item, uint Count)>();
                    var probeTrade = new AccountTrade { AccountId = accountId };
                    CashSelection extras = selection.Clone();
                    valid = valid &&
                            CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                            CashPackageGrantRules.AppendCashPackageGrant(
                                services,
                                goods.Item,
                                1,
                                0,
                                now,
                                probeTrade,
                                packageGrants,
                                packageDisplay,
                                ancestors,
                                extras) &&
                            extras.ItemOptions.Count == 0 &&
                            extras.PackageChoices.Count == 0 &&
                            probeTrade.Premium.Kind == 0 &&
                            probeTrade.RewardPremiums.Count == 0 &&
                            probeTrade.RevivalCredit == 0 &&
                            probeTrade.CargoIncrease == 0 &&
                            probeTrade.CargoTargetCapacity == 0 &&
                            packageGrants.Count > 0 &&
                            packageGrants.Count <= 36;
                    if (valid)
                    {
                        for (int i = 0; i < packageGrants.Count; i++)
                            giftItems.Add(packageGrants[i].Item.Clone());
                    }
                }
                else
                {
                    QuestItemGrant grant = new();
                    uint deliverItem = goods.Item;
                    uint capsuleEgg = ResolveCreatureCapsulePurchaseEgg(goods.Item);
                    if (capsuleEgg != 0)
                        deliverItem = capsuleEgg;
                    valid = valid &&
                            CashShopRules.IsCashNonAvatarSelection(selection.Option, selection.Period) &&
                            ItemRewardGrantRules.MakeItemRewardGrant(services, deliverItem, goods.Count, out grant) &&
                            (grant.Item.Space == 0 || grant.Item.Space == 7);
                    if (valid)
                        giftItems.Add(grant.Item.Clone());
                }

                // s258：活动 29 —— 赠送给好友同样按赠送者（付款方）的黑名单层数加收商城点券手续费
                if (valid && services.ActiveEventEffects(out EventEffects stubbornGiftEvents) && stubbornGiftEvents.StubbornLayers is not null &&
                    trade.CeraCost > 0)
                {
                    uint stacks = services.Characters.GetBlacklistPoints(character.selectedCharacter.CharacterId);
                    uint feeCera = EventStubbornRules.MallCeraWithFee(trade.CeraCost, stacks);
                    if (feeCera != trade.CeraCost)
                    {
                        DnfLog.Info("event", $"event 29 mall cera fee (gift) character={character.selectedCharacter.CharacterId} stacks={stacks} cera={trade.CeraCost}->{feeCera}");
                        trade.CeraCost = feeCera;
                    }
                }

                if (valid && giftItems.Count > 0)
                {
                    long serial = Interlocked.Increment(ref _mailSerial);
                    trade.CashGift = new CashGiftTrade
                    {
                        Recipient = recipient.Name,
                        RequestKey = $"{MailNonce}:{serial}",
                        Items = giftItems,
                    };

                    var delivered = new List<CharacterItem>();
                    var consumed = new List<CharacterItem>();
                    StoreItemResult result = services.Characters.TradeItems(
                        character.selectedCharacter.CharacterId,
                        [],
                        [],
                        [],
                        0,
                        0,
                        [],
                        delivered,
                        consumed,
                        out _,
                        trade);

                    gifted = result == StoreItemResult.Ok;
                    error = trade.FundsFailure == TradeFundsFailure.Cera ? (byte)11 : (byte)1;
                }
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        bool Send(byte type, ushort opcode, byte[] body)
        {
            var outFrame = new WireFrame
            {
                Type = type,
                ProtocolId = opcode,
                Body = body,
            };
            byte[] bytes = codec.EncodeServer(outFrame);
            return TcpServer.SendAll(client, bytes);
        }

        if (gifted)
        {
            var cera = new ByteBuffer(5);
            cera.U8(1);
            cera.U32(trade.CeraBalance);
            if (!Send(0, (ushort)ServerNotification.CERA, cera.Raw()))
                return DispatchResult.Disconnect;
        }

        byte[] reply = CashShopRules.CashPurchaseReply(
            gifted,
            error,
            goods?.Category ?? uint.MaxValue,
            selection.Goods,
            [],
            ordinal,
            total,
            mode: 1);

        DnfLog.Info(
            "server",
            $"Citris cash gift account={accountId} character={character.selectedCharacter.CharacterId} goods={selection.Goods} category={(goods?.Category ?? uint.MaxValue)} committed={(gifted ? 1u : 0u)} cera={trade.CeraCost} remaining={(gifted ? trade.CeraBalance : 0u)} error={(gifted ? (byte)0 : error)}");

        return Send(1, (ushort)ClientCommand.BUY_CERASHOP_ITEM, reply)
            ? DispatchResult.Continue
            : DispatchResult.Disconnect;
    }
}
