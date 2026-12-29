-- 同一来源只托管一次。结清后保留原报价和领取收据，允许已结清的一方删角。
CREATE TABLE auction_orders(
    source TEXT NOT NULL PRIMARY KEY CHECK(length(trim(source)) > 0),
    seller INTEGER NOT NULL CHECK(seller BETWEEN 1 AND 65535),
    offer TEXT NOT NULL,
    item TEXT NOT NULL,
    total INTEGER NOT NULL CHECK(total BETWEEN 1 AND 4294967295),
    expires_at INTEGER NOT NULL CHECK(expires_at > 0),
    state TEXT NOT NULL CHECK(state IN ('open','sold','cancelled','expired')),
    buyer INTEGER CHECK(buyer BETWEEN 1 AND 65535 AND buyer <> seller),
    sold_at INTEGER CHECK(sold_at >= 0 AND sold_at < expires_at),
    item_claimed INTEGER NOT NULL DEFAULT 0 CHECK(item_claimed IN (0,1)),
    gold_claimed INTEGER NOT NULL DEFAULT 0 CHECK(gold_claimed IN (0,1)),
    CHECK((state='sold') = (buyer IS NOT NULL)),
    CHECK((state='sold') = (sold_at IS NOT NULL)),
    CHECK(state='sold' OR gold_claimed=0),
    CHECK(state<>'open' OR item_claimed=0)
);
CREATE INDEX auction_orders_seller ON auction_orders(seller,state,expires_at);
CREATE INDEX auction_orders_buyer ON auction_orders(buyer) WHERE buyer IS NOT NULL;
CREATE INDEX auction_orders_open ON auction_orders(expires_at,source) WHERE state='open';
CREATE INDEX auction_orders_history ON auction_orders(json_extract(offer,'$.template'),sold_at DESC,source)
    WHERE state='sold';

-- 收藏按角色及模板去重，删除角色时不影响其他角色收藏和已有成交收据。
CREATE TABLE auction_favorites(
    id INTEGER PRIMARY KEY,
    character_id INTEGER NOT NULL REFERENCES characters(id) ON DELETE CASCADE,
    template INTEGER NOT NULL CHECK(template BETWEEN 1 AND 4294967295),
    UNIQUE(character_id,template)
);

PRAGMA user_version = 7;
