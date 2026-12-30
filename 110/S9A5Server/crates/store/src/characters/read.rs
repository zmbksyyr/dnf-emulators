use super::RosterEntry;
use anyhow::{Context, Result, ensure};
use game::{Role, accounts::AccountId, equipment::EquippedEnhancement};
use rusqlite::{Connection, OptionalExtension};
use std::collections::BTreeMap;

pub(super) fn roster_layout(db: &Connection, account: AccountId) -> Result<Vec<(u16, Option<u8>, u8)>> {
    let mut statement = db.prepare(
        "SELECT id,roster_order,roster_showcase FROM characters WHERE account=?
         ORDER BY roster_showcase != 0,
                  CASE WHEN roster_showcase=0 THEN coalesce(roster_order,65536+slot)
                       ELSE roster_showcase END,slot",
    )?;
    Ok(statement.query_map([account.0], |row| Ok((row.get(0)?, row.get(1)?, row.get(2)?)))?
        .collect::<rusqlite::Result<_>>()?)
}

pub(super) fn roster(db: &Connection, account: AccountId) -> Result<Vec<(u16, Role)>> {
    let mut statement =
        db.prepare("SELECT slot,state,id FROM characters WHERE account=? ORDER BY slot")?;
    statement
        .query_map([account.0], |row| {
            Ok((
                row.get::<_, u16>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, u16>(2)?,
            ))
        })?
        .map(|row| {
            let (slot, state, id) = row?;
            Ok((slot, decode_role(id, &state)?))
        })
        .collect()
}

pub(super) fn roster_assets(db: &Connection, account: AccountId) -> Result<Vec<RosterEntry>> {
    let mut equipped = BTreeMap::<u16, Vec<_>>::new();
    let mut query = db.prepare_cached(
        "SELECT i.character_id,i.template,i.metadata FROM characters c
         JOIN character_items i ON i.character_id=c.id
         WHERE c.account=? AND i.container IN (1,10)
         ORDER BY i.character_id,i.container,i.slot",
    )?;
    let mut rows = query.query([account.0])?;
    while let Some(row) = rows.next()? {
        let metadata: String = row.get(2)?;
        equipped
            .entry(row.get(0)?)
            .or_default()
            .push(EquippedEnhancement::from_metadata(
                row.get(1)?,
                &serde_json::from_str(&metadata)?,
            ));
    }
    let mut rows: BTreeMap<_, _> = roster(db, account)?.into_iter()
        .map(|(slot, role)| (role.id, (slot, role))).collect();
    roster_layout(db, account)?.into_iter().map(|(id, _, showcase)| {
        let (slot, role) = rows.remove(&id).context("名册角色不存在")?;
        Ok((slot, role, equipped.remove(&id).unwrap_or_default(), showcase))
    }).collect()
}

fn decode_role(id: u16, state: &str) -> Result<Role> {
    let role: Role = serde_json::from_str(state)?;
    ensure!(role.id == id, "存档角色编号不匹配");
    Ok(role)
}

pub(crate) fn load_role(db: &Connection, account: AccountId, id: u16) -> Result<Role> {
    let raw: String = db
        .query_row(
            "SELECT state FROM characters WHERE id=? AND account=?",
            [id, account.0],
            |row| row.get(0),
        )
        .optional()?
        .context("unknown role")?;
    decode_role(id, &raw)
}

pub(super) fn role_at_slot(db: &Connection, account: AccountId, slot: u16) -> Result<Role> {
    let (id, state): (u16, String) = db
        .query_row(
            "SELECT id,state FROM characters WHERE account=? AND slot=?",
            [account.0, slot],
            |row| Ok((row.get(0)?, row.get(1)?)),
        )
        .optional()?
        .context("角色槽不存在")?;
    decode_role(id, &state)
}
