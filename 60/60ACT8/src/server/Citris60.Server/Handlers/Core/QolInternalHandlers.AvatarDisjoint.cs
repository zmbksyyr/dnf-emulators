namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s181 时装分解（内辅「时装分解」页签入口）：
///   内辅 27002 qol/avatar_list 取可分解装扮（未过期/未锁定/可分解）→ 选中后点「分解选中装扮」→ 确认
///   → 27002 qol/avatar_disjoint → 排队 /gm qol avdisj slot=N;key=K → 本文件 QolAvatarDisjointApply：
///   按 AvatarDisjointRules 掷奖（稀有/非稀有 80/15/5 三档）→ TradeItems 扣 1 件装扮 + 发宇宙之眼/灿烂的宇宙灵魂。
///   门禁与 CMD 215 Handle_DISJOINT_AVATAR 完全一致：城镇内、装扮栏(space=1)、未过期、Grade 1..3、Slot<=8、不可分解标记为假。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_QolAvatarDisjointDispatch(string arg)
    {
        string msg;
        try { msg = QolAvatarDisjointApply(arg); }
        catch (Exception ex)
        {
            msg = "[时装分解] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol avdisj failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol avdisj {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    private string QolAvatarDisjointApply(string arg)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[时装分解] 角色未就绪";
        if (character.dungeon.activeDungeonId != 0)
            return "[时装分解] 副本内不可分解，请先回城";
        if (character.dungeon.dungeonLoadingPending)
            return "[时装分解] 过图中，请稍后再试";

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
        if (slot < 0 || slot > 255 || key == 0)
            return "[时装分解] 参数无效，请刷新列表后重试";

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> rows = services.Characters.ListItems(charId);
        CharacterItem? item = null;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Space == 1 && rows[i].SlotIndex == slot && rows[i].ItemKey == key)
            {
                item = rows[i];
                break;
            }
        }
        if (item is null)
            return "[时装分解] 该装扮不在装扮栏（可能已分解或位置变动），请点「刷新」";
        if (item.ItemCount <= 0)
            return "[时装分解] 该格没有可分解的装扮";
        if (!services.EquipmentList.TryGetValue(key, out string? eqPath))
            return "[时装分解] 该装扮不可分解";

        string text = services.Pvf.ReadText("equipment/" + eqPath);
        ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(text);
        EquipmentRule rule = EquipmentRules.ReadEquipmentRule(text);
        if (info.ImpossibleDisjoint)
            return "[时装分解] 该装扮不可分解";
        bool rare = AvatarDisjointRules.IsRareAvatar(info);
        if (item.ExpiresAt != 0 && !rare)   // s192c：限时稀有装扮允许分解（其他限时装扮仍不可分解）
            return "[时装分解] 限时装扮不可分解";
        if (info.Grade < 1 || info.Grade > 3)
            return "[时装分解] 该装扮不可分解";
        if (!rule.Valid || rule.Slot > 8)
            return "[时装分解] 该装扮不可分解";

        var locks = new List<ItemLockState>();
        services.Characters.ListItemLocks(charId, locks);
        if (QolHasLock(locks, 1, (uint)slot))
            return "[时装分解] 该装扮已锁定，请先解锁";

        AvatarDisjointRules.AvatarDisjointReward reward = AvatarDisjointRules.Roll(rare, Random.Shared);
        var grants = new List<QuestItemGrant>();
        if (!ItemRewardGrantRules.AppendItemRewardGrants(services, AvatarDisjointRules.UniverseEye, reward.Eyes, grants) ||
            !ItemRewardGrantRules.AppendItemRewardGrants(services, AvatarDisjointRules.BrilliantSoul, reward.Souls, grants))
            return "[时装分解] 奖励道具定义异常，本次未分解";

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        var owner = new AccountTrade { AccountId = accountId };
        StoreItemResult status = services.Characters.TradeItems(
            charId,
            [item],
            [1u],
            [],
            0,
            0,
            grants,
            delivered,
            consumed,
            out uint balance,
            owner);
        if (status == StoreItemResult.Full)
            return "[时装分解] 背包已满，无法发放奖励（本次未分解）";
        if (status != StoreItemResult.Ok)
            return "[时装分解] 分解失败（装扮可能已变动），请刷新后重试";

        character.selectedCharacter.Gold = balance;
        var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
        affected.AddRange(consumed);
        affected.AddRange(delivered);
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[时装分解] 背包同步失败";

        string name = QolRareVoucherRules.ResolveItemName(services.Pvf, eqPath, "装扮#" + key);
        string tierText = reward.Tier switch { 0 => "80%档", 1 => "15%档", _ => "5%档" };
        DnfLog.Info("qol",
            $"avatar disjoint character={charId} slot={slot} key={key} rare={(rare ? 1 : 0)} eyes={reward.Eyes} souls={reward.Souls} tier={reward.Tier} name={name}");
        return $"[时装分解] 分解「{name}」（{(rare ? "稀有装扮" : "装扮")}·{tierText}）→ 宇宙之眼 ×{reward.Eyes}、灿烂的宇宙灵魂 ×{reward.Souls}";
    }

    /// <summary>2026-12-23 s192 时装分解·一键批量：/gm qol avbulk mode=disj_rare|disj_high|disj_normal</summary>
    internal DispatchResult Handle_QolAvatarBulkDispatch(string arg)
    {
        string msg;
        try { msg = QolAvatarBulkApply(arg); }
        catch (Exception ex)
        {
            msg = "[时装分解] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol avbulk failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol avbulk {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    /// <summary>
    /// s192（用户纠正「分解才对」）：一键分解稀有装扮（稀有，按稀有档 20~50 眼 + 3~4 魂）/ 高级装扮（[grade] 2 非稀有）/
    /// 普通装扮（[grade] 1 非稀有，按其他档 10~30 眼 + 1~3 魂）。门禁与单件 QolAvatarDisjointApply 完全一致：
    /// 装扮栏 space=1、数量 1、未锁定、未过期、!ImpossibleDisjoint、Grade 1..3、rule.Valid、Slot<=8。
    /// 每批最多 100 件走一次 TradeItems 原子事务，每件独立掷点后按批汇总宇宙之眼/灿烂的宇宙灵魂。
    /// </summary>
    private string QolAvatarBulkApply(string arg)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[时装分解] 角色未就绪";
        if (character.dungeon.activeDungeonId != 0)
            return "[时装分解] 副本内不可分解，请先回城";
        if (character.dungeon.dungeonLoadingPending)
            return "[时装分解] 过图中，请稍后再试";

        string mode = "";
        foreach (string seg in arg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = seg.IndexOf('=');
            if (eq <= 0) continue;
            if (seg[..eq].Trim().ToLowerInvariant() == "mode") mode = seg[(eq + 1)..].Trim().ToLowerInvariant();
        }
        if (mode != "disj_rare" && mode != "disj_high" && mode != "disj_normal")
            return "[时装分解] 一键参数无效";

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> rows = services.Characters.ListItems(charId);
        var locks = new List<ItemLockState>();
        services.Characters.ListItemLocks(charId, locks);

        var targets = new List<CharacterItem>();
        var targetEyes = new List<uint>();
        var targetSouls = new List<uint>();
        ulong eyesTotal = 0, soulsTotal = 0;
        int lockedSkip = 0, ruleSkip = 0;
        foreach (CharacterItem row in rows)
        {
            if (row.Space != 1) continue;
            if (row.ItemCount != 1 || row.ItemKey == 0 || row.ItemKey == uint.MaxValue) continue;
            if (!services.EquipmentList.TryGetValue(row.ItemKey, out string? eqPath)) continue;
            string text = services.Pvf.ReadText("equipment/" + eqPath);
            ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(text);
            bool rare = AvatarDisjointRules.IsRareAvatar(info);
            if (mode == "disj_rare") { if (!rare) continue; }
            else if (rare) continue;
            if (mode == "disj_high" && info.Grade != 2) continue;
            if (mode == "disj_normal" && info.Grade != 1) continue;
            if (QolHasLock(locks, 1, (uint)row.SlotIndex)) { lockedSkip++; continue; }
            EquipmentRule rule = EquipmentRules.ReadEquipmentRule(text);
            if (info.ImpossibleDisjoint || (row.ExpiresAt != 0 && !(rare && mode == "disj_rare")) || info.Grade < 1 || info.Grade > 3 || !rule.Valid || rule.Slot > 8) { ruleSkip++; continue; }
            AvatarDisjointRules.AvatarDisjointReward reward = AvatarDisjointRules.Roll(rare, Random.Shared);
            targets.Add(row);
            targetEyes.Add(reward.Eyes);
            targetSouls.Add(reward.Souls);
            eyesTotal += reward.Eyes;
            soulsTotal += reward.Souls;
        }

        string label = mode == "disj_rare" ? "一键分解稀有装扮" : (mode == "disj_high" ? "一键分解高级装扮" : "一键分解普通装扮");
        if (targets.Count == 0)
            return $"[时装分解] {label}：没有符合条件的装扮（已跳过锁定 {lockedSkip} 件 / 不满足条件 {ruleSkip} 件）";
        if (eyesTotal > int.MaxValue || soulsTotal > int.MaxValue)
            return $"[时装分解] {label}：数量过大，已取消（本次未分解）";

        var affected = new List<CharacterItem>();
        uint balance = character.selectedCharacter.Gold;
        int done = 0;
        for (int off = 0; off < targets.Count; off += 100)
        {
            int n = Math.Min(100, targets.Count - off);
            var batch = new List<CharacterItem>(n);
            var amounts = new List<uint>(n);
            uint batchEyes = 0, batchSouls = 0;
            for (int i = 0; i < n; i++)
            {
                batch.Add(targets[off + i]);
                amounts.Add(1u);
                batchEyes += targetEyes[off + i];
                batchSouls += targetSouls[off + i];
            }

            var grants = new List<QuestItemGrant>();
            if (!ItemRewardGrantRules.AppendItemRewardGrants(services, AvatarDisjointRules.UniverseEye, batchEyes, grants) ||
                !ItemRewardGrantRules.AppendItemRewardGrants(services, AvatarDisjointRules.BrilliantSoul, batchSouls, grants))
                return $"[时装分解] {label}：奖励道具定义异常，本次未分解";

            var delivered = new List<CharacterItem>();
            var consumed = new List<CharacterItem>();
            var owner = new AccountTrade { AccountId = accountId };
            StoreItemResult status = services.Characters.TradeItems(
                charId, batch, amounts, [], 0, 0, grants, delivered, consumed, out uint newBalance, owner);
            if (status == StoreItemResult.Full)
                return $"[时装分解] {label}：背包已满，无法发放奖励（已分解 {done} 件，其余未分解）";
            if (status != StoreItemResult.Ok)
                return $"[时装分解] {label}：分解失败（已分解 {done} 件，装扮可能已变动），请刷新后重试";

            balance = newBalance;
            done += n;
            affected.AddRange(consumed);
            affected.AddRange(delivered);
        }

        character.selectedCharacter.Gold = balance;
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return $"[时装分解] {label}：背包同步失败";

        DnfLog.Info("qol",
            $"avatar bulk character={charId} mode={mode} done={done} skippedLocked={lockedSkip} skippedRule={ruleSkip} eyes={eyesTotal} souls={soulsTotal} balance={balance}");
        return $"[时装分解] {label}：已分解 {done} 件 → 宇宙之眼 ×{eyesTotal}、灿烂的宇宙灵魂 ×{soulsTotal}";
    }
}
