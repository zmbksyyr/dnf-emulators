using System.Globalization;
using System.Text;

namespace Citris60.Server;

/// <summary>
/// 2026-12-21 phase13 「S·拾·关关抽好礼」：赛丽亚 NPC 抽奖玩法（服务端自造入口，经内辅面板「S·拾·关关抽好礼」按钮 → 27002 控制口 qol/draw → /gm qol draw 触发）。
///   消耗 1 张 7517「无限挑战活动抽奖券」抽 1 件 60 级以下装备：
///     60% 稀有(紫) / 25% 神器(粉) / 15% 史诗(橙)
///   奖池口径（与 60ACT8 怪物掉落 / 翻牌可自然得到的装备一致，不做人工指定白名单）：
///     - 主背包装备（CharacterEquipment：Space=0 且 Begin=9），排除称号
///     - [creation rate] > 0（自然排除泰拉石光剑 / 悲鸣首饰 等只能制作、不能掉落的神器）
///     - [rarity] ∈ {2,3,4}，[grade] ≤ 60（1~60 级副本怪物掉落 band 的并集）
/// </summary>
public sealed partial class ServerSession
{
    private const uint SerikaTicketItemId = 7517;

    private sealed class SerikaPoolItem
    {
        public uint Id;
        public string Name = string.Empty;
    }

    private static readonly object s_serikaPoolLock = new();
    private static PvfReader? s_serikaPoolPvf;
    private static List<SerikaPoolItem>[]? s_serikaPool;

    /// <summary>S·拾·关关抽好礼：消耗 1 张 7517 抽 1 件装备（60% 稀有 / 25% 神器 / 15% 史诗）。</summary>
    private string QolSerikaDraw()
    {
        if (!character.selectedCharacterValid || services.Pvf is null)
            return "[管家] S·拾·关关抽好礼：角色未就绪";
        if (character.dungeon.dungeonLoadingPending)
            return "[管家] S·拾·关关抽好礼：过图中，请稍后再试";

        long charId = character.selectedCharacter.CharacterId;
        List<CharacterItem> items = services.Characters.ListItems(charId);
        CharacterItem? ticket = null;
        foreach (CharacterItem it in items)
        {
            if (it.Space == 0 && it.ItemKey == SerikaTicketItemId && it.ItemCount > 0)
            {
                ticket = it;
                break;
            }
        }
        if (ticket is null)
            return "[管家] S·拾·关关抽好礼：背包里没有「无限挑战活动抽奖券」，无法抽取";

        List<SerikaPoolItem>[]? pool = SerikaPool();
        if (pool is null || pool[2].Count == 0 || pool[3].Count == 0 || pool[4].Count == 0)
            return "[管家] S·拾·关关抽好礼：奖池构建失败（请检查服务端 Script.pvf）";

        // 概率：0..59 → 稀有(2) 60%；60..84 → 神器(3) 25%；85..99 → 史诗(4) 15%
        int roll = Random.Shared.Next(100);
        int rarity = roll < 60 ? 2 : roll < 85 ? 3 : 4;
        List<SerikaPoolItem> bucket = pool[rarity];
        SerikaPoolItem pick = bucket[Random.Shared.Next(bucket.Count)];

        if (!ItemRewardGrantRules.MakeItemRewardGrant(services, pick.Id, 1u, out QuestItemGrant grant))
            return $"[管家] S·拾·关关抽好礼：奖励生成失败（{pick.Name} #{pick.Id}）";

        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();
        StoreItemResult status = services.Characters.TradeItems(
            charId, [ticket], [1u], [], 0, 0, [grant], delivered, consumed, out uint balance);
        if (status == StoreItemResult.Full)
            return "[管家] S·拾·关关抽好礼：背包已满，请先腾出 1 格空间（本次未消耗抽奖券）";
        if (status != StoreItemResult.Ok)
            return "[管家] S·拾·关关抽好礼：扣除抽奖券失败（请确认抽奖券在背包中且可交易）";

        var affected = new List<CharacterItem>(consumed.Count + delivered.Count);
        affected.AddRange(consumed);
        affected.AddRange(delivered);
        character.selectedCharacter.Gold = balance;
        if (affected.Count > 0 && !syncTradeInventory(affected, balance))
            return "[管家] S·拾·关关抽好礼：背包同步失败";

        DnfLog.Info("qol", $"S·拾·关关抽好礼 character={charId} roll={roll} rarity={rarity} item={pick.Id} name={pick.Name}");
        return $"[管家] S·拾·关关抽好礼：消耗 1 张「无限挑战活动抽奖券」，抽中 {QolGradeNames[rarity]}「{pick.Name}」！";
    }

    /// <summary>
    /// 构建抽奖奖池（首次抽奖时按当前 Script.pvf 解析并缓存；每个稀有度一个桶，桶内等概率）。
    /// </summary>
    private List<SerikaPoolItem>[]? SerikaPool()
    {
        PvfReader? pvf = services.Pvf;
        if (pvf is null) return null;
        lock (s_serikaPoolLock)
        {
            if (s_serikaPool is not null && ReferenceEquals(s_serikaPoolPvf, pvf))
                return s_serikaPool;

            var buckets = new List<SerikaPoolItem>[5];
            for (int i = 0; i < buckets.Length; i++)
                buckets[i] = new List<SerikaPoolItem>();

            // [name] <3::name_27098> 的 3 = string.lst 里的本地化表编号 → equipment/equipment.chn.str（PVF 内置 GBK 中文词条）
            Dictionary<uint, string> stringList;
            try { stringList = PvfScriptHelpers.ParseItemList(pvf.ReadText("string.lst")); }
            catch { stringList = new Dictionary<uint, string>(); }
            var nameTables = new Dictionary<uint, Dictionary<string, string>>();

            int skippedTitle = 0, skippedNoName = 0;
            foreach (KeyValuePair<uint, DropRules.Item> kv in services.DropRules.Items)
            {
                DropRules.Item meta = kv.Value;
                int rarity = (int)meta.Rarity;
                if (meta.Stackable || !meta.CharacterEquipment) continue;   // 只要主背包可装备（自动排除宠物装备/装扮/宠物）
                if (meta.Weight == 0) continue;                              // [creation rate] > 0：排除只能制作、不能掉落的装备
                if (rarity < 2 || rarity > 4) continue;                      // 稀有 / 神器 / 史诗
                if (meta.Grade == 0 || meta.Grade > 60) continue;            // 1~60 级副本怪物掉落 band 并集 = 物品等级 1..60
                if (!services.EquipmentList.TryGetValue(kv.Key, out string? path)) continue;

                string text = pvf.ReadText("equipment/" + path);
                if (text.Length == 0) continue;
                ItemCommerce commerce = PvfScriptHelpers.ReadItemCommerce(text);
                if (!commerce.Valid) continue;
                if (commerce.EquipmentType == "`[title name]`") { skippedTitle++; continue; }

                string name = ResolveSerikaItemName(pvf, stringList, nameTables, text);
                if (name.Length == 0) { skippedNoName++; continue; }

                buckets[rarity].Add(new SerikaPoolItem { Id = kv.Key, Name = name });
            }

            if (buckets[2].Count > 0 && buckets[3].Count > 0 && buckets[4].Count > 0)
            {
                s_serikaPoolPvf = pvf;
                s_serikaPool = buckets;
            }
            DnfLog.Info("qol", $"S·拾·关关抽好礼 奖池构建：稀有(2)={buckets[2].Count} 神器(3)={buckets[3].Count} 史诗(4)={buckets[4].Count}（跳过称号 {skippedTitle} / 无名 {skippedNoName}）");
            return buckets;
        }
    }

    /// <summary>解析装备脚本 [name] 字段：`字面名` 或 &lt;表号::键&gt; 本地化引用（equipment.chn.str 为 GBK 编码）。</summary>
    private static string ResolveSerikaItemName(
        PvfReader pvf, Dictionary<uint, string> stringList,
        Dictionary<uint, Dictionary<string, string>> tables, string text)
    {
        List<string> tokens = PvfScriptHelpers.ItemScriptTokens(text);
        string token = string.Empty;
        for (int i = 0; i + 1 < tokens.Count; i++)
        {
            if (tokens[i] == "[name]") { token = tokens[i + 1]; break; }
        }
        if (token.Length >= 2 && token[0] == '`' && token[^1] == '`')
            return token[1..^1].Trim();

        if (token.Length > 4 && token[0] == '<' && token[^1] == '>')
        {
            int sep = token.IndexOf("::", StringComparison.Ordinal);
            if (sep <= 1 ||
                !uint.TryParse(token[1..sep], NumberStyles.Integer, CultureInfo.InvariantCulture, out uint tableId))
            {
                return string.Empty;
            }
            string key = token[(sep + 2)..^1];
            if (!tables.TryGetValue(tableId, out Dictionary<string, string>? table))
            {
                table = new Dictionary<string, string>(StringComparer.Ordinal);
                if (stringList.TryGetValue(tableId, out string? relPath))
                {
                    byte[] raw = pvf.Read(relPath);
                    if (raw.Length > 0)
                    {
                        string whole = Encoding.GetEncoding(936).GetString(raw);
                        foreach (string line in whole.Split('\n'))
                        {
                            string s = line.TrimEnd('\r', ' ', '\t');
                            int gt = s.IndexOf('>');
                            if (gt > 0) table[s[..gt]] = s[(gt + 1)..];
                        }
                    }
                }
                tables[tableId] = table;
            }
            if (table.TryGetValue(key, out string? value))
                return value.Trim();
        }
        return string.Empty;
    }
}