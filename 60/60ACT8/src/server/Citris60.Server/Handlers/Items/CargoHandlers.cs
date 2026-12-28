namespace Citris60.Server;

/// <summary>
/// 个人仓库内部交换与背包-仓库跨空间存取物品处理器
/// （1:1 对应 C++ handlers/cargo.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_CARGO_MOVE(WireFrame frame)
    {
        bool sized = frame.Body.Length == 22 || frame.Body.Length == 32;
        byte sourceSpace = sized ? frame.Body[0] : (byte)255;
        byte targetSpace = sized ? frame.Body[11] : (byte)255;
        ushort sourceSlot = sized ? BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2)) : (ushort)0;
        ushort requestedSlot = sized ? BinaryHelpers.RdU16(frame.Body.AsSpan(12, 2)) : (ushort)0;
        uint sourceKey = sized ? BinaryHelpers.RdU32(frame.Body.AsSpan(3, 4)) : 0u;
        uint targetKey = sized ? BinaryHelpers.RdU32(frame.Body.AsSpan(14, 4)) : 0u;
        uint amount = sized ? BinaryHelpers.RdU32(frame.Body.AsSpan(7, 4)) : 0u;

        uint targetSlot = requestedSlot;
        bool moved = false;
        uint sameSpaceMerged = 0;
        var movedTargetRows = new List<CharacterItem>();

        if (sized &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            !character.dungeon.dungeonLoadingPending &&
            services.Characters.LoadCargoCapacity(accountId, character.selectedCharacter.CharacterId, out ushort capacity))
        {
            if (sourceSpace == 2 && targetSpace == 2 && sourceSlot < capacity && requestedSlot < capacity)
            {
                ItemDefinition srcDef = services.ResolveItemDefinition(sourceKey);
                uint stackLimit = srcDef.Stackable ? srcDef.StackLimit : 1u;
                moved = services.Characters.SwapBagItems(
                    character.selectedCharacter.CharacterId,
                    2,
                    sourceSlot,
                    requestedSlot,
                    sourceKey,
                    targetKey,
                    amount,
                    stackLimit,
                    out sameSpaceMerged);
                if (moved && sameSpaceMerged != 0)
                    amount = sameSpaceMerged;
            }
            else if ((sourceSpace is 0 or 7 && targetSpace == 2) ||
                     (sourceSpace == 2 && targetSpace is 0 or 7))
            {
                byte bagSpace = sourceSpace == 2 ? targetSpace : sourceSpace;
                List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                CharacterItem? source = null;
                for (int i = 0; i < items.Count; i++)
                {
                    CharacterItem item = items[i];
                    if (item.Space == sourceSpace && item.SlotIndex == sourceSlot && item.ItemKey == sourceKey)
                    {
                        source = item;
                        break;
                    }
                }

                ItemDefinition rule = services.ResolveItemDefinition(sourceKey);
                bool validPetContainer = true;
                if (bagSpace == 7 && source is not null && !rule.Stackable && rule.Begin == 0)
                {
                    // 仅允许未孵化宠物蛋（Subtype == 1）进出仓库，严禁已孵化宠物模板
                    validPetContainer = services.Pvf is not null &&
                                        services.EquipmentList.TryGetValue(sourceKey, out string? eqPath) &&
                                        CreatureRules.ReadCreatureEquipment(services.Pvf.ReadText("equipment/" + eqPath)).Subtype == 1;
                }

                if (source is not null &&
                    source.CreatureUid == 0 &&
                    validPetContainer &&
                    rule.Valid &&
                    rule.Space == bagSpace &&
                    !PvfScriptHelpers.IsTowerTemporaryItem(sourceKey) &&
                    amount != 0 &&
                    amount <= source.ItemCount &&
                    (rule.Stackable || amount == 1) &&
                    (sourceSpace == 2 ? sourceSlot < capacity : PvfScriptHelpers.FitsInventorySlot(rule, sourceSpace, sourceSlot)))
                {
                    CharacterItem destItem = source.Clone();
                    destItem.Space = targetSpace;
                    destItem.SlotIndex = requestedSlot;

                    var grant = new QuestItemGrant
                    {
                        Item = destItem,
                        Begin = targetSpace == 2 ? 0u : rule.Begin,
                        End = targetSpace == 2 ? (uint)(capacity - 1) : rule.End,
                        Stackable = rule.Stackable,
                        StackLimit = rule.StackLimit,
                    };

                    if (targetSpace == 0 && (rule.Begin == 9 || rule.Begin == 41))
                    {
                        grant.ExtraStackBegin = 3;
                        grant.ExtraStackEnd = 8;
                    }

                    moved = services.Characters.MoveCargoOrPetItem(
                        accountId,
                        character.selectedCharacter.CharacterId,
                        source,
                        amount,
                        grant,
                        out targetSlot,
                        movedTargetRows);
                }
            }
        }

        var body = new ByteBuffer(12);
        body.U8(moved ? (byte)1 : (byte)0);
        if (moved)
        {
            body.U8(sourceSpace);
            body.U16(sourceSlot);
            body.U32(amount);
            body.U8(targetSpace);
            body.U16((ushort)targetSlot);
        }
        else
        {
            body.U8(0x15);
            body.U8(sourceSpace);
            body.U8(targetSpace);
        }

        var codec = new WireCodec(services.Config.Mode);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = body.Raw(),
        };
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (moved && sameSpaceMerged != 0)
        {
            List<CharacterItem> currentItems = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? findCargoSlot(ushort slotIdx)
            {
                for (int i = 0; i < currentItems.Count; i++)
                {
                    if (currentItems[i].Space == 2 && currentItems[i].SlotIndex == slotIdx)
                        return currentItems[i];
                }
                return null;
            }

            CharacterItem firstSync = findCargoSlot(sourceSlot) ?? new CharacterItem
            {
                Space = 2,
                SlotIndex = sourceSlot,
                ItemKey = uint.MaxValue,
                ItemCount = 0,
            };
            CharacterItem secondSync = findCargoSlot(requestedSlot) ?? new CharacterItem
            {
                Space = 2,
                SlotIndex = requestedSlot,
                ItemKey = uint.MaxValue,
                ItemCount = 0,
            };

            var mergeNotice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(2, [firstSync, secondSync], includeCargoCapacity: false),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(mergeNotice)))
                return DispatchResult.Disconnect;
        }
        else if (moved && movedTargetRows.Count > 1)
        {
            var targetSlotSet = new HashSet<uint>();
            for (int i = 0; i < movedTargetRows.Count; i++)
                targetSlotSet.Add(movedTargetRows[i].SlotIndex);

            List<CharacterItem> currentItems = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            var refreshedRows = new List<CharacterItem>(targetSlotSet.Count);
            for (int i = 0; i < currentItems.Count; i++)
            {
                if (currentItems[i].Space == targetSpace && targetSlotSet.Contains(currentItems[i].SlotIndex))
                    refreshedRows.Add(currentItems[i]);
            }

            if (refreshedRows.Count > 0)
            {
                var splitNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                    Body = InventoryPackets.BuildInventorySync(targetSpace, refreshedRows, includeCargoCapacity: false),
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(splitNotice)))
                    return DispatchResult.Disconnect;
            }
        }

        // A66 DisPatcher_MoveItem::send (081C5B76) 仅回复本包；Citris 00496980 直接转移原客户端实例并保留锁状态。
        DnfLog.Info(
            "cargo",
            $"character={character.selectedCharacter.CharacterId} from={sourceSpace}:{sourceSlot} to={targetSpace}:{targetSlot} item={sourceKey} amount={amount} committed={(moved ? 1u : 0u)}");
        return DispatchResult.Continue;
    }
}
