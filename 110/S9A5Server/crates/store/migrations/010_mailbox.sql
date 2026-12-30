-- 客户端可见信件。既有单件账本保留物品和终态，未提供展示资料的旧信不生成记录。
CREATE TABLE mailbox_letters(
    id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 2305843009213693951),
    sender INTEGER NOT NULL CHECK(sender BETWEEN 0 AND 65535),
    recipient INTEGER NOT NULL CHECK(recipient BETWEEN 1 AND 65535 AND recipient<>sender),
    source TEXT NOT NULL CHECK(length(CAST(source AS BLOB)) BETWEEN 1 AND 128),
    sender_code INTEGER NOT NULL CHECK(sender_code BETWEEN 0 AND 4294967295),
    sender_name BLOB NOT NULL CHECK(length(sender_name) BETWEEN 1 AND 255),
    recipient_name BLOB NOT NULL CHECK(length(recipient_name)<=255),
    message BLOB NOT NULL CHECK(length(message)<=65535),
    display_time INTEGER NOT NULL CHECK(display_time BETWEEN 0 AND 4294967295),
    expires_at INTEGER NOT NULL CHECK(expires_at>0),
    business_day INTEGER NOT NULL CHECK(business_day>=0),
    postage INTEGER NOT NULL CHECK(postage BETWEEN 0 AND 4294967295),
    opened INTEGER NOT NULL DEFAULT 0 CHECK(opened IN (0,1)),
    saved INTEGER NOT NULL DEFAULT 0 CHECK(saved IN (0,1) AND saved<=opened),
    return_opened INTEGER NOT NULL DEFAULT 0 CHECK(return_opened IN (0,1)),
    return_saved INTEGER NOT NULL DEFAULT 0 CHECK(return_saved IN (0,1) AND return_saved<=return_opened),
    hidden INTEGER NOT NULL DEFAULT 0 CHECK(hidden IN (0,1)),
    return_hidden INTEGER NOT NULL DEFAULT 0 CHECK(return_hidden IN (0,1)),
    UNIQUE(sender,recipient,source)
);
CREATE UNIQUE INDEX mailbox_outgoing ON mailbox_letters(source) WHERE sender<>0;
CREATE INDEX mailbox_inbox ON mailbox_letters(recipient,hidden,expires_at);
CREATE INDEX mailbox_quota ON mailbox_letters(sender,business_day);
CREATE INDEX mailbox_returns ON mailbox_letters(sender,return_hidden,expires_at);

-- 每件附件只有一个权属来源。物品使用原有单据状态，独立金币附件自带状态。
CREATE TABLE mailbox_parts(
    id INTEGER PRIMARY KEY AUTOINCREMENT CHECK(id BETWEEN 1 AND 2305843009213693951),
    letter INTEGER NOT NULL REFERENCES mailbox_letters(id) ON DELETE CASCADE,
    system_owner INTEGER,
    system_source TEXT,
    player_source TEXT UNIQUE REFERENCES player_mail(source),
    gold INTEGER NOT NULL DEFAULT 0 CHECK(gold BETWEEN 0 AND 4294967295),
    gold_state TEXT CHECK(gold_state IN ('pending','claimed','expired','returning','returned')),
    FOREIGN KEY(system_owner,system_source) REFERENCES system_mail(character_id,source) ON DELETE CASCADE,
    UNIQUE(system_owner,system_source),
    CHECK((system_owner IS NOT NULL)=(system_source IS NOT NULL)),
    CHECK((gold>0)=(gold_state IS NOT NULL)),
    CHECK((system_source IS NOT NULL)+(player_source IS NOT NULL)+(gold>0)=1)
);
CREATE INDEX mailbox_by_letter ON mailbox_parts(letter,id);
CREATE INDEX mailbox_gold_due ON mailbox_parts(gold_state,letter) WHERE gold_state='pending';

PRAGMA user_version = 10;
