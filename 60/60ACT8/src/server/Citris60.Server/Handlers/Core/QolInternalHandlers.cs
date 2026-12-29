namespace Citris60.Server;

/// <summary>
/// 2026-12-21 phase12 「OP·105度游戏管家」内辅功能的会话线程实现（经隐藏指令 "/gm qol &lt;sub&gt;" 进入，不要求账号 GM 权限）：
///   disjoint → 一键分解（按内辅「一键分解阈值」稀有度上限，跳过已锁定与强化过的装备）
///   sell     → 一键出售（按「一键出售阈值」）
///   room &lt;left|right|up|down&gt; → 顺图（切到相邻房间；未开「顺图强制」时要求当前房间已清怪）
///   card &lt;1..4&gt; → 立即翻第 N 张免费卡（与自动翻牌同一实现）
///   draw     → S·拾·关关抽好礼：消耗 1 张 7517 抽 1 件 60 级以下装备（60% 稀有 / 25% 神器 / 15% 史诗）
/// 另：3S 评分在 SettlementHandler.Handle_SET_PLAY_RESULT 里按 QolSettings.Score3s 强制 100（SSS）；
///     自动翻牌在 Handle_CARD_SELECT_RIGHT_STATE 里按 QolSettings.AutoCard 自动翻牌。
/// </summary>
public sealed partial class ServerSession
{
    private static readonly string[] QolGradeNames = ["普通(白)", "高级(蓝)", "稀有(紫)", "神器(粉)", "史诗(黄)", "勇者"];

    /// <summary>s186：品质位图 bit0..5（普通/高级/稀有/神器/史诗/勇者）是否命中。</summary>
    private static bool QolGradeInMask(int mask, int rarity) => rarity >= 0 && rarity < 6 && ((mask >> rarity) & 1) != 0;

    private static string QolMaskNames(int mask)
    {
        var names = new List<string>();
        for (int i = 0; i < 6; i++) if (((mask >> i) & 1) != 0) names.Add(QolGradeNames[i]);
        return names.Count == 0 ? "无" : string.Join("/", names);
    }

    /// <summary>s190：快捷行囊 等级范围归一（0=留空 → 默认 1 / 60；越界 clamp 1..60；min&gt;max 自动互换）。</summary>
    private static (int Lo, int Hi) QolNormalizeLevelRange(int min, int max)
    {
        int lo = min <= 0 ? 1 : Math.Clamp(min, 1, 60);
        int hi = max <= 0 ? 60 : Math.Clamp(max, 1, 60);
        if (lo > hi) (lo, hi) = (hi, lo);
        return (lo, hi);
    }

    /// <summary>s190：装备需求等级 = PVF [minimum level]；0（无等级要求）按 1 计，纳入默认 1~60 全范围。</summary>
    private static int QolItemNeedLevel(ItemCommerce policy)
    {
        if (policy.MinimumLevel <= 0) return 1;
        return (int)Math.Min(policy.MinimumLevel, 60u);
    }

    private static string QolRangeText(int lo, int hi) => lo <= 1 && hi >= 60 ? "等级 1-60（全部）" : $"等级 {lo}-{hi}";

    internal DispatchResult Handle_QolInternal(string gmText)
    {
        string rest = gmText.Length > 7 ? gmText[7..].Trim() : string.Empty; // "/gm qol xxx" 之后
        int sp = rest.IndexOf(' ');
        string sub = (sp < 0 ? rest : rest[..sp]).ToLowerInvariant();
        string arg = sp < 0 ? string.Empty : rest[(sp + 1)..].Trim();

        if (sub == "room")
            return Handle_QolRoom(arg);

        if (sub == "godsync")
        {
            // 上帝模式：把「原始属性 + 赋能调整量」重新下发客户端（USERINFO sub=1/3 + 可接任务）
            DnfLog.Info("qol", $"god sync character={character.selectedCharacter.CharacterId} ok={(character.selectedCharacterValid ? 1 : 0)}");
            return sendUpdatedStats() ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (sub == "kill")
        {
            // 上帝模式 · 一键秒杀：秒杀当前房间全部怪物（与 GM /killall 共用实现）
            DispatchResult kr = QolKillRoom(out string km);
            DnfLog.Info("qol", $"/gm qol kill => {km}");
            if (kr == DispatchResult.Disconnect) return DispatchResult.Disconnect;
            return sendChat(0, km) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (sub == "pickall")
        {
            // 内辅功能 · 一键拾取：当前房间地面金币 + 可拾取物品按正常 GET_ITEM 规则逐个拾取一次（堆叠/背包上限等仍按原规则留在地上）
            DispatchResult pr = QolPickAllRoom(out string pm);
            DnfLog.Info("qol", $"/gm qol pickall => {pm}");
            if (pr == DispatchResult.Disconnect) return DispatchResult.Disconnect;
            return sendChat(0, pm) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        if (sub == "peak")
        {
            // 巅峰模式（2026-12-22 s161）：快速练级 / 瞬间专职 / 完成一次觉醒 / 完成任务 / 强化必成，见 QolInternalHandlers.Peak.cs
            return Handle_QolPeakDispatch(arg);
        }

        if (sub == "dgn")
        {
            // s302 内辅「隐藏副本」页入口：/gm qol dgn <id> [difficulty] [mode]（不要求 GM 权限）
            return Handle_QolHiddenDungeon(arg);
        }

        if (sub == "pvp")
            return Handle_QolPvpEnter();

        if (sub == "pvpleave")
            return Handle_QolPvpLeave();

        if (sub == "rare")
        {
            // 稀有装扮兑换券自选兑换（2026-12-22 s162）：/gm qol rare idx=N;opt=M，见 QolInternalHandlers.Rare.cs
            return Handle_QolRareDispatch(arg);
        }

        if (sub == "cosmo")
        {
            // 宇宙之眼的源助力自选礼盒（2026-12-23 s205）：/gm qol cosmo idx=N，见 QolInternalHandlers.Cosmo.cs
            return Handle_QolCosmoDispatch(arg);
        }

        if (sub == "avdisj")
        {
            // 时装分解（2026-12-22 s181）：/gm qol avdisj slot=N;key=K，见 QolInternalHandlers.AvatarDisjoint.cs
            return Handle_QolAvatarDisjointDispatch(arg);
        }

        if (sub == "avbulk")
        {
            // 时装分解·一键批量（2026-12-23 s192）：/gm qol avbulk mode=sell_rare|disj_high|disj_normal
            return Handle_QolAvatarBulkDispatch(arg);
        }

        if (sub == "petconv")
        {
            // 宠物转化（2026-12-22 s182）：/gm qol petconv slot=N;key=K，见 QolInternalHandlers.PetConvert.cs
            return Handle_QolPetConvertDispatch(arg);
        }

        if (sub == "petbulk")
        {
            // 宠物转化·一键批量（2026-12-23 s192）：/gm qol petbulk mode=rare|high
            return Handle_QolPetBulkDispatch(arg);
        }

        string msg;
        try
        {
            msg = sub switch
            {
                "disjoint" => QolOneKeyDisjoint(),
                "sell" => QolOneKeySell(),
                "card" => QolCardSelect(arg),
                "draw" => QolSerikaDraw(),
                _ => "[管家] 未知指令: /gm qol " + sub,
            };
        }
        catch (Exception ex)
        {
            msg = "[管家] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol internal '{sub}' failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol {sub} {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>
    /// s302 内辅「隐藏副本」页入口：/gm qol dgn &lt;id&gt; [difficulty] [mode]
    /// 复用客户端选图的 SELECT_DUNGEON 流程（不走 GM 权限），供 101/102/103 等选图里点不到的废案副本直达。
    /// MOD 开关（如 grim_low）仍由 Handle_SELECT_DUNGEON 的入图门禁拦截。
    /// </summary>
    private DispatchResult Handle_QolHiddenDungeon(string arg)
    {
        string[] parts = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 1 || !int.TryParse(parts[0], out int dgId) || dgId < 1 || dgId > 65535)
            return sendChat(0, "[隐藏副本] 参数错误：/gm qol dgn <副本id> [难度] [模式]") ? DispatchResult.Continue : DispatchResult.Disconnect;
        int dgDiff = 0, dgMode = 0;
        if (parts.Length > 1) int.TryParse(parts[1], out dgDiff);
        if (parts.Length > 2) int.TryParse(parts[2], out dgMode);
        dgDiff = Math.Clamp(dgDiff, 0, 255);
        dgMode = Math.Clamp(dgMode, 0, 255);
        if (!character.selectedCharacterValid || character.dungeon.activeDungeonId != 0 || character.dungeon.dungeonLoadingPending)
            return sendChat(0, "[隐藏副本] 仅在城镇中可进入（请先回到城镇）") ? DispatchResult.Continue : DispatchResult.Disconnect;

        var body = new ByteBuffer(4);
        body.U16((ushort)dgId);
        body.U8((byte)dgDiff);
        body.U8((byte)dgMode);
        var req = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.SELECT_DUNGEON,
            Body = body.Raw(),
        };
        DnfLog.Info("qol", $"hidden dungeon direct entry character={character.selectedCharacter.CharacterId} dungeon={dgId} difficulty={dgDiff} mode={dgMode}");
        return Handle_SELECT_DUNGEON(req);
    }

    private bool QolHasLock(List<ItemLockState> locks, byte space, uint slot)
    {
        for (int i = 0; i < locks.Count; i++)
        {
            ItemLockState lk = locks[i];
            if (lk.State != 0 && lk.Space == space && lk.Slot == slot)
                return true;
        }
        return false;
    }

    private bool QolIsCreaturePolicy(ItemCommerce policy) =>
        policy.EquipmentType == "`[artifact red]`" ||
        policy.EquipmentType == "`[artifact blue]`" ||
        policy.EquipmentType == "`[artifact green]`";

    /// <summary>热键出售（s186；s190 改用独立的出售品质框 SellMask + 出售等级范围）：未锁定且命中「品质 + 等级」的装备直接出售换金币。</summary>
    private string QolOneKeySell()
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[管家] 热键出售：角色未就绪";
        if (character.dungeon.activeDungeonId != 0 && character.dungeon.towerFloor == 0 && !character.dungeon.World().dungeonClearSent)
            return "[管家] 热键出售：副本内不可用，请先回城";
        if (character.dungeon.dungeonLoadingPending)
            return "[管家] 热键出售：过图中，请稍后再试";

        long charId = character.selectedCharacter.CharacterId;
        QolCharState st = services.Qol.Get(charId);
        int mask = st.SellMask & 63;
        if (mask == 0)
            return "[管家] 热键出售：出售品质框为空（在内辅「快捷行囊」右侧点选品质）";
        (int lvLo, int lvHi) = QolNormalizeLevelRange(st.SellLvMin, st.SellLvMax);
        List<CharacterItem> items = services.Characters.ListItems(charId);
        var locks = new List<ItemLockState>();
        services.Characters.ListItemLocks(charId, locks);
        if (!PvfScriptHelpers.ReadSellRate(services.Pvf.ReadText("equipment/pricetable.tbl"), out uint sellRate))
            return "[管家] 热键出售：pricetable.tbl 读取失败";

        int sold = 0;
        ulong goldGain = 0;
        uint balance = character.selectedCharacter.Gold;
        var affected = new List<CharacterItem>();
        foreach (CharacterItem item in items)
        {
            bool creature = item.Space == 7;
            if (item.Space != 0 && !(creature && st.IncludeCreature)) continue;
            if (item.ItemKey == 0 || item.ItemKey == uint.MaxValue) continue;
            if (item.EnhanceValue != 0) continue; // 强化/增幅过的装备不自动出售
            ItemDefinition rule = services.ResolveItemDefinition(item.ItemKey);
            if (!rule.Valid || rule.Stackable) continue;
            if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path)) continue;
            if (!PvfScriptHelpers.FitsInventorySlot(rule, item.Space, item.SlotIndex)) continue;
            ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + path));
            if (creature && !QolIsCreaturePolicy(policy)) continue;
            if (!QolGradeInMask(mask, (int)policy.Rarity)) continue;
            int needLv = QolItemNeedLevel(policy);   // s190：按装备需求等级（[minimum level]）过滤 等级范围
            if (needLv < lvLo || needLv > lvHi) continue;
            if (QolHasLock(locks, item.Space, item.SlotIndex)) continue;
            if (!PvfScriptHelpers.SellItemValue(policy, false, item.Durability, item.ItemCount, sellRate, out uint credit)) continue;

            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();
            StoreItemResult status = services.Characters.TradeItems(
                charId, [item], [item.ItemCount], [], 0, credit, [], delivered, consumed, out uint newBalance);
            if (status != StoreItemResult.Ok) continue;

            sold++;
            goldGain += credit;
            balance = newBalance;
            character.selectedCharacter.Gold = balance;
            affected.AddRange(consumed);
            affected.AddRange(delivered);
        }

        if (sold == 0)
            return $"[管家] 热键出售：没有可出售的装备（品质：{QolMaskNames(mask)}｜{QolRangeText(lvLo, lvHi)}）";
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[管家] 热键出售：背包同步失败";
        DnfLog.Info("qol", $"热键出售 character={charId} sold={sold} gold=+{goldGain} sell_mask={mask} lv={lvLo}-{lvHi} balance={balance}");
        return $"[管家] 热键出售：已出售 {sold} 件（品质：{QolMaskNames(mask)}｜{QolRangeText(lvLo, lvHi)}），金币 +{goldGain}";
    }

    /// <summary>热键分解（s186；s190 改用独立的分解品质框 DisjMask + 分解等级范围）：未锁定且命中「品质 + 等级」的装备按 etc/disjoint.etc 原表规则分解。</summary>
    private string QolOneKeyDisjoint()
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[管家] 热键分解：角色未就绪";
        if (character.dungeon.activeDungeonId != 0 && character.dungeon.towerFloor == 0 && !character.dungeon.World().dungeonClearSent)
            return "[管家] 热键分解：副本内不可用，请先回城";
        if (character.dungeon.dungeonLoadingPending)
            return "[管家] 热键分解：过图中，请稍后再试";

        long charId = character.selectedCharacter.CharacterId;
        QolCharState st = services.Qol.Get(charId);
        int mask = st.DisjMask & 63;
        if (mask == 0)
            return "[管家] 热键分解：分解品质框为空（在内辅「快捷行囊」右侧点选品质）";
        (int lvLo, int lvHi) = QolNormalizeLevelRange(st.DisjLvMin, st.DisjLvMax);
        List<CharacterItem> items = services.Characters.ListItems(charId);
        var locks = new List<ItemLockState>();
        services.Characters.ListItemLocks(charId, locks);
        if (!PvfScriptHelpers.ReadSellRate(services.Pvf.ReadText("equipment/pricetable.tbl"), out uint sellRate))
            return "[管家] 热键分解：pricetable.tbl 读取失败";
        DisjointRules disjointRules;
        try { disjointRules = ItemDisjointRules.ReadDisjointRules(services.Pvf.ReadText("etc/disjoint.etc")); }
        catch (Exception ex) { return "[管家] 热键分解：disjoint.etc 读取失败: " + ex.Message; }
        bool alwaysJackpot = DisjointPolicy.Load(services.Config.DatabasePath).AlwaysJackpot;

        int broken = 0;
        uint balance = character.selectedCharacter.Gold;
        var affected = new List<CharacterItem>();
        foreach (CharacterItem item in items)
        {
            bool creature = item.Space == 7;
            if (item.Space != 0 && !(creature && st.IncludeCreature)) continue;
            if (item.ItemKey == 0 || item.ItemKey == uint.MaxValue) continue;
            if (item.EnhanceValue != 0) continue; // 强化/增幅过的装备不自动分解
            ItemDefinition rule = services.ResolveItemDefinition(item.ItemKey);
            if (!rule.Valid || rule.Stackable) continue;
            if (!services.EquipmentList.TryGetValue(item.ItemKey, out string? path)) continue;
            if (!PvfScriptHelpers.FitsInventorySlot(rule, item.Space, item.SlotIndex)) continue;
            ItemCommerce policy = PvfScriptHelpers.ReadItemCommerce(services.Pvf.ReadText("equipment/" + path));
            if (creature && !QolIsCreaturePolicy(policy)) continue;
            if (!QolGradeInMask(mask, (int)policy.Rarity)) continue;
            int needLv = QolItemNeedLevel(policy);   // s190：按装备需求等级（[minimum level]）过滤 等级范围
            if (needLv < lvLo || needLv > lvHi) continue;
            if (QolHasLock(locks, item.Space, item.SlotIndex)) continue;
            if (!ItemDisjointRules.CanDisjointItem(policy, stackable: false)) continue;

            var results = new List<(uint ItemId, uint Count)>();
            if (!ItemDisjointRules.RollDisjoint(disjointRules, policy, sellRate, Random.Shared, results, alwaysJackpot))
                continue;

            var grants = new List<QuestItemGrant>(results.Count);
            bool valid = true;
            for (int r = 0; r < results.Count; r++)
            {
                var result = results[r];
                ItemDefinition rr = services.ResolveItemDefinition(result.ItemId);
                if (!rr.Valid || !rr.Stackable || rr.Space != 0) { valid = false; break; }
                grants.Add(new QuestItemGrant
                {
                    Item = new CharacterItem { ItemKey = result.ItemId, ItemCount = result.Count, Space = rr.Space },
                    Begin = rr.Begin,
                    End = rr.End,
                    Stackable = rr.Stackable,
                    StackLimit = rr.StackLimit,
                });
            }
            if (!valid) continue;

            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();
            StoreItemResult status = services.Characters.TradeItems(
                charId, [item], [item.ItemCount], [], 0, 0, grants, delivered, consumed, out uint newBalance);
            if (status != StoreItemResult.Ok) continue;

            broken++;
            balance = newBalance;
            affected.AddRange(consumed);
            affected.AddRange(delivered);
        }

        if (broken == 0)
            return $"[管家] 热键分解：没有可分解的装备（品质：{QolMaskNames(mask)}｜{QolRangeText(lvLo, lvHi)}）";
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[管家] 热键分解：背包同步失败";
        DnfLog.Info("qol", $"热键分解 character={charId} broken={broken} disj_mask={mask} lv={lvLo}-{lvHi}");
        return $"[管家] 热键分解：已分解 {broken} 件装备（品质：{QolMaskNames(mask)}｜{QolRangeText(lvLo, lvHi)}）";
    }

    /// <summary>顺图：向相邻房间移动（复用客户端协议 MOVE_MAP 的完整登录室/换房流程）。</summary>
    private DispatchResult Handle_QolRoom(string dir)
    {
        string d = dir.Trim().ToLowerInvariant();
        if (!character.selectedCharacterValid)
            return DispatchResult.Continue;
        if (character.dungeon.activeDungeonId == 0 || character.dungeon.towerFloor != 0)
        {
            var chat = sendChat(0, "[管家] 顺图：当前不在副本内");
            return chat ? DispatchResult.Continue : DispatchResult.Disconnect;
        }
        if (character.dungeon.dungeonLoadingPending)
            return DispatchResult.Continue;

        DungeonWorldState world = character.dungeon.World();
        long charId = character.selectedCharacter.CharacterId;
        QolCharState st = services.Qol.Get(charId);
        if (world.dungeonClearSent)
            return DispatchResult.Continue;

        uint key = world.currentRoomKey;
        int x = (int)((key >> 8) & 255u);
        int y = (int)(key & 255u);
        int tx = x, ty = y;
        switch (d)
        {
            case "left": tx = x - 1; break;
            case "right": tx = x + 1; break;
            case "up": ty = y - 1; break;
            case "down": ty = y + 1; break;
            default:
            {
                var bad = sendChat(0, "[管家] 顺图：方向参数无效");
                return bad ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
        }
        if (tx < 0 || ty < 0 || tx > 255 || ty > 255)
            return DispatchResult.Continue;

        // s285：极限祭坛为 3 连房（x=0/1/2），未清完 5 轮时原生 MOVE_MAP 会被服务端拦截；
        // 内辅顺图直接把当前房间剩余轮次记为已清并标记波次完成，再走正常换房流程。
        if (world.Altar is not null)
        {
            if (!tickAltar())
                return DispatchResult.Disconnect;
            AltarRunState altar = world.Altar;
            if (altar.Finish.CurrentPhase() != AltarFinishState.Phase.Fighting)
                return DispatchResult.Continue;
            if (tx != x + 1 || ty != y || x >= 2)
            {
                bool hintSent = sendChat(0, x >= 2 ? "[管家] 顺图：已到祭坛最后一间" : "[管家] 顺图：祭坛只能向右前往下一房间");
                return hintSent ? DispatchResult.Continue : DispatchResult.Disconnect;
            }
            if (!altar.Waves.MapComplete())
            {
                byte targetCompleted = (byte)(tx * 5);
                while (altar.Finish.CompletedRounds() < targetCompleted)
                {
                    byte nextRound = (byte)(altar.Finish.CompletedRounds() + 1);
                    if (!altar.Finish.CompleteRound(nextRound, 0))
                        return DispatchResult.Continue;
                }
                int skipped = altar.Waves.SkipRoom();
                DnfLog.Info(
                    "qol",
                    $"顺图 altar skip room character={charId} from={x},{y} completed={altar.Finish.CompletedRounds()} skipped={skipped}");
            }
        }

        bool blocking = false;
        if (world.roomLiveUids.TryGetValue(key, out List<ushort>? live) && live is not null)
        {
            foreach (ushort uid in live)
            {
                if (!world.conditionalMonsters.TryGetValue(uid, out bool dormant) || !dormant) { blocking = true; break; }
            }
        }
        // s186：顺图必强制（内辅「顺图（热键+方向键，强制换房）」），有怪也直接换房，不再拦截
        DnfLog.Info("qol", $"顺图 character={charId} from={x},{y} to={tx},{ty} force=1 blocking={(blocking ? 1 : 0)}");
        var frame = new WireFrame
        {
            Type = 1,
            ProtocolId = (ushort)ClientCommand.MOVE_MAP,
            Body = [(byte)tx, (byte)ty],
        };
        return Handle_MOVE_MAP(frame);
    }

    /// <summary>一键秒杀：秒杀当前房间内全部怪物（含领主，领主先代答 boss-check 127 再结算死亡；与 GM /killall 共用）。</summary>
    internal DispatchResult QolKillRoom(out string msg)
    {
        DungeonSessionState dungeon = character.dungeon;
        DungeonWorldState world = dungeon.World();
        if (!character.selectedCharacterValid || dungeon.activeDungeonId == 0 || dungeon.dungeonLoadingPending ||
            dungeon.characterDead || world.dungeonClearSent)
        {
            msg = "[管家] 一键秒杀：当前不在战斗房间内";
            return DispatchResult.Continue;
        }

        if (world.Altar is not null)
            return QolKillAltarRoom(world.Altar, out msg);

        if (!world.roomLiveUids.TryGetValue(world.currentRoomKey, out List<ushort>? roomMobs))
        {
            msg = "[管家] 一键秒杀：当前房间没有怪物";
            return DispatchResult.Continue;
        }

        List<ushort> targets = GmCommandRules.GmRoomKillTargets(
            roomMobs,
            world.runtimeToTemplate,
            world.conditionalMonsters,
            world.bossChecks);

        DnfLog.Info(
            "qol",
            $"一键秒杀 character={character.selectedCharacter.CharacterId} room={world.currentRoomKey} targets={targets.Count} reservedOrRemoved={roomMobs.Count - targets.Count}");

        int killed = 0;
        foreach (ushort uid in targets)
        {
            if (!world.runtimeToTemplate.ContainsKey(uid))
                continue;

            if (world.bossChecks.ContainsKey(uid))
            {
                var reqBody = new ByteBuffer(8);
                reqBody.U16(character.selectedActorId);
                reqBody.U16(uid);
                reqBody.U32(0);
                var request = new WireFrame { Body = reqBody.Raw() };
                if (Handle_CITRIS_COMMAND_127(request) == DispatchResult.Disconnect)
                {
                    msg = "[管家] 一键秒杀：连接中断";
                    return DispatchResult.Disconnect;
                }
            }

            if (processMonsterDeath(uid, character.selectedActorId, 0) == DispatchResult.Disconnect)
            {
                msg = "[管家] 一键秒杀：连接中断";
                return DispatchResult.Disconnect;
            }
            killed++;
        }

        msg = killed == 0 ? "[管家] 一键秒杀：当前房间没有可秒杀的怪物" : $"[管家] 一键秒杀：已秒杀当前房间 {killed} 只怪物";
        return DispatchResult.Continue;
    }

    /// <summary>s285：一键秒杀（极限祭坛）——祭坛波次怪不在 roomLiveUids，清空当前轮剩余波次并补发 DIE_MONSTER。</summary>
    private DispatchResult QolKillAltarRoom(AltarRunState altar, out string msg)
    {
        if (!tickAltar())
        {
            msg = "[管家] 一键秒杀：连接中断";
            return DispatchResult.Disconnect;
        }

        if (altar.Finish.CurrentPhase() != AltarFinishState.Phase.Fighting || !altar.Waves.IsStarted())
        {
            msg = "[管家] 一键秒杀：祭坛波次尚未开始";
            return DispatchResult.Continue;
        }
        if (altar.Waves.MapComplete())
        {
            msg = "[管家] 一键秒杀：祭坛本房间已清空，请前往下一房间";
            return DispatchResult.Continue;
        }

        uint room = character.dungeon.World().currentRoomKey;
        byte round = (byte)(((room >> 8) & 255u) * 5u + altar.Waves.CurrentRound());

        // s286：秒杀前把本轮尚未刷出的阶段补齐（第 5/10 轮延后登场的精英/BOSS 就在这里），
        // 否则 ClearCurrentRound 会把未刷出的 BOSS 一并跳过：客户端既没看到 BOSS，也没收到 BOSS 死亡，
        // 第 5/10 轮清完就卡在空房间。补刷后与已刷出的怪一起逐只下发 DIE_MONSTER。
        int extra = altar.Waves.SpawnRemainingOfRound(TickMs(), SendAltarSpawn);
        if (extra < 0)
        {
            msg = "[管家] 一键秒杀：连接中断";
            return DispatchResult.Disconnect;
        }

        var living = new List<ushort>(altar.Waves.Living());
        living.Sort();
        int killed = living.Count;
        foreach (ushort uid in living)
        {
            var body = new ByteBuffer(6);
            body.U16(uid);
            body.U8(0);
            body.U8(0);
            body.U8(byte.MaxValue);
            body.U8(0);
            var died = new WireFrame
            {
                Type = 0,
                ProtocolId = (ushort)ServerNotification.DIE_MONSTER,
                Body = body.Raw(),
            };
            if (!sendDungeonPacket(died))
            {
                msg = "[管家] 一键秒杀：连接中断";
                return DispatchResult.Disconnect;
            }
        }

        altar.Waves.ClearCurrentRound();
        if (!tickAltar())
        {
            msg = "[管家] 一键秒杀：连接中断";
            return DispatchResult.Disconnect;
        }

        DnfLog.Info(
            "qol",
            $"一键秒杀 altar character={character.selectedCharacter.CharacterId} room={room} round={round} killed={killed} lateSpawn={extra}");
        msg = killed > 0
            ? $"[管家] 一键秒杀：已秒杀祭坛第 {round} 轮 {killed} 只怪物"
            : $"[管家] 一键秒杀：已清空祭坛第 {round} 轮剩余波次";
        return DispatchResult.Continue;
    }

    /// <summary>
    /// 一键拾取：把当前房间地面上（Room == currentRoomKey）的金币与物品，按客户端正常拾取（GET_ITEM）同一套规则逐个拾取一次。
    /// 直接复用 Handle_GET_ITEM（单人走 InventoryHandlers、组队走 pickupPartyItem）：堆叠已达上限 / 背包满 / 物品定义无效 /
    /// 不同房间等一律按原规则拒绝，物品原地保留；成功的才从地面移除并回 GET_ITEM 通知 39 + 背包同步，等价于玩家逐个按 X 拾取。
    /// </summary>
    internal DispatchResult QolPickAllRoom(out string msg)
    {
        if (!character.selectedCharacterValid)
        {
            msg = "[管家] 一键拾取：角色未就绪";
            return DispatchResult.Continue;
        }
        if (character.dungeon.activeDungeonId == 0 || character.dungeon.dungeonLoadingPending ||
            character.dungeon.characterDead || character.dungeon.towerFloor != 0)
        {
            msg = "[管家] 一键拾取：当前不在副本内";
            return DispatchResult.Continue;
        }

        DungeonWorldState world = character.dungeon.partyRun is not null ? character.dungeon.partyRun.World : character.dungeon.World();
        uint room = world.currentRoomKey;
        var uids = new List<ushort>();
        foreach (var kv in world.groundGold) if (kv.Value.Room == room) uids.Add(kv.Key);
        foreach (var kv in world.groundItems) if (kv.Value is not null && kv.Value.Room == room) uids.Add(kv.Key);
        if (uids.Count == 0)
        {
            msg = "[管家] 一键拾取：当前房间没有可拾取的物品";
            return DispatchResult.Continue;
        }
        uids.Sort();   // uid 由 allocateGroundUid 顺序分配：按 uid 排序 = 按掉落先后顺序拾取

        int before = uids.Count;
        int goldPicked = 0;
        foreach (ushort uid in uids)
        {
            bool isGold = world.groundGold.ContainsKey(uid);
            if (!isGold && !world.groundItems.ContainsKey(uid)) continue;

            // 与客户端 GET_ITEM 帧同布局：uid(2) + 掷骰选择(1) + 13 字节保留
            // （组队拾取 pickupPartyItem 要求 Body.Length >= 16 且 Body[2] <= 1；Body[2]=1 表示稀有以上走全队掷骰）
            byte[] body = new byte[16];
            BinaryHelpers.WrU16(body, 0, uid);
            body[2] = 1;
            var frame = new WireFrame { Type = 1, ProtocolId = (ushort)ClientCommand.GET_ITEM, Body = body };
            DispatchResult r = Handle_GET_ITEM(frame);
            if (r == DispatchResult.Disconnect)
            {
                msg = "[管家] 一键拾取：连接中断";
                return DispatchResult.Disconnect;
            }
            if (isGold && !world.groundGold.ContainsKey(uid)) goldPicked++;
        }

        int after = 0;
        foreach (var kv in world.groundGold) if (kv.Value.Room == room) after++;
        foreach (var kv in world.groundItems) if (kv.Value is not null && kv.Value.Room == room) after++;
        int picked = before - after;
        long charId = character.selectedCharacter.CharacterId;
        DnfLog.Info("qol", $"一键拾取 character={charId} room={room} candidates={before} picked={picked} remain={after} gold={goldPicked}");
        if (picked == 0)
            msg = $"[管家] 一键拾取：没有可拾取的物品（{after} 件已达堆叠/背包上限，按规则留在地上）";
        else if (after == 0)
            msg = $"[管家] 一键拾取：已拾取 {picked} 件，本房间可拾取物品已全部收齐";
        else
            msg = $"[管家] 一键拾取：已拾取 {picked} 件，剩余 {after} 件按规则（堆叠/背包上限）无法拾取";
        return DispatchResult.Continue;
    }

    /// <summary>翻牌选择（card 1..4 = 免费卡第 N 张；0 = 不翻）。与自动翻牌共用。</summary>
    private string QolCardSelect(string arg)
    {
        if (!character.selectedCharacterValid || character.dungeon.clearCards is null || !character.dungeon.clearCards.Ready || !character.dungeon.clearCards.SelectionStarted)
            return "[管家] 自动翻牌：当前没有可翻的卡牌";
        if (!int.TryParse(arg, out int n) || n < 1 || n > 4)
            return "[管家] 自动翻牌：编号需为 1~4";
        if (character.dungeon.clearCards.FreeSelection != -1)
            return "[管家] 自动翻牌：免费卡已翻过";
        bool ok = claimClearCard(0, (byte)(n - 1));
        DnfLog.Info("qol", $"自动翻牌 character={character.selectedCharacter.CharacterId} card={n} ok={(ok ? 1 : 0)}");
        return ok ? $"[管家] 自动翻牌：已翻第 {n} 张" : "[管家] 自动翻牌：翻牌被拒绝";
    }

    // ================= s331：内辅「决斗场」一键入口（复用 s282 决斗场全链路） =================
    /// <summary>
    /// /gm qol pvp：在城镇里按一下「决斗场」就能进房。不在房 → PvpRegistry.QuickJoin（同频道无房自动建房，
    /// 有房则加入）；在房 → Ready(true)。房主点一次后由 PvpAutoKick 自动等对手就绪再开局。
    /// </summary>
    internal DispatchResult Handle_QolPvpEnter()
    {
        if (!character.selectedCharacterValid ||
            !character.areaInitialized ||
            character.dungeon.activeDungeonId != 0 ||
            character.dungeon.dungeonLoadingPending)
        {
            const string notTown = "[管家] 决斗场：只能在城镇里进入（副本内请先回城）";
            return sendChat(0, notTown) ? DispatchResult.Continue : DispatchResult.Disconnect;
        }

        TownPresence.Connection? player = character.actorConnection;
        byte err = 0;
        bool created = false;
        if (!services.Pvp.Contains(player))
        {
            err = services.Pvp.QuickJoin(services, player);
            created = err == 0;
        }
        if (err == 0)
            err = services.Pvp.Ready(services, player, true);

        string msg;
        if (err == 0)
        {
            if (created)
            {
                _pvpAutoKick = true;
                _pvpAutoKickAt = Environment.TickCount64 + 400;
            }
            msg = created ? "[管家] 决斗场：已进入房间，等待对手也点「决斗场」…"
                          : "[管家] 决斗场：已准备，等待开局…";
        }
        else if (err == 14 || err == 22)
        {
            // 14=人数/队伍不足（等对手）；22=对手未准备（房主点早了）→ 挂起自动重试
            _pvpAutoKick = true;
            _pvpAutoKickAt = Environment.TickCount64 + 400;
            msg = created ? "[管家] 决斗场：已进入房间，等待对手也点「决斗场」…"
                          : "[管家] 决斗场：等待对手准备…";
        }
        else
        {
            _pvpAutoKick = false;
            msg = err == 19 ? "[管家] 决斗场：当前不可进入（需在城镇且不在战斗中）"
                            : $"[管家] 决斗场：进入失败 error={err}";
        }
        DnfLog.Info("pvp", $"qol pvp enter character={character.selectedCharacter.CharacterId} created={(created ? 1 : 0)} err={err} autoKick={(_pvpAutoKick ? 1 : 0)}");
        if (!sendChat(0, msg)) return DispatchResult.Disconnect;
        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>/gm qol pvpleave：离开决斗场房间并回城。</summary>
    internal DispatchResult Handle_QolPvpLeave()
    {
        TownPresence.Connection? player = character.actorConnection;
        bool inRoom = services.Pvp.Contains(player);
        _pvpAutoKick = false;
        if (inRoom)
            services.Pvp.Leave(services, player, true);
        DnfLog.Info("pvp", $"qol pvp leave character={character.selectedCharacter.CharacterId} inRoom={(inRoom ? 1 : 0)}");
        string msg = inRoom ? "[管家] 已离开决斗场，回到城镇" : "[管家] 当前不在决斗场房间";
        if (!sendChat(0, msg)) return DispatchResult.Disconnect;
        return flushTownPresence() ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>s331：内辅「决斗场」房主自动开局 —— MainLoop 每轮调用，400ms 试一次 Ready(true)；
    /// 对手就绪后 Ready 返回 0（服务端下发协议 45 开局，双方客户端自动切进决斗场地图）。</summary>
    internal void PvpAutoKick()
    {
        if (!_pvpAutoKick) return;
        if (!character.selectedCharacterValid || !character.areaInitialized || character.dungeon.activeDungeonId != 0)
        {
            _pvpAutoKick = false;
            return;
        }
        long now = Environment.TickCount64;
        if (now < _pvpAutoKickAt) return;
        _pvpAutoKickAt = now + 400;
        byte err = services.Pvp.Ready(services, character.actorConnection, true);
        if (err == 0)
        {
            _pvpAutoKick = false;
            DnfLog.Info("pvp", $"qol pvp auto-start character={character.selectedCharacter.CharacterId} ok=1");
        }
        else if (err != 14 && err != 22)
        {
            _pvpAutoKick = false;
            DnfLog.Info("pvp", $"qol pvp auto-start character={character.selectedCharacter.CharacterId} ok=0 err={err}");
        }
    }
}
