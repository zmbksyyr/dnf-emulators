namespace Citris60.Server;

/// <summary>
/// 装备品级调整箱与黄金蜜蜡重新封装处理器
/// （1:1 对应 C++ handlers/item_reseal.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_MOD_ITEM_ATTR(WireFrame frame)
    {
        byte error = 19;
        uint remaining = 0;
        uint cost = 0;
        ushort waxSlot = 0;
        ushort operation = 0;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        byte[] body = frame.Body;

        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null &&
            body.Length >= 8 &&
            (body.Length == 8 || body.Length == 16) &&
            ItemScriptSectionHelpers.AllZero(body.AsSpan(8)))
        {
            ushort slot = BinaryHelpers.RdU16(body.AsSpan(0, 2));
            uint key = BinaryHelpers.RdU32(body.AsSpan(2, 4));
            waxSlot = BinaryHelpers.RdU16(body.AsSpan(6, 2));

            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? equip = null;
            CharacterItem? wax = null;
            for (int i = 0; i < items.Count; i++)
            {
                CharacterItem row = items[i];
                if (equip is null && row.Space == 0 && row.SlotIndex == slot && row.ItemKey == key)
                    equip = row;
                if (wax is null && row.Space == 0 && row.SlotIndex == waxSlot)
                    wax = row;
            }

            var locks = new List<ItemLockState>();
            bool locksRead = services.Characters.ListItemLocks(character.selectedCharacter.CharacterId, locks);
            bool locked = false;
            if (locksRead)
            {
                for (int i = 0; i < locks.Count; i++)
                {
                    if (locks[i].Space == 0 && locks[i].Slot == slot && locks[i].State != 0)
                    {
                        locked = true;
                        break;
                    }
                }
            }

            // Citris 将错误码 199 映射至原生锁定提示字符串 42232（对应 A66 错误码 213）。
            if (equip is not null && locked)
                error = 199;

            if (locksRead &&
                !locked &&
                equip is not null &&
                wax is not null &&
                !ReferenceEquals(equip, wax) &&
                slot != waxSlot &&
                equip.ExpiresAt == 0 &&
                equip.CreatureUid == 0 &&
                equip.ItemCount == 1)
            {
                ItemDefinition definition = services.ResolveItemDefinition(key);
                if (definition.Valid &&
                    !definition.Stackable &&
                    definition.Space == 0 &&
                    definition.Begin == 9 &&
                    definition.End == 40 &&
                    services.EquipmentList.TryGetValue(key, out string? equipmentPath) &&
                    services.StackableList.TryGetValue(wax.ItemKey, out string? waxPath))
                {
                    var grant = new QuestItemGrant { Item = equip.Clone() };
                    string materialPath = PvfScriptHelpers.LowerPath(waxPath);

                    if (materialPath == "cash/box_kaleido.stk")
                    {
                        operation = 2;
                        cost = 1;
                        // A66 以非负 31 位随机品级种子替换装备 add_info，与物理叠加数量分离存储。
                        grant.Item.QualitySeed = ItemQualityRules.NewEquipmentQualitySeed();
                    }
                    else if (materialPath == "cash/candle_goldwax.stk" && !equip.Sealed)
                    {
                        ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + equipmentPath));
                        byte times = (byte)(equip.ItemAttr >> 5);
                        if (ItemResealRules.ReadResealCost(services.Pvf.ReadText("etc/reseal.etc"), info, times, out cost))
                        {
                            operation = 1;
                            grant.Item.Sealed = true;
                            grant.Item.ItemAttr = (byte)((equip.ItemAttr & 31) | ((times + 1) << 5));
                        }
                    }

                    if (operation != 0 && wax.ItemCount >= cost)
                    {
                        grant.Begin = slot;
                        grant.End = slot;
                        grant.Stackable = false;
                        grant.StackLimit = 1;

                        StoreItemResult result = services.Characters.TradeItems(
                            character.selectedCharacter.CharacterId,
                            [equip, wax],
                            [equip.ItemCount, cost],
                            [],
                            0,
                            0,
                            [grant],
                            delivered,
                            consumed,
                            out uint goldBalance);

                        if (result == StoreItemResult.Ok)
                        {
                            character.selectedCharacter.Gold = goldBalance;
                            error = 0;
                            remaining = wax.ItemCount - cost;
                        }
                    }
                }
            }
        }

        var outBuf = new ByteBuffer(10);
        outBuf.U8(error != 0 ? (byte)0 : (byte)1);
        if (error != 0)
        {
            outBuf.U8(error);
        }
        else
        {
            outBuf.U16(waxSlot);
            outBuf.U32(remaining);
            outBuf.U16(operation);
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = outBuf.Raw(),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris modify-item character={character.selectedCharacter.CharacterId} operation={operation} cost={cost} remaining={remaining} error={error}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (error == 0 && !syncTradeInventory(delivered, character.selectedCharacter.Gold))
            return DispatchResult.Disconnect;

        return DispatchResult.Continue;
    }
}
