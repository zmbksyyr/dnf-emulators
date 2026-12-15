pub(super) const VENDOR_PURCHASE_MIGRATION: &str = "
CREATE TABLE IF NOT EXISTS vendor_purchases(
    character_id INTEGER NOT NULL REFERENCES character_assets(character_id),
    template INTEGER NOT NULL CHECK(template>0),
    used INTEGER NOT NULL CHECK(used>0),
    PRIMARY KEY(character_id,template)
);
PRAGMA user_version = 28;
";

pub(super) const MIGRATION: &str = "
CREATE TABLE IF NOT EXISTS scoped_vendor_purchases(
    scope INTEGER NOT NULL CHECK(scope IN (0,1)),
    owner INTEGER NOT NULL CHECK(owner>0),
    template INTEGER NOT NULL CHECK(template>0),
    period_type INTEGER NOT NULL CHECK(period_type IN (0,1,2)),
    period INTEGER NOT NULL,
    used INTEGER NOT NULL CHECK(used>0),
    PRIMARY KEY(scope,owner,template,period_type)
);
PRAGMA user_version = 30;
";
