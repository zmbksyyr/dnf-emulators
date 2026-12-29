using System.Text;

namespace Citris60.Server;

/// <summary>
/// 背包、仓库、时装与穿戴同步协议包构建器（对应 proto/inventory.h）。
/// </summary>
public static class InventoryPackets
{
    public static uint AvatarRemainingSeconds(CharacterItem item, long now)
    {
        if (item.ExpiresAt == 0)
            return 0;
        long diff = Math.Clamp(item.ExpiresAt - now, 1L, int.MaxValue);
        return (uint)diff;
    }

    public static List<CharacterItem> CharacterCurrencyItems(CharacterRecord character)
    {
        ReadOnlySpan<uint> balances = [character.Gold, character.RevivalCoins, character.WinPoints];
        var rows = new List<CharacterItem>(3);
        for (uint slot = 0; slot < 3; slot++)
        {
            rows.Add(new CharacterItem
            {
                SlotIndex = slot,
                ItemKey = slot,
                ItemCount = balances[(int)slot],
            });
        }
        return rows;
    }

    public static byte[] BuildInventorySync(
        byte space,
        IReadOnlyList<CharacterItem> items,
        ushort cargoCapacity = 0,
        bool includeCargoCapacity = true)
    {
        if (space == 2 &&
            includeCargoCapacity &&
            (cargoCapacity < 8 || cargoCapacity > 120 || ((cargoCapacity - 8) % 16) != 0))
        {
            return [];
        }

        var output = new ByteBuffer(8 + items.Count * 56);
        output.U8(space);
        if (space == 2 && includeCargoCapacity)
            output.U16(cargoCapacity);

        output.U16((ushort)items.Count);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem item = items[i];
            output.U16((ushort)item.SlotIndex);
            output.U32(item.ItemKey);
            output.U32(space == 1 ? AvatarRemainingSeconds(item, now) : CharacterItem.ItemAdditionalInfo(item));
            output.U8(item.ItemAttr);
            output.U16((ushort)item.Durability);
            output.U8(item.Sealed ? (byte)1 : (byte)0);
            output.U32(item.EnchantCard);
            output.U8((byte)item.EnhanceType);
            output.U16((ushort)item.EnhanceValue);

            if (space == 1)
            {
                output.U32(30);
                WriteAvatarSockets(output, item.AvatarSockets);
            }
        }

        return output.Raw();
    }

    public static byte[] BuildCharacterInventorySync(
        byte space,
        CharacterRecord character,
        IEnumerable<CharacterItem> inventory)
    {
        List<CharacterItem> rows = space == 0 ? CharacterCurrencyItems(character) : [];
        foreach (CharacterItem item in inventory)
        {
            if (item.Space == space)
                rows.Add(item);
        }
        return BuildInventorySync(space, rows);
    }

    internal static void WriteAvatarSockets(ByteBuffer output, byte[]? sockets)
    {
        if (sockets is { Length: >= 30 })
        {
            output.Append(sockets, 0, 30);
            return;
        }
        int copyLen = sockets?.Length ?? 0;
        if (copyLen > 0)
            output.Append(sockets!, 0, copyLen);
        output.AppendZeros(30 - copyLen);
    }
}

/// <summary>
/// 拍卖行搜索校验与列表行编码协议（对应 proto/auction.h 与 proto/auction_rows.h）。
/// </summary>
public static class AuctionPackets
{
    public static ushort AuctionSearchCategory(ClientCommand command, ReadOnlySpan<byte> body)
    {
        bool keyed = command == ClientCommand.AUCTION_SEARCH_BY_ITEM_KEY;
        int offset = keyed ? 7 : 4;
        if (body.Length < offset + 2)
            return ushort.MaxValue;

        ushort category = BinaryHelpers.RdU16(body.Slice(offset, 2));
        return keyed && category == 0 ? ushort.MaxValue : category;
    }

    public static bool ValidAuctionRequest(ClientCommand command, ReadOnlySpan<byte> body)
    {
        int length = 0;
        switch (command)
        {
            case ClientCommand.AUCTION_ASK_AVERAGE_PRICE:
                length = 5;
                break;
            case ClientCommand.AUCTION_REGIST_ITEM:
                length = 18;
                break;
            case ClientCommand.AUCTION_REGIST_CANCEL:
                length = 8;
                break;
            case ClientCommand.AUCTION_BIDDING:
                length = 12;
                break;
            case ClientCommand.AUCTION_SEARCH_BY_ITEM_KEY:
                if (body.Length < 9 || body[6] == 0 || body[6] > 20 || body[4] > body[5] || body[5] > 31)
                    return false;
                length = 9 + body[6] * 4;
                break;
            case ClientCommand.AUCTION_SEARCH_BY_NO_ITEM_KEY:
                length = 11;
                break;
            case ClientCommand.AUCTION_MY_REGISTED_ITEM_INFO:
            case ClientCommand.AUCTION_MY_BIDDING_INFO:
                break;
            default:
                return false;
        }

        int padded = (length + 15) & ~15;
        return body.Length >= length &&
               (body.Length == length || body.Length == padded) &&
               ItemScriptSectionHelpers.AllZero(body[length..]);
    }

    public static byte[] BuildAuctionBrowseReply(ClientCommand command, bool valid)
    {
        if (!valid)
            return [0, 151];

        return command switch
        {
            ClientCommand.AUCTION_SEARCH_BY_ITEM_KEY or ClientCommand.AUCTION_SEARCH_BY_NO_ITEM_KEY => [1, 0, 0, 0, 0, 0, 0],
            ClientCommand.AUCTION_MY_REGISTED_ITEM_INFO => [1, 0],
            ClientCommand.AUCTION_MY_BIDDING_INFO => [1, 0, 0],
            _ => [0, 151],
        };
    }

    public static void WriteAuctionItem(ByteBuffer output, CharacterItem item, long now = 0, bool citris2009 = false)
    {
        output.U8(item.Sealed ? (byte)1 : (byte)0);
        output.U32(item.ItemKey);
        output.U8(item.ItemAttr);
        output.U32(item.Space == 1
            ? InventoryPackets.AvatarRemainingSeconds(item, now)
            : CharacterItem.ItemAdditionalInfo(item));
        output.U16((ushort)item.Durability);
        output.U32(item.EnchantCard);
        output.U8((byte)item.EnhanceType);
        output.U16((ushort)item.EnhanceValue);
        if (citris2009)
        {
            // Citris 2009 客户端（DNF.exe 0x00A3BA90）紧跟 19B 基础字段后读取 30B 装扮徽章槽位块，物品总长 49B (0x31)。
            InventoryPackets.WriteAvatarSockets(output, item.AvatarSockets);
        }
        else
        {
            for (int i = 0; i < 4; i++)
                output.U32(0);
        }
    }

    public static byte[] BuildAuctionRows(
        ClientCommand command,
        IReadOnlyList<AuctionEscrow> rows,
        uint total,
        long now,
        bool citris2009 = false)
    {
        bool owned = command == ClientCommand.AUCTION_MY_REGISTED_ITEM_INFO;
        bool bids = command == ClientCommand.AUCTION_MY_BIDDING_INFO;
        int maxRows = owned || bids ? 255 : 65535;
        if (rows.Count > maxRows)
            return [0, 151];

        var output = new ByteBuffer(16 + rows.Count * (citris2009 ? 96 : 84));
        output.U8(1);
        if (owned)
        {
            output.U8((byte)rows.Count);
        }
        else
        {
            if (!bids)
                output.U32(total);
            output.U16((ushort)rows.Count);
        }

        int nameFieldWidth = owned || bids ? 13 : 21;
        for (int i = 0; i < rows.Count; i++)
        {
            AuctionEscrow row = rows[i];
            output.U64((ulong)row.Id);
            output.U32(row.HighestBid != 0 ? row.HighestBid : row.Bid);
            output.U32(row.Buyout);
            if (!owned && !bids)
                output.U32(uint.MaxValue);

            // CMD 198（我上架的物品）名称列在客户端表头为“当前竞拍者”，无人出价时应为空。
            WriteClientFixedString(output, owned ? row.BidderName : row.SellerName, nameFieldWidth);

            if (bids)
            {
                output.U32(row.HighestBid);
                output.U32(0);
            }

            long seconds = Math.Max(0L, row.Deadline - now);
            output.U8((byte)Math.Min(255L, (seconds + 3599L) / 3600L));
            WriteAuctionItem(output, row.Item, now, citris2009);
            // Citris 2009 CMD 196 单行固定 91B (0x5B)，不含 HF2009 末尾 4 字节尾缀。
            if (!citris2009 && !owned && !bids)
                output.U32(0);
        }

        return output.Raw();
    }

    private static void WriteClientFixedString(ByteBuffer output, string? text, int width)
    {
        if (width <= 0)
            return;
        if (string.IsNullOrEmpty(text))
        {
            output.AppendZeros(width);
            return;
        }
        if (ClientText.EncodeClientText(text, width, out byte[] encoded))
        {
            int n = Math.Min(encoded.Length, width - 1);
            output.Append(encoded, 0, n);
            output.AppendZeros(width - n);
        }
        else
        {
            output.AsciiFixed(text, width);
        }
    }
}

/// <summary>
/// 邮箱附件与纯文本信件列表同步协议构建器（对应 proto/mail.h）。
/// </summary>
public static class MailPackets
{
    public const long MailRetentionSeconds = 1_296_000L;

    public static bool MailText(string utf8, int limit, out byte[] encoded) =>
        ClientText.EncodeClientText(utf8, limit, out encoded);

    public static bool BuildMailList(
        IReadOnlyList<MailAttachment> rows,
        bool append,
        ushort remaining,
        out byte[] result,
        Func<uint, bool>? avatarItemKnown = null)
    {
        result = [];
        if (rows.Count > 255)
            return false;

        var attachments = new ByteBuffer();
        var letters = new ByteBuffer();
        var seenMailGroups = new HashSet<long>();
        byte attachmentCount = 0;
        ushort letterCount = 0;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        for (int i = 0; i < rows.Count; i++)
        {
            MailAttachment row = rows[i];
            if (row.Id <= 0 || row.Id > uint.MaxValue)
                return false;

            string text = row.Subject ?? string.Empty;
            if (!string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(row.Body))
                text += "\n";
            text += row.Body ?? string.Empty;

            if (!MailText(row.Sender ?? string.Empty, 30, out byte[] senderBytes) ||
                !MailText(text, 512, out byte[] bodyBytes))
            {
                return false;
            }

            // 统一按 15 天（1,296,000 秒）计算附件剩余保管秒数与信件发信时间戳
            uint limitSeconds = row.CreatedAt > 0
                ? (uint)Math.Clamp((row.CreatedAt + MailRetentionSeconds) - now, 1L, MailRetentionSeconds)
                : (uint)MailRetentionSeconds;
            uint sendTime = row.CreatedAt > 0
                ? (uint)Math.Clamp(row.CreatedAt, 1L, uint.MaxValue)
                : (uint)Math.Clamp(now, 1L, uint.MaxValue);

            // 多附件同一批次邮件（MailGroup != 0）：仅首封输出纯文本信件并关联 mailIndex，后续附件设 mailIndex=0 且不重复生成冗余信件
            bool isSecondaryInGroup = row.MailGroup != 0 && !seenMailGroups.Add(row.MailGroup);
            CharacterItem item = row.Item;
            bool hasUnclaimedAttachment = !row.Claimed && (item.ItemKey != 0 || row.Gold != 0 || row.Cera != 0);

            if (hasUnclaimedAttachment)
            {
                attachmentCount++;
                // ACT8 实测（n177 邮箱真机）：附件条目没有 ACT12 的第二个 U32(0)；
                // 旧布局多写 4 字节零会让客户端把发件人长度(=8)当成金币，邮件行显示「金币 8 / 发件人为空」。
                attachments.U32((uint)row.Id);
                attachments.WireString(senderBytes);
                attachments.U32(row.Gold);
                attachments.U32(item.ItemKey);
                attachments.U8(item.Sealed ? (byte)1 : (byte)0);
                attachments.U32(item.Space == 1
                    ? InventoryPackets.AvatarRemainingSeconds(item, now)
                    : CharacterItem.ItemAdditionalInfo(item));
                attachments.U16((ushort)item.Durability);
                attachments.U8(item.ItemAttr);
                attachments.U32(item.EnchantCard);
                attachments.U8((byte)item.EnhanceType);
                attachments.U16((ushort)item.EnhanceValue);

                // 2026-12-22 s170：只有客户端认得（PVF 里仍存在）的装扮道具才写「头像槽位块」。
                // 已废弃 id（如 s167c 初版残留邮件 #291 的 990001）客户端不读这 34 字节 → 整张附件表错位 →
                // 后续附件点领取时发出的 mailId 变成乱码（本次实测为 0x57000000，表现为「+12 强化券领取不了」）。
                if (item.ItemKey != 0 && item.Space == 1 && (avatarItemKnown is null || avatarItemKnown(item.ItemKey)))
                {
                    attachments.U32(30);
                    InventoryPackets.WriteAvatarSockets(attachments, item.AvatarSockets);
                }

                attachments.U32(limitSeconds);
                attachments.U32(isSecondaryInGroup ? 0u : (uint)row.Id);
            }

            if (!isSecondaryInGroup && bodyBytes.Length > 0)
            {
                letterCount++;
                letters.U32((uint)row.Id);
                letters.U32(0);
                letters.WireString(senderBytes);
                letters.WireString(bodyBytes);
                letters.U32(sendTime);
                letters.U16(row.Kept ? (ushort)3 : row.Read ? (ushort)2 : (ushort)1);
            }
        }

        var output = new ByteBuffer(6 + attachments.Size + letters.Size);
        output.U8(attachmentCount);
        output.U8(append ? (byte)1 : (byte)0);
        if (attachments.Size > 0)
            output.Append(attachments.Raw());
        output.U16(remaining);
        output.U16(letterCount);
        if (letters.Size > 0)
            output.Append(letters.Raw());

        result = output.Raw();
        return true;
    }
}

/// <summary>
/// 宠物栏实例列表协议包构建器（对应 proto/creature.h）。
/// </summary>
public static class CreaturePackets
{
    public static byte[] BuildCreatureList(IReadOnlyList<CreatureRecord> rows)
    {
        if (rows.Count > byte.MaxValue)
            return [];

        var output = new ByteBuffer(4 + rows.Count * 24);
        output.U8((byte)rows.Count);

        for (int i = 0; i < rows.Count; i++)
        {
            CreatureRecord row = rows[i];
            if (row.Uid == 0 || row.Level == 0)
                return [];

            if (!ClientText.EncodeClientText(row.Name ?? string.Empty, 30, out byte[] nameBytes))
                return [];

            output.U32(row.Uid);
            byte stomach = (byte)Math.Clamp(row.Stomach, 0.0, 255.0);
            output.U8(stomach);
            output.U32(row.Experience);
            output.U8(row.Level);
            output.WireString(nameBytes);
            output.U8(row.NoCharge ? (byte)1 : (byte)0);
        }

        return output.Raw();
    }
}
