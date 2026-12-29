namespace Citris60.Server;

/// <summary>
/// 2026-12-23 s205 宇宙之眼的源助力自选礼盒（7750）「自选一件奖池物品」服务端实现：
///   右键礼盒（CMD47 USE_STACKABLE）→ InventoryHandlers 只把该角色置为 cosmoPending（不扣盒）
///   → 内辅 act8qol 轮询 cosmo_peek 后自动弹出「宇宙之眼的源助力自选礼盒」窗（cosmo_status 取 288 件奖池）
///   → 玩家点选 1 件 + 确认 cosmo_apply → 排队 /gm qol cosmo idx=N
///   → 本文件 QolCosmoApply：校验 idx / 待选标记 → 扣 1 个礼盒 → 发放所选装备或称号到主背包（Space=0）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_QolCosmoDispatch(string arg)
    {
        string msg;
        try { msg = QolCosmoApply(arg); }
        catch (Exception ex)
        {
            msg = "[源助力自选礼盒] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol cosmo failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol cosmo {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    private string QolCosmoApply(string arg)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[源助力自选礼盒] 角色未就绪";
        if (character.dungeon.dungeonLoadingPending)
            return "[源助力自选礼盒] 过图中，请稍后再试";

        long charId = character.selectedCharacter.CharacterId;
        int idx = -1;
        foreach (string seg in arg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = seg.IndexOf('=');
            if (eq <= 0) continue;
            string k = seg[..eq].Trim().ToLowerInvariant();
            if (!int.TryParse(seg[(eq + 1)..].Trim(), out int v)) continue;
            if (k == "idx") idx = v;
        }

        if (!services.Qol.IsCosmoPending(charId))
            return "[源助力自选礼盒] 当前没有待开启的礼盒，请右键礼盒重新打开自选窗口";
        if (idx < 0 || idx >= QolCosmoBoxRules.Pool.Length)
        {
            services.Qol.SetCosmoPending(charId, false);
            return "[源助力自选礼盒] 物品编号无效，请重新右键礼盒打开自选窗口";
        }
        QolCosmoBoxRules.Entry entry = QolCosmoBoxRules.Pool[idx];

        CharacterItem? box = null;
        List<CharacterItem> items = services.Characters.ListItems(charId);
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem it = items[i];
            if (it.Space == 0 && it.ItemKey == QolCosmoBoxRules.BoxId && it.ItemCount > 0)
            {
                box = it;
                break;
            }
        }
        if (box is null)
        {
            services.Qol.SetCosmoPending(charId, false);
            return "[源助力自选礼盒] 背包里没有「宇宙之眼的源助力自选礼盒」，无法开启";
        }

        if (!ItemRewardGrantRules.MakeItemRewardGrant(services, entry.Id, 1u, out QuestItemGrant grant))
        {
            DnfLog.Warn("qol", $"源助力自选礼盒 物品定义异常 character={charId} idx={idx} item={entry.Id} name={entry.Name}");
            return $"[源助力自选礼盒] 物品定义异常（{entry.Name} #{entry.Id}），请联系管理员";
        }

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        StoreItemResult status = services.Characters.TradeItems(
            charId, [box], [1u], [], 0, 0, [grant], delivered, consumed, out uint balance);
        if (status == StoreItemResult.Full)
            return "[源助力自选礼盒] 背包已满，请先腾出 1 格空间（本次未消耗礼盒）";
        if (status != StoreItemResult.Ok)
        {
            DnfLog.Warn("qol", $"源助力自选礼盒 TradeItems 失败 character={charId} idx={idx} item={entry.Id} result={(int)status}");
            return "[源助力自选礼盒] 扣除礼盒失败，请确认礼盒在背包中";
        }

        services.Qol.SetCosmoPending(charId, false);
        character.selectedCharacter.Gold = balance;
        var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
        affected.AddRange(consumed);
        affected.AddRange(delivered);
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[源助力自选礼盒] 背包同步失败";

        string rarName = entry.Rarity >= 0 && entry.Rarity < QolGradeNames.Length ? QolGradeNames[entry.Rarity] : entry.Rarity.ToString();
        DnfLog.Info("qol", $"源助力自选礼盒 character={charId} idx={idx} item={entry.Id} name={entry.Name} rarity={entry.Rarity} level={entry.Level} kind={entry.Kind}");
        return $"[源助力自选礼盒] 消耗 1 个「宇宙之眼的源助力自选礼盒」→ 获得{rarName}「{entry.Name}」（已放入背包）";
    }
}