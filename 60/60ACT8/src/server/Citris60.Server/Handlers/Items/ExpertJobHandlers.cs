namespace Citris60.Server;

/// <summary>
/// 副职业信息与熟练度同步、城镇共享特效道具及副职业配方学习/制作生产处理器
/// （1:1 对应 C++ handlers/expert_jobs.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool syncExpertJob()
    {
        var recipes = new List<uint>();
        if (!services.Characters.ExpertRecipes(accountId, character.selectedCharacter.CharacterId, recipes))
            return false;

        var body = new ByteBuffer(12 + recipes.Count * 4);
        body.U8(character.selectedCharacter.ExpertGiveupCount);
        body.U8(character.selectedCharacter.ExpertJob);

        if (character.selectedCharacter.ExpertJob == 3)
        {
            body.U32(character.selectedCharacter.ExpertMachineLevel);
            body.U32(character.selectedCharacter.ExpertEndurance);
        }
        else if (character.selectedCharacter.ExpertJob != 0)
        {
            body.U8((byte)recipes.Count);
            for (int i = 0; i < recipes.Count; i++)
                body.U32(recipes[i]);
        }

        var notice = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.EXPERT_JOB_INFO,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(notice);
        return TcpServer.SendAll(client, bytes);
    }

    internal bool syncExpertProgress(bool syncSkills = false)
    {
        var codec = new WireCodec(services.Config.Mode);
        byte[] identityBody = WorldAndPvpPackets.BuildCurrentCharacterInfo(
            character.selectedCharacter,
            character.selectedActorId,
            services.Characters.ListItems(character.selectedCharacter.CharacterId),
            services.ChannelServerGroup);

        services.Town.Refresh(character.actorConnection, identityBody);

        var reply = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.USERINFO,
            Body = identityBody,
        };
        byte[] update = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, update))
            return false;

        // 必须先下发 USERINFO 更新客户端 ExpertExperience 计算副职等级，再下发 NOTI 219 刷新副职业窗口
        if (!syncExpertJob())
            return false;

        if (syncSkills)
        {
            reply.ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19;
            reply.Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter);
            update = codec.EncodeServer(reply);
            if (!TcpServer.SendAll(client, update))
                return false;
        }

        reply.ProtocolId = (ushort)ServerNotification.ACCEPTABLE_QUEST_LIST;
        reply.Body = WorldAndPvpPackets.BuildAcceptableQuests(character.selectedCharacter.Level, availableQuests());
        update = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, update))
            return false;

        return true;
    }

    // 60ACT8 客户端副职制作命令号是 255（内部枚举 COMPOUND_ITEM_BY_EXPERT_JOB=257），回包回显 replyProtocolId。
    internal DispatchResult Handle_EXPERT_RECIPE(WireFrame frame, ushort replyProtocolId = 0)
    {
        ushort echoId = replyProtocolId != 0 ? replyProtocolId : frame.ProtocolId;
        bool learn = frame.ProtocolId == (ushort)ClientCommand.LEARN_EXPERT_RECIPE;
        uint recipeId = 0;
        uint successes = 0;
        uint failures = 0;
        byte count = 1;
        byte error = learn ? (byte)17 : (byte)19;
        ushort slot = ushort.MaxValue;
        bool committed = false;
        bool leveledSkill = false;
        var recipe = new ExpertRecipe();
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        bool parsed = learn
            ? ExpertJobRules.ReadExpertLearnRequest(frame.Body, out recipeId, out slot)
            : ExpertJobRules.ReadExpertProduceRequest(frame.Body, out recipeId, out count);

        // 对照原版 A12：合成（257）包体解析不了时回 21。只改这一种情况——
        // 其他失败（等级/配方不对）保持 19/14，21 在底座里另有"材料不足"的含义。
        if (!learn && !parsed)
            error = 21;

        // Citris 城镇共享特效消耗品同样在 command 270 发送 U32 item + U16 slot；优先判定 PVF 共享特效规则。
        if (learn && parsed && services.Pvf is not null)
        {
            ConsumableRule rule = services.StackableList.TryGetValue(recipeId, out string? effectPath)
                ? ConsumableRules.ReadConsumableRule(services.Pvf.ReadText("stackable/" + effectPath))
                : new ConsumableRule();

            if (rule.Valid && rule.TownEffect && rule.SharedEffect)
            {
                if (character.selectedCharacterValid &&
                    character.characterLease is { IsActive: true } effectLease &&
                    effectLease.CharacterId == character.selectedCharacter.CharacterId &&
                    character.areaInitialized &&
                    character.dungeon.activeDungeonId == 0 &&
                    !character.dungeon.dungeonLoadingPending &&
                    !character.dungeon.characterDead &&
                    services.Town.Snapshot(character.actorConnection, out _) &&
                    slot is >= 3 and <= 231 &&
                    character.selectedCharacter.Level >= rule.MinimumLevel)
                {
                    List<CharacterItem> items = services.Characters.ListItems(character.selectedCharacter.CharacterId);
                    for (int i = 0; i < items.Count; i++)
                    {
                        CharacterItem item = items[i];
                        if (item.Space == 0 && item.SlotIndex == slot && item.ItemKey == recipeId)
                        {
                            committed = services.Characters.ConsumeStack(
                                character.selectedCharacter.CharacterId,
                                slot,
                                recipeId,
                                item.ItemCount);
                            break;
                        }
                    }
                }

                var effectReplyBody = new ByteBuffer(3);
                effectReplyBody.U8(committed ? (byte)1 : (byte)0);
                if (committed)
                    effectReplyBody.U16(slot);
                else
                    effectReplyBody.U8(1);

                var effectReply = new WireFrame
                {
                    Type = 1,
                    ProtocolId = echoId,
                    Body = effectReplyBody.Raw(),
                };
                var effectCodec = new WireCodec(services.Config.Mode);
                byte[] effectBytes = effectCodec.EncodeServer(effectReply);

                if (committed)
                {
                    var effect = new ByteBuffer(6);
                    effect.U16(character.selectedActorId);
                    effect.U32(recipeId);
                    var notice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = 233,
                        Body = effect.Raw(),
                    };
                    services.Town.SendToArea(character.actorConnection, notice);
                }

                DnfLog.Info(
                    "server",
                    $"Citris shared effect character={character.selectedCharacter.CharacterId} slot={slot} item={recipeId} committed={(committed ? 1u : 0u)}");

                return TcpServer.SendAll(client, effectBytes)
                    ? DispatchResult.Continue
                    : DispatchResult.Disconnect;
            }
        }

        if (parsed &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            services.Pvf is not null &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            CharacterRecord current = character.selectedCharacter;
            services.ExpertProduction.TryGetValue(current.ExpertJob, out ExpertProductionRules? rules);
            ExpertRecipeEntry? entry = rules?.FindRecipe(recipeId);
            var learned = new List<uint>();

            if (rules is not null &&
                entry is not null &&
                services.StackableList.TryGetValue(recipeId, out string? path) &&
                services.Characters.ExpertRecipes(accountId, current.CharacterId, learned))
            {
                uint level = rules.LevelAt(current.ExpertExperience);
                bool known = learned.Contains(recipeId);
                string text = services.Pvf.ReadText("stackable/" + path);

                var expert = new ExpertTrade
                {
                    Job = current.ExpertJob,
                    PreviousExperience = current.ExpertExperience,
                    ExperienceCap = rules.ExperienceUpperBounds[^1],
                    Experience = Math.Min(current.ExpertExperience, rules.ExperienceUpperBounds[^1]),
                    Revision = current.ExpertRevision,
                    Recipe = recipeId,
                    Learn = learn,
                };

                bool valid = level != 0 && entry.Level <= level + 2 && (learn ? !known : known);
                if (!learn && (level == 0 || entry.Level > level + 2))
                    error = 14;
                var expected = new List<CharacterItem>();
                var amounts = new List<uint>();
                var materials = new List<EntryItemCost>();
                var grants = new List<QuestItemGrant>();

                if (learn)
                {
                    List<CharacterItem> items = services.Characters.ListItems(current.CharacterId);
                    for (int i = 0; i < items.Count; i++)
                    {
                        CharacterItem item = items[i];
                        if (item.Space == 0 && item.SlotIndex == slot && item.ItemKey == recipeId)
                        {
                            expected.Add(item);
                            amounts.Add(1);
                            break;
                        }
                    }
                    valid = valid && expected.Count == 1;
                }
                else
                {
                    valid = valid &&
                            ExpertJobRules.ReadExpertRecipe(text, out recipe) &&
                            recipe.Products.Count > 0 &&
                            recipe.Products.Count <= byte.MaxValue;

                    for (int i = 0; i < recipe.Skills.Count && valid; i++)
                    {
                        var reqSkill = recipe.Skills[i];
                        bool hasSkill = false;
                        for (int s = 0; s < current.Skills.Count; s++)
                        {
                            CharacterSkill row = current.Skills[s];
                            if (row.Tree == 0 && row.SkillId == reqSkill.Id && row.Level >= reqSkill.Amount)
                            {
                                hasSkill = true;
                                break;
                            }
                        }
                        valid = hasSkill;
                    }

                    ExpertCompoundRate? rate = rules.RateAt((int)entry.Level - (int)level);
                    valid = valid && rate is not null;

                    if (valid && rate is not null)
                    {
                        ulong experience = current.ExpertExperience;
                        for (uint i = 0; i < count; i++)
                        {
                            if ((uint)Random.Shared.Next(100) < rate.Percent)
                            {
                                successes++;
                                experience += (uint)Random.Shared.NextInt64(rate.MinimumExperience, (long)rate.MaximumExperience + 1L);
                            }
                            else
                            {
                                failures++;
                            }
                        }

                        expert.Experience = (uint)Math.Min(experience, (ulong)expert.ExperienceCap);

                        for (int i = 0; i < recipe.Materials.Count; i++)
                        {
                            var mat = recipe.Materials[i];
                            ulong total = (ulong)mat.Amount * count;
                            if (total > int.MaxValue)
                            {
                                valid = false;
                                break;
                            }

                            materials.Add(new EntryItemCost
                            {
                                Item = mat.Id,
                                Count = (uint)total,
                                Consume = true,
                            });
                        }

                        for (int i = 0; i < recipe.Products.Count; i++)
                        {
                            var prod = recipe.Products[i];
                            if (count > 1 && !services.ResolveItemDefinition(prod.Id).Stackable)
                            {
                                error = 23;
                                valid = false;
                                break;
                            }

                            ulong maximum = (ulong)prod.Amount * count;
                            ulong total = (ulong)prod.Amount * successes;

                            if (maximum > int.MaxValue ||
                                !ItemRewardGrantRules.AppendItemRewardGrants(services, prod.Id, (uint)maximum, expert.CapacityGrants) ||
                                (total != 0 && !ItemRewardGrantRules.AppendItemRewardGrants(services, prod.Id, (uint)total, grants)))
                            {
                                valid = false;
                                break;
                            }
                        }

                        uint newLevel = rules.LevelAt(expert.Experience);
                        if (newLevel != level)
                        {
                            ushort skillKey = CharacterGrowthAndSkillRules.CareerSkillKey(current.Job, current.ExpertJob);
                            valid = valid &&
                                    newLevel <= byte.MaxValue &&
                                    services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? baseSkills);

                            if (services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? foundSkills))
                            {
                                expert.Skills = new List<CharacterSkill>(foundSkills.Count);
                                for (int i = 0; i < foundSkills.Count; i++)
                                {
                                    CharacterSkill s = foundSkills[i];
                                    s.Level = (byte)newLevel;
                                    expert.Skills.Add(s);
                                }
                                leveledSkill = expert.Skills.Count > 0;
                            }
                        }
                    }
                }

                if (valid)
                {
                    var trade = new AccountTrade
                    {
                        AccountId = accountId,
                        Expert = expert,
                    };

                    StoreItemResult result = services.Characters.TradeItems(
                        current.CharacterId,
                        expected,
                        amounts,
                        materials,
                        0,
                        0,
                        grants,
                        delivered,
                        consumed,
                        out uint updatedGold,
                        trade);

                    character.selectedCharacter.Gold = updatedGold;
                    committed = result == StoreItemResult.Ok;
                    if (!learn && !committed)
                    {
                        if (result == StoreItemResult.Full)
                            error = 4;
                        else if (trade.MaterialShortage)
                            error = 21;
                    }
                }
            }
        }

        var body = new ByteBuffer(40 + recipe.Products.Count * 8 + consumed.Count * 7);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else if (learn)
        {
            body.U16(slot);
        }
        else
        {
            body.U8((byte)recipe.Products.Count);
            for (int i = 0; i < recipe.Products.Count; i++)
            {
                body.U32(recipe.Products[i].Id);
                body.U32(recipe.Products[i].Amount);
            }

            body.U32(successes);
            body.U32(failures);
            body.U8((byte)consumed.Count);
            for (int i = 0; i < consumed.Count; i++)
            {
                CharacterItem item = consumed[i];
                body.U8(item.Space);
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemCount);
            }
            bool hasInlineProduct = successes > 0 && delivered.Count > 0 && delivered[0].Space == 0;
            body.U8(hasInlineProduct ? (byte)1 : (byte)0);
            if (hasInlineProduct)
            {
                CharacterItem firstProduct = delivered[0];
                body.U16((ushort)firstProduct.SlotIndex);
                body.U32(firstProduct.ItemKey);
                body.U32(CharacterItem.ItemAdditionalInfo(firstProduct));
                body.U8(firstProduct.ItemAttr);
                body.U16((ushort)firstProduct.Durability);
                body.U8((byte)firstProduct.EnhanceType);
                body.U16((ushort)firstProduct.EnhanceValue);
            }
        }

        var reply = new WireFrame
        {
            Type = 1,
            ProtocolId = echoId,
            Body = body.Raw(),
        };
        var codec = new WireCodec(services.Config.Mode);
        byte[] bytes = codec.EncodeServer(reply);
        if (!TcpServer.SendAll(client, bytes))
            return DispatchResult.Disconnect;

        if (committed)
        {
            var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
            affected.AddRange(consumed);
            affected.AddRange(delivered);

            if (!syncTradeInventory(affected, character.selectedCharacter.Gold) ||
                !services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                !syncExpertProgress(syncSkills: leveledSkill))
            {
                return DispatchResult.Disconnect;
            }
        }

        DnfLog.Info(
            "server",
            $"Citris expert command={frame.ProtocolId} character={character.selectedCharacter.CharacterId} recipe={recipeId} attempts={count} success={successes} fail={failures} committed={(committed ? 1u : 0u)}");

        return DispatchResult.Continue;
    }
}
