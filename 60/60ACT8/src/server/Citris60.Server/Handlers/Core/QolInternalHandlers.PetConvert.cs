namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s182 宠物转化（内辅「宠物转化」页签入口）：
///   内辅 27002 qol/pet_list 取宠物栏(space=7, slot 0..139)可转化宠物/宠物蛋 → 选中后点「转化选中宠物」→ 确认
///   → 27002 qol/pet_convert → 排队 /gm qol petconv slot=N;key=K → 本文件 QolPetConvertApply：
///   按 PetConvertRules 掷奖（史诗/其他 × 蛋/宠物）→ ConvertPetItem 扣 1 件宠物并发灿烂的宇宙灵魂。
/// 门禁：城镇内、宠物栏(space=7, slot<=139)、[equipment type] `[creature]` 且非宠物胶囊(sub type 2)、未过期、未锁定。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_QolPetConvertDispatch(string arg)
    {
        string msg;
        try { msg = QolPetConvertApply(arg); }
        catch (Exception ex)
        {
            msg = "[宠物转化] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol petconv failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol petconv {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    private static string QolPetRarityLabel(uint rarity) => rarity switch
    {
        0 => "普通",
        1 => "高级",
        2 => "稀有",
        3 => "神器",
        4 => "史诗",
        5 => "勇者",
        _ => "其他",
    };

    private string QolPetConvertApply(string arg)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[宠物转化] 角色未就绪";
        if (character.dungeon.activeDungeonId != 0)
            return "[宠物转化] 副本内不可转化，请先回城";
        if (character.dungeon.dungeonLoadingPending)
            return "[宠物转化] 过图中，请稍后再试";

        int slot = -1;
        uint key = 0;
        foreach (string seg in arg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = seg.IndexOf('=');
            if (eq <= 0) continue;
            string k = seg[..eq].Trim().ToLowerInvariant();
            string v = seg[(eq + 1)..].Trim();
            if (k == "slot") int.TryParse(v, out slot);
            else if (k == "key") uint.TryParse(v, out key);
        }
        if (slot < 0 || slot > 139 || key == 0)
            return "[宠物转化] 参数无效，请刷新列表后重试";

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> rows = services.Characters.ListItems(charId);
        CharacterItem? item = null;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Space == 7 && rows[i].SlotIndex == slot && rows[i].ItemKey == key)
            {
                item = rows[i];
                break;
            }
        }
        if (item is null)
            return "[宠物转化] 该宠物不在宠物栏（可能已转化或位置变动），请点「刷新」";
        if (item.ItemCount != 1)
            return "[宠物转化] 该格物品不可转化";
        if (!services.EquipmentList.TryGetValue(key, out string? eqPath))
            return "[宠物转化] 该物品不是宠物，不可转化";

        string text = services.Pvf.ReadText("equipment/" + eqPath);
        ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(text);
        CreatureEquipmentRule creature = CreatureRules.ReadCreatureEquipment(text);
        if (info.EquipmentType != "`[creature]`" || !creature.Valid)
            return "[宠物转化] 该物品不是宠物，不可转化";
        if (creature.Subtype == 2)
            return "[宠物转化] 宠物胶囊不能直接转化，请先打开成宠物蛋";
        if (item.ExpiresAt != 0)
            return "[宠物转化] 限时宠物不可转化";

        var locks = new List<ItemLockState>();
        services.Characters.ListItemLocks(charId, locks);
        if (QolHasLock(locks, 7, (uint)slot))
            return "[宠物转化] 该宠物已锁定，请先解锁";

        string name = QolRareVoucherRules.ResolveItemName(services.Pvf, eqPath, "宠物#" + key);
        bool egg = PetConvertRules.IsEggName(name);
        bool epic = PetConvertRules.IsEpicRarity(info.Rarity);
        PetConvertRules.PetConvertReward reward = PetConvertRules.Roll(epic, egg, Random.Shared);
        var grants = new List<QuestItemGrant>();
        if (!ItemRewardGrantRules.AppendItemRewardGrants(services, PetConvertRules.BrilliantSoul, reward.Souls, grants))
            return "[宠物转化] 奖励道具定义异常，本次未转化";

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        StoreItemResult status = services.Characters.ConvertPetItem(charId, item, grants, delivered, consumed, out uint balance);
        if (status == StoreItemResult.Full)
            return "[宠物转化] 背包已满，无法发放奖励（本次未转化）";
        if (status != StoreItemResult.Ok)
            return "[宠物转化] 转化失败（宠物可能已变动），请刷新后重试";

        character.selectedCharacter.Gold = balance;
        var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
        affected.AddRange(consumed);
        affected.AddRange(delivered);
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[宠物转化] 背包同步失败";

        // 已孵化宠物（creature_uid≠0）被删：触发器已清 character_creatures，这里把最新宠物列表（可能为空）下发客户端
        if (item.CreatureUid != 0 && !syncCreatureListAfterPetRemoval())
            return "[宠物转化] 宠物列表同步失败";

        string tierText = reward.Tier == 0 ? "80%档" : "20%档";
        DnfLog.Info("qol",
            $"pet convert character={charId} slot={slot} key={key} rarity={info.Rarity} egg={(egg ? 1 : 0)} epic={(epic ? 1 : 0)} souls={reward.Souls} tier={reward.Tier} creatureUid={item.CreatureUid} name={name}");
        return $"[宠物转化] 转化「{name}」（{QolPetRarityLabel(info.Rarity)}品质·{(egg ? "宠物蛋" : "宠物")}·{tierText}）→ 灿烂的宇宙灵魂 ×{reward.Souls}";
    }

    /// <summary>宠物被转化后重下发 CREATURE_ITEM_LIST（没有宠物时发空表 [0]，覆盖同步函数 rows.Count==0 不发的分支）。</summary>
    private bool syncCreatureListAfterPetRemoval()
    {
        var rows = new List<CreatureRecord>();
        if (!services.Characters.ListCreatures(accountId, character.selectedCharacter.CharacterId, rows))
            return false;
        byte[] body = CreaturePackets.BuildCreatureList(rows);
        if (body.Length == 0)
            body = [0];
        var packet = new WireFrame
        {
            Type = 0,
            ProtocolId = (ushort)ServerNotification.CREATURE_ITEM_LIST,
            Body = body,
        };
        var codec = new WireCodec(services.Config.Mode);
        if (!TcpServer.SendAll(client, codec.EncodeServer(packet)))
            return false;
        character.syncedCreatureUids.Clear();
        foreach (CreatureRecord r in rows)
            character.syncedCreatureUids.Add(r.Uid);
        return true;
    }

    /// <summary>2026-12-23 s192 宠物转化·一键批量：/gm qol petbulk mode=rare|high</summary>
    internal DispatchResult Handle_QolPetBulkDispatch(string arg)
    {
        string msg;
        try { msg = QolPetBulkApply(arg); }
        catch (Exception ex)
        {
            msg = "[宠物转化] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol petbulk failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol petbulk {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>
    /// s192：一键转化稀有宠物（rarity≥2，史诗档）/ 一键转化高级宠物（rarity==1，其他档）。
    /// 口径同单件：宠物栏 space=7 slot 0..139、[creature]、非胶囊、未过期、未锁定、数量 1；含宠物蛋与已孵化宠物。
    /// 每批最多 100 件走一次 ConvertPetItems 原子事务，灿烂的宇宙灵魂按件掷点汇总。
    /// </summary>
    private string QolPetBulkApply(string arg)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[宠物转化] 角色未就绪";
        if (character.dungeon.activeDungeonId != 0)
            return "[宠物转化] 副本内不可转化，请先回城";
        if (character.dungeon.dungeonLoadingPending)
            return "[宠物转化] 过图中，请稍后再试";

        string mode = "";
        foreach (string seg in arg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = seg.IndexOf('=');
            if (eq <= 0) continue;
            if (seg[..eq].Trim().ToLowerInvariant() == "mode") mode = seg[(eq + 1)..].Trim().ToLowerInvariant();
        }
        bool wantRare = mode == "rare";
        if (!wantRare && mode != "high")
            return "[宠物转化] 一键参数无效";

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> rows = services.Characters.ListItems(charId);
        var locks = new List<ItemLockState>();
        services.Characters.ListItemLocks(charId, locks);

        var targets = new List<CharacterItem>();
        var targetSouls = new List<uint>();
        ulong soulsTotal = 0;
        int lockedSkip = 0, ruleSkip = 0, capsuleSkip = 0;
        foreach (CharacterItem row in rows)
        {
            if (row.Space != 7 || row.SlotIndex > 139) continue;
            if (row.ItemKey == 0 || row.ItemKey == uint.MaxValue) continue;
            if (!services.EquipmentList.TryGetValue(row.ItemKey, out string? eqPath)) continue;
            string text = services.Pvf.ReadText("equipment/" + eqPath);
            ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(text);
            CreatureEquipmentRule creature = CreatureRules.ReadCreatureEquipment(text);
            if (info.EquipmentType != "`[creature]`" || !creature.Valid) continue;
            if (creature.Subtype == 2) { capsuleSkip++; continue; }
            if (row.ItemCount != 1 || row.ExpiresAt != 0) { ruleSkip++; continue; }
            if (QolHasLock(locks, 7, (uint)row.SlotIndex)) { lockedSkip++; continue; }
            bool epic = PetConvertRules.IsEpicRarity(info.Rarity);
            if (wantRare) { if (!epic) continue; }
            else { if (epic || info.Rarity != 1) continue; }

            string name = QolRareVoucherRules.ResolveItemName(services.Pvf, eqPath, "宠物#" + row.ItemKey);
            bool egg = PetConvertRules.IsEggName(name);
            PetConvertRules.PetConvertReward reward = PetConvertRules.Roll(epic, egg, Random.Shared);
            targets.Add(row);
            targetSouls.Add(reward.Souls);
            soulsTotal += reward.Souls;
        }

        string label = wantRare ? "一键转化稀有宠物" : "一键转化高级宠物";
        if (targets.Count == 0)
            return $"[宠物转化] {label}：没有符合条件的宠物（已跳过锁定 {lockedSkip} 只 / 胶囊 {capsuleSkip} 只 / 限时等不满足条件 {ruleSkip} 只）";
        if (soulsTotal > int.MaxValue)
            return $"[宠物转化] {label}：数量过大，已取消（本次未转化）";

        var affected = new List<CharacterItem>();
        uint balance = character.selectedCharacter.Gold;
        int done = 0;
        bool anyHatched = false;
        for (int off = 0; off < targets.Count; off += 100)
        {
            int n = Math.Min(100, targets.Count - off);
            var batch = new List<CharacterItem>(n);
            uint batchSouls = 0;
            for (int i = 0; i < n; i++)
            {
                batch.Add(targets[off + i]);
                batchSouls += targetSouls[off + i];
                if (targets[off + i].CreatureUid != 0) anyHatched = true;
            }
            var grants = new List<QuestItemGrant>();
            if (!ItemRewardGrantRules.AppendItemRewardGrants(services, PetConvertRules.BrilliantSoul, batchSouls, grants))
                return $"[宠物转化] {label}：奖励道具定义异常，本次未处理";

            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();
            StoreItemResult status = services.Characters.ConvertPetItems(charId, batch, grants, delivered, consumed, out uint newBalance);
            if (status == StoreItemResult.Full)
                return $"[宠物转化] {label}：背包已满，无法发放奖励（已转化 {done} 只，其余未转化）";
            if (status != StoreItemResult.Ok)
                return $"[宠物转化] {label}：转化失败（已转化 {done} 只，宠物可能已变动），请刷新后重试";

            balance = newBalance;
            done += n;
            affected.AddRange(consumed);
            affected.AddRange(delivered);
        }

        character.selectedCharacter.Gold = balance;
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return $"[宠物转化] {label}：背包同步失败";
        if (anyHatched && !syncCreatureListAfterPetRemoval())
            return $"[宠物转化] {label}：宠物列表同步失败";

        DnfLog.Info("qol",
            $"pet bulk character={charId} mode={mode} done={done} skippedLocked={lockedSkip} skippedRule={ruleSkip} capsule={capsuleSkip} souls={soulsTotal} balance={balance}");
        return $"[宠物转化] {label}：已转化 {done} 只 → 灿烂的宇宙灵魂 ×{soulsTotal}";
    }
}