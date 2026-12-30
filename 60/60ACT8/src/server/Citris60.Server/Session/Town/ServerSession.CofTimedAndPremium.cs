namespace Citris60.Server;

/// <summary>
/// COF 师徒携带指数推进同步、限时冷却/增益药水恢复、黑钻/达人/霸王契约轮询及超等级卸下装备返还同步
/// （1:1 对应 C++ session/cof_progress.cpp、session/timed_item_sync.cpp、session/premium_sync.cpp 与 session/premium_return_sync.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    internal bool commitCofRoom()
    {
        if (!character.dungeon.dungeonUsesCof)
            return true;

        using var guard = lockPartyRun();
        DungeonWorldState world = character.dungeon.World();
        if (world.cofRooms.Contains(world.currentRoomKey))
            return true;

        Span<long> ids = stackalloc long[4];
        ids.Clear();
        PartyDungeonRun? run = character.dungeon.partyRun;
        if (run is not null)
        {
            for (int i = 0; i < run.Members.Length; i++)
            {
                if (run.Members[i].Active)
                    ids[i] = run.Members[i].Character;
            }
        }
        else
        {
            ids[0] = character.selectedCharacter.CharacterId;
        }

        Span<uint> points = stackalloc uint[4];
        points.Clear();
        if (!services.Characters.AdvanceCofRoom(ids, points, out bool carrying))
            return false;

        world.cofRooms.Add(world.currentRoomKey);
        for (int i = 0; i < ids.Length; i++)
        {
            if (ids[i] == 0)
                continue;

            DnfLog.Info(
                "cof",
                $"room character={ids[i]} dungeon={character.dungeon.activeDungeonId} room={world.currentRoomKey} " +
                $"partyCarrying={(carrying ? 1u : 0u)} points={points[i]} penalty={CofRules.Percent(points[i])}");
        }
        return true;
    }

    internal bool syncCof()
    {
        uint previous = CofRules.WirePercent(character.selectedCharacter.CofPoints);
        if (!services.Characters.ReadCofPoints(character.selectedCharacter.CharacterId, out uint currentCof))
            return false;

        character.selectedCharacter.CofPoints = currentCof;
        if (previous == CofRules.WirePercent(character.selectedCharacter.CofPoints))
            return true;

        var update = new WireFrame
        {
            ProtocolId = (ushort)ServerNotification.USERINFO,
            Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                character.selectedCharacter,
                character.selectedActorId,
                services.Characters.ListItems(character.selectedCharacter.CharacterId),
                services.ChannelServerGroup),
        };
        services.Town.Refresh(character.actorConnection, update.Body);
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(update);
        return TcpServer.SendAll(client, bytes);
    }

    internal bool syncTimedItems()
    {
        if (!character.selectedCharacterValid)
            return false;

        long now = UnixNow();
        for (byte kind = 0; kind < 2; kind++)
        {
            if (!services.Characters.LoadTimedItems(
                    character.selectedCharacter.CharacterId,
                    kind,
                    now,
                    out List<(uint ItemId, uint RemainingSeconds)> items))
            {
                return false;
            }

            var body = new ByteBuffer(1 + items.Count * 8);
            body.U8((byte)items.Count);
            foreach ((uint itemId, uint remainingSeconds) in items)
            {
                body.U32(itemId);
                body.U32(remainingSeconds);
            }

            var frame = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)(kind != 0 ? ServerNotification.EFFECT_ITEM_INFO : ServerNotification.COOLTIME_ITEM_INFO),
                Body = body.Raw(),
            };
            byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(frame);
            if (!TcpServer.SendAll(client, bytes))
                return false;

            DnfLog.Info(
                "server",
                $"Citris timed items restored character={character.selectedCharacter.CharacterId} kind={kind} count={items.Count}");
        }
        return true;
    }

    internal bool timedItemExperience(out float rate)
    {
        rate = 0f;
        if (services.Pvf is null || !character.selectedCharacterValid)
            return false;

        if (!services.Characters.LoadTimedItems(
                character.selectedCharacter.CharacterId,
                1,
                UnixNow(),
                out List<(uint ItemId, uint RemainingSeconds)> items))
        {
            return false;
        }

        foreach ((uint itemId, _) in items)
        {
            // 原生攻城士气 7745 是内置状态效果，不属于消耗品经验药水。
            if (itemId == 7745u)
                continue;

            if (!services.StackableList.TryGetValue(itemId, out string? path))
            {
                DnfLog.Warn("server", $"Citris timed item missing in stackable list item={itemId}; skipping clear-exp bonus");
                continue;
            }

            ConsumableRule rule = ConsumableRules.ReadConsumableRule(services.Pvf.ReadText("stackable/" + path));
            if (!rule.Valid)
            {
                DnfLog.Warn("server", $"Citris timed item invalid consumable rule item={itemId} path={path}; skipping clear-exp bonus");
                continue;
            }
            if (rule.ExperienceBonus > 0)
                rate = rule.ExperienceBonus;
        }
        return true;
    }

    internal bool syncPremiums(bool refreshNow)
    {
        if (!syncFreeCoin(refreshNow))
            return false;
        if (!character.selectedCharacterValid)
            return true;

        ulong tick = TickMs();
        if (!refreshNow && tick < character.nextPremiumPoll)
            return true;
        character.nextPremiumPoll = tick + 1000UL;

        if (!expireItems())
            return false;

        var states = new List<PremiumState>();
        if (!services.Characters.LoadPremiums(accountId, states))
            return false;

        if (!services.Characters.LoadCargoCapacity(
                accountId,
                character.selectedCharacter.CharacterId,
                out ushort cargoCapacity))
        {
            return false;
        }

        var codec = new WireCodec(services.Config.Mode);
        if (cargoCapacity != character.syncedCargoCapacity)
        {
            var body = new ByteBuffer(4);
            body.U16(7);
            body.U16(cargoCapacity);
            var cargo = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.PREMIUM,
                Body = body.Raw(),
            };
            byte[] bytes = codec.EncodeServer(cargo);
            if (!TcpServer.SendAll(client, bytes))
                return false;
            character.syncedCargoCapacity = cargoCapacity;
        }

        long now = UnixNow();
        if (!services.Characters.ReconcileLetheSkills(
                accountId,
                character.selectedCharacter.CharacterId,
                now,
                services.ExperienceThresholds,
                out bool letheRestored))
        {
            return false;
        }

        bool hadExpert = false;
        foreach (PremiumState prev in character.premiums)
        {
            if (prev.Kind == (ushort)PremiumKind.Expert && prev.ExpiresAt > 0)
            {
                hadExpert = true;
                break;
            }
        }

        bool expertExpired = hadExpert && !PremiumRules.PremiumActive(states, PremiumKind.Expert, now);
        if (letheRestored || expertExpired)
        {
            if ((expertExpired || (letheRestored && !PremiumRules.PremiumActive(states, PremiumKind.Expert, now))) &&
                !services.Characters.ReconcilePremiumSkills(accountId, character.selectedCharacter.CharacterId, now))
            {
                return false;
            }

            if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord updatedChar))
                return false;
            character.selectedCharacter = updatedChar;

            var skills = new WireFrame
            {
                ProtocolId = (ushort)ServerNotification.CITRIS_NOTIFICATION_19,
                Body = WorldAndPvpPackets.BuildSkillInfo(character.selectedCharacter),
            };
            byte[] bytes = codec.EncodeServer(skills);
            if (!TcpServer.SendAll(client, bytes) || !sendUpdatedStats())
                return false;

            if (letheRestored)
            {
                var letheNotice = new WireFrame
                {
                    Type = 0,
                    ProtocolId = (ushort)ServerNotification.LETHE_CONTRACT_NOTICE,
                    Body = [1],
                };
                if (!TcpServer.SendAll(client, codec.EncodeServer(letheNotice)))
                    return false;
            }
        }

        if (!services.Characters.ReconcileBlackDiamond(accountId, now))
            return false;

        if (!services.Characters.Get(accountId, character.selectedCharacter.Slot, out CharacterRecord current))
            return false;

        if (refreshNow ||
            current.BlacklistPoints != character.selectedCharacter.BlacklistPoints ||
            current.PrivateStoreEnabled != character.selectedCharacter.PrivateStoreEnabled)
        {
            character.selectedCharacter.BlacklistPoints = current.BlacklistPoints;
            character.selectedCharacter.PrivateStoreEnabled = current.PrivateStoreEnabled;
            refreshTownPresence(true);
        }

        if (current.BlackDiamond != character.selectedCharacter.BlackDiamond ||
            current.MaxFatigue != character.selectedCharacter.MaxFatigue)
        {
            character.selectedCharacter.BlackDiamond = current.BlackDiamond;
            character.selectedCharacter.MaxFatigue = current.MaxFatigue;
            character.selectedCharacter.UsedFatigue = current.UsedFatigue;
            character.selectedCharacter.Fatigue = current.Fatigue;

            var identity = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.USERINFO,
                Body = WorldAndPvpPackets.BuildCurrentCharacterInfo(
                    character.selectedCharacter,
                    character.selectedActorId,
                    services.Characters.ListItems(character.selectedCharacter.CharacterId),
                    services.ChannelServerGroup),
            };
            services.Town.Refresh(character.actorConnection, identity.Body);
            byte[] bytes = codec.EncodeServer(identity);
            if (!TcpServer.SendAll(client, bytes))
                return false;
            if (!syncFatigue(character.dungeon.activeDungeonId != 0 && !character.dungeon.dungeonLoadingPending))
                return false;
        }

        // —— 到期播报防抖（BUG：黑钻刚买不到 1 天却播报「[黑钻会员]有效日期已结束」）——
        // 触发链：syncPremiums 每秒轮询 account_premiums → 某契约从「有效」变成「已到期」→ 下发 PREMIUM(kind, 0 秒)
        // → 客户端内置模板「[%s]有效日期已结束」直接播报。若 DB 里的到期时间被瞬时改到过去又改回（运维实验/回滚/时钟抖动），
        // 单次轮询就会把这个假到期广播给在线玩家。现在改为：首次观察到「有效→到期」只登记不发送，连续两次轮询（≥1 秒）
        // 仍确认到期才真正下发；期间保留上一个「有效」状态，恢复有效后自动清除登记。
        var deferredExpiry = new HashSet<ushort>();
        ulong expiryTick = TickMs();
        foreach (PremiumState state in states)
        {
            if (state.ExpiresAt > now || PremiumRules.CitrisPremiumKind(state.Kind) >= 45)
                continue;

            PremiumState? prev = null;
            foreach (PremiumState old in character.premiums)
            {
                if (old.Kind == state.Kind)
                {
                    prev = old;
                    break;
                }
            }
            // 只在「之前有效（ExpiresAt 还在未来）→ 现在到期」这一跳变上防抖
            if (prev is null || prev.Value.ExpiresAt <= now)
                continue;

            if (!character.premiumExpiryPending.TryGetValue(state.Kind, out ulong firstSeen))
            {
                firstSeen = expiryTick;
                character.premiumExpiryPending[state.Kind] = firstSeen;
            }
            if (expiryTick - firstSeen < 1000UL)
                deferredExpiry.Add(state.Kind);
            else
                character.premiumExpiryPending.Remove(state.Kind); // 已确认到期：放行，正常播报
        }
        if (character.premiumExpiryPending.Count > 0)
        {
            // 抖动解除（到期时间又改回未来了）：清掉待确认登记
            var recovered = new List<ushort>();
            foreach (ushort kind in character.premiumExpiryPending.Keys)
            {
                bool stillExpired = false;
                foreach (PremiumState state in states)
                {
                    if (state.Kind == kind && state.ExpiresAt <= now)
                    {
                        stillExpired = true;
                        break;
                    }
                }
                if (!stillExpired) recovered.Add(kind);
            }
            foreach (ushort kind in recovered)
                character.premiumExpiryPending.Remove(kind);
        }

        foreach (PremiumState state in states)
        {
            if (PremiumRules.CitrisPremiumKind(state.Kind) >= 45)
                continue;
            if (deferredExpiry.Contains(state.Kind))
                continue;

            PremiumState? previous = null;
            foreach (PremiumState old in character.premiums)
            {
                if (old.Kind == state.Kind)
                {
                    previous = old;
                    break;
                }
            }

            if (!PremiumRules.PremiumUpdateRequired(previous, state, now))
                continue;

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.PREMIUM,
                Body = PremiumRules.BuildPremiumUpdate(state, now),
            };
            byte[] bytes = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        foreach (PremiumState old in character.premiums)
        {
            if (PremiumRules.CitrisPremiumKind(old.Kind) >= 45 || old.ExpiresAt == 0)
                continue;

            bool stillPresent = false;
            foreach (PremiumState state in states)
            {
                if (state.Kind == old.Kind)
                {
                    stillPresent = true;
                    break;
                }
            }
            if (stillPresent)
                continue;

            var notice = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.PREMIUM,
                Body = PremiumRules.BuildPremiumUpdate(new PremiumState(old.Kind, 0), now),
            };
            byte[] bytes = codec.EncodeServer(notice);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        long prevBlackDiamondExpiry = 0;
        foreach (PremiumState old in character.premiums)
        {
            if (old.Kind == (ushort)PremiumKind.BlackDiamond && old.ExpiresAt > prevBlackDiamondExpiry)
                prevBlackDiamondExpiry = old.ExpiresAt;
        }

        long blackDiamondExpiry = 0;
        foreach (PremiumState st in states)
        {
            if (st.Kind == (ushort)PremiumKind.BlackDiamond && st.ExpiresAt > blackDiamondExpiry)
                blackDiamondExpiry = st.ExpiresAt;
        }

        for (int i = 0; i < states.Count; i++)
        {
            if (states[i].ExpiresAt > now)
                continue;
            if (deferredExpiry.Contains(states[i].Kind))
            {
                // 未确认到期：暂时保留上一个「有效」状态，等下一轮轮询再确认（既不下发 0 秒包，也不把状态写成已到期）
                foreach (PremiumState old in character.premiums)
                {
                    if (old.Kind == states[i].Kind)
                    {
                        states[i] = old;
                        break;
                    }
                }
                continue;
            }
            states[i] = new PremiumState(states[i].Kind, 0);
        }

        character.premiums = states;
        if (character.areaInitialized && character.dungeon.activeDungeonId == 0)
        {
            bool blackDiamondActive = character.selectedCharacter.BlackDiamond ||
                                      PremiumRules.PremiumActive(states, PremiumKind.BlackDiamond, now);
            if (blackDiamondActive)
            {
                long blackDiamondDays = blackDiamondExpiry > now ? (blackDiamondExpiry - now + 86399) / 86400 : 0;
                if (!character.blackDiamondAnnounced)
                {
                    character.blackDiamondAnnounced = true;
                    string noticeText = blackDiamondDays > 0
                        ? $"黑钻特权已生效，剩余 {blackDiamondDays} 天。"
                        : "黑钻特权已生效。";
                    if (!sendChat(0, noticeText))
                        return false;
                }
                else if (prevBlackDiamondExpiry > 0 && blackDiamondExpiry > prevBlackDiamondExpiry && blackDiamondDays > 0)
                {
                    if (!sendChat(0, $"黑钻会员续期成功，当前剩余 {blackDiamondDays} 天。"))
                        return false;
                }
            }
            else
            {
                character.blackDiamondAnnounced = false;
            }
        }

        return true;
    }

    internal bool expireItems()
    {
        var removed = new List<CharacterItem>();
        if (!services.Characters.ExpireItems(accountId, character.selectedCharacter.CharacterId, removed))
            return false;

        var codec = new WireCodec(services.Config.Mode);
        bool equipped = false;
        ReadOnlySpan<byte> spaces = [0, 1, 2, 3, 7];

        foreach (byte space in spaces)
        {
            var rows = new List<CharacterItem>();
            foreach (CharacterItem item in removed)
            {
                if (item.Space != space)
                    continue;

                rows.Add(new CharacterItem
                {
                    Space = space,
                    SlotIndex = item.SlotIndex,
                    ItemKey = uint.MaxValue,
                    ItemCount = 0,
                });
                equipped = equipped || space == 3;
                DnfLog.Info(
                    "server",
                    $"Citris expired item character={character.selectedCharacter.CharacterId} space={space} slot={item.SlotIndex} item={item.ItemKey}");
            }

            if (rows.Count == 0)
                continue;

            // NOTI 14 (UPDATE_ITEM_LIST) 对任何容器均直接读取 U8(space)+U16(count)，不得写入 cargoCapacity。
            var update = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
                Body = InventoryPackets.BuildInventorySync(space, rows, cargoCapacity: 0, includeCargoCapacity: false),
            };
            byte[] bytes = codec.EncodeServer(update);
            if (!TcpServer.SendAll(client, bytes))
                return false;
        }

        if (equipped)
        {
            if (!reconcileEquipment(character.selectedCharacter.CharacterId) ||
                !services.Characters.Get(accountId, character.selectedCharacter.Slot, character.selectedCharacter))
            {
                return false;
            }
            refreshTownPresence(true);
            return sendUpdatedStats();
        }

        return true;
    }

    internal bool reconcileEquipment(long characterId)
    {
        var rules = new List<EquipmentEligibility>();
        IReadOnlyDictionary<ushort, PremiumDefinition> catalog = services.PremiumDefinitions();
        catalog.TryGetValue(22, out PremiumDefinition? monarch);

        foreach (CharacterItem item in services.Characters.ListItems(characterId))
        {
            if (item.Space != 3 || item.SlotIndex < 9 || item.SlotIndex > 18)
                continue;

            if (services.Pvf is null || !services.EquipmentList.TryGetValue(item.ItemKey, out string? path))
                return false;

            EquipmentRule rule = EquipmentRules.ReadEquipmentRule(services.Pvf.ReadText("equipment/" + path));
            if (!rule.Valid || rule.Slot != item.SlotIndex)
                return false;

            ushort allowance = 0;
            if (monarch is not null && monarch.EquipmentAllowance.TryGetValue(rule.Type, out ushort partAllowance))
                allowance = partAllowance;

            rules.Add(new EquipmentEligibility
            {
                ItemKey = item.ItemKey,
                Slot = rule.Slot,
                MinimumLevel = rule.MinimumLevel,
                Allowance = allowance,
            });
        }

        var returned = new List<CharacterItem>();
        return services.Characters.ReconcilePremiumEquipment(accountId, characterId, rules) &&
               services.Characters.DeliverPendingReturns(accountId, characterId, returned);
    }

    internal bool deliverPendingReturns(bool notify)
    {
        var returned = new List<CharacterItem>();
        if (!services.Characters.DeliverPendingReturns(accountId, character.selectedCharacter.CharacterId, returned))
            return false;

        if (!notify || returned.Count == 0)
            return true;

        var update = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.UPDATE_ITEM_LIST,
            Body = InventoryPackets.BuildInventorySync(0, returned),
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(update);
        return TcpServer.SendAll(client, bytes);
    }
}
