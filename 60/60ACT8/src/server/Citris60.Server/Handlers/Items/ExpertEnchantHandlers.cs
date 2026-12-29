namespace Citris60.Server;

/// <summary>
/// 副职业附魔师怪物卡片附魔处理器
/// （1:1 对应 C++ handlers/expert_enchant.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_TRY_ENCHANT(WireFrame frame)
    {
        var codec = new WireCodec(services.Config.Mode);

        // 1) 双人附魔：放入装备 / 附魔卡片 / 手续费金币（CMD 180 PUT_ITEM_FOR_ENCHANT）
        if (frame.ProtocolId == (ushort)ClientCommand.PUT_ITEM_FOR_ENCHANT)
        {
            byte putErr = character.selectedCharacterValid &&
                          character.areaInitialized &&
                          character.dungeon.activeDungeonId == 0
                ? services.Enchants.PutItemOrGold(services, character.actorConnection, frame.Body)
                : (byte)19;

            var putReply = new WireFrame
            {
                Type = 1,
                ProtocolId = frame.ProtocolId,
                Body = putErr == 0 ? [1] : [0, putErr],
            };
            byte[] putBytes = codec.EncodeServer(putReply);
            if (!TcpServer.SendAll(client, putBytes))
                return DispatchResult.Disconnect;
            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        // 2) 双人附魔：客户最终确认 / 拒绝 / 关闭窗口（CMD 178 AGREE_ENCHANT）
        if (frame.ProtocolId == (ushort)ClientCommand.AGREE_ENCHANT)
        {
            byte agreeCode = RequestPackets.ExpertRequestLength(frame.Body, 1) ? frame.Body[0] : (byte)2;
            services.Enchants.AgreeOrCancel(
                services,
                character.actorConnection,
                agreeCode,
                out bool sendReply,
                out byte[] agreeReplyBody,
                out bool wearChanged);

            if (sendReply)
            {
                var agreeReply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = frame.ProtocolId,
                    Body = agreeReplyBody,
                };
                byte[] agreeBytes = codec.EncodeServer(agreeReply);
                if (!TcpServer.SendAll(client, agreeBytes))
                    return DispatchResult.Disconnect;
            }

            if (character.selectedCharacterValid &&
                !services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
            {
                return DispatchResult.Disconnect;
            }

            if (wearChanged && !sendUpdatedStats())
                return DispatchResult.Disconnect;

            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        byte error = 17;
        bool committed = false;
        bool success = false;
        bool leveledSkill = false;
        var expert = new ExpertTrade();
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        bool parsed = RequestPackets.ReadTryEnchantRequest(frame.Body, out TryEnchantRequest request);
        if (parsed && request.Mode == 2)
        {
            services.Enchants.Cancel(services, character.actorConnection);
            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        // 3) 双人附魔：附魔师点击附魔提议（CMD 179 Mode == 1，成功后向客户发 NOTI 168，等客户 CMD 178 后再回 CMD 179）
        if (parsed && request.Mode == 1)
        {
            byte propErr = character.selectedCharacterValid &&
                           character.areaInitialized &&
                           character.dungeon.activeDungeonId == 0
                ? services.Enchants.ProposeEnchant(services, character.actorConnection, request.Recipe)
                : (byte)19;

            if (propErr != 0)
            {
                var errReply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = frame.ProtocolId,
                    Body = [0, propErr],
                };
                byte[] errBytes = codec.EncodeServer(errReply);
                if (!TcpServer.SendAll(client, errBytes))
                    return DispatchResult.Disconnect;
            }

            return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (parsed &&
            request.Mode == 0 &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) &&
            character.selectedCharacter.ExpertJob == 1 &&
            request.Items.Count > 0 &&
            (request.Items[0].Space == 0 || request.Items[0].Space == 3))
        {
            CharacterRecord current = character.selectedCharacter;
            List<CharacterItem> items = services.Characters.ListItems(current.CharacterId);
            services.ExpertProduction.TryGetValue(1, out ExpertProductionRules? rules);
            ExpertRecipeEntry? entry = rules?.FindRecipe(request.Recipe);

            var recipe = new ExpertRecipe();
            bool directCard = false;
            uint cardItemId = 0;
            uint requiredExpertLevel = 1;
            bool recipeReady = false;

            if (rules is not null &&
                entry is not null &&
                services.StackableList.TryGetValue(request.Recipe, out string? path) &&
                ExpertJobRules.ReadExpertRecipe(services.Pvf.ReadText("stackable/" + path), out recipe) &&
                recipe.Products.Count == 0)
            {
                cardItemId = entry.RelatedItem;
                requiredExpertLevel = entry.Level;
                recipeReady = true;
            }
            else if (rules is not null &&
                     services.StackableList.TryGetValue(request.Recipe, out string? directCardPath))
            {
                string directCardText = services.Pvf.ReadText("stackable/" + directCardPath);
                if (directCardText.Contains("[enchant]", StringComparison.Ordinal))
                {
                    directCard = true;
                    cardItemId = request.Recipe;
                    ExpertRecipeEntry? related = rules.FindRecipeByRelatedItem(cardItemId);
                    requiredExpertLevel = related?.Level ?? 1u;

                    if (related is not null &&
                        services.StackableList.TryGetValue(related.Recipe, out string? relPath) &&
                        ExpertJobRules.ReadExpertRecipe(services.Pvf.ReadText("stackable/" + relPath), out ExpertRecipe relRecipe) &&
                        relRecipe.Products.Count == 0)
                    {
                        bool hasAllAuxMaterials = true;
                        foreach (var mat in relRecipe.Materials)
                        {
                            ulong owned = 0;
                            foreach (CharacterItem inv in items)
                            {
                                if (inv.Space == 0 && inv.SlotIndex >= 3 && inv.ItemKey == mat.Id)
                                    owned += inv.ItemCount;
                            }
                            if (owned < mat.Amount)
                            {
                                hasAllAuxMaterials = false;
                                break;
                            }
                        }

                        if (hasAllAuxMaterials)
                            recipe = relRecipe;
                        else
                            recipe.Materials.Add((cardItemId, 1u));
                    }
                    else
                    {
                        recipe.Materials.Add((cardItemId, 1u));
                    }

                    recipeReady = true;
                }
            }

            if (rules is not null && recipeReady)
            {
                uint level = rules.LevelAt(current.ExpertExperience);
                ExpertCompoundRate? rate = rules.RateAt((int)requiredExpertLevel - (int)level);
                bool hasCardPath = services.StackableList.TryGetValue(cardItemId, out string? cardPath);

                bool valid = level != 0 &&
                             requiredExpertLevel <= level + 2 &&
                             rate is not null &&
                             hasCardPath;

                bool cardMaterial = false;
                var materials = new List<EntryItemCost>();
                for (int i = 0; i < recipe.Materials.Count; i++)
                {
                    var material = recipe.Materials[i];
                    ItemDefinition definition = services.ResolveItemDefinition(material.Id);
                    valid = valid && definition.Valid && definition.Stackable && definition.Space == 0;
                    cardMaterial = cardMaterial || (material.Id == cardItemId && material.Amount == 1);
                    materials.Add(new EntryItemCost
                    {
                        Item = material.Id,
                        Count = material.Amount,
                        Consume = true,
                    });
                }

                valid = valid && cardMaterial;

                for (int i = 0; i < recipe.Skills.Count && valid; i++)
                {
                    var required = recipe.Skills[i];
                    bool hasSkill = false;
                    for (int s = 0; s < current.Skills.Count; s++)
                    {
                        CharacterSkill skill = current.Skills[s];
                        if (skill.Tree == 0 && skill.SkillId == required.Id && skill.Level >= required.Amount)
                        {
                            hasSkill = true;
                            break;
                        }
                    }
                    valid = hasSkill;
                }

                byte targetSpace = request.Items[0].Space;
                ushort targetSlot = request.Items[0].Slot;
                bool found = false;
                for (int i = 0; i < items.Count; i++)
                {
                    if (items[i].Space == targetSpace && items[i].SlotIndex == targetSlot)
                    {
                        expert.Equipment = items[i];
                        found = true;
                        break;
                    }
                }

                valid = valid && found && expert.Equipment.ItemCount != 0;

                if (valid && services.EquipmentList.TryGetValue(expert.Equipment.ItemKey, out string? equipmentPath))
                {
                    ItemDefinition definition = services.ResolveItemDefinition(expert.Equipment.ItemKey);
                    EquipmentRule equipment = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + equipmentPath));
                    bool slotAllowed = targetSpace == 0
                        ? (PvfScriptHelpers.FitsMainBagSlot(definition, expert.Equipment.SlotIndex) ||
                           expert.Equipment.SlotIndex is >= 3 and <= 8)
                        : (targetSlot <= 22 && equipment.Slot == targetSlot);

                    valid = definition.Valid &&
                            !definition.Stackable &&
                            slotAllowed &&
                            equipment.Valid &&
                            EquipmentRules.CardAllowsEquipment(services.Pvf.ReadText("stackable/" + cardPath!), equipment.Type);
                    if (!valid)
                        error = 23;
                }
                else
                {
                    valid = false;
                }

                if (valid && rate is not null)
                {
                    uint maxExp = rules.ExperienceUpperBounds[^1];
                    success = (uint)Random.Shared.Next(100) < rate.Percent;
                    expert.Job = 1;
                    expert.Enchant = true;
                    expert.DirectCardEnchant = directCard;
                    expert.Recipe = request.Recipe;
                    expert.Revision = current.ExpertRevision;
                    expert.PreviousExperience = current.ExpertExperience;
                    expert.ExperienceCap = maxExp;
                    expert.Experience = Math.Min(current.ExpertExperience, maxExp);

                    if (success)
                    {
                        expert.EnchantCard = cardItemId;
                        ulong experience = (ulong)current.ExpertExperience +
                                           (uint)Random.Shared.NextInt64(rate.MinimumExperience, (long)rate.MaximumExperience + 1L);
                        expert.Experience = (uint)Math.Min(experience, (ulong)maxExp);

                        uint nextLevel = rules.LevelAt(expert.Experience);
                        if (nextLevel != level)
                        {
                            ushort skillKey = CharacterGrowthAndSkillRules.CareerSkillKey(current.Job, 1);
                            valid = nextLevel <= byte.MaxValue &&
                                    services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? baseSkills);
                            if (valid && services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? foundSkills))
                            {
                                expert.Skills = new List<CharacterSkill>(foundSkills.Count);
                                for (int i = 0; i < foundSkills.Count; i++)
                                {
                                    CharacterSkill s = foundSkills[i];
                                    s.Level = (byte)nextLevel;
                                    expert.Skills.Add(s);
                                }
                                leveledSkill = expert.Skills.Count > 0;
                            }
                        }
                    }

                    if (valid)
                    {
                        var owner = new AccountTrade
                        {
                            AccountId = accountId,
                            Expert = expert,
                        };

                        committed = services.Characters.TradeItems(
                            current.CharacterId,
                            [],
                            [],
                            materials,
                            0,
                            0,
                            [],
                            delivered,
                            consumed,
                            out uint updatedGold,
                            owner) == StoreItemResult.Ok;

                        character.selectedCharacter.Gold = updatedGold;
                        if (!committed)
                            error = 21;
                    }
                }
            }
        }

        var body = new ByteBuffer(16 + consumed.Count * 7);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            body.U8(request.Mode);
            body.U8(success ? (byte)1 : (byte)0);
            body.U32(expert.Experience);
            body.U32(character.selectedCharacter.Gold);
            body.U8((byte)consumed.Count);
            for (int i = 0; i < consumed.Count; i++)
            {
                CharacterItem item = consumed[i];
                body.U8(item.Space);
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemCount);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = frame.ProtocolId,
            Body = body.Raw(),
        };
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (committed)
        {
            consumed.Add(expert.Equipment);
            if (!syncTradeInventory(consumed, character.selectedCharacter.Gold) ||
                !services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                !syncExpertProgress(syncSkills: leveledSkill))
            {
                return DispatchResult.Disconnect;
            }
        }

        DnfLog.Info(
            "server",
            $"Citris enchant character={character.selectedCharacter.CharacterId} mode={request.Mode} recipe={request.Recipe} committed={(committed ? 1u : 0u)} success={(success ? 1u : 0u)} error={(committed ? (byte)0 : error)}");

        return DispatchResult.Continue;
    }
}
