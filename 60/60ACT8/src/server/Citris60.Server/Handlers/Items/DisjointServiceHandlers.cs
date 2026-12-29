namespace Citris60.Server;

/// <summary>
/// 副职业分解师便携分解机装备分解处理器（完整支持摊主自用分解与同区域其他玩家付费分解、摊主 NOTI 217 收益/耐久通知及收摊联动）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_REQUEST_DISJOINT_ITEM(WireFrame frame, ushort replyProtocolId = 0)
    {
        ushort echoId = replyProtocolId != 0 ? replyProtocolId : frame.ProtocolId;
        byte error = 19;
        bool committed = false;
        bool selfShop = false;
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        var expert = new ExpertTrade();
        DisjointShops.ShopEntry? remoteShop = null;
        uint sellerUpdatedGold = 0;

        if (RequestPackets.ReadDisjointServiceRequest(frame.Body, out DisjointServiceRequest request) &&
            character.selectedCharacterValid &&
            character.characterLease is { IsActive: true } lease &&
            lease.CharacterId == character.selectedCharacter.CharacterId &&
            character.areaInitialized &&
            character.dungeon.activeDungeonId == 0 &&
            (request.Space == 0 || request.Space == 7) &&
            services.Pvf is not null &&
            services.DisjointShop.Valid &&
            services.ExpertProduction.TryGetValue(3, out ExpertProductionRules? jobRules) &&
            services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
        {
            CharacterRecord customer = character.selectedCharacter;
            DisjointShopRules rules = services.DisjointShop;
            selfShop = request.Owner == character.selectedActorId;

            CharacterRecord? seller = null;
            long sellerAccountId = 0;
            uint fee = 0;

            if (selfShop)
            {
                DisjointShopState ownShop = character.disjointShop;
                if (ownShop.Open &&
                    customer.ExpertJob == 3 &&
                    customer.ExpertEndurance != 0 &&
                    customer.ExpertMachineLevel != 0 &&
                    customer.Town == ownShop.Town &&
                    customer.Area == ownShop.Area)
                {
                    seller = customer;
                    sellerAccountId = accountId;
                    fee = 0;
                }
            }
            else if (services.DisjointShops.TryGetLiveShop(services, character.actorConnection, request.Owner, out DisjointShops.ShopEntry foundShop) &&
                     services.Characters.Get(foundShop.OwnerAccountId, foundShop.OwnerSlot, out CharacterRecord loadedSeller) &&
                     loadedSeller.CharacterId == foundShop.OwnerCharacterId &&
                     loadedSeller.ExpertJob == 3 &&
                     loadedSeller.ExpertEndurance != 0 &&
                     loadedSeller.ExpertMachineLevel != 0)
            {
                remoteShop = foundShop;
                seller = loadedSeller;
                sellerAccountId = foundShop.OwnerAccountId;
                fee = foundShop.Fee;
            }

            if (seller is not null)
            {
                if (!selfShop && customer.Gold < fee)
                {
                    error = 21;
                }
                else
                {
                    List<CharacterItem> items = services.Characters.ListItems(customer.CharacterId);
                    for (int i = 0; i < items.Count; i++)
                    {
                        CharacterItem item = items[i];
                        if (item.Space != request.Space || item.SlotIndex != request.Slot)
                            continue;

                        ItemDefinition definition = services.ResolveItemDefinition(item.ItemKey);
                        if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path) ||
                            definition.Stackable ||
                            !PvfScriptHelpers.FitsInventorySlot(definition, request.Space, item.SlotIndex))
                        {
                            break;
                        }

                        ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + path));
                        if (request.Space == 7 &&
                            policy.EquipmentType != "`[artifact red]`" &&
                            policy.EquipmentType != "`[artifact blue]`" &&
                            policy.EquipmentType != "`[artifact green]`")
                        {
                            break;
                        }

                        if (!ItemDisjointRules.CanDisjointItem(policy, stackable: false))
                        {
                            error = 23;
                            break;
                        }

                        var activeLocks = new List<ItemLockState>();
                        if (services.Characters.ListItemLocks(customer.CharacterId, activeLocks))
                        {
                            bool isLocked = false;
                            foreach (ItemLockState lk in activeLocks)
                            {
                                if (lk.State != 0 && lk.Space == item.Space && lk.Slot == item.SlotIndex)
                                {
                                    isLocked = true;
                                    break;
                                }
                            }
                            if (isLocked)
                            {
                                error = 23;
                                break;
                            }
                        }

                        if (!rules.Results.TryGetValue((seller.ExpertMachineLevel - 1, policy.Rarity, 0u), out DisjointShopResult? row))
                        {
                            break;
                        }

                        if (!PvfScriptHelpers.ReadSellRate(services.Pvf.ReadText("equipment/pricetable.tbl"), out uint sellRate) ||
                            !ItemDisjointRules.DisjointBaseCount(policy, sellRate, rules.BaseDivisor, row.BaseFactor, out uint count))
                        {
                            break;
                        }

                        var rewardTotals = new List<(uint ItemId, uint Count)> { (row.BaseItem, count) };
                        void MergeReward(uint rewardItem, uint rewardCount)
                        {
                            if (rewardItem == 0 || rewardCount == 0)
                                return;
                            for (int idx = 0; idx < rewardTotals.Count; idx++)
                            {
                                if (rewardTotals[idx].ItemId == rewardItem)
                                {
                                    ulong sum = (ulong)rewardTotals[idx].Count + rewardCount;
                                    rewardTotals[idx] = (rewardItem, (uint)Math.Min(sum, int.MaxValue));
                                    return;
                                }
                            }
                            rewardTotals.Add((rewardItem, rewardCount));
                        }

                        if (row.Additional != 0 && rules.Additional.TryGetValue(row.Additional, out List<DisjointPoolEntry>? addPool))
                        {
                            uint addItem = DisjointShopRuleHelpers.RollDisjointPool(addPool, Random.Shared);
                            if (addItem != 0 &&
                                ItemDisjointRules.DisjointBaseCount(policy, sellRate, rules.AdditionalDivisor, row.AdditionalFactor, out uint addCount))
                            {
                                MergeReward(addItem, addCount);
                            }
                        }

                        if (row.Jackpot != 0 &&
                            row.JackpotPercent != 0 &&
                            rules.Jackpot.TryGetValue(row.Jackpot, out List<DisjointPoolEntry>? jackpotPool))
                        {
                            bool hitJackpot = DisjointPolicy.Load(services.Config.DatabasePath).AlwaysJackpot ||
                                              (uint)Random.Shared.Next(100) < row.JackpotPercent;
                            if (hitJackpot)
                            {
                                uint jackpotItem = DisjointShopRuleHelpers.RollDisjointPool(jackpotPool, Random.Shared);
                                if (jackpotItem != 0 &&
                                    ItemDisjointRules.DisjointBaseCount(policy, sellRate, rules.AdditionalDivisor, row.AdditionalFactor, out uint jackpotCount))
                                {
                                    MergeReward(jackpotItem, jackpotCount);
                                }
                            }
                        }

                        var grants = new List<QuestItemGrant>();
                        bool grantsBuilt = true;
                        foreach (var reward in rewardTotals)
                        {
                            if (!ItemRewardGrantRules.AppendItemRewardGrants(services, reward.ItemId, reward.Count, grants))
                            {
                                grantsBuilt = false;
                                break;
                            }
                        }
                        if (!grantsBuilt)
                            break;

                        bool valid = true;
                        for (int g = 0; g < grants.Count; g++)
                            valid = valid && grants[g].Stackable && grants[g].Item.Space == 0;
                        if (!valid)
                            break;

                        expert.Job = 3;
                        expert.Disjoint = true;
                        expert.Revision = seller.ExpertRevision;
                        expert.MachineLevel = seller.ExpertMachineLevel;
                        expert.PreviousEndurance = seller.ExpertEndurance;

                        uint wear = (uint)Random.Shared.NextInt64(rules.MinimumWear, (long)rules.MaximumWear + 1L);
                        expert.Endurance = seller.ExpertEndurance - Math.Min(seller.ExpertEndurance, wear);
                        expert.PreviousExperience = seller.ExpertExperience;
                        expert.ExperienceCap = jobRules.ExperienceUpperBounds[^1];

                        ulong experience = (ulong)seller.ExpertExperience +
                                           (uint)Random.Shared.NextInt64(rules.MinimumExperience, (long)rules.MaximumExperience + 1L);
                        expert.Experience = (uint)Math.Min(experience, (ulong)expert.ExperienceCap);

                        uint level = jobRules.LevelAt(expert.Experience);
                        if (level != jobRules.LevelAt(seller.ExpertExperience))
                        {
                            ushort skillKey = CharacterGrowthAndSkillRules.CareerSkillKey(seller.Job, 3);
                            if (!services.ExpertSkills.TryGetValue(skillKey, out List<CharacterSkill>? baseSkills) ||
                                level > byte.MaxValue)
                            {
                                break;
                            }

                            expert.Skills = new List<CharacterSkill>(baseSkills.Count);
                            for (int s = 0; s < baseSkills.Count; s++)
                            {
                                CharacterSkill skill = baseSkills[s];
                                skill.Level = (byte)level;
                                expert.Skills.Add(skill);
                            }
                        }

                        if (selfShop)
                        {
                            var trade = new AccountTrade
                            {
                                AccountId = accountId,
                                Expert = expert,
                            };

                            StoreItemResult status = services.Characters.TradeItems(
                                customer.CharacterId,
                                [item],
                                [item.ItemCount],
                                [],
                                0,
                                0,
                                grants,
                                delivered,
                                consumed,
                                out uint updatedGold,
                                trade);

                            character.selectedCharacter.Gold = updatedGold;
                            committed = status == StoreItemResult.Ok;
                            if (status == StoreItemResult.Full)
                                error = 4;
                        }
                        else
                        {
                            uint sellerMaxGold = (uint)int.MaxValue;
                            if (GoldLimitRules.ReadGoldLimits(services.Pvf.ReadText("etc/goldlimitbylevel.etc"), out uint[] goldLimits) &&
                                seller.Level < goldLimits.Length &&
                                goldLimits[seller.Level] > 0)
                            {
                                sellerMaxGold = Math.Min(sellerMaxGold, goldLimits[seller.Level]);
                            }

                            byte shopResult = services.Characters.DisjointAtPlayerShop(
                                accountId,
                                customer.CharacterId,
                                item,
                                grants,
                                fee,
                                sellerAccountId,
                                seller.CharacterId,
                                sellerMaxGold,
                                expert,
                                delivered,
                                consumed,
                                out uint updatedCustomerGold,
                                out sellerUpdatedGold);

                            if (shopResult == 0)
                            {
                                character.selectedCharacter.Gold = updatedCustomerGold;
                                committed = true;
                            }
                            else
                            {
                                error = shopResult;
                                if (shopResult == 10 && remoteShop?.Player is { } sellerConn && SocialSessionHelpers.IsAlive(sellerConn))
                                {
                                    // 摊主金币已达上限（0x0A）：通知摊主自动收摊并向区域广播关闭通知
                                    var capNotice = new WireFrame
                                    {
                                        Type = 0,
                                        ProtocolId = (ushort)ServerNotification.DISJOINT_STORE_RESULT,
                                        Body = [0, 10],
                                    };
                                    services.Town.Send(sellerConn, capNotice, remoteShop.OwnerCharacterId);
                                    services.DisjointShops.Close(services, sellerConn, notifyOwnerQueue: true);
                                }
                            }
                        }
                        break;
                    }
                }
            }
        }

        var body = new ByteBuffer(16 + delivered.Count * 10);
        body.U8(committed ? (byte)1 : (byte)0);
        if (!committed)
        {
            body.U8(error);
        }
        else
        {
            body.U16(request.Slot);
            body.U8(request.Space);
            body.U8((byte)delivered.Count);
            for (int i = 0; i < delivered.Count; i++)
            {
                CharacterItem item = delivered[i];
                body.U16((ushort)item.SlotIndex);
                body.U32(item.ItemKey);
                body.U32(item.ItemCount);
            }
            body.U32(character.selectedCharacter.Gold);
            body.U32(expert.Endurance);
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
            consumed.AddRange(delivered);
            if (!syncTradeInventory(consumed, character.selectedCharacter.Gold))
                return DispatchResult.Disconnect;

            if (selfShop)
            {
                if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter) ||
                    !syncExpertProgress(syncSkills: expert.Skills.Count > 0) ||
                    (expert.Endurance == 0 && !closeDisjointShop()))
                {
                    return DispatchResult.Disconnect;
                }
            }
            else if (remoteShop?.Player is { } sellerConn && SocialSessionHelpers.IsAlive(sellerConn))
            {
                // 向摊主下发 NOTI 217 (REQUEST_DISJOINT_ITEM @ 0x00432967): u8(1) + u32(sellerGold) + u32(endurance)
                var sellerResultBody = new ByteBuffer(9);
                sellerResultBody.U8(1);
                sellerResultBody.U32(sellerUpdatedGold);
                sellerResultBody.U32(expert.Endurance);
                var sellerResult = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.DISJOINT_STORE_RESULT,
                    Body = sellerResultBody.Raw(),
                };
                services.Town.Send(sellerConn, sellerResult, remoteShop.OwnerCharacterId);
                sellerConn.DisjointUpdated = true;

                if (expert.Endurance == 0)
                {
                    // 耐久归零（0xBC = 188）：通知摊主并向全区域广播分解机收摊
                    var brokenNotice = new WireFrame
                    {
                        Type = 0,
                        ProtocolId = (ushort)ServerNotification.DISJOINT_STORE_RESULT,
                        Body = [0, 188],
                    };
                    services.Town.Send(sellerConn, brokenNotice, remoteShop.OwnerCharacterId);
                    services.DisjointShops.Close(services, sellerConn, notifyOwnerQueue: true);
                }
            }
        }

        DnfLog.Info(
            "server",
            $"Citris disjoint service character={character.selectedCharacter.CharacterId} owner={request.Owner} slot={request.Slot} self={(selfShop ? 1u : 0u)} committed={(committed ? 1u : 0u)} endurance={expert.Endurance} error={(committed ? (byte)0 : error)}");

        return DispatchResult.Continue;
    }
}
