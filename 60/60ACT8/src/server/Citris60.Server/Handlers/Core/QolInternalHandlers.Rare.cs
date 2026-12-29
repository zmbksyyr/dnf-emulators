namespace Citris60.Server;

/// <summary>
/// 2026-12-22 s162 稀有装扮兑换券（2681594）「自选兑换」服务端实现：
///   右键兑换券（CMD47 USE_STACKABLE）→ InventoryHandlers 只把该角色置为 pending（不扣券）→ 内辅 act8qol 轮询 rare_peek 后自动弹出
///   「稀有装扮 · 自选兑换」窗（rare_status 取目录：套装/部位/属性）→ 点确认 rare_apply → 排队 /gm qol rare idx=N;opt=M
///   → 本文件 QolRareApply：校验目录 → 扣 1 张券 → 发放所选稀有装扮（Durability=属性序号，ExpiresAt=0 无期限，Space=1 装扮栏）。
/// </summary>
public sealed partial class ServerSession
{
    internal DispatchResult Handle_QolRareDispatch(string arg)
    {
        string msg;
        try { msg = QolRareApply(arg); }
        catch (Exception ex)
        {
            msg = "[稀有装扮兑换] 执行异常: " + ex.GetBaseException().Message;
            DnfLog.Err("qol", $"qol rare failed: {ex}");
        }
        DnfLog.Info("qol", $"/gm qol rare {arg} => {msg}");
        return sendChat(0, msg) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }

    private string QolRareApply(string arg)
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[稀有装扮兑换] 角色未就绪";
        if (character.dungeon.dungeonLoadingPending)
            return "[稀有装扮兑换] 过图中，请稍后再试";

        long charId = character.selectedCharacter.CharacterId;
        int idx = -1, opt = 0;
        foreach (string seg in arg.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = seg.IndexOf('=');
            if (eq <= 0) continue;
            string k = seg[..eq].Trim().ToLowerInvariant();
            if (!int.TryParse(seg[(eq + 1)..].Trim(), out int v)) continue;
            if (k == "idx") idx = v;
            else if (k == "opt") opt = v;
        }

        int job = character.selectedCharacter.Job;
        QolRareVoucherRules.Catalog? cat = QolRareVoucherRules.Get(services.Pvf, job);
        if (cat is null || cat.Entries.Count == 0)
            return "[稀有装扮兑换] 当前职业在 ACT8 数据里没有可兑换的稀有装扮目录";

        if (idx < 0 || idx >= cat.Entries.Count)
            return "[稀有装扮兑换] 装扮编号无效，请重新右键兑换券打开自选窗口";
        QolRareVoucherRules.Entry entry = cat.Entries[idx];
        if (entry.Options.Count == 0)
            opt = 0;
        else if (opt < 0 || opt >= entry.Options.Count)
            return "[稀有装扮兑换] 属性编号无效，请重新选择属性";

        CharacterItem? voucher = null;
        List<CharacterItem> items = services.Characters.ListItems(charId);
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem it = items[i];
            if (it.Space == 0 && it.ItemKey == QolRareVoucherRules.VoucherId && it.ItemCount > 0)
            {
                voucher = it;
                break;
            }
        }
        if (voucher is null)
        {
            services.Qol.SetRarePending(charId, false);
            return "[稀有装扮兑换] 背包里没有「稀有装扮兑换券」，无法兑换";
        }

        ItemDefinition avatarDef = services.ResolveItemDefinition(entry.ItemId);
        if (!avatarDef.Valid)
            return $"[稀有装扮兑换] 装扮定义异常（{entry.Name} #{entry.ItemId}）";
        var grant = new QuestItemGrant
        {
            Item = new CharacterItem
            {
                ItemKey = entry.ItemId,
                Space = 1,
                ItemCount = 1,
                Durability = (byte)opt,
                ExpiresAt = 0,
            },
            Begin = avatarDef.Begin,
            End = avatarDef.End,
            StackLimit = 1,
        };
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        StoreItemResult status = services.Characters.TradeItems(
            charId, [voucher], [1u], [], 0, 0, [grant], delivered, consumed, out uint balance);
        if (status == StoreItemResult.Full)
            return "[稀有装扮兑换] 装扮栏已满，请先腾出 1 格空间（本次未消耗兑换券）";
        if (status != StoreItemResult.Ok)
        {
            DnfLog.Warn("qol", $"稀有装扮兑换 TradeItems 失败 character={charId} item={entry.ItemId} result={(int)status} begin={avatarDef.Begin} end={avatarDef.End}");
            return "[稀有装扮兑换] 扣除兑换券失败，请确认兑换券在背包中";
        }

        services.Qol.SetRarePending(charId, false);
        character.selectedCharacter.Gold = balance;
        var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
        affected.AddRange(consumed);
        affected.AddRange(delivered);
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[稀有装扮兑换] 背包同步失败";

        string optText = entry.Options.Count > 0 ? entry.Options[Math.Clamp(opt, 0, entry.Options.Count - 1)] : "无";
        DnfLog.Info("qol", $"稀有装扮兑换 character={charId} job={job} idx={idx} item={entry.ItemId} name={entry.Name} set={entry.SetName} opt={opt}:{optText}");
        return $"[稀有装扮兑换] 消耗 1 张稀有装扮兑换券 → 获得「{entry.Name}」（{entry.SetName}），属性：{optText}（无期限）";
    }
}