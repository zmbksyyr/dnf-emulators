namespace Citris60.Server;

/// <summary>
/// 设计图与 NPC 生产配方合成处理器
/// （1:1 对应 C++ handlers/compound.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private static bool IsNpcProductionRecipe(PvfReader pvf, uint recipe)
    {
        Dictionary<uint, string> shops = PvfScriptHelpers.ParseItemList(pvf.ReadText("itemshop/itemshop.lst"));
        Dictionary<uint, string> npcs = PvfScriptHelpers.ParseItemList(pvf.ReadText("npc/npc.lst"));
        foreach (var npc in npcs)
        {
            List<uint> productionShops = ItemCompoundRules.NpcProductionShops(pvf.ReadText("npc/" + npc.Value));
            for (int i = 0; i < productionShops.Count; i++)
            {
                if (shops.TryGetValue(productionShops[i], out string? shopPath) &&
                    PvfScriptHelpers.ShopContainsItem(pvf.ReadText("itemshop/" + shopPath), recipe))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal DispatchResult Handle_COMPOUND(WireFrame frame)
    {
        // A66 读取前 7 字节头部；Citris 实机请求尾部附带不透明填充字节。
        bool parsed = frame.Body.Length >= 7 && frame.Body.Length <= 16;
        uint source = parsed ? BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4)) : 0u;
        uint recipeId = source;
        byte mode = parsed ? frame.Body[4] : byte.MaxValue;
        ushort count = parsed ? BinaryHelpers.RdU16(frame.Body.AsSpan(5, 2)) : (ushort)0;

        bool committed = false;
        byte error = 17;
        uint cost = 0;
        uint balance = 0;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        if (parsed &&
            mode <= 1 &&
            source != 0 &&
            count != 0 &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            !character.dungeon.dungeonLoadingPending &&
            services.Pvf is not null)
        {
            var blueprints = new List<CharacterItem>();
            var blueprintCounts = new List<uint>();
            List<CharacterItem>? inventoryItems = null;
            bool sourceValid = mode == 1;

            if (mode == 0)
            {
                inventoryItems = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                CharacterItem? held = null;
                for (int i = 0; i < inventoryItems.Count; i++)
                {
                    if (inventoryItems[i].Space == 0 && inventoryItems[i].SlotIndex == source)
                    {
                        held = inventoryItems[i];
                        break;
                    }
                }

                sourceValid = held is not null &&
                              held.ItemCount >= count &&
                              PvfScriptHelpers.FitsMainBagSlot(services.ResolveItemDefinition(held.ItemKey), held.SlotIndex);
                if (sourceValid && held is not null)
                {
                    recipeId = held.ItemKey;
                    blueprints.Add(held);
                    blueprintCounts.Add(count);
                }
            }

            if (sourceValid &&
                services.StackableList.TryGetValue(recipeId, out string? path) &&
                (mode == 0 || IsNpcProductionRecipe(services.Pvf, recipeId)) &&
                ItemCompoundRules.ReadCompoundRecipe(services.Pvf.ReadText("stackable/" + path), out CompoundRecipe recipe) &&
                PvfScriptHelpers.CommerceProduct(recipe.Gold, count, out cost))
            {
                bool valid = true;
                var materials = new List<EntryItemCost>();
                var grants = new List<QuestItemGrant>();
                HashSet<uint>? lockedMainBagSlots = null;
                long now = UnixNow();

                for (int i = 0; i < recipe.Skills.Count && valid; i++)
                {
                    var reqSkill = recipe.Skills[i];
                    bool hasSkill = false;
                    for (int s = 0; s < character.selectedCharacter.Skills.Count; s++)
                    {
                        CharacterSkill row = character.selectedCharacter.Skills[s];
                        if (row.Tree == 0 && row.SkillId == reqSkill.Id && row.Level >= reqSkill.Amount)
                        {
                            hasSkill = true;
                            break;
                        }
                    }
                    valid = hasSkill;
                }

                for (int i = 0; i < recipe.Materials.Count && valid; i++)
                {
                    var material = recipe.Materials[i];
                    ItemDefinition rule = services.ResolveItemDefinition(material.Id);
                    if (!rule.Valid ||
                        rule.Space != 0 ||
                        !PvfScriptHelpers.CommerceProduct(material.Amount, count, out uint total))
                    {
                        valid = false;
                        break;
                    }

                    if (!rule.Stackable)
                    {
                        if (total > 100)
                        {
                            valid = false;
                            break;
                        }

                        inventoryItems ??= services.Characters.ListItems(character.selectedCharacter.CharacterId);
                        if (lockedMainBagSlots is null)
                        {
                            var locks = new List<ItemLockState>();
                            if (!services.Characters.ListItemLocks(character.selectedCharacter.CharacterId, locks))
                            {
                                valid = false;
                                break;
                            }

                            lockedMainBagSlots = [];
                            for (int l = 0; l < locks.Count; l++)
                            {
                                if (locks[l].Space == 0 && locks[l].State != 0)
                                    lockedMainBagSlots.Add(locks[l].Slot);
                            }
                        }

                        uint matched = 0;
                        for (int idx = 0; idx < inventoryItems.Count && matched < total; idx++)
                        {
                            CharacterItem candidate = inventoryItems[idx];
                            if (candidate.Space != 0 ||
                                candidate.ItemKey != material.Id ||
                                candidate.ItemCount != 1 ||
                                (candidate.ExpiresAt != 0 && candidate.ExpiresAt <= now) ||
                                !PvfScriptHelpers.FitsMainBagSlot(rule, candidate.SlotIndex) ||
                                lockedMainBagSlots.Contains(candidate.SlotIndex) ||
                                blueprints.Exists(b => b.Space == candidate.Space && b.SlotIndex == candidate.SlotIndex))
                            {
                                continue;
                            }

                            blueprints.Add(candidate);
                            blueprintCounts.Add(1u);
                            matched++;
                        }

                        if (matched != total || blueprints.Count > 100)
                        {
                            valid = false;
                            break;
                        }

                        continue;
                    }

                    int existingIdx = materials.FindIndex(row => row.Item == material.Id);
                    if (existingIdx < 0)
                    {
                        materials.Add(new EntryItemCost
                        {
                            Item = material.Id,
                            Count = total,
                            Consume = true,
                        });
                    }
                    else if (total > (uint)int.MaxValue - materials[existingIdx].Count)
                    {
                        valid = false;
                        break;
                    }
                    else
                    {
                        EntryItemCost updated = materials[existingIdx];
                        updated.Count += total;
                        materials[existingIdx] = updated;
                    }
                }

                for (int i = 0; i < recipe.Products.Count; i++)
                {
                    var product = recipe.Products[i];
                    ItemDefinition rule = services.ResolveItemDefinition(product.Id);
                    var prodIndex = rule.Stackable ? services.StackableList : services.EquipmentList;
                    // 支持主背包、装扮栏与宠物栏产物，并读取产物自身的期限规则写入入库记录
                    if (!rule.Valid ||
                        (rule.Space != 0 && rule.Space != 1 && rule.Space != 7) ||
                        !prodIndex.TryGetValue(product.Id, out string? prodPath) ||
                        !ItemExpiryRules.ReadItemExpiry(
                            services.Pvf.ReadText((rule.Stackable ? "stackable/" : "equipment/") + prodPath),
                            out ItemExpiryRule prodExpiry) ||
                        !PvfScriptHelpers.CommerceProduct(product.Amount, count, out uint total))
                    {
                        valid = false;
                        break;
                    }

                    long prodExpiresAt = prodExpiry.Days != 0
                        ? now + (long)prodExpiry.Days * 86400L
                        : prodExpiry.Absolute;
                    if (!ItemRewardGrantRules.AppendItemRewardGrants(services, product.Id, total, grants, prodExpiresAt))
                    {
                        valid = false;
                        break;
                    }
                }

                if (valid)
                {
                    StoreItemResult status = services.Characters.TradeItems(
                        character.selectedCharacter.CharacterId,
                        blueprints,
                        blueprintCounts,
                        materials,
                        cost,
                        0,
                        grants,
                        delivered,
                        consumed,
                        out balance);

                    committed = status == StoreItemResult.Ok;
                    error = status == StoreItemResult.Full ? (byte)4 : (byte)10;
                }
            }
        }

        var body = new ByteBuffer(16 + consumed.Count * 7 + delivered.Count * 16);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            body.U8((byte)(consumed.Count + (cost != 0 ? 1 : 0)));
            if (cost != 0)
            {
                body.U8(0);
                body.U16(0);
                body.U32(cost);
            }

            for (int i = 0; i < consumed.Count; i++)
            {
                CharacterItem item = consumed[i];
                body.U8(item.Space);
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemCount);
            }

            body.U8((byte)delivered.Count);
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
                body.U8((byte)item.EnhanceType);
                body.U16((ushort)item.EnhanceValue);
                body.U8(0);
                body.U16(0);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.COMPOUND,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);

        DnfLog.Info(
            "server",
            $"Citris compound character={character.selectedCharacter.CharacterId} recipe={recipeId} mode={mode} count={count} cost={cost} consumed={consumed.Count} results={delivered.Count} committed={(committed ? 1u : 0u)} error={(committed ? (byte)0 : error)}");

        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (committed)
        {
            consumed.AddRange(delivered);
            if (!syncTradeInventory(consumed, balance))
                return DispatchResult.Disconnect;
        }

        return DispatchResult.Continue;
    }
}
