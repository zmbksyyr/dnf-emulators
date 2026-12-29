namespace Citris60.Server;

/// <summary>
/// 组队地下城金币平分与掉落轮流顺位/本职武器偏好掷骰拾取处理器
/// （1:1 对应 C++ handlers/party_pickup.cpp；Handle_GET_ITEM 位于库存模块并转发至 pickupPartyItem）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult pickupPartyItem(WireFrame frame)
    {
        PartyDungeonRun? run = character.dungeon.partyRun;
        int picker = partyRunSlot();
        byte error = 21;
        var codec = new WireCodec(services.Config.Mode);

        if (run is not null &&
            picker >= 0 &&
            frame.ProtocolId == (ushort)ClientCommand.GET_ITEM &&
            frame.Body.Length >= 16 &&
            frame.Body[2] <= 1 &&
            character.dungeon.activeDungeonId != 0 &&
            !run.Loading &&
            !run.Returning &&
            !character.dungeon.dungeonLoadingPending &&
            !character.dungeon.characterDead)
        {
            ushort uid = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
            DungeonWorldState world = run.World;
            bool hasMoney = world.groundGold.TryGetValue(uid, out DungeonWorldState.GroundGold money);
            bool hasItem = world.groundItems.TryGetValue(uid, out DungeonWorldState.GroundItem? found);

            var body = new ByteBuffer(32);
            body.U16(uid);
            body.U16(character.selectedActorId);
            PartyLootResult? lootResult = null;

            if (hasMoney && money.Room == world.currentRoomKey)
            {
                Span<long> characters = stackalloc long[4];
                Span<uint> amounts = stackalloc uint[4];
                uint count = 0;
                for (int i = 0; i < 4; i++)
                {
                    if (run.Members[i].Active)
                    {
                        characters[i] = run.Members[i].Character;
                        count++;
                    }
                }

                if (count != 0)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        if (characters[i] != 0)
                            amounts[i] = money.Amount / count;
                    }
                    amounts[picker] += money.Amount % count;

                    if (services.Characters.AddPartyGold(characters, amounts))
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            body.U8(characters[i] != 0 ? (byte)1 : (byte)0);
                            body.U32(amounts[i]);
                            if (characters[i] != 0)
                                body.U8(0);
                        }
                        world.groundGold.Remove(uid);
                        error = 1;
                        queuePartyEvent(new PartyDungeonEvent { Type = PartyDungeonEvent.Kind.Reload });
                    }
                }
            }
            else if (hasItem && found is not null && found.Room == world.currentRoomKey)
            {
                var request = new PartyLootRequest
                {
                    Item = found.Item.Clone(),
                    Definition = services.ResolveItemDefinition(found.Item.ItemKey),
                    PreviousOrdinal = run.LastLootSlot,
                };

                string script = string.Empty;
                var equipment = new EquipmentRule();
                if (request.Definition.Stackable)
                {
                    if (services.StackableList.TryGetValue(request.Item.ItemKey, out string? stackPath) && services.Pvf is not null)
                        script = services.Pvf.ReadText("stackable/" + stackPath);
                }
                else
                {
                    if (services.EquipmentList.TryGetValue(request.Item.ItemKey, out string? equipPath) && services.Pvf is not null)
                        script = services.Pvf.ReadText("equipment/" + equipPath);
                    equipment = EquipmentRules.ReadEquipmentRule(script);
                }

                var sections = DropRules.ReadDropSections(script);
                List<double> rarity = DropRules.DropNumbers(sections, "[rarity]");
                List<double> epicRouting = DropRules.DropNumbers(sections, "[epic routing]");
                bool choiceRequired = (rarity.Count > 0 && (rarity[0] == 4 || rarity[0] == 5)) ||
                                      (epicRouting.Count > 0 && epicRouting[0] == 1);

                request.Roll = choiceRequired
                    ? frame.Body[2] == 1
                    : (!request.Definition.Stackable || (rarity.Count > 0 && rarity[0] > 0));

                for (int i = 0; i < 4; i++)
                {
                    PartyDungeonMember member = run.Members[i];
                    if (!member.Active || !member.Alive || (!request.Roll && i != picker))
                        continue;

                    if (!services.Characters.Get(member.Account, member.Slot, out CharacterRecord current) ||
                        current.CharacterId != member.Character)
                    {
                        return DispatchResult.Disconnect;
                    }

                    request.Characters[i] = member.Character;
                    request.WeaponPreference[i] =
                        equipment.Valid &&
                        equipment.Slot == 9 &&
                        current.Job < 32 &&
                        (equipment.Jobs & (1u << current.Job)) != 0;
                }

                StoreItemResult stored = services.Characters.StorePartyDrop(request, out PartyLootResult result);
                if (stored == StoreItemResult.Ok)
                {
                    lootResult = result;
                    for (int i = 0; i < result.Dice.Length; i++)
                        body.U8(result.Dice[i]);
                    body.U16(run.Members[result.Winner].Actor);
                    body.U16((ushort)result.Slot);
                    body.U8(0);

                    run.LastLootSlot = result.NextOrdinal;
                    world.groundItems.Remove(uid);
                    error = 1;
                    // s263：活动 56「为了变强」—— 组队拾取胜者实际入包神器品质卡片后触发（每角色每周期最多 3 次）
                    services.NotifyPowerCardObtained(
                        run.Members[result.Winner].Character,
                        request.Item.ItemKey,
                        (int)Math.Min(int.MaxValue, request.Item.ItemCount));

                    DnfLog.Info(
                        "server",
                        $"Citris party pickup uid={uid} item={request.Item.ItemKey} picker={character.selectedActorId} " +
                        $"winner={run.Members[result.Winner].Actor} slot={result.Slot} " +
                        $"dice={result.Dice[0]},{result.Dice[1]},{result.Dice[2]},{result.Dice[3]} " +
                        $"choiceRequired={(choiceRequired ? 1u : 0u)} requestedRoll={frame.Body[2]} roll={(request.Roll ? 1u : 0u)}");
                }
                else if (stored == StoreItemResult.Full)
                {
                    error = 4;
                }
            }

            if (error == 1)
            {
                body.U32(0);
                sendDungeonPacket(new WireFrame
                {
                    ProtocolId = (ushort)ServerNotification.GET_ITEM,
                    Body = body.Raw(),
                });

                if (lootResult is { StoredRows.Count: > 1 } &&
                    lootResult.Winner < run.Members.Length &&
                    run.Members[lootResult.Winner].Character == character.selectedCharacter.CharacterId)
                {
                    byte storedSpace = lootResult.StoredRows[0].Space;
                    var slotSet = new HashSet<uint>();
                    for (int i = 0; i < lootResult.StoredRows.Count; i++)
                        slotSet.Add(lootResult.StoredRows[i].SlotIndex);

                    List<CharacterItem> currentItems = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                    var refreshedRows = new List<CharacterItem>(slotSet.Count);
                    for (int i = 0; i < currentItems.Count; i++)
                    {
                        if (currentItems[i].Space == storedSpace && slotSet.Contains(currentItems[i].SlotIndex))
                            refreshedRows.Add(currentItems[i]);
                    }

                    if (refreshedRows.Count > 0)
                    {
                        var sync = new WireFrame
                        {
                            Type = 0,
                            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                            Body = InventoryPackets.BuildInventorySync(storedSpace, refreshedRows, includeCargoCapacity: false),
                        };
                        if (!TcpServer.SendAll(client, codec.EncodeServer(sync)))
                            return DispatchResult.Disconnect;
                    }
                }
            }
        }

        // A66 GetItem::send 成功返回 {1}；若前置字节为 0 会进入 Citris 错误分支并误消费超重自动丢弃队列。
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = error == 1 ? [1] : [0, error],
        };
        byte[] bytes = codec.EncodeServer(reply);
        return TcpServer.SendAll(client, bytes) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
