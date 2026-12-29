using System.Text;

namespace Citris60.Server;

/// <summary>
/// 邮箱未读轮询、打开分页、附件领取、信件状态变更与玩家寄信处理器（对应 C++ handlers/mail.cpp、handlers/mail_send.cpp）。
/// </summary>
public sealed partial class ServerSession
{
    private static long _mailSerial;
    private static readonly string MailNonce =
        $"{(uint)Random.Shared.Next()}-{(uint)Random.Shared.Next()}-{(uint)Random.Shared.Next()}-{(uint)Random.Shared.Next()}";

    private static bool VisibleMail(MailAttachment mail) =>
        (!mail.Claimed && (mail.Item.ItemKey != 0 || mail.Gold != 0 || mail.Cera != 0)) ||
        !string.IsNullOrEmpty(mail.Subject) ||
        !string.IsNullOrEmpty(mail.Body);

    // BUG-025 修复（2026-12-19）：MAILBOX_UNLOADED(99) 的「收到新邮件」提醒只统计尚未领取的邮件。
    // 旧逻辑对所有 VisibleMail 计数，已领取但未删除/已保存到保管箱的信件仍会被算进去 →
    // 每次登录都弹「收到新邮件」，点开邮箱却是空（只存在于保管箱）。
    private static bool NewMailNotice(MailAttachment mail) =>
        !mail.Claimed &&
        (mail.Item.ItemKey != 0 || mail.Gold != 0 || mail.Cera != 0 ||
         !string.IsNullOrEmpty(mail.Subject) || !string.IsNullOrEmpty(mail.Body));

    private static bool MailRequestSize(ReadOnlySpan<byte> body, int length) =>
        length >= 0 &&
        body.Length >= length &&
        (body.Length == length || body.Length == 16) &&
        ItemScriptSectionHelpers.AllZero(body[length..]);

    private bool SendDirectMailFrame(byte type, ushort protocolId, byte[] body)
    {
        var frame = new WireFrame
        {
            Type = type,
            ProtocolId = protocolId,
            Body = body,
        };
        byte[] bytes = new WireCodec(services.Config.Mode).EncodeServer(frame);
        return TcpServer.SendAll(client, bytes);
    }

    internal bool syncMail()
    {
        long id = character.selectedCharacter.CharacterId;
        ulong now = TickMs();
        if (mailCharacter == id && now < nextMailPoll)
            return true;

        nextMailPoll = now + 2000UL;
        if (mailCharacter != id)
        {
            if (!MailPackets.BuildMailList([], false, 0, out byte[] empty) ||
                !SendDirectMailFrame(0, (ushort)ServerNotification.MAILBOX_LIST, empty))
            {
                return false;
            }

            mailCharacter = id;
            loadedMail.Clear();
            mailPending = ushort.MaxValue;
        }

        var mail = new List<MailAttachment>();
        if (!services.Characters.ListMailAttachments(accountId, id, mail, true))
            return false;

        var seenGroups = new HashSet<long>();
        int count = 0;
        foreach (MailAttachment row in mail)
        {
            // BUG-025：只对「未领取」的邮件提醒（已领取/已保存保管箱的不再算新邮件）
            if (!NewMailNotice(row))
                continue;

            bool isSecondaryInGroup = row.MailGroup != 0 && !seenGroups.Add(row.MailGroup);
            bool hasUnclaimed = !row.Claimed && (row.Item.ItemKey != 0 || row.Gold != 0 || row.Cera != 0);
            if (isSecondaryInGroup && !hasUnclaimed)
                continue;

            if (!loadedMail.Contains(row.Id))
                count++;
        }

        ushort pending = (ushort)Math.Min(count, short.MaxValue);
        if (pending == mailPending)
            return true;

        var body = new ByteBuffer(2);
        body.U16(pending);
        if (!SendDirectMailFrame(0, (ushort)ServerNotification.MAILBOX_UNLOADED, body.Raw()))
            return false;

        mailPending = pending;
        return true;
    }

    internal DispatchResult Handle_MAILBOX(WireFrame frame)
    {
        if (!HasValidSelectedCharacterLease())
            return DispatchResult.Continue;

        var command = (ClientCommand)frame.ProtocolId;
        DispatchResult ReplyMail(byte[] body) =>
            SendDirectMailFrame(1, frame.ProtocolId, body) ? DispatchResult.Continue : DispatchResult.Disconnect;

        long id = character.selectedCharacter.CharacterId;
        if (command == ClientCommand.QUERY_CHARAC_INFO_MAILBOX)
        {
            // s340：F6' 排查 —— 记录每一次收件人查询上行（此前各失败分支全部静默，UI 上收件人不被认可时服务端无痕迹）。
            DnfLog.Info("mail", $"recipient query request character={id} bytes={frame.Body.Length} body={ChannelCodec.HexPrefix(frame.Body, 48)}");

            if (frame.Body.Length < 4)
                return ReplyMail([0, 2]);

            uint length = BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4));
            if (length == 0 ||
                length >= 30 ||
                frame.Body.Length < 4 + (int)length ||
                !ItemScriptSectionHelpers.AllZero(frame.Body.AsSpan(4 + (int)length)))
            {
                return ReplyMail([0, 2]);
            }

            ReadOnlySpan<byte> nameSpan = frame.Body.AsSpan(4, (int)length);
            if (nameSpan.IndexOf((byte)0) >= 0)
                return ReplyMail([0, 2]);

            string rawName = Encoding.Latin1.GetString(nameSpan);
            if (!services.Characters.FindMailRecipient(rawName, out CharacterRecord recipient, out bool foundRecipient))
                return ReplyMail([0, 2]);
            if (!foundRecipient)
                return ReplyMail([0, 21]);
            if (recipient.CharacterId == id)
                return ReplyMail([0, 7]);
            if (recipient.Job >= 7)
                return ReplyMail([0, 2]);

            byte[] recipientNameBytes = SocialSessionHelpers.EncodeWireBytes(recipient.Name, 30);
            var queryResult = new ByteBuffer(10 + recipientNameBytes.Length);
            queryResult.U8(1);
            queryResult.WireString(recipientNameBytes);
            queryResult.U16(recipient.Level);
            queryResult.U8(recipient.Job);
            queryResult.U8(recipient.GrowType);
            queryResult.U8(1);

            DnfLog.Info("mail", $"recipient query character={id} recipient={recipient.CharacterId}");
            return ReplyMail(queryResult.Raw());
        }

        if (command == ClientCommand.MAILBOX_OPEN)
        {
            if (!MailRequestSize(frame.Body, 0))
                return ReplyMail([0, 17]);

            var all = new List<MailAttachment>();
            if (!services.Characters.ListMailAttachments(accountId, id, all, true))
                return ReplyMail([0, 17]);

            // 2026-12-21 修复（邮箱列表空 / 删了还提示有邮件 复发）：
            //  旧逻辑用 loadedMail 做增量去重，MAILBOX_OPEN 只下发「本会话还没发过的行」(append=1)：
            //   - 已下发过的行重开邮箱不再出现（客户端重建列表/同进程切角重登后列表为空）；
            //   - 打开邮箱时只把 mailPending 悄悄改小，从不补发 MAILBOX_UNLOADED(0)，信封提示永不熄灭。
            //  新逻辑（对照原版 CMailBoxHelper\SetMailBoxInfo）：可见邮件 ≤20 封时每次打开都下发
            //  append=0 的全量快照（客户端以快照替换列表）；>20 封时首开快照前 20 行，后续开箱按
            //  append=1 分页续发；served 后若 pending 变化立即补发 MAILBOX_UNLOADED(pending)。
            var visible = new List<MailAttachment>();
            var isSecondaryRow = new List<bool>();
            var seenGroups = new HashSet<long>();
            foreach (MailAttachment row in all)
            {
                if (!VisibleMail(row))
                    continue;

                bool isSecondaryInGroup = row.MailGroup != 0 && !seenGroups.Add(row.MailGroup);
                bool hasUnclaimed = !row.Claimed && (row.Item.ItemKey != 0 || row.Gold != 0 || row.Cera != 0);
                if (isSecondaryInGroup && !hasUnclaimed)
                    continue;

                visible.Add(row);
                isSecondaryRow.Add(isSecondaryInGroup);
            }

            bool snapshot = !mailBoxSnapshotSent || visible.Count <= 20;
            int start = snapshot ? 0 : mailBoxCursor;
            if (start > visible.Count)
                start = visible.Count;

            var page = new List<MailAttachment>(20);
            var pageIds = new List<long>(20);
            var pageGroups = new HashSet<long>();
            int remaining = 0;
            for (int i = start; i < visible.Count; i++)
            {
                MailAttachment row = visible[i];
                if (page.Count >= 20)
                {
                    remaining++;
                    continue;
                }

                if (isSecondaryRow[i] && !pageGroups.Contains(row.MailGroup))
                {
                    // 首封已在前一页下发，跨页附属附件仅下发包裹条目而不重复附带信件正文
                    MailAttachment attachmentOnly = row.Clone();
                    attachmentOnly.Subject = string.Empty;
                    attachmentOnly.Body = string.Empty;
                    page.Add(attachmentOnly);
                }
                else
                {
                    if (row.MailGroup != 0)
                        pageGroups.Add(row.MailGroup);
                    page.Add(row);
                }
                pageIds.Add(row.Id);
            }

            ushort pending = (ushort)Math.Min(remaining, short.MaxValue);
            if (snapshot || page.Count > 0)
            {
                if (!MailPackets.BuildMailList(page, !snapshot, pending, out byte[] listBody,
                        key => services.ResolveItemDefinition(key).Valid))
                    return ReplyMail([0, 17]);

                if (!SendDirectMailFrame(0, (ushort)ServerNotification.MAILBOX_LIST, listBody))
                    return DispatchResult.Disconnect;

                foreach (long rowId in pageIds)
                    loadedMail.Add(rowId);
                mailBoxSnapshotSent = true;
                mailBoxCursor = start + page.Count;
            }

            if (pending != mailPending)
            {
                var notice = new ByteBuffer(2);
                notice.U16(pending);
                if (!SendDirectMailFrame(0, (ushort)ServerNotification.MAILBOX_UNLOADED, notice.Raw()))
                    return DispatchResult.Disconnect;
            }
            mailPending = pending;

            var success = new ByteBuffer(3);
            success.U8(1);
            success.U16(pending);
            return ReplyMail(success.Raw());
        }

        if (!MailRequestSize(frame.Body, command == ClientCommand.MAILBOX_EXTRACT_ITEM ? 4 : 6))
            return ReplyMail([0, 17]);

        uint mailId = BinaryHelpers.RdU32(frame.Body.AsSpan(0, 4));
        if (command == ClientCommand.CHANGE_LETTER_STAT)
        {
            ushort action = BinaryHelpers.RdU16(frame.Body.AsSpan(4, 2));
            if (!services.Characters.ChangeMailState(accountId, id, mailId, action))
                return ReplyMail([0, 17]);

            var stateBody = new ByteBuffer(7);
            stateBody.U8(1);
            stateBody.U32(mailId);
            stateBody.U16(action);
            return ReplyMail(stateBody.Raw());
        }

        var mailList = new List<MailAttachment>();
        if (!services.Characters.ListMailAttachments(accountId, id, mailList))
            return ReplyMail([0, 17]);

        MailAttachment? found = null;
        foreach (MailAttachment row in mailList)
        {
            if (row.Id == mailId)
            {
                found = row;
                break;
            }
        }
        if (found is null)
        {
            // s170：领取失败不再静默（此前客户端发来乱码 mailId 时只回 [0,17]，服务端一条日志都没有）
            DnfLog.Warn("mail", $"extract miss character={id} mail={mailId} (not found in visible/claimable list)");
            return ReplyMail([0, 17]);
        }

        // s201：GM 活动 13「点券狂欢活动」的 GM 邮件 —— 带点券附件的邮件：领取时把 mail.cera 直接充入账号点券余额
        // （NOTI 53 CERA 通知客户端刷新点券；邮件里的 PVF「点券」只是显示占位，不进背包、不加金币）。
        if (found.Cera != 0)
        {
            StoreItemResult ceraStatus = services.Characters.ClaimMailCeraAttachment(
                accountId,
                id,
                mailId,
                out uint claimedCera,
                out uint ceraBalance);
            if (ceraStatus != StoreItemResult.Ok)
            {
                DnfLog.Warn("mail", $"claim cera fail character={id} mail={mailId} cera={found.Cera} result={ceraStatus}");
                return ReplyMail([0, 17]);
            }

            if (!sendCeraBalanceNotice(ceraBalance))
                return DispatchResult.Disconnect;

            var ceraClaimBody = new ByteBuffer(5);
            ceraClaimBody.U8(1);
            ceraClaimBody.U32(mailId);
            DnfLog.Info("event", $"daily cera mail claimed character={id} mail={mailId} cera={claimedCera} balance={ceraBalance}");
            return ReplyMail(ceraClaimBody.Raw());
        }

        var specialTrade = new AccountTrade { AccountId = accountId };
        if (found.Item.ItemKey != 0 &&
            found.Item.Space == 0 &&
            SpecialRewardGrantRules.AppendSpecialReward(
                services,
                found.Item.ItemKey,
                found.Item.ItemCount,
                0,
                specialTrade) == SpecialRewardResult.Applied)
        {
            StoreItemResult specialStatus = services.Characters.ClaimMailSpecialAttachment(
                accountId,
                id,
                mailId,
                found.Item.ItemKey,
                found.Item.ItemCount,
                specialTrade,
                out uint specialGold);
            if (specialStatus != StoreItemResult.Ok)
                return ReplyMail([0, specialStatus == StoreItemResult.Full ? (byte)4 : (byte)17]);

            character.selectedCharacter.Gold = specialGold;
            if (specialTrade.RevivalCredit != 0)
                character.selectedCharacter.RevivalCoins = specialTrade.RevivalBalance;

            if (specialTrade.CargoCapacity != 0)
            {
                var capacity = new ByteBuffer(4);
                capacity.U16(7);
                capacity.U16(specialTrade.CargoCapacity);
                if (!SendDirectMailFrame(0, (ushort)ServerNotification.PREMIUM, capacity.Raw()))
                    return DispatchResult.Disconnect;
                character.syncedCargoCapacity = specialTrade.CargoCapacity;
            }

            if ((specialTrade.Premium.Kind != 0 || specialTrade.RewardPremiums.Count > 0) && !syncPremiums(true))
                return DispatchResult.Disconnect;

            if (found.Gold != 0 || specialTrade.RevivalCredit != 0)
            {
                List<CharacterItem> currencies = InventoryPackets.CharacterCurrencyItems(character.selectedCharacter);
                if (!SendDirectMailFrame(0, (ushort)ServerNotification.UPDATE_ITEM_LIST, InventoryPackets.BuildInventorySync(0, currencies)))
                    return DispatchResult.Disconnect;
            }

            var specialClaimBody = new ByteBuffer(5);
            specialClaimBody.U8(1);
            specialClaimBody.U32(mailId);
            DnfLog.Info(
                "mail",
                $"claim special character={id} mail={mailId} item={found.Item.ItemKey} count={found.Item.ItemCount} gold={specialGold} premiums={specialTrade.RewardPremiums.Count} revival={specialTrade.RevivalCredit} cargo={specialTrade.CargoCapacity}");
            return ReplyMail(specialClaimBody.Raw());
        }

        var grant = new QuestItemGrant();
        if (found.Item.ItemKey != 0)
        {
            ItemDefinition rule = services.ResolveItemDefinition(found.Item.ItemKey);
            if (!rule.Valid || (rule.Space != 0 && rule.Space != 1 && rule.Space != 7))
            {
                DnfLog.Warn("mail", $"extract invalid item character={id} mail={mailId} item={found.Item.ItemKey} space={found.Item.Space} valid={(rule.Valid ? 1 : 0)}");
                return ReplyMail([0, 17]);
            }

            grant.Item = found.Item.Clone();
            grant.Item.Space = rule.Space;
            grant.Begin = rule.Begin;
            grant.End = rule.End;
            grant.Stackable = rule.Stackable;
            grant.StackLimit = rule.StackLimit;
            if (rule.Space == 0 && rule.Begin == 41)
            {
                grant.ExtraStackBegin = 3;
                grant.ExtraStackEnd = 8;
            }
        }

        var delivered = new List<CharacterItem>();
        StoreItemResult claimResult = services.Characters.ClaimMailAttachment(accountId, id, mailId, grant, delivered, out uint gold);
        if (claimResult != StoreItemResult.Ok)
        {
            DnfLog.Warn("mail", $"claim fail character={id} mail={mailId} item={found.Item.ItemKey} result={claimResult}");
            return ReplyMail([0, claimResult == StoreItemResult.Full ? (byte)4 : (byte)17]);
        }

        if (!syncTradeInventory(delivered, gold))
            return DispatchResult.Disconnect;

        var claimBody = new ByteBuffer(5);
        claimBody.U8(1);
        claimBody.U32(mailId);
        DnfLog.Info("mail", $"claim character={id} mail={mailId} gold={gold} rows={delivered.Count}");
        return ReplyMail(claimBody.Raw());
    }

    internal DispatchResult Handle_MAILBOX_SEND(WireFrame frame)
    {
        long attemptCharacter = character.selectedCharacter.CharacterId;
        DispatchResult ReplyCode(byte error)
        {
            if (error != 0)
                DnfLog.Info("mail", $"send reject character={attemptCharacter} command={frame.ProtocolId} error={error}");

            byte[] body = error != 0 ? [0, error] : [1];
            return SendDirectMailFrame(1, frame.ProtocolId, body)
                ? DispatchResult.Continue
                : DispatchResult.Disconnect;
        }

        // s340：F6' 排查 —— 记录每一次客户端寄信上行（成功/拒绝均有日志；此前失败分支完全静默，只看到「没反应」）。
        DnfLog.Info("mail", $"send request character={attemptCharacter} command={frame.ProtocolId} bytes={frame.Body.Length} body={ChannelCodec.HexPrefix(frame.Body, 96)}");

        if (!HasValidSelectedCharacterLease() || character.dungeon.activeDungeonId != 0)
            return ReplyCode(17);

        bool multiple = frame.ProtocolId == (ushort)ClientCommand.MAILBOX_SEND_MULTI;
        if (!RequestPackets.ReadPlayerMailRequest(frame.Body, multiple, out PlayerMailRequest request))
            return ReplyCode(17);

        long id = character.selectedCharacter.CharacterId;
        if (!services.Characters.FindMailRecipient(request.Recipient, out CharacterRecord recipient, out bool found))
            return ReplyCode(17);
        if (!found)
            return ReplyCode(19);
        if (recipient.CharacterId == id)
            return ReplyCode(7);

        List<CharacterItem> inventory = services.Characters.ListItems(id);
        var itemLocks = new List<ItemLockState>();
        if (!services.Characters.ListItemLocks(id, itemLocks))
            return ReplyCode(17);

        var expected = new List<CharacterItem>(request.Items.Count);
        var amounts = new List<uint>(request.Items.Count);
        long now = UnixNow();

        foreach (MailItemRequest entry in request.Items)
        {
            foreach (ItemLockState lockRow in itemLocks)
            {
                if (lockRow.Space == entry.Space && lockRow.Slot == entry.Slot)
                    return ReplyCode(23);
            }

            CharacterItem? source = null;
            foreach (CharacterItem row in inventory)
            {
                if (row.Space == entry.Space && row.SlotIndex == entry.Slot)
                {
                    source = row;
                    break;
                }
            }

            if (source is null || source.ItemKey != entry.Item || source.ItemCount < entry.Count)
                return ReplyCode(17);

            ItemDefinition rule = services.ResolveItemDefinition(entry.Item);
            if (!PvfScriptHelpers.FitsInventorySlot(rule, entry.Space, entry.Slot) ||
                (!rule.Stackable && entry.Count != 1) ||
                source.CreatureUid != 0 ||
                (entry.Space != 0 && entry.Space != 1 && entry.Space != 7) ||
                services.Pvf is null)
            {
                return ReplyCode(23);
            }

            IReadOnlyDictionary<uint, string> index = rule.Stackable ? services.StackableList : services.EquipmentList;
            if (!index.TryGetValue(entry.Item, out string? relPath))
                return ReplyCode(23);

            string script = services.Pvf.ReadText((rule.Stackable ? "stackable/" : "equipment/") + relPath);
            if (entry.Space == 7 && entry.Slot < 140 && CreatureRules.ReadCreatureEquipment(script).Subtype != 1)
                return ReplyCode(23);

            ItemCommerce info = PvfScriptHelpers.ReadItemCommerce(script);
            if (!PvfScriptHelpers.CanTransferItem(info, source.Sealed) ||
                (source.ExpiresAt != 0 && (source.ExpiresAt <= now || source.Space == 1)))
            {
                return ReplyCode(23);
            }

            expected.Add(source.Clone());
            amounts.Add(entry.Count);
        }

        var mail = new PlayerMailTrade
        {
            Recipient = request.Recipient,
            Body = request.Body,
            Gold = request.Gold,
            Postage = RequestPackets.PlayerMailPostage(request.Gold, request.Items.Count),
        };

        ulong cost = (ulong)mail.Gold + mail.Postage;
        if (cost > int.MaxValue)
            return ReplyCode(10);

        ulong serial = (ulong)Interlocked.Increment(ref _mailSerial);
        mail.RequestKey = $"{MailNonce}-{serial}";

        var owner = new AccountTrade
        {
            AccountId = accountId,
            Mail = mail,
        };
        var delivered = new List<CharacterItem>();
        var consumed = new List<CharacterItem>();

        StoreItemResult result = services.Characters.TradeItemsWithPetSupport(
            id,
            expected,
            amounts,
            (uint)cost,
            delivered,
            consumed,
            out uint gold,
            owner);

        if (result != StoreItemResult.Ok)
            return ReplyCode(owner.FundsFailure == TradeFundsFailure.Gold ? (byte)10 : (byte)17);

        DnfLog.Info("mail", $"send sender={id} recipient={recipient.CharacterId} attachments={consumed.Count} gold={mail.Gold} postage={mail.Postage}");
        if (ReplyCode(0) == DispatchResult.Disconnect)
            return DispatchResult.Disconnect;

        return syncTradeInventory(consumed, gold) ? DispatchResult.Continue : DispatchResult.Disconnect;
    }
}
