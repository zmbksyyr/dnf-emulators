namespace Citris60.Server;

/// <summary>
/// 宠物台词气泡转发、宠物改名、宠物蛋孵化与宠物栏列表初始化同步
/// （1:1 对应 C++ session/creature_sync.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_CREATURE_SCRIPT_MESSAGE(WireFrame frame)
    {
        if (!character.selectedCharacterValid ||
            character.dungeon.activeDungeonId != 0 ||
            character.dungeon.dungeonLoadingPending)
        {
            return DispatchResult.Continue;
        }

        byte[] b = frame.Body;
        if (b.Length < 11)
            return DispatchResult.Continue;

        uint length = BinaryHelpers.RdU32(b.AsSpan(7, 4));
        if (length == 0 ||
            length >= 256 ||
            length > (uint)(b.Length - 11) ||
            b.Length - 11 - (int)length > 15 ||
            !ItemScriptSectionHelpers.AllZero(b.AsSpan(11 + (int)length)))
        {
            return DispatchResult.Continue;
        }

        // Citris sub_91AB50 将城镇映射为类型 3；绝不信任客户端上行的 actor 标识。
        if (b[0] != 3)
            return DispatchResult.Continue;

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        bool hasActiveCreature = false;
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem item = items[i];
            if (item.Space == 3 && item.SlotIndex == 19 && item.CreatureUid != 0 && item.CreatureAlive)
            {
                hasActiveCreature = true;
                break;
            }
        }

        if (!hasActiveCreature)
            return DispatchResult.Continue;

        var body = new ByteBuffer(8 + (int)length);
        body.U8(3);
        body.U16(character.selectedActorId);
        body.U8(services.ChannelServerGroup);
        body.U32(length);
        body.Append(b.AsSpan(11, (int)length));

        // Citris notification 131 为脚本宠物台词分支（对应 A66 notification 119）。
        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = 131,
            Body = body.Raw(),
        };
        services.Town.SendToArea(character.actorConnection, notice);
        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    internal DispatchResult Handle_RENAME_CREATURE(WireFrame frame)
    {
        bool success = false;
        byte error = 159;
        ushort slot = 0;
        byte space = 0;
        byte[] rawName = [];

        if (character.selectedCharacterValid &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            services.Pvf is not null &&
            frame.Body.Length >= 7)
        {
            slot = BinaryHelpers.RdU16(frame.Body.AsSpan(0, 2));
            space = frame.Body[2];
            uint length = BinaryHelpers.RdU32(frame.Body.AsSpan(3, 4));

            if (space == 7 &&
                length <= 12 &&
                7 + (int)length <= frame.Body.Length &&
                ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(7 + (int)length)))
            {
                ReadOnlySpan<byte> nameSlice = frame.Body.AsSpan(7, (int)length);
                rawName = nameSlice.ToArray();

                bool printable = true;
                for (int i = 0; i < rawName.Length; i++)
                {
                    if (rawName[i] < 32 || rawName[i] == 127)
                    {
                        printable = false;
                        break;
                    }
                }

                bool valid = ClientText.DecodeClientText(rawName, out _) && printable;
                if (valid)
                {
                    error = 19;
                    List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                    for (int i = 0; i < items.Count; i++)
                    {
                        CharacterItem card = items[i];
                        if (card.Space == space && card.SlotIndex == slot)
                        {
                            if (!services.StackableList.TryGetValue(card.ItemKey, out string? path))
                                break;

                            var fields = ItemScriptSectionHelpers.ReadQuestFields(services.Pvf.ReadText("stackable/" + path));
                            List<string> stType = ItemScriptSectionHelpers.QuestValues(fields, "[stackable type]");

                            // 原生宠物消耗品子类型 1 为宠物改名卡。
                            if (stType.Count != 2 || stType[0] != "`[creature]`" || stType[1] != "1")
                                break;

                            success = services.Characters.RenameCreature(
                                accountId,
                                character.selectedCharacter.CharacterId,
                                card,
                                rawName);
                            break;
                        }
                    }
                }
            }
        }

        var body = new ByteBuffer(4);
        body.U8(success ? (byte)1 : (byte)0);
        if (success)
        {
            body.U16(slot);
            body.U8(space);
        }
        else
        {
            body.U8(error);
        }

        var codec = new WireCodec(services.Config.Mode);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.RENAME_CREATURE,
            Body = body.Raw(),
        };
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (success)
        {
            var renamed = new ByteBuffer(6 + rawName.Length);
            renamed.U16(character.selectedActorId);
            renamed.U32((uint)rawName.Length);
            renamed.Append(rawName);

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = 101,
                Body = renamed.Raw(),
            };
            byte[] encoded = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, encoded))
                return DispatchResult.Disconnect;

            var rows = new List<CreatureRecord>();
            if (!services.Characters.ListCreatures(accountId, character.selectedCharacter.CharacterId, rows))
                return DispatchResult.Disconnect;

            var inventory = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.CREATURE_ITEM_LIST,
                Body = CreaturePackets.BuildCreatureList(rows),
            };
            byte[] listBytes = codec.EncodeServer(inventory);
            if (!TcpServer.SendAll(client, listBytes))
                return DispatchResult.Disconnect;

            character.syncedCreatureUids.Clear();
            foreach (CreatureRecord r in rows)
                character.syncedCreatureUids.Add(r.Uid);

            refreshTownPresence(false);
            services.Town.SendToArea(character.actorConnection, notice);
        }

        DnfLog.Info(
            "server",
            $"Citris creature rename character={character.selectedCharacter.CharacterId} slot={slot} committed={(success ? 1u : 0u)}");
        return DispatchResult.Continue;
    }

    internal DispatchResult Handle_HATCH_CREATURE(WireFrame frame)
    {
        bool success = false;
        var egg = new CharacterItem();

        if (character.selectedCharacterValid &&
            !character.dungeon.dungeonLoadingPending &&
            services.Pvf is not null &&
            frame.Body.Length >= 3 &&
            frame.Body[0] == 7 &&
            BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2)) < 140)
        {
            ushort slot = BinaryHelpers.RdU16(frame.Body.AsSpan(1, 2));
            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? found = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Space == 7 && items[i].SlotIndex == slot)
                {
                    found = items[i];
                    break;
                }
            }

            if (found is not null)
            {
                egg = found;
                if (services.EquipmentList.TryGetValue(egg.ItemKey, out string? path))
                {
                    string text = services.Pvf.ReadText("equipment/" + path);
                    CreatureEquipmentRule source = CreatureRules.ReadCreatureEquipment(text);
                    uint output = source.Output;
                    if (source.Subtype == 2)
                    {
                        // 宠物胶囊（[equipment type] [creature] [sub type] 2）：按 [int data] 权重随机开出一只蛋，原地替换该槽物品。
                        List<(uint Item, uint Weight)> rewards = CreatureRules.ReadCreatureCapsuleRewards(text);
                        if (rewards.Count > 0)
                        {
                            uint total = 0;
                            foreach ((uint _, uint weight) in rewards)
                                total += weight;
                            uint roll = (uint)Random.Shared.NextInt64(0, total);
                            uint picked = 0;
                            foreach ((uint item, uint weight) in rewards)
                            {
                                if (roll < weight)
                                {
                                    picked = item;
                                    break;
                                }
                                roll -= weight;
                            }
                            if (picked != 0 && picked != egg.ItemKey && services.EquipmentList.ContainsKey(picked))
                            {
                                success = services.Characters.OpenCreatureCapsule(
                                    accountId, character.selectedCharacter.CharacterId, egg, picked);
                                DnfLog.Info(
                                    "server",
                                    $"Citris creature capsule character={character.selectedCharacter.CharacterId} capsule={egg.ItemKey} slot={egg.SlotIndex} egg={picked} committed={(success ? 1u : 0u)}");
                            }
                        }
                    }
                    else if (source.Valid &&
                        source.Subtype == 1 &&
                        services.EquipmentList.TryGetValue(output, out string? targetPath))
                    {
                        string equipment = services.Pvf.ReadText("equipment/" + targetPath);
                        CreatureEquipmentRule targetRule = CreatureRules.ReadCreatureEquipment(equipment);
                        Dictionary<uint, string> species = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("creature/creature.lst"));
                        CreatureCommonRule common = CreatureRules.ReadCreatureCommonRule(services.Pvf.ReadText("creature/common/creaturecommon.cre"));
                        List<uint> experience = CreatureRules.ReadCreatureExperience(services.Pvf.ReadText("creature/exptable.tbl"));

                        if (species.TryGetValue(targetRule.Species, out string? script) &&
                            common.Valid &&
                            ItemExpiryRules.ReadItemExpiry(equipment, out ItemExpiryRule expiry))
                        {
                            CreatureDefinition rule = CreatureRules.ReadCreatureDefinition(equipment, services.Pvf.ReadText("creature/" + script));
                            long expiresAt = expiry.Days != 0
                                ? UnixNow() + (long)expiry.Days * 86400L
                                : expiry.Absolute;

                            if (rule.Valid &&
                                rule.Subtype == 0 &&
                                rule.StartLevel > 0 &&
                                rule.StartLevel <= (uint)experience.Count)
                            {
                                success = services.Characters.HatchCreature(
                                    accountId,
                                    character.selectedCharacter.CharacterId,
                                    egg,
                                    output,
                                    (byte)rule.StartLevel,
                                    experience[(int)rule.StartLevel - 1],
                                    (byte)common.Maximum,
                                    expiresAt);
                            }
                        }
                    }
                }
            }
        }

        var codec = new WireCodec(services.Config.Mode);
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.HATCH_CREATURE,
            Body = success ? [1] : [0, 21],
        };
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Citris creature hatch character={character.selectedCharacter.CharacterId} egg={egg.ItemKey} slot={egg.SlotIndex} committed={(success ? 1u : 0u)}");

        if (success)
        {
            if (!syncCreatureInventory())
                return DispatchResult.Disconnect;

            List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
            CharacterItem? hatched = null;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Space == 7 && items[i].SlotIndex == egg.SlotIndex)
                {
                    hatched = items[i];
                    break;
                }
            }

            if (hatched is null)
                return DispatchResult.Disconnect;

            // 客户端 UPDATE_ITEM_LIST 对“同槽位换 key”不做原地替换（只会按 v44 判同 key 改数量，
            // key 不同直接跳过），必须先发一行 key=0xFFFFFFFF 让该槽被移除，再新建新物品。
            var slotRows = new List<CharacterItem>
            {
                new() { Space = 7, SlotIndex = egg.SlotIndex, ItemKey = uint.MaxValue, ItemCount = 0 },
                hatched,
            };
            var update = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(7, slotRows),
            };
            byte[] encoded = codec.EncodeServer(update);
            if (!TcpServer.SendAll(client, encoded))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    /// <summary>
    /// 宠物胶囊（[equipment type] [creature] [sub type] 2，[int data] 内为“蛋 itemId 权重”列表）。
    /// 客户端对胶囊没有单独的“使用”命令：右键/双击宠物栏里的胶囊发的是 MOVE_ITEMSPACE(19)
    /// “把宠物栏物品装到宠物槽(3:19)”。官方行为是胶囊原地变成随机宠物蛋，
    /// 因此这里在装备交换之前拦截：胶囊槽位原地换成随机蛋，装备槽里的宠物保持不动。
    /// 返回 null 表示该请求不是胶囊使用，继续走原有装备交换逻辑。
    /// </summary>
    internal DispatchResult? TryUseCreatureCapsule(EquipmentMove move)
    {
        if (move.BagSpace != 7 || move.EquipmentSlot != 19 || move.BagSlot >= 140 || move.BagItem == 0)
            return null;
        if (!character.selectedCharacterValid || character.dungeon.dungeonLoadingPending || services.Pvf is null)
            return null;

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> items = services.Characters.ListItems(charId);
        CharacterItem? capsule = null;
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].Space == 7 && items[i].SlotIndex == move.BagSlot && items[i].ItemKey == move.BagItem)
            {
                capsule = items[i];
                break;
            }
        }
        if (capsule is null || !services.EquipmentList.TryGetValue(capsule.ItemKey, out string? path))
            return null;

        string text = services.Pvf.ReadText("equipment/" + path);
        CreatureEquipmentRule rule = CreatureRules.ReadCreatureEquipment(text);
        if (rule.Subtype != 2)
            return null;

        List<(uint Item, uint Weight)> rewards = CreatureRules.ReadCreatureCapsuleRewards(text);
        uint picked = 0;
        if (rewards.Count > 0)
        {
            uint total = 0;
            foreach ((uint _, uint weight) in rewards)
                total += weight;
            uint roll = (uint)Random.Shared.NextInt64(0, total);
            foreach ((uint item, uint weight) in rewards)
            {
                if (roll < weight)
                {
                    picked = item;
                    break;
                }
                roll -= weight;
            }
            if (picked == capsule.ItemKey || !services.EquipmentList.ContainsKey(picked))
                picked = 0;
        }

        bool opened = picked != 0 &&
                      services.Characters.OpenCreatureCapsule(accountId, charId, capsule, picked);
        var codec = new WireCodec(services.Config.Mode);
        // 回复“装备移动失败”：胶囊不会被真的穿到宠物槽；随后用 UPDATE_ITEM_LIST 把该槽刷新为随机蛋。
        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.MOVE_ITEMSPACE,
            Body = EquipmentRules.BuildEquipmentMoveReply(move, false),
        };
        if (!TcpServer.SendAll(client, codec.EncodeServer(reply)))
            return DispatchResult.Disconnect;

        DnfLog.Info(
            "server",
            $"Citris creature capsule character={charId} capsule={capsule.ItemKey} slot={capsule.SlotIndex} egg={picked} committed={(opened ? 1u : 0u)}");

        if (opened)
        {
            List<CharacterItem> after = services.Characters.ListItems(charId);
            CharacterItem? egg = null;
            for (int i = 0; i < after.Count; i++)
            {
                if (after[i].Space == 7 && after[i].SlotIndex == capsule.SlotIndex)
                {
                    egg = after[i];
                    break;
                }
            }
            if (egg is null)
                return DispatchResult.Disconnect;

            // 胶囊→蛋是同槽换 key：客户端对同槽不同 key 的 UPDATE 会直接跳过，
            // 先发 key=0xFFFFFFFF 删除该槽，再以新物品重建（见 noti14 反汇编 0x42c91a/0x42caf5）。
            var capsuleRows = new List<CharacterItem>
            {
                new() { Space = 7, SlotIndex = egg.SlotIndex, ItemKey = uint.MaxValue, ItemCount = 0 },
                egg,
            };
            var update = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(7, capsuleRows),
            };
            if (!TcpServer.SendAll(client, codec.EncodeServer(update)))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }

    internal bool syncCreatureInventory()
    {
        if (services.Pvf is null)
            return false;

        List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
        CreatureCommonRule common = CreatureRules.ReadCreatureCommonRule(services.Pvf.ReadText("creature/common/creaturecommon.cre"));
        character.creatureCommon = common;

        Dictionary<uint, string> species = PvfScriptHelpers.ParseItemList(services.Pvf.ReadText("creature/creature.lst"));
        List<uint> experience = CreatureRules.ReadCreatureExperience(services.Pvf.ReadText("creature/exptable.tbl"));

        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem item = items[i];
            if (!((item.Space == 7 && item.SlotIndex < 140) || (item.Space == 3 && item.SlotIndex == 19)))
                continue;

            if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path))
                return false;

            string text = services.Pvf.ReadText("equipment/" + path);
            CreatureEquipmentRule itemRule = CreatureRules.ReadCreatureEquipment(text);
            if (!itemRule.Valid)
            {
                // 宠物栏(space 7, slot<140)里还存放未开启的宠物胶囊（[sub type] 2，无 [creature species]）。
                // 它既不是宠物也不是蛋，不参与宠物列表同步，跳过即可。
                // （曾在带胶囊选角时因这里 return false 触发“网络连接中断”。）
                if (itemRule.Subtype == 2)
                    continue;
                return false;
            }
            if (itemRule.Subtype == 1)
                continue;

            if (!common.Valid || !species.TryGetValue(itemRule.Species, out string? script))
                return false;

            CreatureDefinition rule = CreatureRules.ReadCreatureDefinition(text, services.Pvf.ReadText("creature/" + script));
            if (!rule.Valid ||
                rule.StartLevel == 0 ||
                rule.StartLevel > (uint)experience.Count ||
                !services.Characters.EnsureCreature(
                    accountId,
                    character.selectedCharacter.CharacterId,
                    item,
                    (byte)rule.StartLevel,
                    experience[(int)rule.StartLevel - 1],
                    (byte)common.Maximum))
            {
                return false;
            }
        }

        var rows = new List<CreatureRecord>();
        if (!services.Characters.ListCreatures(accountId, character.selectedCharacter.CharacterId, rows))
            return false;

        if (rows.Count == 0)
            return true;

        byte[] body = CreaturePackets.BuildCreatureList(rows);
        if (body.Length == 0)
            return false;

        var packet = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CREATURE_ITEM_LIST,
            Body = body,
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(packet);
        if (!TcpServer.SendAll(client, bytes))
            return false;

        character.syncedCreatureUids.Clear();
        foreach (CreatureRecord r in rows)
            character.syncedCreatureUids.Add(r.Uid);
        return true;
    }
}
