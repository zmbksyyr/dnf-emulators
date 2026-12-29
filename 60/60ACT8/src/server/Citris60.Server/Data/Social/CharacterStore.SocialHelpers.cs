using System.Text;
using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 社交、邮件、拍卖与摆摊存储内部辅助方法（客户端文本校验、时装徽章孔位归一化及内部安全入包）。
/// </summary>
public sealed partial class CharacterStore
{
    private static ReadOnlySpan<byte> GetAvatarSocketsSpan(byte[]? sockets, Span<byte> scratch)
    {
        if (sockets is { Length: 30 })
            return sockets;

        scratch[..30].Clear();
        if (sockets is { Length: > 0 })
        {
            int copyLen = Math.Min(30, sockets.Length);
            sockets.AsSpan(0, copyLen).CopyTo(scratch);
        }
        return scratch[..30];
    }

    private static bool AvatarSocketsEqual(byte[]? left, byte[]? right)
    {
        Span<byte> leftBuf = stackalloc byte[30];
        Span<byte> rightBuf = stackalloc byte[30];
        return GetAvatarSocketsSpan(left, leftBuf).SequenceEqual(GetAvatarSocketsSpan(right, rightBuf));
    }

    private static string StripLeadingBom(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        int index = 0;
        while (index < text.Length && text[index] == '\uFEFF')
            index++;

        return index == 0 ? text : text[index..];
    }

    private static bool TryValidateDbClientText(string? dbText, int limit, bool allowEmpty, out string normalized)
    {
        normalized = StripLeadingBom(dbText);
        if (normalized.Length == 0)
            return allowEmpty;
        if (normalized.Contains('\0'))
            return false;
        return ClientText.EncodeClientText(normalized, limit, out _);
    }

    /// <summary>
    /// 校验并规范化上层传入的角色名/客户端文本：
    /// 同时支持标准 C# UTF-16 字符串（验证客户端代码页编码后字节长度 &lt; maxClientBytes）
    /// 与 Latin1 包装的原始多字节线帧序列（兼容直接透传原始字节串的调用方）。
    /// </summary>
    private static bool TryNormalizeClientName(string? input, int maxClientBytes, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrEmpty(input) || input.Contains('\0'))
            return false;

        string candidate = StripLeadingBom(input);
        if (candidate.Length > 0 &&
            ClientText.EncodeClientText(candidate, maxClientBytes, out byte[] wireBytes) &&
            wireBytes.Length > 0 &&
            wireBytes.Length < maxClientBytes)
        {
            normalized = candidate;
            return true;
        }

        if (input.Length < maxClientBytes)
        {
            bool allByteRange = true;
            for (int i = 0; i < input.Length; i++)
            {
                if (input[i] > 0xFF)
                {
                    allByteRange = false;
                    break;
                }
            }

            if (allByteRange)
            {
                byte[] rawBytes = Encoding.Latin1.GetBytes(input);
                if (ClientText.DecodeClientText(rawBytes, out string decoded))
                {
                    string clean = StripLeadingBom(decoded);
                    if (clean.Length > 0 &&
                        ClientText.EncodeClientText(clean, maxClientBytes, out byte[] reencoded) &&
                        reencoded.Length > 0 &&
                        reencoded.Length < maxClientBytes)
                    {
                        normalized = clean;
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsValidUtf8Field(string? value, int maxUtf8Bytes, bool allowEmpty = true)
    {
        if (string.IsNullOrEmpty(value))
            return allowEmpty;
        if (value.Contains('\0'))
            return false;
        return Encoding.UTF8.GetByteCount(value) <= maxUtf8Bytes;
    }

    /// <summary>
    /// 与 character_inventory.cpp StoreItemLocked 1:1 对应的内部入包/加减金币保存点实现，
    /// 供翻牌奖励、邮件附件领取与个人商店撤摊退回在同一锁上下文内使用。
    /// </summary>
    private StoreItemResult StoreSocialItemLocked(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        out uint slotOut,
        uint extraStackBegin,
        uint extraStackEnd,
        uint goldCredit,
        uint goldCost,
        bool updateGold,
        out uint balanceOut,
        uint preferredSlot = uint.MaxValue)
    {
        slotOut = 0;
        balanceOut = 0;
        if (_db is null || item is null)
            return StoreItemResult.DatabaseError;

        if (PvfScriptHelpers.HasShortcutStacks(item.Space, slotBegin, stackable))
        {
            extraStackBegin = 3;
            extraStackEnd = 8;
        }

        bool hasExpiryRule = _itemExpiryRules.TryGetValue(item.ItemKey, out ItemExpiryRule expiryRule);
        bool timedStack = stackable && (hasExpiryRule || item.ExpiresAt != 0);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (timedStack)
        {
            uint durabilityTmp = item.Durability;
            long expiresTmp = item.ExpiresAt;
            if (!ItemExpiryRules.NormalizeStackExpiry(hasExpiryRule ? expiryRule : default, now, ref durabilityTmp, ref expiresTmp))
                return StoreItemResult.Invalid;
            item.Durability = durabilityTmp;
            item.ExpiresAt = expiresTmp;
        }

        uint itemKey = item.ItemKey;
        uint count = item.ItemCount;
        uint durability = item.Durability;
        if (characterId <= 0 ||
            (itemKey == 0 && !updateGold) ||
            slotEnd < slotBegin ||
            slotEnd > ushort.MaxValue ||
            (item.Space != 0 && item.Space != 1 && item.Space != 2 && item.Space != 7) ||
            durability > ushort.MaxValue ||
            item.EnhanceType > byte.MaxValue ||
            item.ExpiresAt < 0 ||
            (item.ExpiresAt != 0 && item.Space != 1 && !timedStack) ||
            (item.ExpiresAt != 0 && item.ExpiresAt <= now) ||
            item.QualitySeed < -1 ||
            item.QualitySeed > int.MaxValue ||
            (stackable && (count == 0 || count > stackLimit || item.QualitySeed != -1)))
        {
            return StoreItemResult.Invalid;
        }

        if (item.Space == 2)
        {
            using var capacity = Prepare("SELECT cargo_capacity FROM characters WHERE character_id=?1;");
            if (!capacity.IsValid)
                return StoreItemResult.DatabaseError;
            capacity.BindInt64(1, characterId);
            if (!capacity.StepRow() || slotEnd >= (uint)capacity.ColInt(0) || extraStackBegin <= extraStackEnd)
                return StoreItemResult.Invalid;
        }

        using var sp = Savepoint("store_item");
        if (!sp.Ok)
            return StoreItemResult.DatabaseError;

        uint balance = 0;
        if (updateGold)
        {
            using var updateGoldStmt = Prepare(
                "UPDATE characters SET gold=gold+?2-?3,updated_at=CURRENT_TIMESTAMP " +
                "WHERE character_id=?1 AND gold>=?3 AND gold+?2-?3 BETWEEN 0 AND 2147483647;");
            using var readGoldStmt = Prepare("SELECT gold FROM characters WHERE character_id=?1;");
            if (!updateGoldStmt.IsValid || !readGoldStmt.IsValid)
                return StoreItemResult.DatabaseError;

            updateGoldStmt.BindInt64(1, characterId);
            updateGoldStmt.BindInt64(2, goldCredit);
            updateGoldStmt.BindInt64(3, goldCost);
            if (!updateGoldStmt.StepDone() || Changes() != 1)
                return StoreItemResult.Invalid;

            readGoldStmt.BindInt64(1, characterId);
            if (!readGoldStmt.StepRow())
                return StoreItemResult.DatabaseError;
            balance = readGoldStmt.ColUInt(0);
            readGoldStmt.Reset();

            if (itemKey == 0)
            {
                if (!sp.Release())
                    return StoreItemResult.DatabaseError;
                balanceOut = balance;
                return StoreItemResult.Ok;
            }
        }

        using var existing = Prepare(
            "SELECT slot_index FROM character_items WHERE character_id=?1 AND item_key=?2 " +
            "AND durability=?3 AND enhance_type=?8 AND enhance_value=?9 AND item_space=?7 AND sealed=?12 AND item_attr=?13 " +
            "AND (slot_index BETWEEN ?4 AND ?5 OR slot_index BETWEEN ?10 AND ?11) " +
            "AND item_count>0 AND item_count<=?6 AND expires_at=?14 AND enchant_card=?15 " +
            "ORDER BY slot_index LIMIT 1;");
        if (!existing.IsValid)
            return StoreItemResult.DatabaseError;

        existing.BindInt64(1, characterId);
        existing.BindInt64(2, itemKey);
        existing.BindInt64(3, durability);
        existing.BindInt64(4, slotBegin);
        existing.BindInt64(5, slotEnd);
        existing.BindInt64(6, stackable ? stackLimit - count : 0u);
        existing.BindInt(7, item.Space);
        existing.BindInt64(8, item.EnhanceType);
        existing.BindInt64(9, item.EnhanceValue);
        existing.BindInt64(10, extraStackBegin);
        existing.BindInt64(11, extraStackEnd);
        existing.BindInt(12, item.Sealed ? 1 : 0);
        existing.BindInt(13, item.ItemAttr);
        existing.BindInt64(14, item.ExpiresAt);
        existing.BindInt64(15, item.EnchantCard);

        int existingStatus = existing.Step();
        if (existingStatus == raw.SQLITE_ROW)
        {
            uint existingSlot = existing.ColUInt(0);
            existing.Reset();

            using var merge = Prepare(
                "UPDATE character_items SET item_count=item_count+?3 " +
                "WHERE character_id=?1 AND slot_index=?2 AND item_count<=?4 AND item_space=?5;");
            if (!merge.IsValid)
                return StoreItemResult.DatabaseError;

            merge.BindInt64(1, characterId);
            merge.BindInt64(2, existingSlot);
            merge.BindInt64(3, count);
            merge.BindInt64(4, stackLimit - count);
            merge.BindInt(5, item.Space);
            if (!merge.StepDone() || Changes() != 1 || !sp.Release())
                return StoreItemResult.DatabaseError;

            if (updateGold)
                balanceOut = balance;
            slotOut = existingSlot;
            return StoreItemResult.Ok;
        }
        if (existingStatus != raw.SQLITE_DONE)
            return StoreItemResult.DatabaseError;

        using var occupied = Prepare(
            "SELECT 1 FROM character_items WHERE character_id=?1 AND slot_index=?2 AND item_space=?3;");
        if (!occupied.IsValid)
            return StoreItemResult.DatabaseError;

        var candidates = new List<uint>((int)(slotEnd - slotBegin + 8));
        if (preferredSlot >= slotBegin && preferredSlot <= slotEnd)
            candidates.Add(preferredSlot);
        if (stackable && item.Space == 0 && slotBegin == 41 && slotEnd == 72 && extraStackBegin == 3 && extraStackEnd == 8)
        {
            for (uint candidate = 3; candidate <= 8; candidate++)
                candidates.Add(candidate);
        }
        for (uint candidate = slotBegin; candidate <= slotEnd; candidate++)
            candidates.Add(candidate);

        uint chosenSlot = uint.MaxValue;
        foreach (uint candidate in candidates)
        {
            occupied.Reset();
            occupied.BindInt64(1, characterId);
            occupied.BindInt(2, (int)candidate);
            occupied.BindInt(3, item.Space);
            int occStatus = occupied.Step();
            if (occStatus == raw.SQLITE_DONE)
            {
                chosenSlot = candidate;
                break;
            }
            if (occStatus != raw.SQLITE_ROW)
                return StoreItemResult.DatabaseError;
        }

        if (chosenSlot == uint.MaxValue)
            return StoreItemResult.Full;

        using var insert = Prepare(
            "INSERT INTO character_items(character_id,slot_index,item_key,item_count,durability,item_space,enhance_type,enhance_value,sealed,item_attr,expires_at,enchant_card,quality_seed,avatar_sockets) " +
            "VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13,?14);");
        if (!insert.IsValid)
            return StoreItemResult.DatabaseError;

        Span<byte> socketScratch = stackalloc byte[30];
        insert.BindInt64(1, characterId);
        insert.BindInt(2, (int)chosenSlot);
        insert.BindInt64(3, itemKey);
        insert.BindInt64(4, count);
        insert.BindInt(5, (int)durability);
        insert.BindInt(6, item.Space);
        insert.BindInt64(7, item.EnhanceType);
        insert.BindInt64(8, item.EnhanceValue);
        insert.BindInt(9, item.Sealed ? 1 : 0);
        insert.BindInt(10, item.ItemAttr);
        insert.BindInt64(11, item.ExpiresAt);
        insert.BindInt64(12, item.EnchantCard);
        insert.BindInt64(13, item.QualitySeed);
        insert.BindBlob(14, GetAvatarSocketsSpan(item.AvatarSockets, socketScratch));

        if (!insert.StepDone() || !sp.Release())
            return StoreItemResult.DatabaseError;

        if (updateGold)
            balanceOut = balance;
        slotOut = chosenSlot;
        return StoreItemResult.Ok;
    }

    /// <summary>
    /// 已持锁状态下原子拆分并补满未满旧格后存入社交相关容器（支持首分段金币联动结算）。
    /// </summary>
    private StoreItemResult StoreSocialItemSplitLocked(
        long characterId,
        CharacterItem item,
        uint slotBegin,
        uint slotEnd,
        bool stackable,
        uint stackLimit,
        List<CharacterItem> storedOut,
        uint extraStackBegin,
        uint extraStackEnd,
        uint goldCredit,
        uint goldCost,
        bool updateGold,
        out uint balanceOut,
        uint preferredSlot = uint.MaxValue)
    {
        balanceOut = 0;
        if (_db is null)
            return StoreItemResult.DatabaseError;
        if (item is null || storedOut is null || characterId <= 0)
            return StoreItemResult.Invalid;

        if (!stackable || item.ItemKey == 0)
        {
            CharacterItem single = item.Clone();
            StoreItemResult singleResult = StoreSocialItemLocked(
                characterId,
                single,
                slotBegin,
                slotEnd,
                stackable: false,
                stackLimit,
                out uint singleSlot,
                extraStackBegin,
                extraStackEnd,
                goldCredit,
                goldCost,
                updateGold,
                out balanceOut,
                preferredSlot);
            if (singleResult == StoreItemResult.Ok && single.ItemKey != 0)
            {
                single.SlotIndex = singleSlot;
                storedOut.Add(single);
            }
            return singleResult;
        }

        if (item.ItemCount == 0 || stackLimit == 0 || stackLimit > int.MaxValue)
            return StoreItemResult.Invalid;

        using var sp = Savepoint("store_social_split");
        if (!sp.Ok)
            return StoreItemResult.DatabaseError;

        CharacterItem source = item.Clone();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool hasExpiryRule = _itemExpiryRules.TryGetValue(source.ItemKey, out ItemExpiryRule expiryRule);
        if (hasExpiryRule || source.ExpiresAt != 0)
        {
            uint normDur = source.Durability;
            long normExp = source.ExpiresAt;
            if (!ItemExpiryRules.NormalizeStackExpiry(hasExpiryRule ? expiryRule : default, now, ref normDur, ref normExp))
                return StoreItemResult.Invalid;
            source.Durability = normDur;
            source.ExpiresAt = normExp;
        }

        bool shortcutStacks = PvfScriptHelpers.HasShortcutStacks(source.Space, slotBegin, stackable: true);
        uint effExtraBegin = shortcutStacks ? 3u : extraStackBegin;
        uint effExtraEnd = shortcutStacks ? 8u : extraStackEnd;

        var added = new List<CharacterItem>();
        uint remaining = source.ItemCount;
        uint pendingBalance = 0;
        bool needGoldUpdate = updateGold;

        while (remaining != 0)
        {
            if (added.Count >= 254)
                return StoreItemResult.Full;

            uint chunkCount = Math.Min(remaining, stackLimit);
            using (var partial = Prepare(
                "SELECT (?4 - item_count) FROM character_items WHERE character_id=?1 " +
                "AND item_key=?2 AND item_space=?3 AND (slot_index BETWEEN ?5 AND ?6 OR slot_index BETWEEN ?12 AND ?13) " +
                "AND item_count>0 AND item_count<?4 AND durability=?7 AND enhance_type=?8 AND enhance_value=?9 " +
                "AND sealed=?10 AND item_attr=?11 AND expires_at=?14 AND enchant_card=?15 " +
                "ORDER BY slot_index LIMIT 1;"))
            {
                if (!partial.IsValid)
                    return StoreItemResult.DatabaseError;

                partial.BindInt64(1, characterId);
                partial.BindInt64(2, source.ItemKey);
                partial.BindInt(3, source.Space);
                partial.BindInt64(4, stackLimit);
                partial.BindInt64(5, slotBegin);
                partial.BindInt64(6, slotEnd);
                partial.BindInt64(7, source.Durability);
                partial.BindInt64(8, source.EnhanceType);
                partial.BindInt64(9, source.EnhanceValue);
                partial.BindInt(10, source.Sealed ? 1 : 0);
                partial.BindInt(11, source.ItemAttr);
                partial.BindInt64(12, effExtraBegin);
                partial.BindInt64(13, effExtraEnd);
                partial.BindInt64(14, source.ExpiresAt);
                partial.BindInt64(15, source.EnchantCard);

                int partialStatus = partial.Step();
                if (partialStatus == raw.SQLITE_ROW)
                    chunkCount = Math.Min(chunkCount, partial.ColUInt(0));
                else if (partialStatus != raw.SQLITE_DONE)
                    return StoreItemResult.DatabaseError;
            }

            CharacterItem chunk = source.Clone();
            chunk.ItemCount = chunkCount;
            StoreItemResult chunkResult = StoreSocialItemLocked(
                characterId,
                chunk,
                slotBegin,
                slotEnd,
                stackable: true,
                stackLimit,
                out uint storedSlot,
                extraStackBegin,
                extraStackEnd,
                needGoldUpdate ? goldCredit : 0u,
                needGoldUpdate ? goldCost : 0u,
                needGoldUpdate,
                out uint chunkBalance,
                preferredSlot);
            if (chunkResult != StoreItemResult.Ok)
                return chunkResult;

            if (needGoldUpdate)
            {
                pendingBalance = chunkBalance;
                needGoldUpdate = false;
            }

            chunk.SlotIndex = storedSlot;
            added.Add(chunk);
            remaining -= chunkCount;
        }

        if (!sp.Release())
            return StoreItemResult.DatabaseError;

        if (updateGold)
            balanceOut = pendingBalance;
        storedOut.AddRange(added);
        return StoreItemResult.Ok;
    }
}
