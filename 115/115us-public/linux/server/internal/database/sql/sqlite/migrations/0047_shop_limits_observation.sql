-- >>> [115US-NEW:activity-core] P2 shop limits + daily observation
-- 1) account_shop_limits: period_type 1=weekly, 2=monthly, 3=permanent.
--    The P1 table only allowed (1,2); rebuild it once so permanent rules can
--    be recorded without changing the meaning of existing keys.
ALTER TABLE account_shop_limits RENAME TO account_shop_limits_p2_old;
CREATE TABLE account_shop_limits (
 account_id  BIGINT  NOT NULL,
 shop_id     INTEGER NOT NULL,
 template    INTEGER NOT NULL,
 period_type INTEGER NOT NULL CHECK(period_type IN (1,2,3)),
 period_key  TEXT    NOT NULL,
 bought      INTEGER NOT NULL DEFAULT 0 CHECK(bought>=0),
 updated_at  TEXT    NOT NULL,
 PRIMARY KEY (account_id, shop_id, template, period_type, period_key)
);
INSERT INTO account_shop_limits (account_id, shop_id, template, period_type, period_key, bought, updated_at)
 SELECT account_id, shop_id, template, period_type, period_key, bought, updated_at
 FROM account_shop_limits_p2_old;
DROP TABLE account_shop_limits_p2_old;

-- 2) Daily aggregates. day is the UTC+8 natural day (crystal.DayKey), the same
--    zone used by crystal.WeekKey. metric/position/key form the dimension tuple.
CREATE TABLE IF NOT EXISTS daily_metrics (
 day      TEXT    NOT NULL,
 metric   TEXT    NOT NULL,
 position TEXT    NOT NULL DEFAULT '',
 key      INTEGER NOT NULL DEFAULT 0,
 count    INTEGER NOT NULL DEFAULT 0 CHECK(count>=0),
 PRIMARY KEY (day, metric, position, key)
);
CREATE INDEX IF NOT EXISTS idx_daily_metrics_metric_day ON daily_metrics(metric, day);
-- <<< [115US-NEW:activity-core]
