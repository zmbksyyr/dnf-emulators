using System.Text;

namespace Citris60.Server;

/// <summary>
/// 背包丢弃销毁、整理排序、副本丢弃与地面拾取、消耗品使用及栏位移动/装备穿脱命令处理器
/// （1:1 对应 C++ handlers/inventory.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    /// <summary>s220 宠物权限书（stackable [legacy]，右键 CMD47）：把角色名下体验版宠物变成永久宠物。</summary>
    private const uint CreatureMaintenanceBookItemId = 7761;

    /// <summary>
    /// 判断道具是否为点券购物券并解析对应点券面额（优先读取 PVF [int data] 首数，兜底内置面额表）。
    /// </summary>
    private bool TryGetCeraVoucherAmount(uint itemKey, out uint ceraAmount)
    {
        ceraAmount = itemKey switch
        {
            133 => 5000u,
            134 => 10000u,
            135 => 30000u,
            136 => 50000u,
            190 or 191 or 192 or 740 => 2000u,
            2681510 => 1000u,
            2681511 => 5000u,
            2681512 => 10000u,
            _ => 0u,
        };
        if (ceraAmount == 0)
            return false;

        if (services.Pvf is not null && services.StackableList.TryGetValue(itemKey, out string? stackPath))
        {
            var fields = ItemScriptSectionHelpers.ReadQuestFields(services.Pvf.ReadText("stackable/" + stackPath));
            List<string> intData = ItemScriptSectionHelpers.QuestValues(fields, "[int data]");
            if (intData.Count > 0 &&
                ItemScriptSectionHelpers.StrictInt64(intData[0], out long parsed) &&
                parsed >= 100 &&
                parsed <= 1_000_000_000)
            {
                ceraAmount = (uint)parsed;
            }
        }

        return true;
    }

    /// <summary>
    /// 角色职业（0 鬼剑士 / 1 格斗家 / 2 神枪手 / 3 魔法师 / 4 圣职者 / 6 暗夜使者）对应的
    /// 稀有克隆装扮 8 个部位物品 id（头→发→脸→颈→上衣→下装→腰带→鞋）。无对应职业返回 null。
    /// </summary>
    private static uint[]? RareCloneAvatarParts(byte job) => job switch
    {
        0 => [42601, 42603, 42605, 42607, 42609, 42611, 42613, 42615],
        1 => [46601, 46603, 46605, 46607, 46609, 46611, 46613, 46615],
        2 => [50601, 50603, 50605, 50607, 50609, 50611, 50613, 50615],
        3 => [54601, 54603, 54605, 54607, 54609, 54611, 54613, 54615],
        4 => [58601, 58603, 58605, 58607, 58609, 58611, 58613, 58615],
        6 => [1810001, 1810003, 1810005, 1810007, 1810009, 1810011, 1810013, 1810015],
        _ => null,
    };

    /// <summary>
    /// 查询数据库指定背包槽位当前真实物品并下发 NOTI 14 (UPDATE_ITEM_LIST)，若槽位已空则下发 uint.MaxValue 删槽。
    /// </summary>
    private bool sendBagSlotRefresh(byte space, ushort slot)
    {
        List<CharacterItem> currentItems = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CharacterItem? row = null;
        for (int i = 0; i < currentItems.Count; i++)
        {
            if (currentItems[i].Space == space && currentItems[i].SlotIndex == slot)
            {
                row = currentItems[i];
                break;
            }
        }

        row ??= new CharacterItem
        {
            Space = space,
            SlotIndex = slot,
            ItemKey = uint.MaxValue,
            ItemCount = 0,
        };

        var syncNotice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(space, [row]),
        };
        byte[] encoded = new WireCodec(services.Config.Mode).EncodeServer(syncNotice);
        return TcpServer.SendAll(client, encoded);
    }

    /// <summary>
    /// 向客户端推送账号最新点券余额通知 NOTI 53 (CERA)：U8(1) + U32(ceraBalance)。
    /// </summary>
    private bool sendCeraBalanceNotice(uint ceraBalance)
    {
        var ceraBody = new ByteBuffer(5);
        ceraBody.U8(1);
        ceraBody.U32(ceraBalance);
        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CERA,
            Body = ceraBody.Raw(),
        };
        byte[] encoded = new WireCodec(services.Config.Mode).EncodeServer(notice);
        return TcpServer.SendAll(client, encoded);
    }

    internal DispatchResult Handle_DELETE_ITEM(WireFrame frame)
    {
        byte space = frame.Body.Length == 0 ? byte.MaxValue : frame.Body[0];
        int count = frame.Body.Length >= 2 ? frame.Body[1] : 0;
        bool validLength = count > 0 &&
                           count <= 100 &&
                           frame.Body.Length >= 2 + count * 12 + 4 &&
                           (RequestPackets.CommerceRequestLength(frame.Body, 2 + count * 12 + 5) ||
                            RequestPackets.CommerceRequestLength(frame.Body, 2 + count * 12 + 4));

        bool permitted = character.selectedCharacterValid &&
                         character.characterLease is { IsActive: true } lease &&
                         lease.CharacterId == character.selectedCharacter.CharacterId &&
                         !character.dungeon.dungeonLoadingPending &&
                         (space == 0 || space == 1) &&
                         services.Pvf is not null &&
                         validLength;

        // 分支 A：城镇主动销毁金币（reason==1）或副本内召唤师桑德尔等技能扣金币（reason==2）
        if (permitted && count == 1)
        {
            ReadOnlySpan<byte> firstEntry = frame.Body.AsSpan(2, 12);
            ushort goldReason = BinaryHelpers.RdU16(firstEntry[..2]);
            ushort goldSlot = BinaryHelpers.RdU16(firstEntry.Slice(2, 2));
            uint goldKey = BinaryHelpers.RdU32(firstEntry.Slice(4, 4));
            uint goldAmount = BinaryHelpers.RdU32(firstEntry.Slice(8, 4));

            if (goldSlot == 0 && goldKey == 0)
            {
                bool validGoldReason = goldReason == 1 ||
                                       (goldReason == 2 &&
                                        character.dungeon.activeDungeonId != 0 &&
                                        !character.dungeon.characterDead);
                bool goldDeducted = false;
                uint remainingGold = character.selectedCharacter.Gold;
                if (validGoldReason &&
                    goldAmount > 0 &&
                    goldAmount <= int.MaxValue &&
                    services.Characters.DeductCharacterGold(
                        character.selectedCharacter.CharacterId,
                        goldAmount,
                        out remainingGold))
                {
                    goldDeducted = true;
                    character.selectedCharacter.Gold = remainingGold;
                }

                var goldReplyBuf = new ByteBuffer(9);
                goldReplyBuf.U8(goldDeducted ? (byte)1 : (byte)0);
                if (goldDeducted)
                {
                    goldReplyBuf.U8(0);
                    goldReplyBuf.U8(1);
                    goldReplyBuf.U16(0);
                    goldReplyBuf.U32(goldAmount);
                }
                else
                {
                    goldReplyBuf.U8(23);
                    goldReplyBuf.U8(0);
                }

                var goldCodec = new WireCodec(services.Config.Mode);
                var goldPackets = new List<byte>(goldCodec.EncodeServer(new WireFrame
                {
                    Type = 1,
                    ProtocolId = (ushort)ClientCommand.DELETE_ITEM,
                    Body = goldReplyBuf.Raw(),
                }));

                if (goldDeducted)
                {
                    CharacterItem goldCurrency = InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)[0];
                    goldPackets.AddRange(goldCodec.EncodeServer(new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                        Body = InventoryPackets.BuildInventorySync(0, [goldCurrency]),
                    }));
                }

                DnfLog.Info(
                    "server",
                    $"Citris gold delete character={character.selectedCharacter.CharacterId} reason={goldReason} amount={goldAmount} remaining={remainingGold} committed={(goldDeducted ? 1u : 0u)}");

                return TcpServer.SendAll(client, goldPackets.ToArray())
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }
        }

        var expected = new List<CharacterItem>();
        var amounts = new List<uint>();
        var reasons = new List<ushort>();

        if (permitted)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> entry = frame.Body.AsSpan(2 + i * 12, 12);
                ushort reason = BinaryHelpers.RdU16(entry[..2]);
                ushort slot = BinaryHelpers.RdU16(entry.Slice(2, 2));
                uint key = BinaryHelpers.RdU32(entry.Slice(4, 4));
                uint amount = BinaryHelpers.RdU32(entry.Slice(8, 4));

                CharacterItem? found = null;
                for (int j = 0; j < items.Count; j++)
                {
                    CharacterItem item = items[j];
                    if (item.Space == space && item.SlotIndex == slot && item.ItemKey == key)
                    {
                        found = item;
                        break;
                    }
                }

                ItemDefinition rule = services.ResolveItemDefinition(key);
                var index = rule.Stackable ? services.StackableList : services.EquipmentList;
                if (found is null ||
                    !PvfScriptHelpers.FitsInventorySlot(rule, space, slot) ||
                    amount == 0 ||
                    amount > int.MaxValue ||
                    amount > found.ItemCount ||
                    (!rule.Stackable && amount != 1) ||
                    !index.TryGetValue(key, out string? scriptPath))
                {
                    permitted = false;
                    break;
                }

                if (reason == 1)
                {
                    string prefix = rule.Stackable ? "stackable/" : "equipment/";
                    if (!PvfScriptHelpers.CanDestroyItem(PvfScriptHelpers.ReadItemCommerce(services.Pvf!.ReadText(prefix + scriptPath))))
                    {
                        permitted = false;
                        break;
                    }
                }
                else if (reason == 2)
                {
                    // 放行副本内装备与技能自动耗材：灵魂晶石（3187）、各色/无色小晶块（3033..3037）及塔内无色（6515）
                    bool towerCube = character.dungeon.towerFloor != 0 && character.dungeon.towerCube;
                    bool validDungeonMaterial =
                        key is 3187 or 3033 or 3034 or 3035 or 3036 or 3037 ||
                        (key == 6515 && character.dungeon.towerFloor != 0) ||
                        PvfScriptHelpers.SkillMaterialInDungeon(key, towerCube) == key;

                    if (character.dungeon.activeDungeonId == 0 ||
                        character.dungeon.characterDead ||
                        !rule.Stackable ||
                        !validDungeonMaterial ||
                        (PvfScriptHelpers.IsTowerTemporaryItem(key) && character.dungeon.towerFloor == 0))
                    {
                        permitted = false;
                        break;
                    }
                }
                else
                {
                    permitted = false;
                    break;
                }

                expected.Add(found);
                amounts.Add(rule.Stackable ? amount : found.ItemCount);
                reasons.Add(reason);
            }
        }

        // 装备锁校验（BUG-024 收尾 TODO）：玩家主动销毁（reason==1）不可作用于已加锁/解锁倒计时中的物品，
        // 与出售/强化/封印共用同一张 character_item_locks 锁表（State 1=永久锁 2=解锁倒计时中）。
        if (permitted)
        {
            bool destroyRequested = false;
            for (int i = 0; i < reasons.Count; i++)
            {
                if (reasons[i] == 1)
                {
                    destroyRequested = true;
                    break;
                }
            }

            if (destroyRequested)
            {
                var destroyLocks = new List<ItemLockState>();
                if (!services.Characters.ListItemLocks(character.selectedCharacter.CharacterId, destroyLocks))
                {
                    permitted = false;
                }
                else
                {
                    for (int i = 0; i < destroyLocks.Count && permitted; i++)
                    {
                        if (destroyLocks[i].Space != space || destroyLocks[i].State == 0)
                            continue;
                        for (int j = 0; j < expected.Count; j++)
                        {
                            if (reasons[j] == 1 && expected[j].SlotIndex == destroyLocks[i].Slot)
                            {
                                permitted = false;
                                break;
                            }
                        }
                    }
                }
            }
        }

        bool removed = permitted && services.Characters.RemoveBagItems(character.selectedCharacter.CharacterId, expected, amounts);
        var body = new ByteBuffer(4 + count * 6);
        body.U8(removed ? (byte)1 : (byte)0);
        if (removed)
        {
            body.U8(space);
            body.U8((byte)count);
            for (int i = 0; i < count; i++)
            {
                body.U16((ushort)expected[i].SlotIndex);
                body.U32(BinaryHelpers.RdU32(frame.Body.AsSpan(10 + i * 12, 4)));
            }
        }
        else
        {
            body.U8(23);
            body.U8(space);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.DELETE_ITEM,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        var outBytes = new List<byte>(codec.EncodeServer(reply));

        // 堆叠物品扣除后立即补发 UPDATE_ITEM_LIST 同步槽位准确余量（副本自动耗材用尽时显式发 uint.MaxValue 删槽）
        if (removed)
        {
            var remainingRows = new List<CharacterItem>();
            for (int i = 0; i < count; i++)
            {
                if (expected[i].ItemCount > amounts[i])
                {
                    CharacterItem updated = expected[i].Clone();
                    updated.ItemCount = expected[i].ItemCount - amounts[i];
                    remainingRows.Add(updated);
                }
                else if (reasons[i] == 2)
                {
                    remainingRows.Add(new CharacterItem
                    {
                        Space = space,
                        SlotIndex = expected[i].SlotIndex,
                        ItemKey = uint.MaxValue,
                        ItemCount = 0,
                    });
                }
            }

            if (remainingRows.Count > 0)
            {
                var syncNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(space, remainingRows),
                };
                outBytes.AddRange(codec.EncodeServer(syncNotice));
            }
        }

        DnfLog.Info(
            "server",
            $"Citris discard character={character.selectedCharacter.CharacterId} dungeon={character.dungeon.activeDungeonId} count={count} committed={(removed ? 1u : 0u)}");

        if (!TcpServer.SendAll(client, outBytes.ToArray()))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_SORT_ITEM(WireFrame frame)
    {
        byte space = frame.Body.Length == 0 ? byte.MaxValue : frame.Body[0];
        bool sorted = character.selectedCharacterValid &&
                      !character.dungeon.dungeonLoadingPending &&
                      (space == 0 || space == 2) &&
                      services.Characters.CompactMainBag(
                          character.selectedCharacter.CharacterId,
                          space,
                          itemKey =>
                          {
                              ItemDefinition def = services.ResolveItemDefinition(itemKey);
                              return def.Valid && def.Stackable ? def.StackLimit : 1u;
                          });

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.SORT_ITEM,
            Body = sorted ? [1, space] : [0, 18, space],
        };
        var codec = new WireCodec(services.Config.Mode);
        var bytes = new List<byte>(codec.EncodeServer(reply));
        byte[] lockBody = [];

        if (sorted)
        {
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            items.RemoveAll(item => item.Space != space);

            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                return DispatchResult.Disconnect;

            character.selectedCharacter.Gold = current.Gold;
            if (space == 0)
            {
                List<CharacterItem> currencies = InventoryPackets.CharacterCurrencyItems(current);
                items.InsertRange(0, currencies);
            }

            ushort capacity = 0;
            if (space == 2 && !services.Characters.LoadCargoCapacity(accountId, current.CharacterId, out capacity))
                return DispatchResult.Disconnect;

            var sync = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(space, items, capacity),
            };
            bytes.AddRange(codec.EncodeServer(sync));

            // A66 81C9DBA 在全量空间同步后立即补发装备锁列表。
            // Citris notification 13 会重建物品对象，因此即使锁状态未变也必须同批恢复，不走 1 秒节流定时器。
            var locks = new List<ItemLockState>();
            if (!services.Characters.ListItemLocks(current.CharacterId, locks))
                return DispatchResult.Disconnect;

            lockBody = RequestPackets.BuildItemLockList(locks);
            var lockNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = 270,
                Body = lockBody,
            };
            bytes.AddRange(codec.EncodeServer(lockNotice));
        }

        if (!TcpServer.SendAll(client, bytes.ToArray()))
            return DispatchResult.Disconnect;

        if (sorted)
        {
            lastItemLockSync = lockBody;
            nextItemLockSync = TickMs() + 1000;
        }

        DnfLog.Info(
            "server",
            $"Citris sort character={character.selectedCharacter.CharacterId} space={space} committed={(sorted ? 1u : 0u)} locksRestored={(sorted ? 1u : 0u)}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_DROP_ITEM(WireFrame frame)
    {
        bool sized = frame.Body.Length >= 11;
        byte space = sized ? frame.Body[4] : byte.MaxValue;
        ushort slot = sized ? BinaryHelpers.RdU16(frame.Body.AsSpan(5, 2)) : ushort.MaxValue;
        uint count = sized ? BinaryHelpers.RdU32(frame.Body.AsSpan(7, 4)) : 0;

        bool dropped = false;
        ushort uid = 0;
        uint itemKey = 0;
        var notice = new ByteBuffer(32);

        if (sized &&
            character.selectedCharacterValid &&
            character.dungeon.activeDungeonId != 0 &&
            !character.dungeon.dungeonLoadingPending &&
            !character.dungeon.characterDead &&
            space == 0 &&
            count != 0 &&
            count <= int.MaxValue &&
            services.Pvf is not null)
        {
            if (slot == 0)
            {
                // 地下城房间内丢弃金币：分配地面 UID 存入 groundGold（不加入 roomLiveUids），广播 26B NOTI 40
                uid = allocateGroundUid();
                if (uid != 0 &&
                    services.Characters.DeductCharacterGold(
                        character.selectedCharacter.CharacterId,
                        count,
                        out uint remainingGold))
                {
                    DungeonWorldState world = character.dungeon.World();
                    world.groundGold[uid] = new DungeonWorldState.GroundGold
                    {
                        Amount = count,
                        Room = world.currentRoomKey,
                    };
                    character.selectedCharacter.Gold = remainingGold;
                    dropped = true;

                    // DNF.exe 0x0042DEC0 读取顺序：U16 groundUid + I16 x + I16 y + U16 dropperActorId
                    notice.U16(uid);
                    notice.U16(BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)));
                    notice.U16(BinaryHelpers.RdU16(frame.Body.AsSpan(2, 2)));
                    notice.U16(character.selectedActorId);
                    notice.U32(0);
                    notice.U8(0);
                    notice.U32(count);
                    notice.U16(0);
                    notice.U32(0);
                    notice.U8(0);
                    notice.U16(0);
                }
            }
            else
            {
                List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                for (int i = 0; i < items.Count; i++)
                {
                    CharacterItem item = items[i];
                    if (item.Space != space || item.SlotIndex != slot)
                        continue;

                    itemKey = item.ItemKey;
                    ItemDefinition rule = services.ResolveItemDefinition(itemKey);
                    var index = rule.Stackable ? services.StackableList : services.EquipmentList;
                    if (!PvfScriptHelpers.FitsMainBagSlot(rule, slot) ||
                        !index.TryGetValue(itemKey, out string? scriptPath) ||
                        (rule.Stackable ? count > item.ItemCount : count != 1) ||
                        item.Durability > ushort.MaxValue ||
                        item.EnhanceType > byte.MaxValue ||
                        item.EnhanceValue > ushort.MaxValue)
                    {
                        break;
                    }

                    string prefix = rule.Stackable ? "stackable/" : "equipment/";
                    ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText(prefix + scriptPath));
                    if (!ItemDisjointRules.CanDropDungeonItem(policy, rule.Stackable, item.Sealed))
                        break;

                    uid = allocateGroundUid();
                    if (uid == 0)
                        break;

                    DungeonWorldState world = character.dungeon.World();
                    var ground = new DungeonWorldState.GroundItem
                    {
                        Item = item.Clone(),
                        Room = world.currentRoomKey,
                    };
                    if (rule.Stackable)
                        ground.Item.ItemCount = count;

                    if (!world.groundItems.TryAdd(uid, ground))
                        break;

                    dropped = services.Characters.RemoveBagItems(
                        character.selectedCharacter.CharacterId,
                        [item],
                        [rule.Stackable ? count : item.ItemCount]);

                    if (!dropped)
                    {
                        world.groundItems.Remove(uid);
                        break;
                    }

                    // 修正前 8 字节顺序：U16 groundUid + I16 x + I16 y + U16 dropperActorId
                    notice.U16(uid);
                    notice.U16(BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)));
                    notice.U16(BinaryHelpers.RdU16(frame.Body.AsSpan(2, 2)));
                    notice.U16(character.selectedActorId);
                    notice.U32(itemKey);
                    notice.U8(0);
                    notice.U32(CharacterItem.ItemAdditionalInfo(ground.Item));
                    notice.U16((ushort)item.Durability);
                    notice.U32(0);
                    notice.U8((byte)item.EnhanceType);
                    notice.U16((ushort)item.EnhanceValue);
                    break;
                }
            }
        }

        byte[] noticeBytes = notice.Raw();
        if (dropped)
        {
            var notification = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.DROP_ITEM,
                Body = noticeBytes,
            };
            if (!sendDungeonPacket(notification))
                return DispatchResult.Disconnect;
        }

        var body = new ByteBuffer(8);
        body.U8(dropped ? (byte)1 : (byte)0);
        if (dropped)
        {
            body.U8(space);
            body.U16(slot);
            body.U32(count);
        }
        else
        {
            body.U8(23);
            body.U8(space);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.DROP_ITEM,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris dungeon discard character={character.selectedCharacter.CharacterId} room={character.dungeon.World().currentRoomKey} slot={slot} item={itemKey} count={count} uid={uid} committed={(dropped ? 1u : 0u)} notice={BinaryHelpers.HexPrefix(noticeBytes, 64)}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }

    /// <summary>
    /// 拦截并处理 CMD 32 (INCREASE_STATUS) 中的特殊道具：
    /// 1) 2600026（30点缓解疲劳灵药）CMD 47 成功后的衍生 CMD 32 解锁与 NOTI 14 真实余量覆写；
    /// 2) 7456 / 7518（12点疲劳药）恢复疲劳与冷却同步；
    /// 3) 点券购物券增加账号点券与 NOTI 53 (CERA) 推送。
    /// 命中特殊道具处理完毕返回 true；否则返回 false 交由 PermanentItemHandlers.Handle_INCREASE_STATUS 处理。
    /// </summary>
    internal bool TryHandleSpecialIncreaseStatus(WireFrame frame, out DispatchResult result)
    {
        result = DispatchResult.Continue;
        byte[] raw = frame.Body;
        bool sized = raw.Length >= 2 &&
                     (raw.Length == 2 || ItemScriptSectionHelpers.AllZero(raw.AsSpan(2)));
        if (!sized || !character.selectedCharacterValid)
            return false;

        ushort slot = BinaryHelpers.RdU16(raw.AsSpan(0, 2));
        var codec = new WireCodec(services.Config.Mode);

        // ① 2600026 衍生 CMD 32 二段包：不再二次扣物品或加疲劳，直接回复 10B CMD 32 解锁背包并补发 NOTI 14 修正堆叠余量
        if (character.pendingDerivedStatusSlot >= 0 && slot == (ushort)character.pendingDerivedStatusSlot)
        {
            uint recovered30 = character.pendingDerivedStatusFatigue;
            character.pendingDerivedStatusSlot = -1;
            character.pendingDerivedStatusFatigue = 0;

            var derivedBuf = new ByteBuffer(10);
            derivedBuf.U8(1);
            derivedBuf.U16(slot);
            derivedBuf.U8(11);
            derivedBuf.U32(recovered30);
            derivedBuf.U16(0);

            var derivedReply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.INCREASE_STATUS,
                Body = derivedBuf.Raw(),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(derivedReply)) ||
                !sendBagSlotRefresh(0, slot))
            {
                result = DispatchResult.Disconnect;
                return true;
            }

            DnfLog.Info(
                "server",
                $"Citris derived fatigue unlock character={character.selectedCharacter.CharacterId} slot={slot} recovered={recovered30}");
            result = DispatchResult.Continue;
            return true;
        }

        if (character.dungeon.dungeonLoadingPending ||
            character.dungeon.characterDead ||
            services.Pvf is null)
        {
            return false;
        }

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> items = services.Characters.ListItems(charId);
        CharacterItem? item = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Space == 0 && items[i].SlotIndex == slot)
            {
                item = items[i];
                break;
            }
        }

        if (item is null)
            return false;

        long now = UnixNow();

        // ② 7456 / 7518（12点疲劳药，[etc]，城镇或副本均可使用）
        if (item.ItemKey is 7456 or 7518)
        {
            bool used = false;
            ushort recovered = 0;
            bool towerBlocked = character.dungeon.towerFloor != 0 && character.dungeon.towerConsumablesOnly;
            bool cooling = item.ItemKey == 7518 && services.Characters.IsTimedItemCooling(charId, 7518, now);

            if (!towerBlocked &&
                !cooling &&
                item.ItemCount > 0 &&
                !(item.ExpiresAt != 0 && item.ExpiresAt <= now) &&
                services.Characters.RecoverFatigue(charId, 12, out recovered, out _, out _))
            {
                used = services.Characters.ConsumeSlotWithTimedState(
                    charId,
                    0,
                    slot,
                    item.ItemKey,
                    item.ItemCount,
                    unlimited: false,
                    groupId: item.ItemKey,
                    coolSeconds: item.ItemKey == 7518 ? 10u : 0u,
                    effectSeconds: 0,
                    nowSec: now);
            }

            var replyBuf = new ByteBuffer(10);
            replyBuf.U8(used ? (byte)1 : (byte)0);
            if (used)
            {
                replyBuf.U16(slot);
                replyBuf.U8(11);
                replyBuf.U32(recovered);
                replyBuf.U16(0);
            }
            else
            {
                replyBuf.U8(19);
            }

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.INCREASE_STATUS,
                Body = replyBuf.Raw(),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(reply)))
            {
                result = DispatchResult.Disconnect;
                return true;
            }

            if (used)
            {
                if (!syncFatigue(character.dungeon.activeDungeonId != 0) ||
                    (item.ItemKey == 7518 && !syncTimedItems()))
                {
                    result = DispatchResult.Disconnect;
                    return true;
                }
            }

            DnfLog.Info(
                "server",
                $"Citris fatigue potion cmd32 character={charId} slot={slot} item={item.ItemKey} recovered={recovered} committed={(used ? 1u : 0u)}");
            result = DispatchResult.Continue;
            return true;
        }

        // ③ 点券购物券（支持客户端通过 CMD 32 使用）
        if (TryGetCeraVoucherAmount(item.ItemKey, out uint voucherCera))
        {
            var trade = new AccountTrade
            {
                AccountId = accountId,
                CeraCredit = voucherCera,
            };
            bool used = character.characterLease is { IsActive: true } lease &&
                        lease.CharacterId == charId &&
                        item.ItemCount > 0 &&
                        !(item.ExpiresAt != 0 && item.ExpiresAt <= now) &&
                        services.Characters.TradeItems(
                            charId,
                            [item],
                            [1u],
                            [],
                            0,
                            0,
                            [],
                            [],
                            [],
                            out _,
                            trade) == StoreItemResult.Ok;

            var replyBuf = new ByteBuffer(10);
            replyBuf.U8(used ? (byte)1 : (byte)0);
            if (used)
            {
                replyBuf.U16(slot);
                replyBuf.U8(byte.MaxValue);
                replyBuf.U32(0);
                replyBuf.U16(0);
            }
            else
            {
                replyBuf.U8(19);
            }

            var reply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.INCREASE_STATUS,
                Body = replyBuf.Raw(),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(reply)))
            {
                result = DispatchResult.Disconnect;
                return true;
            }

            if (used && (!sendBagSlotRefresh(0, slot) || !sendCeraBalanceNotice(trade.CeraBalance)))
            {
                result = DispatchResult.Disconnect;
                return true;
            }

            DnfLog.Info(
                "server",
                $"Citris cera voucher cmd32 character={charId} slot={slot} item={item.ItemKey} credit={voucherCera} balance={trade.CeraBalance} committed={(used ? 1u : 0u)}");
            result = DispatchResult.Continue;
            return true;
        }

        return false;
    }

    internal DispatchResult Handle_USE_STACKABLE(WireFrame frame)
    {
        ushort slot = frame.Body.Length >= 3 ? BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2)) : ushort.MaxValue;
        byte space = frame.Body.Length >= 3 ? frame.Body[2] : (byte)0;
        bool used = false;
        uint itemId = 0;
        uint creatureUid = 0;
        double creatureStomach = 0;
        bool refreshMainSlot = false;
        bool refreshTimed = false;
        bool refreshFatigueInTown = false;
        bool refreshExpert = false;
        bool refreshCera = false;
        uint updatedCeraBalance = 0;
        bool clearSiegeGhost = false;
        AccountTrade? contractTrade = null;
        var contractDelivered = new List<CharacterItem>();
        var consumedMaterials = new List<CharacterItem>();
        byte disguiseKind = 0;
        ushort disguiseTargetId = 0;
        uint disguiseDurationSec = 0;
        uint victoryPointsAdded = 0;
        uint revivalCoinsAdded = 0;
        uint rareAvatarGranted = 0;
        List<CharacterItem>? rareAvatarDelivered = null;
        List<CharacterItem>? loosePackageDelivered = null;
        bool rareGuideShown = false;
        List<CharacterItem>? maintenancePets = null;
        bool maintenanceNoTrial = false;

        long now = UnixNow();
        long charId = character.selectedCharacter.CharacterId;

        if (space == 7 && frame.Body.Length >= 3 && character.selectedCharacterValid && services.Pvf is not null)
        {
            // 宠物喂食：检查饲料冷却，投喂成功后记录饲料冷却并同步饲料槽与饱食度
            uint feedCoolSec = 10u;
            bool feedCooling = false;
            List<CharacterItem> petBagItems = services.Characters.ListItems(charId);
            for (int i = 0; i < petBagItems.Count; i++)
            {
                CharacterItem row = petBagItems[i];
                if (row.Space == 7 && row.SlotIndex == slot)
                {
                    if (services.StackableList.TryGetValue(row.ItemKey, out string? feedPath))
                    {
                        CreatureFeedRule feedRule = CreatureRules.ReadCreatureFeedRule(services.Pvf.ReadText("stackable/" + feedPath));
                        if (feedRule.CoolTime > 0)
                            feedCoolSec = (feedRule.CoolTime + 999u) / 1000u;
                    }
                    feedCooling = services.Characters.IsTimedItemCooling(charId, row.ItemKey, now);
                    break;
                }
            }

            if (!feedCooling)
            {
                used = consumeCreatureFeed(slot, out itemId, out creatureUid, out creatureStomach);
                if (used && itemId != 0 && feedCoolSec > 0)
                {
                    services.Characters.RecordTimedItemCooldown(charId, itemId, itemId, feedCoolSec, now);
                    refreshTimed = true;
                }
            }
        }

        if (character.selectedCharacterValid &&
            !character.dungeon.characterDead &&
            !character.dungeon.dungeonLoadingPending &&
            (character.dungeon.partyRun is null || (!character.dungeon.partyRun.Loading && !character.dungeon.partyRun.Returning)) &&
            space == 0 &&
            frame.Body.Length >= 3 &&
            services.Pvf is not null &&
            slot is >= 3 and <= 231)
        {
            List<CharacterItem> items = services.Characters.ListItems(charId);
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem item = items[i];
                if (item.Space != space || item.SlotIndex != slot)
                    continue;

                if (item.ItemCount == 0 || (item.ExpiresAt != 0 && item.ExpiresAt <= now))
                    break;

                itemId = item.ItemKey;

                // 0) 宠物权限书（s220，7761，stackable [expert town potion] 右键 CMD47；s220b 起不用 [legacy]）：把角色名下体验版（限时，expires_at>0）
                //    宠物/宠物蛋转为永久（expires_at=0），成功才消耗 1 本；没有体验版宠物时不扣书并聊天栏提示。
                if (itemId == CreatureMaintenanceBookItemId)
                {
                    if (character.characterLease is { IsActive: true } bookLease && bookLease.CharacterId == charId)
                    {
                        if (services.Characters.UseCreatureMaintenanceBook(accountId, charId, item, out List<CharacterItem> maintPets))
                        {
                            used = true;
                            refreshMainSlot = true;
                            maintenancePets = maintPets;
                        }
                        else
                        {
                            maintenanceNoTrial = true;
                        }
                    }
                    break;
                }

                // 1) 点券购物券（CMD 47 路径）
                if (TryGetCeraVoucherAmount(itemId, out uint voucherCera))
                {
                    var trade = new AccountTrade
                    {
                        AccountId = accountId,
                        CeraCredit = voucherCera,
                    };
                    if (character.characterLease is { IsActive: true } lease &&
                        lease.CharacterId == charId &&
                        services.Characters.TradeItems(
                            charId,
                            [item],
                            [1u],
                            [],
                            0,
                            0,
                            [],
                            [],
                            [],
                            out _,
                            trade) == StoreItemResult.Ok)
                    {
                        used = true;
                        refreshMainSlot = true;
                        refreshCera = true;
                        updatedCeraBalance = trade.CeraBalance;
                    }
                    break;
                }

                // 1.1) 散装礼包（s180：2周年庆礼包 2681634，PVF 的 [stackable type] 由 [cera package] 改为 [expert town potion]，
                //      客户端右键才会发 CMD47）：按 [package data] 逐项发放内容并消耗 1 个礼包；
                //      子项里的 [booster]（勇士之魔盒）按普通道具入包，玩家再右键开启随机称号。
                if (services.StackableList.TryGetValue(itemId, out string? loosePath))
                {
                    string looseScript = services.Pvf.ReadText("stackable/" + loosePath);
                    var looseFields = ItemScriptSectionHelpers.ReadQuestFields(looseScript);
                    var looseType = ItemScriptSectionHelpers.QuestValues(looseFields, "[stackable type]");
                    bool looseCera = looseType.Count > 0 && looseType[0] == "`[cera package]`";
                    if (!looseCera &&
                        PackageRewardRules.ReadPackageRewards(looseScript, out List<PackageReward> looseRewards) &&
                        looseRewards.Count > 0 &&
                        character.characterLease is { IsActive: true } looseLease &&
                        looseLease.CharacterId == charId)
                    {
                        var looseTrade = new AccountTrade { AccountId = accountId };
                        var looseGrants = new List<QuestItemGrant>();
                        var looseDisplay = new List<(uint Item, uint Count)>();
                        var looseAncestors = new HashSet<uint>();
                        bool looseOk = true;
                        for (int r = 0; r < looseRewards.Count && looseOk; r++)
                        {
                            PackageReward reward = looseRewards[r];
                            looseOk = CashPackageGrantRules.AppendCashPackageGrant(
                                services,
                                reward.Item,
                                reward.Count,
                                reward.Days,
                                now,
                                looseTrade,
                                looseGrants,
                                looseDisplay,
                                looseAncestors,
                                null);
                        }
                        if (looseOk)
                        {
                            var looseDelivered = new List<CharacterItem>();
                            var looseConsumed = new List<CharacterItem>();
                            if (services.Characters.TradeItems(
                                    charId,
                                    [item],
                                    [1u],
                                    [],
                                    0,
                                    0,
                                    looseGrants,
                                    looseDelivered,
                                    looseConsumed,
                                    out _,
                                    looseTrade) == StoreItemResult.Ok)
                            {
                                used = true;
                                refreshMainSlot = true;
                                loosePackageDelivered = looseDelivered;
                                consumedMaterials = looseConsumed;
                                DnfLog.Info("server", $"Citris loose-package character={charId} slot={slot} item={itemId} delivered={looseDelivered.Count}");
                            }
                        }
                    }
                }
                if (used)
                    break;

                // 1.2) PvP胜点（stackable/medal.stk，item 2，s148）：整组兑换进角色胜点余额（characters.win_points，
                //      与夏洛克商店 [medal] 价扣费、货币栏 slot2/ItemKey2 共用同一字段）。PVF 改为 [expert town potion] 让客户端发 CMD47。
                if (itemId == 2)
                {
                    uint pointsToAdd = item.ItemCount;
                    if (pointsToAdd > 0 && character.selectedCharacter.WinPoints <= int.MaxValue - pointsToAdd)
                    {
                        var victoryConsumed = new List<CharacterItem>();
                        if (services.Characters.TradeItems(
                                charId,
                                [item],
                                [pointsToAdd],
                                [],
                                0,
                                0,
                                [],
                                [],
                                victoryConsumed,
                                out _,
                                null) == StoreItemResult.Ok &&
                            services.Characters.AddVictoryPoints(charId, pointsToAdd, out uint victoryTotal))
                        {
                            used = true;
                            character.selectedCharacter.WinPoints = victoryTotal;
                            consumedMaterials = victoryConsumed;
                            victoryPointsAdded = pointsToAdd;
                        }
                    }
                    break;
                }

                // 1.3) 可乐金牌（stackable/event/coke/coke_goldchip.stk，item 7101，s152）：说明“使用后补充8个复活币”，
                //      整组每个 +8 进角色复活币余额（characters.revival_coins，货币栏 slot1/ItemKey 1）。
                //      PVF 改为 [expert town potion] 让客户端发 CMD47。
                if (itemId == 7101)
                {
                    if (item.ItemCount <= (uint)int.MaxValue / 8u)
                    {
                        uint coinsToAdd = item.ItemCount * 8u;
                        if (character.selectedCharacter.RevivalCoins <= int.MaxValue - coinsToAdd)
                        {
                            var coinConsumed = new List<CharacterItem>();
                            var coinTrade = new AccountTrade { AccountId = accountId, RevivalCredit = coinsToAdd };
                            if (services.Characters.TradeItems(
                                    charId,
                                    [item],
                                    [item.ItemCount],
                                    [],
                                    0,
                                    0,
                                    [],
                                    [],
                                    coinConsumed,
                                    out _,
                                    coinTrade) == StoreItemResult.Ok)
                            {
                                used = true;
                                character.selectedCharacter.RevivalCoins = coinTrade.RevivalBalance;
                                consumedMaterials = coinConsumed;
                                revivalCoinsAdded = coinsToAdd;
                            }
                        }
                    }
                    break;
                }

                // 1.4) 稀有装扮兑换券（stackable/cash/chn_Avatar_gift_certificate/chn_gift_certificate_rare_avatar.stk，
                //      item 2681594）：s162 的内辅自选窗已按用户要求撤回（不允许把功能做进内辅）。
                //      s163：兑换入口改为游戏内原生【商城 → 装扮】的稀有装扮商品（goods 470000..470191，
                //      见 QolRareVoucherRules.IsRareShopItem / CashShopHandlers.purchaseCashSelection 购买时扣 1 张券）。
                //      右键只给聊天栏指引：回复「使用成功」不扣券。
                if (itemId == 2681594)
                {
                    rareGuideShown = true;
                    used = true;             // 回复「使用成功」让客户端不弹「无法使用」；下方 refreshMainSlot 会把未扣减的券重新同步回背包
                    refreshMainSlot = true;
                    DnfLog.Info("server", $"Citris rare-voucher guide character={charId} slot={slot}");
                    break;
                }

                // 1.4b) s207：7750「宇宙之眼的源助力袖珍罐」已改为 `[legacy]` 随机罐（右键 CMD29 LOTTERY，
                //       见 LotteryHandlers / QolCosmoBoxRules.Roll 288 件均等抽取）；原 s205 的 CMD47 cosmoPending
                //       自选路径已停用（不再置 pending，内辅自选窗不会弹）。

                // 1.5) 挑战者礼品（挑战者包裹赠品，item 29）：使用后疲劳值变为无限使用（24 小时）
                if (itemId == 29)
                {
                    if (services.Characters.ConsumeSlotWithTimedState(
                            charId,
                            0,
                            slot,
                            itemId,
                            item.ItemCount,
                            unlimited: false,
                            groupId: 29,
                            coolSeconds: 0,
                            effectSeconds: 86400,
                            nowSec: now))
                    {
                        used = true;
                        refreshMainSlot = true;
                        refreshTimed = true;
                        character.pendingChallengerPremiumNotice = true;
                    }
                    break;
                }

                // 1.6) 会员类道具（旧版三契约 18 勇猛 / 19 守护 / 20 祝福 → premiumlist type 9/10/11；
                //      冒险家礼包 9/11 → type 1/3；成员店礼品 22/23 → type 13/14；以及霸王/达人/遗忘/拍卖行/黑钻令牌等）：
                //      右键使用消耗 1 个 → 开通对应 premium（天数取 premiumlist [term]，可叠加）。
                //      旧版三契约按道具说明文案发 50 个魔力果汁（1085）+ 2 个复活币；
                //      其余按 premiumlist [items] 随赠道具、[coin] 补充复活币。
                //      （前提：PVF 已把这类 [etc] 道具的 [stackable type] 改成 [expert town potion]，
                //        否则 60ACT8 客户端右键本地拦截、不发 CMD47。）
                var premiumCatalog = services.PremiumDefinitions();
                if (PremiumRules.ResolvePremiumPurchase(itemId, 1, premiumCatalog, out PremiumPurchase contractPremium))
                {
                    var trade = new AccountTrade { AccountId = accountId };
                    var contractGrants = new List<QuestItemGrant>();
                    bool perksOk = PremiumRules.IsLegacyFighterContract(itemId)
                        ? PremiumRules.AppendLegacyContractPerks(services, contractGrants, trade)
                        : PremiumRules.AppendPremiumTokenPerks(services, premiumCatalog, contractPremium.Kind, contractGrants, trade);
                    if (perksOk)
                    {
                        trade.Premium = contractPremium;
                        var deliveredContract = new List<CharacterItem>();
                        var consumedContract = new List<CharacterItem>();
                        if (services.Characters.TradeItems(
                                charId,
                                [item],
                                [1u],
                                [],
                                0,
                                0,
                                contractGrants,
                                deliveredContract,
                                consumedContract,
                                out _,
                                trade) == StoreItemResult.Ok)
                        {
                            used = true;
                            refreshMainSlot = true;
                            contractTrade = trade;
                            contractDelivered = deliveredContract;
                        }
                    }
                    break;
                }

                if ((PvfScriptHelpers.IsTowerTemporaryItem(itemId) && character.dungeon.towerFloor == 0) ||
                    (character.dungeon.towerFloor != 0 && character.dungeon.towerConsumablesOnly &&
                     !PvfScriptHelpers.IsTowerTemporaryItem(itemId) && itemId != 24))
                {
                    break;
                }

                // 2) 副职业配方卷轴右键学习（炼金术师 1 / 人偶师 2 / 附魔师 4）
                if (character.dungeon.activeDungeonId == 0 &&
                    character.selectedCharacter.ExpertJob is 1 or 2 or 4 &&
                    services.ExpertProduction.TryGetValue(character.selectedCharacter.ExpertJob, out ExpertProductionRules? prodRules) &&
                    prodRules is not null &&
                    prodRules.FindRecipe(itemId) is { } recipeEntry)
                {
                    var learned = new List<uint>();
                    if (services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) &&
                        services.Characters.ExpertRecipes(accountId, charId, learned))
                    {
                        CharacterRecord current = character.selectedCharacter;
                        uint expLevel = prodRules.LevelAt(current.ExpertExperience);
                        if (expLevel != 0 &&
                            recipeEntry.Level <= expLevel + 2 &&
                            !learned.Contains(itemId))
                        {
                            var expert = new ExpertTrade
                            {
                                Job = current.ExpertJob,
                                PreviousExperience = current.ExpertExperience,
                                Experience = current.ExpertExperience,
                                Revision = current.ExpertRevision,
                                Recipe = itemId,
                                Learn = true,
                            };
                            var trade = new AccountTrade
                            {
                                AccountId = accountId,
                                Expert = expert,
                            };
                            if (services.Characters.TradeItems(
                                    charId,
                                    [item],
                                    [1u],
                                    [],
                                    0,
                                    0,
                                    [],
                                    [],
                                    [],
                                    out _,
                                    trade) == StoreItemResult.Ok)
                            {
                                used = true;
                                refreshMainSlot = true;
                                refreshExpert = true;
                            }
                        }
                    }
                    break;
                }

                // 3) 2600026（30点缓解疲劳灵药，[expert town potion]，CD 86400s，触发客户端衍生 CMD 32 双包流程）
                if (itemId == 2600026)
                {
                    if (character.dungeon.activeDungeonId == 0 &&
                        !services.Characters.IsTimedItemCooling(charId, 2600026, now) &&
                        services.Characters.RecoverFatigue(charId, 30, out ushort rec30, out _, out _) &&
                        services.Characters.ConsumeSlotWithTimedState(
                            charId,
                            0,
                            slot,
                            2600026,
                            item.ItemCount,
                            unlimited: false,
                            groupId: 2600026,
                            coolSeconds: 86400,
                            effectSeconds: 0,
                            nowSec: now))
                    {
                        used = true;
                        character.pendingDerivedStatusSlot = slot;
                        character.pendingDerivedStatusFatigue = rec30;
                        refreshFatigueInTown = true;
                        refreshTimed = true;
                    }
                    break;
                }

                // 4) 2600025（强化秘药，城镇使用，持续 1800s / 冷却 1800s）
                if (itemId == 2600025)
                {
                    if (character.dungeon.activeDungeonId == 0 &&
                        services.Characters.ConsumeSlotWithTimedState(
                            charId,
                            0,
                            slot,
                            2600025,
                            item.ItemCount,
                            unlimited: false,
                            groupId: 2600025,
                            coolSeconds: 1800,
                            effectSeconds: 1800,
                            nowSec: now))
                    {
                        used = true;
                        refreshMainSlot = true;
                        refreshTimed = true;
                    }
                    break;
                }

                // 5) 2600010（和平之吼，城镇使用，解除怪物攻城幽灵状态，冷却 10s）
                if (itemId == 2600010)
                {
                    if (character.dungeon.activeDungeonId == 0 &&
                        services.Characters.ConsumeSlotWithTimedState(
                            charId,
                            0,
                            slot,
                            2600010,
                            item.ItemCount,
                            unlimited: false,
                            groupId: 2600010,
                            coolSeconds: 10,
                            effectSeconds: 0,
                            nowSec: now))
                    {
                        used = true;
                        clearSiegeGhost = true;
                        refreshMainSlot = true;
                        refreshTimed = true;
                    }
                    break;
                }

                // 6) 2600018（财宝猎人药水，副本内使用，持续 1800s / 冷却 10s）
                if (itemId == 2600018)
                {
                    if (character.dungeon.activeDungeonId != 0 &&
                        services.Characters.ConsumeSlotWithTimedState(
                            charId,
                            0,
                            slot,
                            2600018,
                            item.ItemCount,
                            unlimited: false,
                            groupId: 2600018,
                            coolSeconds: 10,
                            effectSeconds: 1800,
                            nowSec: now))
                    {
                        used = true;
                        refreshMainSlot = true;
                        refreshTimed = true;
                    }
                    break;
                }

                if (!services.StackableList.TryGetValue(itemId, out string? stackPath))
                    break;

                ConsumableRule rule = ConsumableRules.ReadConsumableRule(services.Pvf.ReadText("stackable/" + stackPath));
                ulong key = rule.HasCoolGroup ? (1UL << 32) | rule.CoolGroup : itemId;
                if (!rule.Valid || character.selectedCharacter.Level < rule.MinimumLevel)
                    break;

                if (rule.TownEffect ? character.dungeon.activeDungeonId != 0 : character.dungeon.activeDungeonId == 0)
                    break;

                // 7) [unlimited waste] 无限消耗品（无限猫头鹰 51、混沌王牌无限人偶 1143..1147, 1198 等）：不扣减堆叠数量
                if (rule.Unlimited)
                {
                    uint coolSec = rule.CoolTime == 0 ? 0u : (rule.CoolTime + 999u) / 1000u;
                    uint effectSec = rule.EffectDuration == 0 ? 0u : (rule.EffectDuration + 999u) / 1000u;
                    (uint Item, uint Count)[] wasteMats = ConsumableRules.UnlimitedWasteMaterials(itemId);
                    if (wasteMats.Length > 0)
                    {
                        // 按道具说明消耗副材料（如 1126/1127 消耗 1 个宇宙之眼 3216）：先校验冷却与是否凑得齐，再扣。
                        if (services.Characters.IsTimedItemCooling(charId, (long)key, now))
                            break;
                        bool enough = true;
                        for (int m = 0; m < wasteMats.Length && enough; m++)
                        {
                            ulong have = 0;
                            for (int k = 0; k < items.Count; k++)
                            {
                                CharacterItem row = items[k];
                                if (row.Space == 0 && row.SlotIndex is >= 3 and <= 231 && row.ItemKey == wasteMats[m].Item &&
                                    row.ItemCount > 0 && (row.ExpiresAt == 0 || row.ExpiresAt > now))
                                {
                                    have += row.ItemCount;
                                }
                            }
                            if (have < wasteMats[m].Count)
                                enough = false;
                        }
                        if (!enough)
                            break;
                    }
                    used = services.Characters.ConsumeSlotWithTimedState(
                        charId,
                        0,
                        slot,
                        itemId,
                        item.ItemCount,
                        unlimited: true,
                        groupId: (long)key,
                        coolSeconds: coolSec,
                        effectSeconds: effectSec,
                        nowSec: now);
#if !VANILLA
                    if (used && itemId == QolSettings.InfArmorPotionItemId)
                    {
                        // s194：无限霸体药水（7748，unlimited waste，0 冷却）被使用 → 记本进本次数已触发（内辅轮询据此停止重试）
                        services.Qol.NoteInfArmorPotionUsed(charId);
                        DnfLog.Info("qol", $"infarmor potion used character={charId} slot={slot} item={itemId}");
                    }
#endif
                    if (used && wasteMats.Length > 0)
                    {
                        var matCosts = new List<EntryItemCost>(wasteMats.Length);
                        for (int m = 0; m < wasteMats.Length; m++)
                            matCosts.Add(new EntryItemCost { Item = wasteMats[m].Item, Count = wasteMats[m].Count, Consume = true });
                        var matTaken = new List<CharacterItem>();
                        if (services.Characters.TradeItems(
                                charId,
                                [],
                                [],
                                matCosts,
                                0,
                                0,
                                [],
                                [],
                                matTaken,
                                out _,
                                null) == StoreItemResult.Ok)
                        {
                            consumedMaterials = matTaken;
                        }
                        else
                        {
                            DnfLog.Info("server", $"Citris consume material-shortage character={charId} slot={slot} item={itemId}");
                        }
                    }
                    if (used && (coolSec > 0 || effectSec > 0))
                        refreshTimed = true;
                    break;
                }

                // 8) [disguise] 城镇 COS 变身消耗品：扣减 1 个并记录冷却，服务端按 stk 的
                //    [string data]（`monster` / `npc`）+ [int data]（targetId, 持续秒数）直接设置变装外观并广播，
                //    不再等待客户端 CMD224 DISGUISE_REQUEST（60ACT8 客户端右键后并不发该包）。
                //    2026-12-21 真机校准（s149）：USERINFO 变装字段 type=1 查 npc/npc.lst（实证：type=1 id=10 → Lorian.npc 罗莉安），
                //    type=2 查 monster/monster.lst（胆小哥布林 monster 10 = Goblin/CowardGoblin.mob；婚纱哥布林 monster 61731 = Wedding_Goblin.mob）。
                if (rule.Disguise)
                {
                    byte kind = rule.DataString == "npc" ? (byte)1 : rule.DataString == "monster" ? (byte)2 : (byte)0;
                    ushort target = rule.DataInts.Count > 0 && rule.DataInts[0] is > 0 and <= 65535 ? (ushort)rule.DataInts[0] : (ushort)0;
                    uint durSec = rule.DataInts.Count > 1 && rule.DataInts[1] > 0 ? rule.DataInts[1] : 300u;
                    if (kind == 0 || target == 0)
                        break;
                    uint coolSec = rule.CoolTime == 0 ? 10u : (rule.CoolTime + 999u) / 1000u;
                    if (services.Characters.IsTimedItemCooling(charId, (long)key, now))
                        break;
                    used = services.Characters.ConsumeSlotWithTimedState(
                        charId,
                        0,
                        slot,
                        itemId,
                        item.ItemCount,
                        unlimited: false,
                        groupId: (long)key,
                        coolSeconds: coolSec,
                        effectSeconds: 0,
                        nowSec: now);
                    if (used)
                    {
                        refreshMainSlot = true;
                        refreshTimed = true;
                        disguiseKind = kind;
                        disguiseTargetId = target;
                        disguiseDurationSec = durSec;
                    }
                    break;
                }

                used = services.ConsumeWithCooldown(
                    charId,
                    slot,
                    itemId,
                    item.ItemCount,
                    key,
                    rule.CoolTime,
                    rule);
                if (used && rule.TownEffect && (rule.CoolTime > 0 || rule.EffectDuration > 0))
                    refreshTimed = true;
                break;
            }
        }

        var body = new ByteBuffer(4);
        body.U8(used ? (byte)1 : (byte)0);
        if (used)
        {
            body.U16(slot);
            body.U8(space);
        }
        else
        {
            body.U8(19);
            body.U8(space);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.USE_STACKABLE,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        bool sent = TcpServer.SendAll(client, bytes);

        DnfLog.Info(
            "server",
            $"Citris consume character={charId} slot={slot} space={space} item={itemId} committed={(used ? 1u : 0u)} sent={(sent ? 1u : 0u)}" +
            (consumedMaterials.Count > 0
                ? " mats=" + string.Join(",", consumedMaterials.ConvertAll(r => $"{r.ItemKey}x{r.ItemCount}"))
                : "") +
            (disguiseKind != 0 ? $" disguise={disguiseKind}:{disguiseTargetId}:{disguiseDurationSec}" : "") +
            (victoryPointsAdded != 0 ? $" winpoints=+{victoryPointsAdded}:{character.selectedCharacter.WinPoints}" : "") +
            (revivalCoinsAdded != 0 ? $" revival=+{revivalCoinsAdded}:{character.selectedCharacter.RevivalCoins}" : "") +
            (rareAvatarGranted != 0 ? $" rareavatar={rareAvatarGranted}" : "") +
            (rareGuideShown ? " rareguide=1" : "") +
            (maintenancePets is not null
                ? " maintenance=" + maintenancePets.Count + ":" +
                  string.Join(",", maintenancePets.ConvertAll(p => $"{p.Space}/{p.SlotIndex}:{p.ItemKey}"))
                : maintenanceNoTrial ? " maintenance=notrial" : ""));

        if (!sent)
            return DispatchResult.Disconnect;

        if (used && creatureUid != 0)
        {
            if (character.creatureDead && !sendCreatureLife(false))
                return DispatchResult.Disconnect;

            character.lastSyncedCreatureStomach = (uint)creatureStomach;
            var stomach = new ByteBuffer(8);
            stomach.U32(creatureUid);
            stomach.U32((uint)creatureStomach);
            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CREATURE_STATE,
                Body = stomach.Raw(),
            };
            byte[] update = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, update) || !sendBagSlotRefresh(7, slot))
                return DispatchResult.Disconnect;
        }

        if (used && clearSiegeGhost)
        {
            services.Characters.ClearVillageSiegeGhost(charId);
            if (character.selectedCharacter.VillageSiegeGhostUntil != 0)
            {
                character.selectedCharacter.VillageSiegeGhostUntil = 0;
                if (character.actorConnection is not null)
                    services.Town.SetTownGhost(character.actorConnection, false);

                var stateNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = 3,
                    Body = WorldAndPvpPackets.BuildUserState(character.selectedActorId, 0),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(stateNotice)))
                    return DispatchResult.Disconnect;

                refreshTownPresence(includeSelf: true);
                if (!flushTownPresence())
                    return DispatchResult.Disconnect;
            }
        }

        if (used && refreshMainSlot && !sendBagSlotRefresh(0, slot))
            return DispatchResult.Disconnect;

        if (used && maintenancePets is not null)
        {
            // s220 宠物权限书：逐槽刷新已转为永久的宠物（space3 装备宠物 / space7 宠物蛋），聊天栏提示结果。
            for (int i = 0; i < maintenancePets.Count; i++)
            {
                CharacterItem pet = maintenancePets[i];
                if (!sendBagSlotRefresh(pet.Space, (ushort)pet.SlotIndex))
                    return DispatchResult.Disconnect;
            }

            if (!sendChat(0, $"宠物权限书生效：已将 {maintenancePets.Count} 只体验版宠物变成永久宠物。"))
                return DispatchResult.Disconnect;
        }
        else if (maintenanceNoTrial &&
                 !sendChat(0, "宠物权限书：当前没有可变成永久的体验版宠物（未扣除权限书）。"))
        {
            return DispatchResult.Disconnect;
        }

        if (used && consumedMaterials.Count > 0 &&
            !syncTradeInventory(consumedMaterials, character.selectedCharacter.Gold))
        {
            return DispatchResult.Disconnect;
        }

        if (used && loosePackageDelivered is not null && loosePackageDelivered.Count > 0)
        {
            // 散装礼包（2周年庆礼包等）：同步新入包的内容物并提示。
            if (!syncTradeInventory(loosePackageDelivered, character.selectedCharacter.Gold))
                return DispatchResult.Disconnect;
            if (!sendChat(0, $"已开启礼包，获得 {loosePackageDelivered.Count} 件物品，已放入背包。"))
                return DispatchResult.Disconnect;
        }

        if (used && rareAvatarDelivered is not null && rareAvatarDelivered.Count > 0)
        {
            // 稀有装扮兑换券：同步新发放的稀有克隆装扮（space 1 装扮栏）并提示玩家。
            if (!syncTradeInventory(rareAvatarDelivered, character.selectedCharacter.Gold))
                return DispatchResult.Disconnect;
            if (!sendChat(0, "已使用稀有装扮兑换券，获得稀有克隆装扮 1 件（已放入装扮栏）。"))
                return DispatchResult.Disconnect;
        }

        if (used && rareGuideShown)
        {
            // s163：右键兑换券只在聊天栏给兑换指引（不扣券）；先确认本帧发送成功再提示。
            if (!sendChat(0, "[稀有装扮兑换] 使用方式：打开【商城 → 装扮】选择稀有装扮，在结算窗选好属性/期限后点「购买」，系统自动消耗 1 张稀有装扮兑换券（不扣点券）。"))
                return DispatchResult.Disconnect;
        }

        if (used && victoryPointsAdded != 0)
        {
            // PvP胜点兑换：刷新货币栏第 3 行（slot2 / ItemKey 2，WinPoints），与复活币刷 slot1 同法。
            var winPointNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(
                    0,
                    [InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)[2]]),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(winPointNotice)))
                return DispatchResult.Disconnect;
        }

        if (used && revivalCoinsAdded != 0)
        {
            // 可乐金牌兑换：刷新货币栏第 2 行（slot1 / ItemKey 1，RevivalCoins），与永久道具复活币补充包同法。
            var revivalNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(
                    0,
                    [InventoryPackets.CharacterCurrencyItems(character.selectedCharacter)[1]]),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(revivalNotice)))
                return DispatchResult.Disconnect;
        }

        if (used && disguiseKind != 0)
        {
            // COS 变装：服务端直接落变装状态并广播城镇 USERINFO（kind+index），无需客户端再发 CMD224。
            character.selectedCharacter.DisguiseType = disguiseKind;
            character.selectedCharacter.DisguiseTargetId = disguiseTargetId;
            character.selectedCharacter.DisguiseExpiresAt = now + disguiseDurationSec;
            refreshTownPresence(includeSelf: true);
            if (!flushTownPresence())
                return DispatchResult.Disconnect;
        }

        if (used && contractTrade is not null)
        {
            // 旧版三契约右键使用成功：同步新契约（PREMIUM 通知 kind 9/10/11 + 剩余秒数）、复活币余额、
            // 赠送的 50 个魔力果汁槽位，以及刷新后的角色属性（负重上限 +50% 等）。
            character.selectedCharacter.RevivalCoins = contractTrade.RevivalBalance;
            if (!syncPremiums(true))
                return DispatchResult.Disconnect;

            if (contractTrade.RevivalCredit != 0)
            {
                var coin = new CharacterItem
                {
                    SlotIndex = 1,
                    ItemKey = 1,
                    ItemCount = contractTrade.RevivalBalance,
                };
                var coinNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(0, [coin]),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(coinNotice)))
                    return DispatchResult.Disconnect;
            }

            if (contractDelivered.Count > 0 &&
                !syncTradeInventory(contractDelivered, character.selectedCharacter.Gold))
            {
                return DispatchResult.Disconnect;
            }

            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                !sendUpdatedStats())
            {
                return DispatchResult.Disconnect;
            }
        }

        if (used && refreshCera && !sendCeraBalanceNotice(updatedCeraBalance))
            return DispatchResult.Disconnect;

        if (used && refreshExpert)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                !syncExpertJob())
            {
                return DispatchResult.Disconnect;
            }
        }

        if (used && refreshFatigueInTown && !syncFatigue(false))
            return DispatchResult.Disconnect;

        if (used && refreshTimed && !syncTimedItems())
            return DispatchResult.Disconnect;

        if (character.pendingChallengerPremiumNotice)
        {
            character.pendingChallengerPremiumNotice = false;
            if (used && !sendChat(0, "挑战者礼品已使用：24 小时内疲劳值无限使用。"))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_MOVE_ITEMSPACE(WireFrame frame)
    {
        if (frame.Body.Length > 11 && (frame.Body[0] == 2 || frame.Body[11] == 2))
            return Handle_CARGO_MOVE(frame);
        if (frame.Body.Length > 11 && (frame.Body[0] == 4 || frame.Body[11] == 4))
            return Handle_TRADE_MOVE(frame);

        if (frame.Body.Length >= 22 &&
            frame.Body[0] == frame.Body[11] &&
            (frame.Body[0] == 0 || frame.Body[0] == 1 || frame.Body[0] == 7))
        {
            byte space = frame.Body[0];
            ushort firstSlot = BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2));
            uint firstItem = BinaryHelpers.RdU32(frame.Body.AsSpan(3, 4));
            uint count = BinaryHelpers.RdU32(frame.Body.AsSpan(7, 4));
            ushort secondSlot = BinaryHelpers.RdU16(frame.Body.AsSpan(12, 2));
            uint secondItem = BinaryHelpers.RdU32(frame.Body.AsSpan(14, 4));

            bool Fits(uint item, ushort slot)
            {
                if (item == 0)
                {
                    return space == 0
                        ? slot is >= 3 and <= 231
                        : space == 1
                            ? slot <= 104
                            : slot <= 237;
                }
                return PvfScriptHelpers.FitsInventorySlot(services.ResolveItemDefinition(item), space, slot);
            }

            ItemDefinition firstDef = services.ResolveItemDefinition(firstItem);
            uint stackLimit = firstDef.Stackable ? firstDef.StackLimit : 1u;

            uint mergedCount = 0;
            bool bagMoved = character.selectedCharacterValid &&
                            Fits(firstItem, firstSlot) &&
                            Fits(firstItem, secondSlot) &&
                            Fits(secondItem, firstSlot) &&
                            Fits(secondItem, secondSlot) &&
                            services.Characters.SwapBagItems(
                                character.selectedCharacter.CharacterId,
                                space,
                                firstSlot,
                                secondSlot,
                                firstItem,
                                secondItem,
                                count,
                                stackLimit,
                                out mergedCount);

            if (bagMoved && mergedCount != 0)
                count = mergedCount;

            var body = new ByteBuffer(12);
            body.U8(bagMoved ? (byte)1 : (byte)0);
            if (bagMoved)
            {
                body.U8(space);
                body.U16(firstSlot);
                body.U32(count);
                body.U8(space);
                body.U16(secondSlot);
            }
            else
            {
                body.U8(0x15);
                body.U8(space);
                body.U8(space);
            }

            var swapReply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.MOVE_ITEMSPACE,
                Body = body.Raw(),
            };
            var swapCodec = new WireCodec(services.Config.Mode);
            byte[] swapBytes = swapCodec.EncodeServer(swapReply);
            bool swapSent = TcpServer.SendAll(client, swapBytes);
            if (swapSent && bagMoved && mergedCount != 0)
            {
                List<CharacterItem> currentItems = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                CharacterItem? findSlotRow(ushort targetSlot)
                {
                    for (int i = 0; i < currentItems.Count; i++)
                    {
                        if (currentItems[i].Space == space && currentItems[i].SlotIndex == targetSlot)
                            return currentItems[i];
                    }
                    return null;
                }

                CharacterItem firstSync = findSlotRow(firstSlot) ?? new CharacterItem
                {
                    Space = space,
                    SlotIndex = firstSlot,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                };
                CharacterItem secondSync = findSlotRow(secondSlot) ?? new CharacterItem
                {
                    Space = space,
                    SlotIndex = secondSlot,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                };

                var mergeNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(space, [firstSync, secondSync], includeCargoCapacity: false),
                };
                if (!TcpServer.SendAll(client, swapCodec.EncodeServer(mergeNotice)))
                    return DispatchResult.Disconnect;
            }

            DnfLog.Info(
                "server",
                $"Citris bag swap character={character.selectedCharacter.CharacterId} slots={firstSlot},{secondSlot} items={firstItem},{secondItem} count={count} committed={(bagMoved ? 1u : 0u)} sent={(swapSent ? 1u : 0u)}");

            return swapSent ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        bool moved = false;
        byte savedDisguiseType = character.selectedCharacter.DisguiseType;
        ushort savedDisguiseTarget = character.selectedCharacter.DisguiseTargetId;
        long savedDisguiseExpires = character.selectedCharacter.DisguiseExpiresAt;

        if (character.selectedCharacterValid &&
            !character.dungeon.characterDead &&
            !character.dungeon.dungeonLoadingPending &&
            EquipmentRules.ReadEquipmentMove(frame.Body, out EquipmentMove move) &&
            services.Pvf is not null &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            character.selectedCharacter.DisguiseType = savedDisguiseType;
            character.selectedCharacter.DisguiseTargetId = savedDisguiseTarget;
            character.selectedCharacter.DisguiseExpiresAt = savedDisguiseExpires;

            // 宠物胶囊：客户端右键/双击宠物栏里的胶囊发的是“装备到宠物槽(3:19)”请求（19 号命令）。
            // 官方行为是胶囊原地变成随机宠物蛋，这里在装备交换之前拦截（见 CreatureSync.TryUseCreatureCapsule）。
            if (move.BagSpace == 7 && move.EquipmentSlot == 19 && move.BagSlot < 140 && move.BagItem != 0)
            {
                DispatchResult? capsule = TryUseCreatureCapsule(move);
                if (capsule.HasValue)
                    return capsule.Value;
            }

            if (!syncPremiums(false))
                return DispatchResult.Disconnect;

            long charId = character.selectedCharacter.CharacterId;
            long now = UnixNow();
            bool permitted = true;
            ushort requiredLevel = 0;
            byte requiredCreatureLevel = 0;
            ushort allowance = 0;
            bool incomingClearAvatar = false;
            bool outgoingClearAvatar = false;

            // 禁止每次穿脱宠物/宠物装备都无条件重发 NOTI 105 (CREATURE_ITEM_LIST)；
            // 仅当穿戴尚未完成 EnsureCreature 初始化或本会话首次见到的新宠物时按需同步一次。
            if (move.BagSpace == 7 && move.EquipmentSlot == 19 && move.BagItem != 0)
            {
                List<CharacterItem> petItems = services.Characters.ListItems(charId);
                CharacterItem? bagPet = null;
                for (int i = 0; i < petItems.Count; i++)
                {
                    if (petItems[i].Space == 7 && petItems[i].SlotIndex == move.BagSlot)
                    {
                        bagPet = petItems[i];
                        break;
                    }
                }

                if (bagPet is null)
                {
                    permitted = false;
                }
                else if (bagPet.CreatureUid == 0 || !character.syncedCreatureUids.Contains(bagPet.CreatureUid))
                {
                    if (!syncCreatureInventory())
                        return DispatchResult.Disconnect;

                    List<CharacterItem> refreshedPets = services.Characters.ListItems(charId);
                    for (int i = 0; i < refreshedPets.Count; i++)
                    {
                        if (refreshedPets[i].Space == 7 &&
                            refreshedPets[i].SlotIndex == move.BagSlot &&
                            refreshedPets[i].CreatureUid != 0)
                        {
                            character.syncedCreatureUids.Add(refreshedPets[i].CreatureUid);
                            break;
                        }
                    }
                }
            }

            ReadOnlySpan<uint> pair = [move.BagItem, move.EquippedItem];
            foreach (uint item in pair)
            {
                if (!permitted)
                    break;
                if (item == 0)
                    continue;

                if (!services.EquipmentList.TryGetValue(item, out string? eqPath))
                {
                    permitted = false;
                    break;
                }

                EquipmentRule rule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + eqPath));
                if (item == move.BagItem)
                    incomingClearAvatar = rule.ClearAvatar;
                else
                    outgoingClearAvatar = rule.ClearAvatar;

                if (item == move.BagItem)
                {
                    requiredLevel = rule.MinimumLevel;
                    requiredCreatureLevel = rule.CreatureMinimumLevel;
                    if (move.BagSpace == 7 && rule.Slot == 19 && rule.CreatureSubtype != 0)
                    {
                        permitted = false;
                        break;
                    }

                    // 穿戴宠物装备（槽位 20..22）时，强制校验当前出战宠物存在、未过期、物种槽位匹配且宠物等级达标
                    if (move.BagSpace == 7 && move.EquipmentSlot is >= 20 and <= 22)
                    {
                        List<CharacterItem> currentItems = services.Characters.ListItems(charId);
                        CharacterItem? equippedPet = null;
                        for (int i = 0; i < currentItems.Count; i++)
                        {
                            if (currentItems[i].Space == 3 && currentItems[i].SlotIndex == 19)
                            {
                                equippedPet = currentItems[i];
                                break;
                            }
                        }

                        if (equippedPet is null ||
                            equippedPet.CreatureUid == 0 ||
                            (equippedPet.ExpiresAt != 0 && equippedPet.ExpiresAt <= now) ||
                            !services.Characters.ReadCreature(charId, equippedPet.CreatureUid, out CreatureRecord activePet) ||
                            activePet.Level < requiredCreatureLevel ||
                            !services.EquipmentList.TryGetValue(equippedPet.ItemKey, out string? petEqPath))
                        {
                            permitted = false;
                            break;
                        }

                        string petEqText = services.Pvf.ReadText("equipment/" + petEqPath);
                        CreatureEquipmentRule petEqRule = CreatureRules.ReadCreatureEquipment(petEqText);
                        Dictionary<uint, string> speciesMap = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("creature/creature.lst"));
                        if (!petEqRule.Valid ||
                            !speciesMap.TryGetValue(petEqRule.Species, out string? speciesScript))
                        {
                            permitted = false;
                            break;
                        }

                        CreatureDefinition speciesDef = CreatureRules.ReadCreatureDefinition(
                            petEqText,
                            services.Pvf.ReadText("creature/" + speciesScript));
                        if (!speciesDef.Valid ||
                            (speciesDef.ArtifactSlots & (1u << (move.EquipmentSlot - 20))) == 0)
                        {
                            permitted = false;
                            break;
                        }
                    }

                    var definitions = services.PremiumDefinitions();
                    // 霸王契约（type 22，全部位 +5）与旧版勇猛/守护/祝福之契约（type 9/10/11，分别 武器 / 防具 / 首饰 +5）
                    // 都按 premiumlist [over equipinfo] 的 slot→level 表给对应部位放宽穿戴登记。
                    allowance = PremiumRules.EquipmentAllowanceFor(character.premiums, definitions, rule.Type, now);
                }

                if (!rule.Valid ||
                    rule.Slot != move.EquipmentSlot ||
                    (item == move.BagItem &&
                     (character.selectedCharacter.Job >= 7 ||
                      (rule.Jobs & (1u << character.selectedCharacter.Job)) == 0 ||
                      (int)character.selectedCharacter.Level + allowance < rule.MinimumLevel)))
                {
                    permitted = false;
                    break;
                }
            }

            if (permitted)
            {
                moved = services.Characters.SwapEquipment(
                    charId,
                    move.BagSpace,
                    move.BagSlot,
                    move.EquipmentSlot,
                    move.BagItem,
                    move.EquippedItem,
                    requiredLevel,
                    allowance,
                    incomingClearAvatar,
                    outgoingClearAvatar,
                    requiredCreatureLevel);
            }
        }
        else
        {
            EquipmentRules.ReadEquipmentMove(frame.Body, out move);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.MOVE_ITEMSPACE,
            Body = EquipmentRules.BuildEquipmentMoveReply(move, moved),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        bool sent = TcpServer.SendAll(client, bytes);

        DnfLog.Info(
            "server",
            $"Citris equipment swap character={character.selectedCharacter.CharacterId} bag={move.BagSpace}:{move.BagSlot} item={move.BagItem} equip=3:{move.EquipmentSlot} item={move.EquippedItem} committed={(moved ? 1u : 0u)} sent={(sent ? 1u : 0u)}");

        if (!sent)
            return DispatchResult.Disconnect;

        if (moved)
        {
            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
                return DispatchResult.Disconnect;

            character.selectedCharacter.AvatarLooks = current.AvatarLooks;
            long charId = character.selectedCharacter.CharacterId;

            if (move.EquipmentSlot == 19)
            {
                List<CharacterItem> updatedItems = services.Characters.ListItems(charId);
                CharacterItem? activePetItem = null;
                for (int i = 0; i < updatedItems.Count; i++)
                {
                    if (updatedItems[i].Space == 3 && updatedItems[i].SlotIndex == 19)
                    {
                        activePetItem = updatedItems[i];
                        break;
                    }
                }

                uint newPetUid = activePetItem?.CreatureUid ?? 0;
                if (newPetUid != 0)
                    character.syncedCreatureUids.Add(newPetUid);

                character.activeCreatureUid = newPetUid;
                character.lastSyncedCreatureStomach = uint.MaxValue;
                character.creatureTick = TickMs();

                if (character.dungeon.activeDungeonId != 0)
                {
                    if (newPetUid != 0 && services.Characters.ReadCreature(charId, newPetUid, out CreatureRecord petState))
                    {
                        bool alive = petState.NoCharge || petState.Stomach >= 1.0;
                        character.creatureDead = !alive;

                        character.lastSyncedCreatureStomach = (uint)petState.Stomach;
                        var stomachBuf = new ByteBuffer(8);
                        stomachBuf.U32(newPetUid);
                        stomachBuf.U32((uint)petState.Stomach);
                        var stateNotice = new WireFrame
                        {
                            Type = 0,
                            ProtocolId = (ushort)ServerNotification.CREATURE_STATE,
                            Body = stomachBuf.Raw(),
                        };
                        if (!TcpServer.SendAll(client, codec.EncodeServer(stateNotice)))
                            return DispatchResult.Disconnect;
                    }
                    else if (newPetUid == 0)
                    {
                        character.creatureDead = false;
                    }

                    // 无论单人还是组队地下城，穿戴/更换/卸下宠物后都必须推送 USERINFO (sub=0)，
                    // 触发客户端 CPlayer::ApplyUserInfo (0x004E4EA0) -> CPlayer::CreateCreature (0x004D9F70)
                    // 实时生成/替换/移除当前房间内的宠物实体并绑定右下角宠物状态 UI。
                    var dungeonIdentity = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.USERINFO,
                        Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                            character.selectedCharacter,
                            character.selectedActorId,
                            updatedItems,
                            services.ChannelServerGroup),
                    };
                    if (!sendDungeonPacket(dungeonIdentity))
                        return DispatchResult.Disconnect;
                }
            }

            if (character.dungeon.activeDungeonId == 0)
            {
                refreshTownPresence(true);
                if (!flushTownPresence())
                    return DispatchResult.Disconnect;
            }
        }

        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_GET_ITEM(WireFrame frame)
    {
        if (character.dungeon.partyRun is not null)
            return pickupPartyItem(frame);

        var hex = new StringBuilder(frame.Body.Length * 3);
        for (int i = 0; i < frame.Body.Length; i++)
        {
            hex.Append(frame.Body[i].ToString("X2"));
            hex.Append(' ');
        }

        DnfLog.Info(
            "server",
            $"Citris {(frame.ProtocolId == (ushort)ClientCommand.GET_ITEM ? "GetItem" : "CollectItems")} command {frame.ProtocolId} observed len={frame.Body.Length} hex={hex}");

        if (frame.ProtocolId == (ushort)ClientCommand.GET_ITEM &&
            frame.Body.Length >= 2 &&
            character.selectedCharacterValid)
        {
            // A66 GetItem::send 使用 SendCmdOkPacket：成功为 {1}，失败为 {0, error}。
            ushort groundUid = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
            DungeonWorldState world = character.dungeon.World();
            bool hasItem = world.groundItems.TryGetValue(groundUid, out DungeonWorldState.GroundItem? found);
            bool hasMoney = world.groundGold.TryGetValue(groundUid, out DungeonWorldState.GroundGold money);

            uint creditedGold = 0;
            byte resultCode = 21;
            uint storedSlot = 0;
            byte storedSpace = 0;
            var storedRows = new List<CharacterItem>();

            if (hasMoney)
            {
                if (character.dungeon.activeDungeonId != 0 &&
                    money.Room == world.currentRoomKey &&
                    services.Characters.AddGold(
                        character.selectedCharacter.CharacterId,
                        money.Amount,
                        out uint balance,
                        dungeonReward: true))
                {
                    creditedGold = money.Amount;
                    character.selectedCharacter.Gold = balance;
                    world.groundGold.Remove(groundUid);
                    resultCode = 1;
                    DnfLog.Info("server", $"Citris gold pickup uid={groundUid} credit={creditedGold} balance={balance}");
                }
            }
            else if (hasItem && found is not null)
            {
                ItemDefinition definition = services.ResolveItemDefinition(found.Item.ItemKey);
                if (character.dungeon.activeDungeonId == 0 || found.Room != world.currentRoomKey)
                {
                    DnfLog.Warn("server", $"Citris pickup uid={groundUid} rejected: wrong room");
                }
                else if (!definition.Valid)
                {
                    DnfLog.Warn("server", $"Citris pickup unsupported definition item={found.Item.ItemKey}; retained");
                }
                else
                {
                    CharacterItem item = found.Item.Clone();
                    item.Space = definition.Space;
                    bool consumable = definition.Stackable && definition.Space == 0 && definition.Begin == 41;
                    StoreItemResult stored = services.Characters.StoreItemSplit(
                        character.selectedCharacter.CharacterId,
                        item,
                        definition.Begin,
                        definition.End,
                        definition.Stackable,
                        definition.StackLimit,
                        storedRows,
                        consumable ? 3u : 1u,
                        consumable ? 8u : 0u);

                    if (stored == StoreItemResult.Ok && storedRows.Count > 0)
                    {
                        storedSlot = storedRows[0].SlotIndex;
                        storedSpace = item.Space;
                        resultCode = 1;
                        DnfLog.Info(
                            "server",
                            $"Citris pickup uid={groundUid} item={item.ItemKey} amount={item.ItemCount} space={item.Space} slot={storedSlot} rows={storedRows.Count}");
                        world.groundItems.Remove(groundUid);
                        // s263：活动 56「为了变强」—— 神器品质卡片实际拾取入包后触发（每角色每周期最多 3 次）
                        services.NotifyPowerCardObtained(
                            character.selectedCharacter.CharacterId,
                            item.ItemKey,
                            (int)Math.Min(int.MaxValue, item.ItemCount));
                    }
                    else
                    {
                        if (stored == StoreItemResult.Full)
                            resultCode = 4;
                        DnfLog.Warn("server", $"Citris pickup uid={groundUid} item={item.ItemKey} storage result={(uint)stored}; retained");
                    }
                }
            }
            else
            {
                DnfLog.Warn("server", $"Citris pickup uid={groundUid} is not one of our ground items");
            }

            if (resultCode == 1)
            {
                var pickBody = new ByteBuffer(28);
                pickBody.U16(groundUid);
                pickBody.U16(character.selectedActorId);
                if (creditedGold != 0)
                {
                    for (byte partySlot = 0; partySlot < 4; partySlot++)
                    {
                        pickBody.U8(partySlot == 0 ? (byte)1 : (byte)0);
                        pickBody.U32(partySlot == 0 ? creditedGold : 0u);
                        if (partySlot == 0)
                            pickBody.U8(0);
                    }
                }
                else
                {
                    pickBody.U8(0);
                    pickBody.U8(0);
                    pickBody.U8(0);
                    pickBody.U8(0);
                    pickBody.U16(character.selectedActorId);
                    pickBody.U16((ushort)storedSlot);
                    pickBody.U8(0);
                }

                // 尾部追加 4 字节零填充，防止 Citris case 39 回退分支 sub_C306B0 多读一个 U32 导致下溢异常。
                pickBody.U32(0);

                var pickNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.GET_ITEM,
                    Body = pickBody.Raw(),
                };
                var pickCodec = new WireCodec(services.Config.Mode);
                byte[] pickBytes = pickCodec.EncodeServer(pickNotice);
                bool pickSent = TcpServer.SendAll(client, pickBytes);

                DnfLog.Info(
                    "server",
                    $"Citris pickup notification 39 uid={groundUid} actor={character.selectedActorId} slot={storedSlot} body={pickNotice.Body.Length} ok={(pickSent ? 1u : 0u)}");

                if (!pickSent)
                    return DispatchResult.Disconnect;

                if (creditedGold == 0)
                {
                    var slotSet = new HashSet<uint> { storedSlot };
                    for (int i = 0; i < storedRows.Count; i++)
                        slotSet.Add(storedRows[i].SlotIndex);

                    List<CharacterItem> rows = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                    var refreshedRows = new List<CharacterItem>(slotSet.Count);
                    for (int i = 0; i < rows.Count; i++)
                    {
                        if (rows[i].Space == storedSpace && slotSet.Contains(rows[i].SlotIndex))
                            refreshedRows.Add(rows[i]);
                    }

                    if (refreshedRows.Count > 0)
                    {
                        var sync = new WireFrame
                        {
                            Type = 0,
                            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                            Body = InventoryPackets.BuildInventorySync(storedSpace, refreshedRows, includeCargoCapacity: false),
                        };
                        byte[] syncBytes = pickCodec.EncodeServer(sync);
                        if (!TcpServer.SendAll(client, syncBytes))
                            return DispatchResult.Disconnect;
                    }
                }
            }

            var pickupReplyBody = new ByteBuffer(2);
            pickupReplyBody.U8(resultCode == 1 ? (byte)1 : (byte)0);
            if (resultCode != 1)
                pickupReplyBody.U8(resultCode);

            var pickupReply = new WireFrame
            {
                Type = 1,
                ProtocolId = (ushort)ClientCommand.GET_ITEM,
                Body = pickupReplyBody.Raw(),
            };
            var pickupCodec = new WireCodec(services.Config.Mode);
            byte[] pickupBytes = pickupCodec.EncodeServer(pickupReply);
            bool pickupSent = TcpServer.SendAll(client, pickupBytes);

            DnfLog.Info(
                "server",
                $"Citris GetItem 46 reply code={resultCode} body={pickupReply.Body.Length} ok={(pickupSent ? 1u : 0u)}");

            if (!pickupSent)
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal ushort allocateGroundUid()
    {
        DungeonWorldState world = character.dungeon.World();
        const ushort first = 1;
        const ushort last = ushort.MaxValue - 1;

        if (world.nextGroundItemId < first || world.nextGroundItemId > last)
            world.nextGroundItemId = first;

        for (uint attempts = 0; attempts <= (uint)last - first; attempts++)
        {
            ushort uid = world.nextGroundItemId;
            world.nextGroundItemId = uid == last ? first : (ushort)(uid + 1);
            if (!world.groundItems.ContainsKey(uid) && !world.groundGold.ContainsKey(uid))
                return uid;
        }

        DnfLog.Err(
            "server",
            $"Citris ground uid exhausted room={world.currentRoomKey} items={world.groundItems.Count} gold={world.groundGold.Count}");
        return 0;
    }
}
