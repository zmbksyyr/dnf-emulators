using SQLitePCL;

namespace Citris60.Server;

/// <summary>
/// 角色邮箱系统邮件、附件领取、玩家寄信、收件人查找、信件状态变更与通关翻牌兜底邮寄（对应 data/mail_store.cpp、data/mail_state_store.cpp）。
/// </summary>
public sealed partial class CharacterStore
{
    /// <summary>
    /// 所有类型邮件统一的保管期限秒数（15 天 = 1,296,000 秒）。
    /// </summary>
    public const long MailRetentionSeconds = 15L * 86_400L;

    private sqlite3? _mailColumnsEnsuredDb;

    public StoreItemResult StoreCardReward(
        long characterId,
        IReadOnlyList<QuestItemGrant> grants,
        uint gold,
        uint cost,
        out uint balance,
        List<CharacterItem> delivered)
    {
        balance = 0;
        if (delivered is null || grants is null)
            return StoreItemResult.DatabaseError;

        delivered.Clear();
        var storedItems = new List<CharacterItem>();
        MentorOnlineHint mentorHint = gold != 0 ? ProbeMentorOnlineUnlocked(characterId) : default;

        lock (_mutex)
        {
            if (_db is null || grants.Count > 2)
                return StoreItemResult.DatabaseError;

            using var sp = Savepoint("card_reward");
            if (!sp.Ok)
                return StoreItemResult.DatabaseError;

            var money = new CharacterItem();
            StoreItemResult result = StoreSocialItemLocked(
                characterId, money, 0, 0, stackable: false, stackLimit: 1,
                out uint slot, extraStackBegin: 1, extraStackEnd: 0,
                goldCredit: gold, goldCost: cost, updateGold: true, out uint updatedBalance);
            if (result != StoreItemResult.Ok)
                return result;

            foreach (QuestItemGrant grant in grants)
            {
                if (grant?.Item is null || grant.Item.ItemKey == 0)
                    return StoreItemResult.Invalid;

                CharacterItem item = grant.Item.Clone();
                var grantAdded = new List<CharacterItem>();
                result = StoreSocialItemSplitLocked(
                    characterId, item, grant.Begin, grant.End, grant.Stackable, grant.StackLimit,
                    grantAdded, grant.ExtraStackBegin, grant.ExtraStackEnd,
                    goldCredit: 0, goldCost: 0, updateGold: false, out _);

                if (result == StoreItemResult.Full)
                {
                    using var key = Prepare("SELECT lower(hex(randomblob(16)));");
                    if (!key.IsValid || !key.StepRow())
                        return StoreItemResult.DatabaseError;
                    string randHex = key.ColText(0);
                    if (string.IsNullOrEmpty(randHex))
                        return StoreItemResult.DatabaseError;
                    key.Reset();

                    var mail = new MailAttachment
                    {
                        Item = item,
                        Sender = "Dungeon",
                        Subject = "Dungeon reward",
                    };
                    if (!CreateSystemMailLocked(characterId, $"clear-card:{randHex}", mail))
                        return StoreItemResult.DatabaseError;
                }
                else if (result != StoreItemResult.Ok)
                {
                    return result;
                }
                else
                {
                    storedItems.AddRange(grantAdded);
                }
            }

            if ((gold != 0 && !RecordMentorContributionLocked(characterId, gold, 0, mentorHint)) || !sp.Release())
                return StoreItemResult.DatabaseError;

            balance = updatedBalance;
            delivered.AddRange(storedItems);
            return StoreItemResult.Ok;
        }
    }

    public bool CreateSystemMail(long characterId, string sourceKey, MailAttachment mail)
    {
        lock (_mutex)
            return CreateSystemMailLocked(characterId, sourceKey, mail);
    }

    internal bool CreateSystemMailLocked(long characterId, string sourceKey, MailAttachment mail)
    {
        if (mail is null || mail.Item is null)
            return false;

        CharacterItem item = mail.Item.Clone();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (item.ExpiresAt == 0 && _itemExpiryRules.TryGetValue(item.ItemKey, out ItemExpiryRule expiryRule))
        {
            uint durability = item.Durability;
            long expiresAt = item.ExpiresAt;
            if (!ItemExpiryRules.NormalizeStackExpiry(expiryRule, now, ref durability, ref expiresAt))
                return false;
            item.Durability = durability;
            item.ExpiresAt = expiresAt;
        }

        string sender = mail.Sender ?? string.Empty;
        string subject = mail.Subject ?? string.Empty;
        string body = mail.Body ?? string.Empty;

        if (_db is null ||
            characterId <= 0 ||
            !IsValidUtf8Field(sourceKey, 256, allowEmpty: false) ||
            !IsValidUtf8Field(sender, 256) ||
            !IsValidUtf8Field(subject, 1024) ||
            !IsValidUtf8Field(body, 65535) ||
            mail.Gold > int.MaxValue ||
            mail.Cera > int.MaxValue ||
            (item.ItemKey == 0 && mail.Gold == 0 && mail.Cera == 0 && subject.Length == 0 && body.Length == 0) ||
            (item.ItemKey != 0 && (item.ItemCount == 0 || item.ItemCount > int.MaxValue)) ||
            (item.Space != 0 && item.Space != 1 && item.Space != 7) ||
            item.Durability > ushort.MaxValue ||
            item.EnhanceType > byte.MaxValue ||
            item.EnhanceValue > ushort.MaxValue ||
            item.ExpiresAt < 0 ||
            !EnsureMailSchemaLocked())
        {
            return false;
        }

        long createdAt = mail.CreatedAt > 0 ? mail.CreatedAt : now;
        long mailGroup = mail.MailGroup > 0 ? mail.MailGroup : 0L;

        using var insert = Prepare(
            "INSERT INTO character_mail(character_id,auction_id,reason,source_key,sender,subject,body," +
            "gold,item,count,space,durability,enhance_type,enhance_value,sealed,attr,expires_at,creature_uid,enchant_card,quality_seed,avatar_sockets,created_at,mail_group,cera) " +
            "SELECT ?1,NULL,0,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13,?14,?15,?16,?17,?18,?19,?20,?21,?22 " +
            "FROM characters WHERE character_id=?1 ON CONFLICT(character_id,source_key) DO NOTHING;");
        if (!insert.IsValid)
            return false;

        insert.BindInt64(1, characterId);
        insert.BindText(2, sourceKey);
        insert.BindText(3, sender);
        insert.BindText(4, subject);
        insert.BindText(5, body);

        ReadOnlySpan<long> values =
        [
            mail.Gold,
            item.ItemKey,
            item.ItemKey != 0 ? item.ItemCount : 0u,
            item.Space,
            item.Durability,
            item.EnhanceType,
            item.EnhanceValue,
            item.Sealed ? 1L : 0L,
            item.ItemAttr,
            item.ExpiresAt,
            item.CreatureUid,
            item.EnchantCard,
            item.QualitySeed,
        ];

        for (int i = 0; i < values.Length; i++)
            insert.BindInt64(i + 6, values[i]);

        Span<byte> socketScratch = stackalloc byte[30];
        insert.BindBlob(19, GetAvatarSocketsSpan(item.AvatarSockets, socketScratch));
        insert.BindInt64(20, createdAt);
        insert.BindInt64(21, mailGroup);
        insert.BindInt64(22, mail.Cera);
        return insert.StepDone() && Changes() == 1;
    }

    internal bool EnsureMailSchemaLocked()
    {
        if (_db is null)
            return false;
        if (_schemasReady && ReferenceEquals(_mailColumnsEnsuredDb, _db))
            return true;

        const string schema =
            "CREATE TABLE IF NOT EXISTS character_mail(" +
            "id INTEGER PRIMARY KEY AUTOINCREMENT,character_id INTEGER NOT NULL,auction_id INTEGER," +
            "reason INTEGER NOT NULL,claimed INTEGER NOT NULL DEFAULT 0 CHECK(claimed IN(0,1))," +
            "source_key TEXT,sender TEXT NOT NULL DEFAULT '',subject TEXT NOT NULL DEFAULT '',body TEXT NOT NULL DEFAULT ''," +
            "is_read INTEGER NOT NULL DEFAULT 0 CHECK(is_read IN(0,1))," +
            "gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 2147483647)," +
            "cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2147483647)," +
            "item INTEGER NOT NULL,count INTEGER NOT NULL CHECK(count>=0),space INTEGER NOT NULL," +
            "durability INTEGER NOT NULL,enhance_type INTEGER NOT NULL,enhance_value INTEGER NOT NULL," +
            "sealed INTEGER NOT NULL,attr INTEGER NOT NULL,expires_at INTEGER NOT NULL,creature_uid INTEGER NOT NULL," +
            "CHECK((item=0 AND count=0) OR (item>0 AND count>0))," +
            "UNIQUE(auction_id,reason,character_id),UNIQUE(character_id,source_key)," +
            "FOREIGN KEY(character_id) REFERENCES characters(character_id));";

        if (!Exec(schema))
            return false;

        if (!HasColumn("character_mail", "avatar_sockets") &&
            !Exec("ALTER TABLE character_mail ADD COLUMN avatar_sockets BLOB NOT NULL DEFAULT X'000000000000000000000000000000000000000000000000000000000000' CHECK(length(avatar_sockets)=30);"))
            return false;

        if (HasColumn("character_mail", "body"))
        {
            if (!HasColumn("character_mail", "quality_seed") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN quality_seed INTEGER NOT NULL DEFAULT -1 CHECK(quality_seed BETWEEN -1 AND 2147483647);"))
                return false;

            if (!HasColumn("character_mail", "enchant_card") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN enchant_card INTEGER NOT NULL DEFAULT 0 CHECK(enchant_card BETWEEN 0 AND 2147483647);"))
                return false;

            if (!HasColumn("character_mail", "kept") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN kept INTEGER NOT NULL DEFAULT 0 CHECK(kept IN(0,1));"))
                return false;

            if (!HasColumn("character_mail", "deleted") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN deleted INTEGER NOT NULL DEFAULT 0 CHECK(deleted IN(0,1));"))
                return false;

            if (!HasColumn("character_mail", "created_at") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN created_at INTEGER NOT NULL DEFAULT 0;"))
                return false;

            if (!HasColumn("character_mail", "mail_group") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN mail_group INTEGER NOT NULL DEFAULT 0;"))
                return false;

            // s201：活动 13 点券狂欢活动 —— 邮件点券附件列（领取时直接充入账号点券，不进背包）
            if (!HasColumn("character_mail", "cera") &&
                !Exec("ALTER TABLE character_mail ADD COLUMN cera INTEGER NOT NULL DEFAULT 0 CHECK(cera BETWEEN 0 AND 2147483647);"))
                return false;

            // 将历史存量未记录发信时间的邮件统一补齐为当前 Unix 秒，纳入 15 天保管期管理
            using var backfill = Prepare("UPDATE character_mail SET created_at=?1 WHERE created_at<=0;");
            if (!backfill.IsValid)
                return false;
            backfill.BindInt64(1, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (!backfill.StepDone())
                return false;

            _mailColumnsEnsuredDb = _db;
            return true;
        }

        using var sp = Savepoint("mail_schema");
        if (!sp.Ok)
            return false;

        bool ok =
            Exec("ALTER TABLE character_mail RENAME TO character_mail_legacy;") &&
            Exec(schema) &&
            Exec("INSERT INTO character_mail(id,character_id,auction_id,reason,claimed,gold,item,count,space,durability," +
                 "enhance_type,enhance_value,sealed,attr,expires_at,creature_uid) SELECT id,character_id,auction_id,reason," +
                 "claimed,gold,item,count,space,durability,enhance_type,enhance_value,sealed,attr,expires_at,creature_uid " +
                 "FROM character_mail_legacy;") &&
            Exec("DROP TABLE character_mail_legacy;");
        if (!ok)
            return false;

        return sp.Release() && EnsureMailSchemaLocked();
    }

    /// <summary>
    /// 清理所有达到或超过统一 15 天（1,296,000 秒）保管期限的邮件（涵盖系统、拍卖、玩家、已读及保管箱邮件）。
    /// </summary>
    public bool ExpireMails()
    {
        lock (_mutex)
        {
            return ExpireMailsLocked(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }
    }

    internal bool ExpireMailsLocked(long now)
    {
        if (_db is null || !EnsureMailSchemaLocked())
            return false;

        using var del = Prepare("DELETE FROM character_mail WHERE created_at>0 AND created_at+1296000<=?1;");
        if (!del.IsValid)
            return false;

        del.BindInt64(1, now);
        return del.StepDone();
    }

    /// <summary>
    /// 查询角色当前有效可见邮件数量（查询前自动执行 15 天过期清理，并跳过同组已领完附件的冗余附属信件）。
    /// </summary>
    public bool PendingMailCount(long accountId, long characterId, out ushort count)
    {
        count = 0;
        var rows = new List<MailAttachment>();
        if (!ListMailAttachments(accountId, characterId, rows, includeClaimed: true))
            return false;

        var seenGroups = new HashSet<long>();
        int visible = 0;
        foreach (MailAttachment row in rows)
        {
            // BUG-025：新邮件提醒只统计尚未领取的邮件（已领取/已保存保管箱的不算）
            if (row.Claimed)
                continue;
            bool hasUnclaimed = row.Item.ItemKey != 0 || row.Gold != 0 || row.Cera != 0;
            bool hasText = !string.IsNullOrEmpty(row.Subject) || !string.IsNullOrEmpty(row.Body);
            if (!hasUnclaimed && !hasText)
                continue;

            bool isSecondary = row.MailGroup != 0 && !seenGroups.Add(row.MailGroup);
            if (isSecondary && !hasUnclaimed)
                continue;

            visible++;
        }

        count = (ushort)Math.Min(visible, short.MaxValue);
        return true;
    }

    private static MailAttachment ReadMailAttachmentRow(SqlStmt query, bool includeExtendedColumns)
    {
        var row = new MailAttachment
        {
            Id = query.ColInt64(0),
            AuctionId = query.ColInt64(1),
            Gold = query.ColUInt(2),
        };

        CharacterItem item = row.Item;
        item.ItemKey = query.ColUInt(3);
        item.ItemCount = query.ColUInt(4);
        item.Space = query.ColByte(5);
        item.Durability = query.ColUInt(6);
        item.EnhanceType = query.ColUInt(7);
        item.EnhanceValue = query.ColUInt(8);
        item.Sealed = query.ColInt(9) != 0;
        item.ItemAttr = query.ColByte(10);
        item.ExpiresAt = query.ColInt64(11);
        item.CreatureUid = query.ColUInt(12);
        item.EnchantCard = query.ColUInt(13);
        item.QualitySeed = query.ColInt64(14);
        item.AvatarSockets = query.ColAvatarSockets(15);

        if (includeExtendedColumns)
        {
            row.Sender = query.ColText(16);
            row.Subject = query.ColText(17);
            row.Body = query.ColText(18);
            row.Claimed = query.ColInt(19) != 0;
            row.Read = query.ColInt(20) != 0;
            row.Kept = query.ColInt(21) != 0;
            row.CreatedAt = query.ColInt64(22);
            row.MailGroup = query.ColInt64(23);
            // s201：点券附件列（两套 SELECT 都把 m.cera 放最后一列：扩展列=24，精简列=17）
            row.Cera = query.ColUInt(24);
        }
        else
        {
            row.Cera = query.ColUInt(17);
        }

        return row;
    }

    public bool ListMailAttachments(long accountId, long characterId, List<MailAttachment> rows, bool includeClaimed = false)
    {
        if (rows is null)
            return false;

        lock (_mutex)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (_db is null || accountId <= 0 || characterId <= 0 || !ExpireMailsLocked(now))
                return false;

            using var expire = Prepare(
                "UPDATE character_mail SET item=0,count=0,space=0,durability=0,expires_at=0,creature_uid=0,enchant_card=0,quality_seed=-1,cera=0 " +
                "WHERE character_id=?2 AND claimed=0 AND deleted=0 AND expires_at>0 AND expires_at<=?3 " +
                "AND EXISTS(SELECT 1 FROM characters c WHERE c.character_id=?2 AND c.account_id=?1);");
            if (!expire.IsValid)
                return false;

            expire.BindInt64(1, accountId);
            expire.BindInt64(2, characterId);
            expire.BindInt64(3, now);
            if (!expire.StepDone())
                return false;

            using var query = Prepare(
                "SELECT m.id,m.auction_id,m.gold,m.item,m.count,m.space,m.durability,m.enhance_type,m.enhance_value," +
                "m.sealed,m.attr,m.expires_at,m.creature_uid,m.enchant_card,m.quality_seed,m.avatar_sockets,m.sender,m.subject,m.body,m.claimed,m.is_read,m.kept,m.created_at,m.mail_group,m.cera " +
                "FROM character_mail m JOIN characters c ON c.character_id=m.character_id " +
                "WHERE c.account_id=?1 AND c.character_id=?2 AND m.deleted=0 AND (?3=1 OR (m.claimed=0 AND (m.item>0 OR m.gold>0 OR m.cera>0))) ORDER BY m.id;");
            if (!query.IsValid)
                return false;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            query.BindInt(3, includeClaimed ? 1 : 0);

            var result = new List<MailAttachment>();
            int status;
            while ((status = query.Step()) == raw.SQLITE_ROW)
                result.Add(ReadMailAttachmentRow(query, includeExtendedColumns: true));

            if (status != raw.SQLITE_DONE)
                return false;

            rows.Clear();
            rows.AddRange(result);
            return true;
        }
    }

    public StoreItemResult ClaimMailAttachment(
        long accountId,
        long characterId,
        long mailId,
        QuestItemGrant destination,
        List<CharacterItem> delivered,
        out uint balance)
    {
        balance = 0;
        if (destination?.Item is null || delivered is null)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || mailId <= 0 || destination.StackLimit == 0 || destination.StackLimit > int.MaxValue)
                return StoreItemResult.Invalid;
            if (!EnsureMailSchemaLocked())
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            if (!ExpireMailsLocked(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                return StoreItemResult.DatabaseError;

            using var query = Prepare(
                "SELECT m.id,m.auction_id,m.gold,m.item,m.count,m.space,m.durability,m.enhance_type,m.enhance_value," +
                "m.sealed,m.attr,m.expires_at,m.creature_uid,m.enchant_card,m.quality_seed,m.avatar_sockets,m.mail_group,m.cera " +
                "FROM character_mail m JOIN characters c ON c.character_id=m.character_id " +
                "WHERE c.account_id=?1 AND c.character_id=?2 AND m.id=?3 AND m.claimed=0 AND m.deleted=0;");
            if (!query.IsValid)
                return StoreItemResult.DatabaseError;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            query.BindInt64(3, mailId);
            if (!query.StepRow())
                return StoreItemResult.Invalid;

            MailAttachment row = ReadMailAttachmentRow(query, includeExtendedColumns: false);
            long mailGroup = query.ColInt64(16);
            query.Reset();

            // s201：带点券附件的邮件必须走 ClaimMailCeraAttachment（直充账号点券），不得从普通物品/金币路径领取
            if (row.Cera != 0)
                return StoreItemResult.Invalid;
            if (row.Item.ItemKey == 0 && row.Gold == 0)
                return StoreItemResult.Invalid;
            if (row.Item.ItemKey != destination.Item.ItemKey ||
                (row.Item.ItemKey != 0 &&
                 ((destination.Item.Space != 0 && destination.Item.Space != 1 && destination.Item.Space != 7) ||
                  (!destination.Stackable && row.Item.ItemCount != 1))))
            {
                return StoreItemResult.Invalid;
            }

            using var mark = Prepare("UPDATE character_mail SET claimed=1 WHERE id=?1 AND character_id=?2 AND claimed=0;");
            if (!mark.IsValid)
                return StoreItemResult.DatabaseError;
            mark.BindInt64(1, mailId);
            mark.BindInt64(2, characterId);
            if (!mark.StepDone() || Changes() != 1)
                return StoreItemResult.Invalid;

            // 若该行为多附件同组附属行且首封代表信件已被玩家删除，则在提取完成后同步标记删除，避免重登重复生成空信件
            if (mailGroup > 0 && mailId != mailGroup)
            {
                using var cleanGroup = Prepare(
                    "UPDATE character_mail SET deleted=1 WHERE id=?1 AND character_id=?2 AND NOT EXISTS(" +
                    "SELECT 1 FROM character_mail p WHERE p.id=?3 AND p.character_id=?2 AND p.deleted=0);");
                if (!cleanGroup.IsValid)
                    return StoreItemResult.DatabaseError;
                cleanGroup.BindInt64(1, mailId);
                cleanGroup.BindInt64(2, characterId);
                cleanGroup.BindInt64(3, mailGroup);
                if (!cleanGroup.StepDone())
                    return StoreItemResult.DatabaseError;
            }

            var added = new List<CharacterItem>();
            uint updatedBalance = 0;

            if (row.Item.ItemKey == 0)
            {
                CharacterItem money = row.Item.Clone();
                StoreItemResult result = StoreSocialItemLocked(
                    characterId, money, 0, 0, stackable: false, stackLimit: 1,
                    out uint moneySlot, extraStackBegin: 1, extraStackEnd: 0,
                    goldCredit: row.Gold, goldCost: 0, updateGold: true, out updatedBalance);
                money.SlotIndex = moneySlot;
                if (result != StoreItemResult.Ok)
                    return result;
            }
            else
            {
                CharacterItem item = row.Item.Clone();
                item.Space = destination.Item.Space;
                StoreItemResult result = StoreSocialItemSplitLocked(
                    characterId, item, destination.Begin, destination.End, destination.Stackable,
                    destination.StackLimit, added, destination.ExtraStackBegin, destination.ExtraStackEnd,
                    goldCredit: row.Gold, goldCost: 0, updateGold: true, out updatedBalance);
                if (result != StoreItemResult.Ok)
                    return result;
            }

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            delivered.Clear();
            delivered.AddRange(added);
            balance = updatedBalance;
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// s201：领取带点券附件的邮件（活动 13 点券狂欢活动 GM 邮件）—— 邮件里的点券（character_mail.cera）直接充入账号点券余额
    /// （accounts.cera，不走背包槽位、不发道具），成功后标记该邮件已领取并回传本次点券数与最新账号点券余额。
    /// 邮件里的 item（PVF 7749「点券」）只是邮箱列表的显示占位，不会进背包。
    /// </summary>
    public StoreItemResult ClaimMailCeraAttachment(
        long accountId,
        long characterId,
        long mailId,
        out uint cera,
        out uint ceraBalance)
    {
        cera = 0;
        ceraBalance = 0;
        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || mailId <= 0)
                return StoreItemResult.Invalid;
            if (!EnsureMailSchemaLocked())
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            if (!ExpireMailsLocked(DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                return StoreItemResult.DatabaseError;

            using var query = Prepare(
                "SELECT m.id,m.auction_id,m.gold,m.item,m.count,m.space,m.durability,m.enhance_type,m.enhance_value," +
                "m.sealed,m.attr,m.expires_at,m.creature_uid,m.enchant_card,m.quality_seed,m.avatar_sockets,m.mail_group,m.cera " +
                "FROM character_mail m JOIN characters c ON c.character_id=m.character_id " +
                "WHERE c.account_id=?1 AND c.character_id=?2 AND m.id=?3 AND m.claimed=0 AND m.deleted=0;");
            if (!query.IsValid)
                return StoreItemResult.DatabaseError;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            query.BindInt64(3, mailId);
            if (!query.StepRow())
                return StoreItemResult.Invalid;

            MailAttachment row = ReadMailAttachmentRow(query, includeExtendedColumns: false);
            query.Reset();

            if (row.Cera == 0 || row.Cera > int.MaxValue)
                return StoreItemResult.Invalid;

            using var mark = Prepare("UPDATE character_mail SET claimed=1 WHERE id=?1 AND character_id=?2 AND claimed=0;");
            if (!mark.IsValid)
                return StoreItemResult.DatabaseError;
            mark.BindInt64(1, mailId);
            mark.BindInt64(2, characterId);
            if (!mark.StepDone() || Changes() != 1)
                return StoreItemResult.Invalid;

            using var credit = Prepare(
                "UPDATE accounts SET cera=cera+?2 WHERE account_id=?1 AND cera+?2 BETWEEN 0 AND 2147483647 RETURNING cera;");
            if (!credit.IsValid)
                return StoreItemResult.DatabaseError;
            credit.BindInt64(1, accountId);
            credit.BindInt64(2, row.Cera);
            if (!credit.StepRow())
                return StoreItemResult.Invalid;
            uint updated = credit.ColUInt(0);
            if (!credit.StepDone())
                return StoreItemResult.DatabaseError;

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            cera = row.Cera;
            ceraBalance = updated;
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// 领取邮件中的特殊商城附件（契约、复活币、金库升级券等），对齐原版 df_game_r CMailBoxHelper::_DoGetPackage 在提取瞬间自动生效且不进入背包槽位的规则。
    /// </summary>
    public StoreItemResult ClaimMailSpecialAttachment(
        long accountId,
        long characterId,
        long mailId,
        uint expectedItemKey,
        uint expectedItemCount,
        AccountTrade specialTrade,
        out uint balance)
    {
        balance = 0;
        if (specialTrade is null || expectedItemKey == 0 || expectedItemCount == 0)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            if (_db is null || accountId <= 0 || characterId <= 0 || mailId <= 0 || specialTrade.AccountId != accountId)
                return StoreItemResult.Invalid;
            if (!EnsureMailSchemaLocked())
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!ExpireMailsLocked(now))
                return StoreItemResult.DatabaseError;

            using var query = Prepare(
                "SELECT m.id,m.auction_id,m.gold,m.item,m.count,m.space,m.durability,m.enhance_type,m.enhance_value," +
                "m.sealed,m.attr,m.expires_at,m.creature_uid,m.enchant_card,m.quality_seed,m.avatar_sockets,m.mail_group,m.cera " +
                "FROM character_mail m JOIN characters c ON c.character_id=m.character_id " +
                "WHERE c.account_id=?1 AND c.character_id=?2 AND m.id=?3 AND m.claimed=0 AND m.deleted=0;");
            if (!query.IsValid)
                return StoreItemResult.DatabaseError;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            query.BindInt64(3, mailId);
            if (!query.StepRow())
                return StoreItemResult.Invalid;

            MailAttachment row = ReadMailAttachmentRow(query, includeExtendedColumns: false);
            long mailGroup = query.ColInt64(16);
            query.Reset();

            // s201：带点券附件的邮件必须走 ClaimMailCeraAttachment，不得走特殊商城附件路径
            if (row.Cera != 0)
                return StoreItemResult.Invalid;
            if (row.Item.ItemKey != expectedItemKey || row.Item.ItemCount != expectedItemCount || row.Item.Space != 0)
                return StoreItemResult.Invalid;

            using var mark = Prepare("UPDATE character_mail SET claimed=1 WHERE id=?1 AND character_id=?2 AND claimed=0;");
            if (!mark.IsValid)
                return StoreItemResult.DatabaseError;
            mark.BindInt64(1, mailId);
            mark.BindInt64(2, characterId);
            if (!mark.StepDone() || Changes() != 1)
                return StoreItemResult.Invalid;

            if (mailGroup > 0 && mailId != mailGroup)
            {
                using var cleanGroup = Prepare(
                    "UPDATE character_mail SET deleted=1 WHERE id=?1 AND character_id=?2 AND NOT EXISTS(" +
                    "SELECT 1 FROM character_mail p WHERE p.id=?3 AND p.character_id=?2 AND p.deleted=0);");
                if (!cleanGroup.IsValid)
                    return StoreItemResult.DatabaseError;
                cleanGroup.BindInt64(1, mailId);
                cleanGroup.BindInt64(2, characterId);
                cleanGroup.BindInt64(3, mailGroup);
                if (!cleanGroup.StepDone())
                    return StoreItemResult.DatabaseError;
            }

            uint updatedBalance = 0;
            CharacterItem money = new();
            StoreItemResult goldStatus = StoreSocialItemLocked(
                characterId, money, 0, 0, stackable: false, stackLimit: 1,
                out _, extraStackBegin: 1, extraStackEnd: 0,
                goldCredit: row.Gold, goldCost: 0, updateGold: true, out updatedBalance);
            if (goldStatus != StoreItemResult.Ok)
                return goldStatus;

            if (specialTrade.RevivalCredit != 0)
            {
                using var coins = Prepare(
                    "UPDATE characters SET revival_coins=revival_coins+?3 " +
                    "WHERE character_id=?1 AND account_id=?2 AND revival_coins BETWEEN 0 AND 2147483647-?3 RETURNING revival_coins;");
                if (!coins.IsValid)
                    return StoreItemResult.DatabaseError;
                coins.BindInt64(1, characterId);
                coins.BindInt64(2, accountId);
                coins.BindInt64(3, specialTrade.RevivalCredit);
                if (!coins.StepRow())
                    return StoreItemResult.Invalid;
                specialTrade.RevivalBalance = coins.ColUInt(0);
                if (!coins.StepDone())
                    return StoreItemResult.DatabaseError;
            }

            if (specialTrade.CargoTargetCapacity != 0)
            {
                ushort target = specialTrade.CargoTargetCapacity;
                if (target < 24 || target > 120 || ((target - 8) % 16) != 0)
                    return StoreItemResult.Invalid;

                using var upgrade = Prepare(
                    "UPDATE characters SET cargo_capacity=MAX(cargo_capacity,?2) " +
                    "WHERE account_id=?1 AND character_id=?3 AND cargo_capacity IN (8,24,40,56,72,88,104,120) RETURNING cargo_capacity;");
                if (!upgrade.IsValid)
                    return StoreItemResult.DatabaseError;
                upgrade.BindInt64(1, accountId);
                upgrade.BindInt(2, target);
                upgrade.BindInt64(3, characterId);
                if (!upgrade.StepRow())
                    return StoreItemResult.Invalid;
                specialTrade.CargoCapacity = upgrade.ColUShort(0);
                if (!upgrade.StepDone())
                    return StoreItemResult.DatabaseError;
            }

            if (specialTrade.Premium.Kind != 0 && !ExtendPremiumLocked(accountId, specialTrade.Premium, now))
                return StoreItemResult.Invalid;

            foreach (PremiumPurchase premium in specialTrade.RewardPremiums)
            {
                if (!ExtendPremiumLocked(accountId, premium, now))
                    return StoreItemResult.Invalid;
            }

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            balance = updatedBalance;
            return StoreItemResult.Ok;
        }
    }

    internal bool CommitCashGiftLocked(long sender, CashGiftTrade gift)
    {
        if (gift is null || gift.Items.Count == 0 || gift.Items.Count > 36)
            return false;

        if (!TryNormalizeClientName(gift.Recipient, 30, out string recipientName) ||
            !IsValidUtf8Field(gift.RequestKey, 160, allowEmpty: false))
        {
            return false;
        }

        using var query = Prepare(
            "SELECT r.character_id,r.job,s.name FROM characters r JOIN characters s ON s.character_id=?2 " +
            "WHERE r.name=?1 AND r.character_id<>s.character_id;");
        if (!query.IsValid)
            return false;

        query.BindText(1, recipientName);
        query.BindInt64(2, sender);
        if (!query.StepRow() || query.ColIsNull(2))
            return false;

        long recipient = query.ColInt64(0);
        byte recipientJob = query.ColByte(1);
        string senderName = query.ColText(2);
        query.Reset();

        if (recipientJob >= 7)
            return false;

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string prefix = $"cashgift:{sender}:{gift.RequestKey}:";
        for (int i = 0; i < gift.Items.Count; i++)
        {
            var row = new MailAttachment
            {
                CreatedAt = now,
                Sender = senderName,
                Subject = "商城礼物",
                Body = $"{senderName}赠送的商城礼物。",
                Item = gift.Items[i].Clone(),
            };

            if (!CreateSystemMailLocked(recipient, $"{prefix}{i}", row))
                return false;
        }

        return true;
    }

    internal bool CommitPlayerMailLocked(long sender, PlayerMailTrade mail, IReadOnlyList<CharacterItem> attachments)
    {
        if (mail is null || attachments is null)
            return false;

        string body = mail.Body ?? string.Empty;
        if (!TryNormalizeClientName(mail.Recipient, 30, out string recipientName) ||
            !IsValidUtf8Field(mail.RequestKey, 160, allowEmpty: false) ||
            attachments.Count > 10 ||
            mail.Gold > int.MaxValue ||
            (attachments.Count == 0 && mail.Gold == 0 && body.Length == 0) ||
            body.Contains('\0') ||
            !ClientText.EncodeClientText(body, 512, out _))
        {
            return false;
        }

        using var query = Prepare(
            "SELECT r.character_id,s.name FROM characters r JOIN characters s ON s.character_id=?2 WHERE r.name=?1 AND r.character_id<>s.character_id;");
        if (!query.IsValid)
            return false;

        query.BindText(1, recipientName);
        query.BindInt64(2, sender);
        if (!query.StepRow() || query.ColIsNull(1))
            return false;

        long recipient = query.ColInt64(0);
        string senderName = query.ColText(1);
        query.Reset();

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long groupId = 0;
        string prefix = $"player:{sender}:{mail.RequestKey}:";
        int count = Math.Max(1, attachments.Count);
        for (int i = 0; i < count; i++)
        {
            var row = new MailAttachment
            {
                CreatedAt = now,
                MailGroup = groupId,
                Sender = senderName,
                Body = body,
            };
            if (i == 0)
                row.Gold = mail.Gold;
            if (i < attachments.Count)
                row.Item = attachments[i].Clone();

            if (!CreateSystemMailLocked(recipient, $"{prefix}{i}", row))
                return false;

            // 多附件同一批次邮件：以首封自增主键作为 mail_group 归组，同时完整保留各行数据库正文
            if (count > 1 && i == 0)
            {
                groupId = LastInsertRowId();
                if (groupId <= 0)
                    return false;

                using var setGroup = Prepare("UPDATE character_mail SET mail_group=?1 WHERE id=?1 AND character_id=?2;");
                if (!setGroup.IsValid)
                    return false;
                setGroup.BindInt64(1, groupId);
                setGroup.BindInt64(2, recipient);
                if (!setGroup.StepDone() || Changes() != 1)
                    return false;
            }
        }

        return true;
    }

    public bool FindMailRecipient(string name, out CharacterRecord character, out bool found)
    {
        character = new CharacterRecord();
        found = false;

        lock (_mutex)
        {
            if (_db is null || !TryNormalizeClientName(name, 30, out string storedName))
                return false;

            using var query = Prepare("SELECT character_id,name,level,job,grow_type FROM characters WHERE name=?1;");
            if (!query.IsValid)
                return false;

            query.BindText(1, storedName);
            int result = query.Step();
            if (result == raw.SQLITE_DONE)
                return true;
            if (result != raw.SQLITE_ROW || query.ColIsNull(1))
                return false;

            if (!TryValidateDbClientText(query.ColText(1), 30, allowEmpty: false, out string validName))
                return false;

            character = new CharacterRecord
            {
                CharacterId = query.ColInt64(0),
                Name = validName,
                Level = query.ColByte(2),
                Job = query.ColByte(3),
                GrowType = query.ColByte(4),
            };
            found = true;
            return true;
        }
    }

    public bool FindMailRecipient(string name, CharacterRecord character, out bool found)
    {
        found = false;
        if (character is null)
            return false;

        if (!FindMailRecipient(name, out CharacterRecord parsed, out found))
            return false;

        if (found)
        {
            character.CharacterId = parsed.CharacterId;
            character.Name = parsed.Name;
            character.Level = parsed.Level;
            character.Job = parsed.Job;
            character.GrowType = parsed.GrowType;
        }
        return true;
    }

    public bool ChangeMailState(long accountId, long characterId, long mailId, ushort action)
    {
        lock (_mutex)
        {
            if (_db is null ||
                accountId <= 0 ||
                characterId <= 0 ||
                mailId <= 0 ||
                (action != 0 && action != 2 && action != 3) ||
                !EnsureMailSchemaLocked())
            {
                return false;
            }

            using var sp = Savepoint("mail_state");
            if (!sp.Ok)
                return false;

            string sql = action switch
            {
                0 => "UPDATE character_mail SET deleted=1 WHERE id=?3 AND character_id=?2 AND deleted=0 AND (claimed=1 OR (item=0 AND gold=0)) AND EXISTS(SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?1);",
                2 => "UPDATE character_mail SET is_read=1 WHERE id=?3 AND character_id=?2 AND deleted=0 AND EXISTS(SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?1);",
                _ => "UPDATE character_mail SET kept=1,is_read=1 WHERE id=?3 AND character_id=?2 AND deleted=0 AND (claimed=1 OR (item=0 AND gold=0)) AND EXISTS(SELECT 1 FROM characters WHERE character_id=?2 AND account_id=?1);",
            };

            using var query = Prepare(sql);
            if (!query.IsValid)
                return false;

            query.BindInt64(1, accountId);
            query.BindInt64(2, characterId);
            query.BindInt64(3, mailId);
            if (!query.StepDone() || Changes() != 1)
                return false;

            // 同步更新同批次多附件邮件（mail_group > 0）附属行的已读/保管/删除状态，避免删除首封后附属行重登复活
            string syncGroupSql = action switch
            {
                0 => "UPDATE character_mail SET deleted=1 WHERE character_id=?1 AND deleted=0 AND mail_group>0 AND mail_group=(SELECT mail_group FROM character_mail WHERE id=?2 AND character_id=?1) AND (claimed=1 OR (item=0 AND gold=0));",
                2 => "UPDATE character_mail SET is_read=1 WHERE character_id=?1 AND deleted=0 AND mail_group>0 AND mail_group=(SELECT mail_group FROM character_mail WHERE id=?2 AND character_id=?1);",
                _ => "UPDATE character_mail SET kept=1,is_read=1 WHERE character_id=?1 AND deleted=0 AND mail_group>0 AND mail_group=(SELECT mail_group FROM character_mail WHERE id=?2 AND character_id=?1) AND (claimed=1 OR (item=0 AND gold=0));",
            };

            using var syncGroup = Prepare(syncGroupSql);
            if (!syncGroup.IsValid)
                return false;
            syncGroup.BindInt64(1, characterId);
            syncGroup.BindInt64(2, mailId);
            return syncGroup.StepDone() && sp.Release();
        }
    }

    private static bool HasExtendedPetContainerItems(IReadOnlyList<CharacterItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            CharacterItem? item = items[i];
            if (item is not null &&
                item.Space == 7 &&
                (item.SlotIndex < 140 || item.SlotIndex > 188 || item.ItemCount != 1))
            {
                return true;
            }
        }
        return false;
    }

    internal StoreItemResult DeductCommercialItemsLocked(
        long characterId,
        IReadOnlyList<CharacterItem> expected,
        IReadOnlyList<uint> amounts,
        uint goldCost,
        List<CharacterItem> removed,
        out uint updatedBalance)
    {
        updatedBalance = 0;
        removed.Clear();
        if (_db is null || expected.Count != amounts.Count || expected.Count > 100 || goldCost > int.MaxValue)
            return StoreItemResult.Invalid;

        var slots = new HashSet<uint>();
        for (int i = 0; i < expected.Count; i++)
        {
            CharacterItem item = expected[i];
            if (item is null)
                return StoreItemResult.Invalid;

            bool validContainer =
                (item.Space == 0 && item.SlotIndex is >= 3 and <= 231) ||
                (item.Space == 1 && item.SlotIndex <= 104 && item.ItemCount == 1) ||
                (item.Space == 7 && item.SlotIndex <= 237 && item.CreatureUid == 0 &&
                 (item.SlotIndex >= 189 || item.ItemCount == 1));

            if (!validContainer ||
                item.ItemKey == 0 ||
                amounts[i] == 0 ||
                amounts[i] > item.ItemCount ||
                !slots.Add(((uint)item.Space << 16) | item.SlotIndex))
            {
                return StoreItemResult.Invalid;
            }
        }

        using var lockCheck = Prepare(
            "SELECT 1 FROM character_item_locks WHERE character_id=?1 AND item_space=?2 AND slot_index=?3 " +
            "AND (unlock_at=0 OR unlock_at>CAST(strftime('%s','now') AS INTEGER));");
        if (!lockCheck.IsValid)
            return StoreItemResult.DatabaseError;

        for (int i = 0; i < expected.Count; i++)
        {
            CharacterItem item = expected[i];
            lockCheck.Reset();
            lockCheck.BindInt64(1, characterId);
            lockCheck.BindInt(2, item.Space);
            lockCheck.BindInt64(3, item.SlotIndex);
            if (lockCheck.StepRow())
                return StoreItemResult.Invalid;
        }

        using (var money = Prepare(
            "UPDATE characters SET gold=gold-?2,updated_at=CURRENT_TIMESTAMP " +
            "WHERE character_id=?1 AND gold BETWEEN ?2 AND 2147483647;"))
        {
            if (!money.IsValid)
                return StoreItemResult.DatabaseError;
            money.BindInt64(1, characterId);
            money.BindInt64(2, goldCost);
            if (!money.StepDone())
                return StoreItemResult.DatabaseError;
            if (Changes() != 1)
                return StoreItemResult.Invalid;
        }

        Span<byte> socketScratch = stackalloc byte[30];
        for (int i = 0; i < expected.Count; i++)
        {
            CharacterItem item = expected[i];
            using var remove = Prepare(amounts[i] == item.ItemCount
                ? "DELETE FROM character_items WHERE character_id=?1 AND item_space=?11 AND slot_index=?2 " +
                  "AND item_key=?3 AND item_count=?4 AND durability=?5 AND enhance_type=?6 AND enhance_value=?7 AND sealed=?9 AND item_attr=?10 AND expires_at=?12 AND enchant_card=?13 AND creature_uid=0 AND quality_seed=?15 AND avatar_sockets=?16 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));"
                : "UPDATE character_items SET item_count=item_count-?8 WHERE character_id=?1 AND item_space=?11 AND slot_index=?2 " +
                  "AND item_key=?3 AND item_count=?4 AND durability=?5 AND enhance_type=?6 AND enhance_value=?7 AND sealed=?9 AND item_attr=?10 AND expires_at=?12 AND enchant_card=?13 AND creature_uid=0 AND quality_seed=?15 AND avatar_sockets=?16 AND (expires_at=0 OR expires_at>CAST(strftime('%s','now') AS INTEGER));");
            if (!remove.IsValid)
                return StoreItemResult.DatabaseError;

            remove.BindInt64(1, characterId);
            remove.BindInt64(2, item.SlotIndex);
            remove.BindInt64(3, item.ItemKey);
            remove.BindInt64(4, item.ItemCount);
            remove.BindInt64(5, item.Durability);
            remove.BindInt64(6, item.EnhanceType);
            remove.BindInt64(7, item.EnhanceValue);
            remove.BindInt(9, item.Sealed ? 1 : 0);
            remove.BindInt(10, item.ItemAttr);
            remove.BindInt(11, item.Space);
            remove.BindInt64(12, item.ExpiresAt);
            remove.BindInt64(13, item.EnchantCard);
            remove.BindInt64(15, item.QualitySeed);
            remove.BindBlob(16, GetAvatarSocketsSpan(item.AvatarSockets, socketScratch));
            if (amounts[i] != item.ItemCount)
                remove.BindInt64(8, amounts[i]);

            if (!remove.StepDone())
                return StoreItemResult.DatabaseError;
            if (Changes() != 1)
                return StoreItemResult.Invalid;

            CharacterItem taken = item.Clone();
            taken.ItemCount = amounts[i];
            removed.Add(taken);
        }

        using var readMoney = Prepare("SELECT gold FROM characters WHERE character_id=?1;");
        if (!readMoney.IsValid)
            return StoreItemResult.DatabaseError;
        readMoney.BindInt64(1, characterId);
        if (!readMoney.StepRow())
            return StoreItemResult.DatabaseError;
        updatedBalance = readMoney.ColUInt(0);
        return StoreItemResult.Ok;
    }

    /// <summary>
    /// 支持宠物栏全合法流转槽段（0..139 未孵化宠物蛋、140..188 宠物装备、189..237 宠物消耗品，且 CreatureUid == 0）的商业扣减入口。
    /// </summary>
    internal StoreItemResult TradeItemsWithPetSupport(
        long characterId,
        IReadOnlyList<CharacterItem> expected,
        IReadOnlyList<uint> amounts,
        uint goldCost,
        List<CharacterItem> delivered,
        List<CharacterItem> consumed,
        out uint balance,
        AccountTrade owner)
    {
        if (expected is null || !HasExtendedPetContainerItems(expected))
        {
            return TradeItems(characterId, expected ?? [], amounts, [], goldCost, 0, [], delivered, consumed, out balance, owner);
        }

        balance = 0;
        if (owner is null || amounts is null || delivered is null || consumed is null || owner.AccountId <= 0 || characterId <= 0)
            return StoreItemResult.Invalid;

        lock (_mutex)
        {
            owner.FundsFailure = TradeFundsFailure.None;
            if (_db is null)
                return StoreItemResult.DatabaseError;

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            using (var funds = Prepare("SELECT gold FROM characters WHERE character_id=?1 AND account_id=?2;"))
            {
                if (!funds.IsValid)
                    return StoreItemResult.DatabaseError;
                funds.BindInt64(1, characterId);
                funds.BindInt64(2, owner.AccountId);
                if (!funds.StepRow())
                    return StoreItemResult.Invalid;
                if (funds.ColInt64(0) < goldCost)
                {
                    owner.FundsFailure = TradeFundsFailure.Gold;
                    return StoreItemResult.Invalid;
                }
            }

            if (owner.Auction is not null)
            {
                if (expected.Count != 1 || owner.Auction.Cancel || goldCost != owner.Auction.Listing.DepositGold)
                    return StoreItemResult.Invalid;
                if (!CommitAuctionLocked(characterId, owner.Auction))
                    return StoreItemResult.Invalid;
            }
            else if (owner.Mail is null || (ulong)owner.Mail.Gold + owner.Mail.Postage != goldCost)
            {
                return StoreItemResult.Invalid;
            }

            var removed = new List<CharacterItem>(expected.Count);
            StoreItemResult deductResult = DeductCommercialItemsLocked(characterId, expected, amounts, goldCost, removed, out uint updatedBalance);
            if (deductResult != StoreItemResult.Ok)
                return deductResult;

            if (owner.Mail is not null && !CommitPlayerMailLocked(characterId, owner.Mail, removed))
                return StoreItemResult.Invalid;

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            delivered.Clear();
            consumed.Clear();
            consumed.AddRange(removed);
            balance = updatedBalance;
            return StoreItemResult.Ok;
        }
    }

    /// <summary>
    /// 支持宠物栏全合法流转槽段（0..237 且 CreatureUid == 0）的玩家面对面原子交割入口。
    /// </summary>
    internal StoreItemResult ExchangePlayersWithPetSupport(PlayerExchange exchange)
    {
        if (exchange?.Sides is null || exchange.Sides.Length != 2 || exchange.Sides[0] is null || exchange.Sides[1] is null)
            return StoreItemResult.Invalid;

        if (!HasExtendedPetContainerItems(exchange.Sides[0].Expected) &&
            !HasExtendedPetContainerItems(exchange.Sides[1].Expected))
        {
            return ExchangePlayers(exchange);
        }

        lock (_mutex)
        {
            if (_db is null)
                return StoreItemResult.DatabaseError;

            var pendingSides = new PlayerExchangeSide[2];
            for (int s = 0; s < 2; s++)
            {
                PlayerExchangeSide src = exchange.Sides[s];
                if (src.Expected is null || src.Amounts is null || src.Grants is null)
                    return StoreItemResult.Invalid;

                pendingSides[s] = new PlayerExchangeSide
                {
                    Account = src.Account,
                    Character = src.Character,
                    Gold = src.Gold,
                    GoldFeePercent = src.GoldFeePercent,
                    Balance = src.Balance,
                    Expected = src.Expected.Select(static x => x.Clone()).ToList(),
                    Amounts = [.. src.Amounts],
                    Grants = src.Grants.Select(static g => g.Clone()).ToList(),
                    Received = [],
                    Consumed = [],
                };
            }

            if (pendingSides[0].Character == pendingSides[1].Character)
                return StoreItemResult.Invalid;

            foreach (PlayerExchangeSide side in pendingSides)
            {
                if (side.Account <= 0 ||
                    side.Character <= 0 ||
                    side.Gold > int.MaxValue ||
                    side.GoldFeePercent is < 0 or > 100 ||
                    side.Expected.Count != side.Amounts.Count ||
                    side.Expected.Count != side.Grants.Count ||
                    side.Expected.Count > 24)
                {
                    return StoreItemResult.Invalid;
                }

                for (int i = 0; i < side.Expected.Count; i++)
                {
                    CharacterItem item = side.Expected[i];
                    CharacterItem grant = side.Grants[i].Item;
                    if (item is null ||
                        grant is null ||
                        grant.ItemKey != item.ItemKey ||
                        grant.ItemCount != side.Amounts[i] ||
                        grant.Space != item.Space ||
                        grant.Durability != item.Durability ||
                        grant.EnhanceType != item.EnhanceType ||
                        grant.EnhanceValue != item.EnhanceValue ||
                        grant.Sealed != item.Sealed ||
                        grant.ItemAttr != item.ItemAttr ||
                        grant.ExpiresAt != item.ExpiresAt ||
                        grant.EnchantCard != item.EnchantCard ||
                        grant.QualitySeed != item.QualitySeed ||
                        !AvatarSocketsEqual(grant.AvatarSockets, item.AvatarSockets) ||
                        item.CreatureUid != 0 ||
                        grant.CreatureUid != 0)
                    {
                        return StoreItemResult.Invalid;
                    }
                }
            }

            using var tx = BeginWrite();
            if (!tx.Ok)
                return StoreItemResult.DatabaseError;

            foreach (PlayerExchangeSide side in pendingSides)
            {
                using var owner = Prepare("SELECT 1 FROM characters WHERE account_id=?1 AND character_id=?2;");
                if (!owner.IsValid)
                    return StoreItemResult.DatabaseError;
                owner.BindInt64(1, side.Account);
                owner.BindInt64(2, side.Character);
                if (!owner.StepRow())
                    return StoreItemResult.Invalid;
                owner.Reset();

                StoreItemResult removed = DeductCommercialItemsLocked(
                    side.Character, side.Expected, side.Amounts, side.Gold, side.Consumed, out uint afterDebitBalance);
                if (removed != StoreItemResult.Ok)
                    return removed;
                side.Balance = afterDebitBalance;
            }

            for (int i = 0; i < pendingSides.Length; i++)
            {
                PlayerExchangeSide recipient = pendingSides[i];
                PlayerExchangeSide sender = pendingSides[1 - i];
                // s258：活动 29 —— 玩家间交易收款方按自身有效黑名单层数缴纳金币手续费（系统回收）
                uint receivedGold = sender.Gold;
                if (receivedGold > 0 && recipient.GoldFeePercent > 0)
                    receivedGold -= (uint)((ulong)receivedGold * (uint)recipient.GoldFeePercent / 100UL);
                var unused = new List<CharacterItem>();
                StoreItemResult received = TradeItemsLocked(
                    recipient.Character, [], [], [],
                    0, receivedGold, sender.Grants, recipient.Received, unused, out uint finalBalance, null, false);
                if (received != StoreItemResult.Ok)
                    return received;
                recipient.Balance = finalBalance;
            }

            if (!tx.Commit())
                return StoreItemResult.DatabaseError;

            for (int s = 0; s < 2; s++)
            {
                PlayerExchangeSide dst = exchange.Sides[s];
                PlayerExchangeSide committed = pendingSides[s];
                dst.Balance = committed.Balance;
                dst.Received.Clear();
                dst.Received.AddRange(committed.Received);
                dst.Consumed.Clear();
                dst.Consumed.AddRange(committed.Consumed);
            }

            return StoreItemResult.Ok;
        }
    }
}
