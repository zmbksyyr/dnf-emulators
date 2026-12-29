namespace Citris60.Server;

/// <summary>
/// 装扮镶嵌徽章、装扮分解、装扮打孔与装扮合成器处理器
/// （1:1 对应 C++ handlers/avatar_compound.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_USE_AVATAR_EMBLEM(WireFrame frame)
    {
        // Citris ABB B60: U16 avatar slot, U32 key, U8 count; 每项 U16 emblem bag slot, U32 key, U8 socket index。
        bool committed = false;
        ushort slot = 0;
        byte error = 17;
        var emblems = new List<CharacterItem>();
        var amounts = new List<uint>();
        int count = frame.Body.Length >= 7 ? frame.Body[6] : 0;

        if (count > 0 &&
            count <= 5 &&
            RequestPackets.CommerceRequestLength(frame.Body, 7 + count * 7) &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null)
        {
            slot = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
            uint key = BinaryHelpers.RdU32(frame.Body.AsSpan(2, 4));
            List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);

            CharacterItem? avatar = null;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Space == 1 && rows[i].SlotIndex == slot && rows[i].ItemKey == key)
                {
                    avatar = rows[i];
                    break;
                }
            }

            if (avatar is not null)
            {
                byte[] sockets = avatar.AvatarSockets is { Length: 30 }
                    ? (byte[])avatar.AvatarSockets.Clone()
                    : new byte[30];
                uint selected = 0;
                bool valid = true;

                for (int n = 0; n < count && valid; n++)
                {
                    ReadOnlySpan<byte> entry = frame.Body.AsSpan(7 + n * 7, 7);
                    ushort bag = BinaryHelpers.RdU16(entry[..2]);
                    uint emblemKey = BinaryHelpers.RdU32(entry.Slice(2, 4));
                    uint socket = entry[6];

                    CharacterItem? item = null;
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (rows[i].Space == 0 && rows[i].SlotIndex == bag && rows[i].ItemKey == emblemKey)
                        {
                            item = rows[i];
                            break;
                        }
                    }

                    ItemDefinition definition = services.ResolveItemDefinition(emblemKey);
                    if (socket >= 5 ||
                        (selected & (1u << (int)socket)) != 0 ||
                        item is null ||
                        !definition.Valid ||
                        !definition.Stackable ||
                        definition.Begin != 169 ||
                        !services.StackableList.TryGetValue(emblemKey, out string? path))
                    {
                        valid = false;
                        break;
                    }

                    ushort mask = AvatarSocketRules.ReadAvatarEmblemTargets(services.Pvf.ReadText("stackable/" + path));
                    int socketOffset = (int)socket * 6;
                    ushort type = BinaryHelpers.RdU16(sockets.AsSpan(socketOffset, 2));
                    if (type == 0 ||
                        (mask & type) == 0 ||
                        BinaryHelpers.RdU32(sockets.AsSpan(socketOffset + 2, 4)) == emblemKey)
                    {
                        valid = false;
                        break;
                    }

                    selected |= 1u << (int)socket;
                    BinaryHelpers.WrU32(sockets.AsSpan(socketOffset + 2, 4), emblemKey);

                    int heldIdx = emblems.FindIndex(x => x.SlotIndex == bag);
                    if (heldIdx < 0)
                    {
                        emblems.Add(item);
                        amounts.Add(1);
                    }
                    else
                    {
                        amounts[heldIdx]++;
                    }
                }

                if (valid)
                {
                    committed = services.Characters.InlayAvatarEmblems(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        avatar,
                        emblems,
                        amounts,
                        sockets);
                }
            }
        }

        var body = new ByteBuffer(4 + emblems.Count * 6);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            // 410E90 case D6 对堆叠直接调用 SetCount（剩余总量），而非 ConsumeCount。
            body.U8((byte)emblems.Count);
            for (int i = 0; i < emblems.Count; i++)
            {
                body.U16((ushort)emblems[i].SlotIndex);
                body.U32(emblems[i].ItemCount - amounts[i]);
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.USE_AVATAR_EMBLEM,
            Body = body.Raw(),
        };
        var bytes = new List<byte>(codec.EncodeServer(reply));

        if (committed)
        {
            List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            var updated = new List<CharacterItem>(1);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Space == 1 && rows[i].SlotIndex == slot)
                    updated.Add(rows[i]);
            }

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(1, updated),
            };
            bytes.AddRange(codec.EncodeServer(notice));
        }

        DnfLog.Info(
            "server",
            $"Citris emblem inlay character={character.selectedCharacter.CharacterId} slot={slot} count={count} committed={(committed ? 1 : 0)}");

        return TcpServer.SendAll(client, bytes.ToArray()) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_DISJOINT_AVATAR(WireFrame frame)
    {
        bool committed = false;
        byte error = 17;
        ushort slot = 0;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        bool disjointRare = false;
        uint disjointEyes = 0;
        uint disjointSouls = 0;

        if (RequestPackets.CommerceRequestLength(frame.Body, 6) &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null)
        {
            slot = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
            uint key = BinaryHelpers.RdU32(frame.Body.AsSpan(2, 4));
            List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);

            CharacterItem? item = null;
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Space == 1 && rows[i].SlotIndex == slot && rows[i].ItemKey == key)
                {
                    item = rows[i];
                    break;
                }
            }

            if (item is not null && services.EquipmentList.TryGetValue(key, out string? eqPath))
            {
                string text = services.Pvf.ReadText("equipment/" + eqPath);
                ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(text);
                EquipmentRule rule = EquipmentRules.ReadEquipmentRule(text);

                if (info.ImpossibleDisjoint)
                {
                    error = 17;
                }
                else if (item.ExpiresAt != 0)
                {
                    error = 23;
                }
                else if (info.Grade < 1 || info.Grade > 3)
                {
                    error = 19;
                }
                else if (rule.Valid && rule.Slot <= 8)
                {
                    // s181 时装分解：不再给徽章，按稀有/非稀有给宇宙之眼 + 灿烂的宇宙灵魂。
                    disjointRare = AvatarDisjointRules.IsRareAvatar(info);
                    AvatarDisjointRules.AvatarDisjointReward reward = AvatarDisjointRules.Roll(disjointRare, Random.Shared);
                    disjointEyes = reward.Eyes;
                    disjointSouls = reward.Souls;

                    var grants = new List<QuestItemGrant>();
                    bool valid =
                        ItemRewardGrantRules.AppendItemRewardGrants(services, AvatarDisjointRules.UniverseEye, reward.Eyes, grants) &&
                        ItemRewardGrantRules.AppendItemRewardGrants(services, AvatarDisjointRules.BrilliantSoul, reward.Souls, grants);

                    if (valid)
                    {
                        var owner = new AccountTrade { AccountId = accountId };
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
                            out _,
                            owner);

                        committed = result == StoreItemResult.Ok;
                        error = result == StoreItemResult.Full ? (byte)4 : (byte)22;
                    }
                }
            }
        }

        var body = new ByteBuffer(8 + delivered.Count * 9);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            body.U16(slot);
            body.U16((ushort)delivered.Count);
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem row = delivered[i];
                body.U8((byte)row.SlotIndex);
                body.U32(row.ItemKey);
                body.U32(row.ItemCount);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = 215,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris avatar disjoint character={character.selectedCharacter.CharacterId} slot={slot} committed={(committed ? 1 : 0)} rewards={delivered.Count} rare={(disjointRare ? 1 : 0)} eyes={disjointEyes} souls={disjointSouls} error={(committed ? 0 : error)}");

        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_ADD_AVATAR_SOCKET(WireFrame frame)
    {
        bool committed = false;
        byte error = 17;
        ushort slot = 0;
        ushort toolSlot = 0;

        if (RequestPackets.CommerceRequestLength(frame.Body, 8) &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null)
        {
            slot = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
            uint key = BinaryHelpers.RdU32(frame.Body.AsSpan(2, 4));
            toolSlot = BinaryHelpers.RdU16(frame.Body.AsSpan(6, 2));

            List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? avatar = null;
            CharacterItem? tool = null;
            for (int i = 0; i < rows.Count; i++)
            {
                CharacterItem row = rows[i];
                if (avatar is null && row.Space == 1 && row.SlotIndex == slot && row.ItemKey == key)
                    avatar = row;
                if (tool is null && row.Space == 0 && row.SlotIndex == toolSlot)
                    tool = row;
            }

            if (avatar is null)
            {
                error = 4;
            }
            else if (tool is null)
            {
                error = 22;
            }
            else if (!ItemScriptSectionHelpers.AllZero(avatar.AvatarSockets))
            {
                error = 19;
            }
            else if (services.EquipmentList.TryGetValue(key, out string? eqPath) &&
                     services.StackableList.TryGetValue(tool.ItemKey, out string? toolPath))
            {
                string equ = services.Pvf.ReadText("equipment/" + eqPath);
                string stk = services.Pvf.ReadText("stackable/" + toolPath);
                ItemCommerce a = PvfScriptHelpers.ReadItemCommerce(equ);
                ItemCommerce b = PvfScriptHelpers.ReadItemCommerce(stk);
                EquipmentRule rule = EquipmentRules.ReadEquipmentRule(equ);
                List<string> tokens = PvfScriptHelpers.ItemScriptTokens(equ);

                bool clone = false;
                for (int i = 0; i + 1 < tokens.Count; i++)
                {
                    if (tokens[i] == "[clear avatar]")
                        clone = tokens[i + 1] == "1";
                }

                // Citris 原生打孔对话框 (0xA27200) 显式选择物品 7421，其早期 PVF 未带 A66 的 action type 标签。
                bool drill = AvatarSocketRules.ReadAvatarDrillAction(stk, out uint mode);
                if (!drill && tool.ItemKey == 7421)
                {
                    mode = 2;
                    drill = true;
                }

                if (!drill)
                {
                    error = 4;
                }
                else if (a.Valid &&
                         b.Valid &&
                         a.Grade == b.Grade &&
                         rule.Valid &&
                         rule.Slot < 8 &&
                         (mode == 2 || ((mode == 1) == clone)) &&
                         AvatarSocketRules.ReadAvatarSocketPlan(equ, out byte[] plan))
                {
                    committed = services.Characters.AddAvatarSockets(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        avatar,
                        tool,
                        plan);
                }
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        if (committed)
        {
            List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            var updated = new List<CharacterItem>(1);
            for (int i = 0; i < rows.Count; i++)
            {
                if (rows[i].Space == 1 && rows[i].SlotIndex == slot)
                    updated.Add(rows[i]);
            }

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(1, updated),
            };
            byte[] noticeBytes = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, noticeBytes))
                return DispatchResult.Disconnect;
        }

        var body = new ByteBuffer(5);
        body.U8(committed ? (byte)1 : (byte)0);
        if (committed)
        {
            body.U16(slot);
            body.U16(toolSlot);
        }
        else
        {
            body.U8(error);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = 219,
            Body = body.Raw(),
        };
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris avatar socket character={character.selectedCharacter.CharacterId} slot={slot} tool={toolSlot} committed={(committed ? 1 : 0)} error={(committed ? 0 : error)}");

        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>s225：合成必中稀有池候选件的「真实部位」校验——装备 [equipment type] 换出的 EquipmentRule.Slot 必须等于合成部位。</summary>
    private bool PeakRareAvatarSlotOk(uint itemId, ushort slot)
    {
        if (services.Pvf is null || !services.EquipmentList.TryGetValue(itemId, out string? path))
            return false;
        EquipmentRule rule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + path));
        return rule.Valid && rule.Slot == slot;
    }

    internal DispatchResult Handle_COMPOUND_AVATAR(WireFrame frame)
    {
        byte error = 17;
        bool committed = false;
        string why = "outer-cond";   // s224 诊断：error 23 的具体失败点
        int composePct = -1;   // s226 模块5 合成必中率 %（-1=关闭按原概率；0=永不出稀有（强制普通池）；1..99=按该概率出稀有；100=必中；方法级，日志用）
        int eventComposePct = -1;   // s232 活动 59「天空套的合同旅途」全服天空套（稀有装扮）合成率 %（-1=系统合成率不干预；0..100 字面成功率；方法级，日志用）
        bool composeFreeUsed = false;   // s238 本次合成是否走「免金币免材料」（方法级，日志用）
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        long now = UnixNow();

        if (AvatarCompoundRules.ReadAvatarCompoundRequest(frame.Body, out AvatarCompoundRequest request) &&
            (request.Mode == 0 || request.Mode == 1) &&
            services.Pvf is not null &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.dungeon.activeDungeonId == 0)
        {
            if (!services.Characters.GmEffectPending(accountId, character.selectedCharacter.CharacterId, 3, out bool guaranteedRare))
                return DispatchResult.Disconnect;
            // 2026-12-23 s185 巅峰模式「模块5 · 合成必中」：长期生效标记（不消耗一次性 GM 效果；不设 RequireGm）
            // 2026-12-24 s212：改刻度尺百分比 0–100（0=关闭走原概率；100=必中）
            // 2026-12-24 s226：composePct 字面语义 —— -1=关闭；0=0%（永不出稀有，强制普通池）；1..99=按概率走巅峰稀有池；100=必中
            // 2026-12-24 s234：活动 59「天空套的合同旅途」开启期间管家模块5 锁定 —— 不采用管家百分比（强制 -1），全服只按活动 59 生效
            // （活动开启时管家修改本就无法保存）；活动 59 关闭后管家模块5 才重新可用。不含 GM 一次性必中（guaranteedRare）
            bool composeEventOn = services.IsEventActive(EventComposeRateRules.EventId);
            bool composeEventActive = !guaranteedRare && composeEventOn;
#if VANILLA
            composePct = -1;
#else
            composePct = composeEventActive
                ? -1
                : services.Qol.PeakComposePercent(character.selectedCharacter.CharacterId);
#endif
            // s232 活动 59「天空套的合同旅途」：全服天空套（稀有装扮）合成率（0..100 字面成功率：0 = 永不出稀有，100 = 必中稀有；-1 = 系统合成率不干预）
            if (composeEventActive &&
                services.ActiveEventEffects(out EventEffects composeEvents) &&
                composeEvents.ComposeRarePercent >= 0)
            {
                eventComposePct = composeEvents.ComposeRarePercent;
            }
            // s238：免金币免材料（装扮合成不扣金币、不扣装扮合成器；合成器槽可空/数量不足也放行）—— 活动 59 开启时以活动复选框为准（管家已锁定），否则看管家模块5
            bool composeFreeApply = false;
            if (!guaranteedRare)
            {
                if (composeEventOn)
                {
                    if (services.ActiveEventEffects(out EventEffects composeFreeEv))
                        composeFreeApply = composeFreeEv.ComposeFreeCost;
                }
                else
                {
#if !VANILLA
                    composeFreeApply = services.Qol.PeakComposeFree(character.selectedCharacter.CharacterId);
#endif
                }
            }
            composeFreeUsed = composeFreeApply;

            int ratePct = composePct >= 0 ? composePct : eventComposePct;
            bool peakRare = ratePct > 0 && (ratePct >= 100 || Random.Shared.Next(100) < ratePct);
            bool peakNoRare = ratePct == 0;
            bool forcedRare = guaranteedRare || peakRare;

            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? Find(byte space, ushort slot)
            {
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Space == space && items[i].SlotIndex == slot)
                        return items[i];
                }
                return null;
            }

            CharacterItem? first = Find(1, request.FirstSlot);
            CharacterItem? second = Find(1, request.SecondSlot);
            CharacterItem? tool = Find(0, request.ToolSlot);
            var equipment = services.EquipmentList;
            why = "ok";

            if (first is not null &&
                second is not null &&
                (tool is not null || composeFreeApply) &&
                first.ItemKey == request.FirstItem &&
                second.ItemKey == request.SecondItem &&
                equipment.TryGetValue(first.ItemKey, out string? firstPath) &&
                equipment.TryGetValue(second.ItemKey, out string? secondPath))
            {
                string firstText = services.Pvf.ReadText("equipment/" + firstPath);
                string secondText = services.Pvf.ReadText("equipment/" + secondPath);
                EquipmentRule firstRule = EquipmentRules.ReadEquipmentRule(firstText);
                EquipmentRule secondRule = EquipmentRules.ReadEquipmentRule(secondText);
                ItemCommerce firstInfo = PvfScriptHelpers.ReadItemCommerce(firstText);
                ItemCommerce secondInfo = PvfScriptHelpers.ReadItemCommerce(secondText);

                string ancientIndexText = tool is not null ? services.Pvf.ReadText($"etc/ancient_compound_avatar/{tool.ItemKey}.etc") : string.Empty;
                bool isAncientCube = !string.IsNullOrEmpty(ancientIndexText);
                string tablePrefix = isAncientCube ? "etc/ancient_compound_avatar/" : "etc/";
                Dictionary<uint, string> index = PvfScriptHelpers.ParseItemList(
                    isAncientCube ? ancientIndexText : services.Pvf.ReadText("etc/compoundavatar.etc"));
                uint job = character.selectedCharacter.Job;

                if (job < 7 &&
                    index.TryGetValue(job + 1, out string? tablePath) &&
                    firstRule.Valid &&
                    secondRule.Valid &&
                    firstRule.Slot < 8 &&
                    firstRule.Slot == secondRule.Slot &&
                    (firstRule.Jobs & (1u << (int)job)) != 0 &&
                    (secondRule.Jobs & (1u << (int)job)) != 0 &&
                    firstInfo.Valid &&
                    secondInfo.Valid &&
                    firstInfo.Rarity <= 1 &&
                    secondInfo.Rarity <= 1 &&
                    firstInfo.Grade == secondInfo.Grade &&
                    (first.ExpiresAt == 0) == (second.ExpiresAt == 0) &&
                    (first.ExpiresAt == 0 || (first.ExpiresAt > now + 5 && second.ExpiresAt > now + 5)))
                {
                    AvatarCompoundRule rule = AvatarCompoundRules.ReadAvatarCompoundRule(services.Pvf.ReadText(tablePrefix + tablePath));
                    AvatarCompoundPart part = rule.Parts[firstRule.Slot];
                    bool upper = !isAncientCube && request.Mode == 1;
                    var materials = upper ? rule.UpperMaterials : rule.Materials;

                    bool valid = rule.Valid &&
                                 (firstInfo.Grade == rule.Grade || firstInfo.Grade == rule.UpperGrade) &&
                                 part.Rare.Count > 0 &&
                                 part.Normal.Count > 0 &&
                                 materials.Count == 1 &&
                                 (composeFreeApply ||
                                  (tool is not null &&
                                   tool.ItemKey == materials[0].Item &&
                                   tool.ItemCount >= materials[0].Weight));
                    if (!valid)
                        why = $"rule v={rule.Valid} grade={rule.Grade}/{rule.UpperGrade} itemGrade={firstInfo.Grade} rare={part.Rare.Count} normal={part.Normal.Count} mats={materials.Count} tool={(tool is not null ? tool.ItemKey : 0)} need={(materials.Count > 0 ? materials[0].Item : 0)}x{(materials.Count > 0 ? materials[0].Weight : 0)} have={(tool is not null ? tool.ItemCount : 0)} free={(composeFreeApply ? 1 : 0)}";

                    uint resultItem = 0;
                    int poolSize = 0;
                    ulong poolTotal = 0;
                    uint pickRate = 0;
                    if (valid)
                    {
                        if (request.Random || forcedRare)
                        {
                            uint rate = firstInfo.Grade == rule.Grade ? part.Rate : part.UpperRate;
                            pickRate = rate;
                            if (upper)
                            {
                                rate = Math.Min(
                                    10000u,
                                    rate + AvatarCompoundRules.ReadUpperBindCubeRateBonus(services.Pvf.ReadText("etc/serverparameter.etc")));
                            }

                            // s185：合成必中 → 专用稀有池（同部位随机稀有装扮，100% 命中）；否则原逻辑（表内稀有池 / 普通池按概率）
                            // s212：peakRare 由百分比判定（100% = 必中）
                            // s226：peakNoRare（0%）= 强制普通池（永不出稀有，连原概率出稀有的那一路也砍掉）
                            List<(uint Item, uint Weight)> pool = peakRare
                                ? AvatarCompoundRules.BuildPeakRarePool(part, (int)job, firstRule.Slot, id => PeakRareAvatarSlotOk(id, firstRule.Slot))
                                : (peakNoRare
                                    ? part.Normal
                                    : ((guaranteedRare || (uint)Random.Shared.Next(10000) < rate)
                                        ? part.Rare
                                        : part.Normal));

                            ulong total = 0;
                            for (int i = 0; i < pool.Count; i++)
                                total += pool[i].Weight;
                            poolSize = pool.Count;
                            poolTotal = total;

                            if (total != 0)
                            {
                                ulong roll = (ulong)Random.Shared.NextInt64(0L, (long)total);
                                resultItem = AvatarCompoundRules.SelectCompoundAvatar(pool, roll);
                            }
                        }
                        else
                        {
                            for (int i = 0; i < part.Normal.Count; i++)
                            {
                                if (part.Normal[i].Item == request.RequestedItem)
                                    resultItem = part.Normal[i].Item;
                            }
                        }

                        valid = resultItem != 0 && equipment.ContainsKey(resultItem);
                        if (!valid)
                            why = $"pick random={request.Random} forced={forcedRare} peak={peakRare} guaranteed={guaranteedRare} rate={pickRate} pool={poolSize} total={poolTotal} -> {resultItem}";
                    }

                    if (valid && equipment.TryGetValue(resultItem, out string? resultPath))
                    {
                        ItemDefinition definition = services.ResolveItemDefinition(resultItem);
                        string resultText = services.Pvf.ReadText("equipment/" + resultPath);
                        EquipmentRule resultRule = EquipmentRules.ReadEquipmentRule(resultText);

                        int abilities = 0;
                        valid = definition.Valid &&
                                definition.Space == 1 &&
                                resultRule.Valid &&
                                resultRule.Slot == firstRule.Slot &&
                                (resultRule.Jobs & (1u << (int)job)) != 0 &&
                                AvatarShopRules.ReadAvatarAbilityCount(PvfScriptHelpers.ItemScriptTokens(resultText), out abilities) &&
                                (abilities != 0 ? request.Option < abilities : request.Option == 0);
                        if (!valid)
                            why = $"res def={definition.Valid} space={definition.Space} rValid={resultRule.Valid} rSlot={resultRule.Slot} fSlot={firstRule.Slot} jobs=0x{resultRule.Jobs:X} opt={request.Option} abilities={abilities}";

                        if (valid)
                        {
                            var grant = new QuestItemGrant
                            {
                                Item = new CharacterItem
                                {
                                    Space = 1,
                                    ItemKey = resultItem,
                                    ItemCount = 1,
                                    Durability = request.Option,
                                    ExpiresAt = first.ExpiresAt != 0 ? first.ExpiresAt + second.ExpiresAt - now : 0L,
                                },
                                Begin = definition.Begin,
                                End = definition.End,
                                StackLimit = 1,
                            };

                            var owner = new AccountTrade
                            {
                                AccountId = accountId,
                                RequireGm = guaranteedRare,
                                ConsumeGmEffect = guaranteedRare ? (byte)3 : (byte)0,
                            };

                            // s238：免金币免材料时只扣两件装扮（合成器不扣、可为空）
                            List<CharacterItem> tradeInputs;
                            List<uint> tradeCounts;
                            if (composeFreeApply || tool is null)
                            {
                                tradeInputs = [first, second];
                                tradeCounts = [1u, 1u];
                            }
                            else
                            {
                                tradeInputs = [tool, first, second];
                                tradeCounts = [materials[0].Weight, 1u, 1u];
                            }
                            StoreItemResult tradeResult = services.Characters.TradeItems(
                                character.selectedCharacter.CharacterId,
                                tradeInputs,
                                tradeCounts,
                                [],
                                0,
                                0,
                                [grant],
                                delivered,
                                consumed,
                                out _,
                                owner);
                            committed = tradeResult == StoreItemResult.Ok;
                            if (!committed)
                                why = $"trade={tradeResult}";
                        }
                    }

                    if (!valid)
                        error = 23;
                }
                else
                {
                    error = 23;
                    why = $"outer job={job} table={index.ContainsKey(job + 1)} firstValid={firstRule.Valid} secondValid={secondRule.Valid} fSlot={firstRule.Slot} sSlot={secondRule.Slot} fJobs=0x{firstRule.Jobs:X} sJobs=0x{secondRule.Jobs:X} fInfo={firstInfo.Valid}/{firstInfo.Rarity}/{firstInfo.Grade} sInfo={secondInfo.Valid}/{secondInfo.Rarity}/{secondInfo.Grade} exp={first.ExpiresAt}/{second.ExpiresAt} now={now} rnd={(request.Random ? 1 : 0)} mode={request.Mode}";
                }
            }
        }

        var body = new ByteBuffer(64 + consumed.Count * 7);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            body.U8((byte)consumed.Count);
            for (int i = 0; i < consumed.Count; i++)
            {
                CharacterItem row = consumed[i];
                body.U8(row.Space);
                body.U16((ushort)row.SlotIndex);
                body.U32(row.ItemCount);
            }

            CharacterItem result = delivered[0];
            body.U16((ushort)result.SlotIndex);
            body.U32(result.ItemKey);
            body.U32(InventoryPackets.AvatarRemainingSeconds(result, now));
            body.U16((ushort)result.Durability);
            body.U32(30);
            InventoryPackets.WriteAvatarSockets(body, result.AvatarSockets);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.COMPOUND_AVATAR,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        bool sent = TcpServer.SendAll(client, bytes);

        DnfLog.Info(
            "server",
            $"Citris avatar compound character={character.selectedCharacter.CharacterId} sources={request.FirstItem},{request.SecondItem} random={(request.Random ? 1u : 0u)} compose_pct={composePct} event_compose_pct={eventComposePct} compose_free={(composeFreeUsed ? 1u : 0u)} mode={request.Mode} committed={(committed ? 1u : 0u)} result={(delivered.Count == 0 ? 0u : delivered[0].ItemKey)} error={(committed ? (byte)0 : error)} why={(committed ? "ok" : why)} sent={(sent ? 1u : 0u)}");

        return sent ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_COMPOUND_EMBLEM(WireFrame frame)
    {
        byte error = 17;
        bool committed = false;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        int count = frame.Body.Length >= 1 ? frame.Body[0] : 0;
        if (count is >= 2 and <= 5 &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            int compactLen = 1 + count * 2;
            int explicitKeyLen = 1 + count * 6;
            bool compactFormat = RequestPackets.CommerceRequestLength(frame.Body, compactLen) &&
                                 (frame.Body.Length == compactLen || ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(compactLen)));
            bool explicitFormat = !compactFormat && RequestPackets.CommerceRequestLength(frame.Body, explicitKeyLen);

            if (compactFormat || explicitFormat)
            {
                if (!services.Characters.GmEffectPending(accountId, character.selectedCharacter.CharacterId, 3, out bool guaranteedUpgrade))
                    return DispatchResult.Disconnect;

                List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                var selectedItems = new List<CharacterItem>();
                var amounts = new List<uint>();
                uint? commonRarity = null;
                bool valid = true;

                for (int n = 0; n < count && valid; n++)
                {
                    ushort slot = explicitFormat
                        ? BinaryHelpers.RdU16(frame.Body.AsSpan(1 + n * 6, 2))
                        : BinaryHelpers.RdU16(frame.Body.AsSpan(1 + n * 2, 2));
                    uint expectedKey = explicitFormat
                        ? BinaryHelpers.RdU32(frame.Body.AsSpan(3 + n * 6, 4))
                        : 0u;

                    CharacterItem? found = null;
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (rows[i].Space == 0 && rows[i].SlotIndex == slot)
                        {
                            found = rows[i];
                            break;
                        }
                    }

                    if (found is null || (expectedKey != 0 && found.ItemKey != expectedKey))
                    {
                        valid = false;
                        break;
                    }

                    ItemDefinition def = services.ResolveItemDefinition(found.ItemKey);
                    if (!def.Valid || !def.Stackable || def.Begin != 169 ||
                        !services.StackableList.TryGetValue(found.ItemKey, out string? stkPath))
                    {
                        valid = false;
                        break;
                    }

                    ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("stackable/" + stkPath));
                    if (!info.Valid || info.Rarity > 2)
                    {
                        valid = false;
                        break;
                    }

                    if (commonRarity is null)
                        commonRarity = info.Rarity;
                    else if (commonRarity.Value != info.Rarity)
                    {
                        valid = false;
                        break;
                    }

                    int idx = selectedItems.FindIndex(x => x.SlotIndex == slot);
                    if (idx < 0)
                    {
                        if (found.ItemCount < 1)
                        {
                            valid = false;
                            break;
                        }
                        selectedItems.Add(found);
                        amounts.Add(1u);
                    }
                    else
                    {
                        if (found.ItemCount < amounts[idx] + 1u)
                        {
                            valid = false;
                            break;
                        }
                        amounts[idx]++;
                    }
                }

                if (valid && commonRarity is { } baseRarity)
                {
                    IReadOnlyDictionary<uint, List<uint>> pools = services.EmblemsByRarity();
                    uint upgradeChance = count switch
                    {
                        2 => 2000u,
                        3 => 4500u,
                        4 => 7000u,
                        _ => 9000u,
                    };

                    bool upgrade = guaranteedUpgrade || (uint)Random.Shared.Next(10000) < upgradeChance;
                    uint targetRarity = upgrade && pools.TryGetValue(baseRarity + 1, out List<uint>? higher) && higher.Count > 0
                        ? baseRarity + 1
                        : baseRarity;

                    if (pools.TryGetValue(targetRarity, out List<uint>? candidates) && candidates.Count > 0)
                    {
                        uint resultItemId = candidates[Random.Shared.Next(candidates.Count)];
                        var grants = new List<QuestItemGrant>();
                        if (ItemRewardGrantRules.AppendItemRewardGrants(services, resultItemId, 1, grants))
                        {
                            var owner = new AccountTrade
                            {
                                AccountId = accountId,
                                RequireGm = guaranteedUpgrade,
                                ConsumeGmEffect = guaranteedUpgrade ? (byte)3 : (byte)0,
                            };

                            StoreItemResult status = services.Characters.TradeItems(
                                character.selectedCharacter.CharacterId,
                                selectedItems,
                                amounts,
                                [],
                                0,
                                0,
                                grants,
                                delivered,
                                consumed,
                                out uint updatedGold,
                                owner);

                            character.selectedCharacter.Gold = updatedGold;
                            committed = status == StoreItemResult.Ok;
                            error = status == StoreItemResult.Full ? (byte)4 : (byte)22;
                        }
                    }
                }
            }
        }

        var body = new ByteBuffer(16);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            CharacterItem result = delivered[0];
            body.U16((ushort)result.SlotIndex);
            body.U32(result.ItemKey);
            body.U32(result.ItemCount);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.COMPOUND_EMBLEM,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (committed)
        {
            consumed.AddRange(delivered);
            if (!syncTradeInventory(consumed, character.selectedCharacter.Gold))
                return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "server",
            $"Citris emblem compound character={character.selectedCharacter.CharacterId} count={count} committed={(committed ? 1u : 0u)} result={(delivered.Count == 0 ? 0u : delivered[0].ItemKey)} error={(committed ? (byte)0 : error)}");

        return DispatchResult.Continue;
    }
}
