using Microsoft.Data.Sqlite;

namespace Serve100.Infrastructure.Storage;

// 冒险团（100 国服新版）账号数据。
// 表结构参照 DfoServer 的 client100_adventure_accounts / shop_accounts / shop_purchases，
// 差别只在于本服账号主键是 TEXT（local_entry_accounts.account），不是自增整数。
internal static partial class SqliteSchemaMigrations
{
    private const string AdventureGroupSql="""
        CREATE TABLE local_adventure_accounts (
            account TEXT PRIMARY KEY REFERENCES local_entry_accounts(account),
            group_name TEXT CHECK(group_name IS NULL OR typeof(group_name)='text'),
            created_at_utc TEXT,
            level INTEGER NOT NULL DEFAULT 1 CHECK(typeof(level)='integer' AND level BETWEEN 1 AND 255),
            level_experience INTEGER NOT NULL DEFAULT 0 CHECK(typeof(level_experience)='integer' AND level_experience>=0),
            capsule_charge INTEGER NOT NULL DEFAULT 0 CHECK(typeof(capsule_charge)='integer' AND capsule_charge>=0),
            capsule_period INTEGER NOT NULL DEFAULT 202611 CHECK(typeof(capsule_period)='integer' AND capsule_period BETWEEN 10101 AND 99991231),
            revision INTEGER NOT NULL DEFAULT 0 CHECK(typeof(revision)='integer' AND revision>=0));
        CREATE UNIQUE INDEX idx_local_adventure_group_name
            ON local_adventure_accounts(group_name COLLATE NOCASE) WHERE group_name IS NOT NULL;

        CREATE TABLE local_adventure_points (
            account TEXT PRIMARY KEY REFERENCES local_adventure_accounts(account),
            points0 INTEGER NOT NULL DEFAULT 0 CHECK(typeof(points0)='integer' AND points0>=0),
            points1 INTEGER NOT NULL DEFAULT 0 CHECK(typeof(points1)='integer' AND points1>=0),
            points2 INTEGER NOT NULL DEFAULT 0 CHECK(typeof(points2)='integer' AND points2>=0),
            points3 INTEGER NOT NULL DEFAULT 0 CHECK(typeof(points3)='integer' AND points3>=0),
            points4 INTEGER NOT NULL DEFAULT 0 CHECK(typeof(points4)='integer' AND points4>=0),
            month_bucket INTEGER NOT NULL DEFAULT 202611 CHECK(typeof(month_bucket)='integer' AND month_bucket BETWEEN 101 AND 999912),
            revision INTEGER NOT NULL DEFAULT 0 CHECK(typeof(revision)='integer' AND revision>=0));

        CREATE TABLE local_adventure_purchases (
            account TEXT NOT NULL,
            shop_id INTEGER NOT NULL CHECK(typeof(shop_id)='integer' AND shop_id BETWEEN 0 AND 4),
            item_id INTEGER NOT NULL CHECK(typeof(item_id)='integer' AND item_id BETWEEN 1 AND 2147483647),
            month_bucket INTEGER NOT NULL CHECK(typeof(month_bucket)='integer' AND month_bucket BETWEEN 101 AND 999912),
            purchased_count INTEGER NOT NULL CHECK(typeof(purchased_count)='integer' AND purchased_count BETWEEN 0 AND 4294967295),
            PRIMARY KEY(account,shop_id,item_id,month_bucket),
            FOREIGN KEY(account) REFERENCES local_adventure_accounts(account));
        CREATE INDEX idx_local_adventure_purchases_month
            ON local_adventure_purchases(account,month_bucket);
        """;

    private const string AdventureGroupStateSql="""
        ALTER TABLE local_adventure_accounts ADD COLUMN challenge_category INTEGER NOT NULL DEFAULT 0
            CHECK(typeof(challenge_category)='integer' AND challenge_category BETWEEN 0 AND 65535);
        CREATE TABLE local_adventure_representatives (
            account TEXT NOT NULL REFERENCES local_adventure_accounts(account),
            job INTEGER NOT NULL CHECK(typeof(job)='integer' AND job BETWEEN 0 AND 15),
            packed_grow INTEGER NOT NULL CHECK(typeof(packed_grow)='integer' AND packed_grow BETWEEN 0 AND 255),
            group_tag INTEGER NOT NULL CHECK(typeof(group_tag)='integer' AND group_tag BETWEEN 0 AND 19),
            character_id INTEGER NOT NULL CHECK(typeof(character_id)='integer' AND character_id BETWEEN 1 AND 4294967295),
            revision INTEGER NOT NULL DEFAULT 0 CHECK(typeof(revision)='integer' AND revision>=0),
            PRIMARY KEY(account,job,packed_grow),
            UNIQUE(account,character_id));
        CREATE TABLE local_adventure_collection_items (
            account TEXT NOT NULL REFERENCES local_adventure_accounts(account),
            box_index INTEGER NOT NULL CHECK(typeof(box_index)='integer' AND box_index BETWEEN 1 AND 255),
            slot_index INTEGER NOT NULL CHECK(typeof(slot_index)='integer' AND slot_index BETWEEN 0 AND 65535),
            item_id INTEGER NOT NULL CHECK(typeof(item_id)='integer' AND item_id BETWEEN 1 AND 2147483647),
            item_json TEXT NOT NULL CHECK(json_valid(item_json)),
            PRIMARY KEY(account,box_index,slot_index),
            UNIQUE(account,item_id));
        """;
}
