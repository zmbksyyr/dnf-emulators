use anyhow::{Result, ensure};
use game::{
    accounts::AccountId,
    inventory::Assets,
    shops::{PurchaseCount, PurchaseOwner},
};
use rusqlite::{Connection, params};
use std::collections::BTreeMap;

fn key(account: AccountId, character: u16, owner: PurchaseOwner) -> (u8, u16) {
    match owner {
        PurchaseOwner::Character => (0, character),
        PurchaseOwner::Account => (1, account.0),
    }
}

pub(super) fn load(
    db: &Connection,
    account: AccountId,
    character: u16,
    owner: PurchaseOwner,
) -> Result<BTreeMap<(u32, u8), PurchaseCount>> {
    let (scope, owner) = key(account, character, owner);
    Ok(db.prepare(
        "SELECT template,period_type,period,used FROM scoped_vendor_purchases WHERE scope=? AND owner=?",
    )?.query_map(params![scope, owner], |row| {
        Ok(((row.get(0)?, row.get(1)?), PurchaseCount { period: row.get(2)?, used: row.get(3)? }))
    })?.collect::<rusqlite::Result<_>>()?)
}

fn save(
    db: &Connection,
    account: AccountId,
    character: u16,
    owner: PurchaseOwner,
    before: &BTreeMap<(u32, u8), PurchaseCount>,
    after: &BTreeMap<(u32, u8), PurchaseCount>,
) -> Result<()> {
    ensure!(
        before
            .iter()
            .all(|(key, prior)| after.get(key).is_some_and(|next| {
                next.period > prior.period
                    || (next.period == prior.period && next.used >= prior.used)
            })),
        "商店限购账本不能倒退"
    );
    let (scope, owner) = key(account, character, owner);
    for (&(template, kind), count) in after {
        if before.get(&(template, kind)) != Some(count) {
            db.execute(
                "INSERT INTO scoped_vendor_purchases(scope,owner,template,period_type,period,used)
                 VALUES(?,?,?,?,?,?) ON CONFLICT(scope,owner,template,period_type)
                 DO UPDATE SET period=excluded.period,used=excluded.used",
                params![scope, owner, template, kind, count.period, count.used],
            )?;
        }
    }
    Ok(())
}

pub(crate) fn lifetime(db: &Connection, character: u16) -> Result<BTreeMap<u32, u32>> {
    Ok(db
        .prepare("SELECT template,used FROM vendor_purchases WHERE character_id=?")?
        .query_map([character], |row| Ok((row.get(0)?, row.get(1)?)))?
        .collect::<rusqlite::Result<_>>()?)
}

pub(crate) fn save_purchases(
    tx: &Connection,
    account: AccountId,
    character: u16,
    before: &Assets,
    after: &Assets,
) -> Result<()> {
    for owner in [PurchaseOwner::Character, PurchaseOwner::Account] {
        let previous = before.scoped_purchases(owner);
        let next = after.scoped_purchases(owner);
        if previous != next {
            save(tx, account, character, owner, previous, next)?;
        }
    }
    if after.vendor_purchases != before.vendor_purchases {
        ensure!(
            before.vendor_purchases.iter().all(|(template, used)| {
                after
                    .vendor_purchases
                    .get(template)
                    .is_some_and(|next| next >= used)
            }),
            "累计已购数量不可降低"
        );
        for (&template, &used) in &after.vendor_purchases {
            if before.vendor_purchases.get(&template) != Some(&used) {
                tx.execute(
                    "INSERT INTO vendor_purchases(character_id,template,used) VALUES(?,?,?)
                     ON CONFLICT(character_id,template) DO UPDATE SET used=excluded.used",
                    params![character, template, used],
                )?;
            }
        }
    }
    Ok(())
}
