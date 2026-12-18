use crate::{StoreError, accounts};
use anyhow::{Result, ensure};
use game::{accounts::AccountId, dungeons::Run};
use rusqlite::{Connection, Transaction, params};

pub(super) fn has_pending_tutorial_or_solo(db: &Connection, account: AccountId) -> Result<bool> {
    Ok(db.query_row(
        "SELECT EXISTS(SELECT 1 FROM characters
                WHERE account=?1 AND json_extract(state,'$.pending_tutorial') IS NOT NULL)
                OR EXISTS(SELECT 1 FROM solo_runs r JOIN characters c ON c.id=r.character_id
                          WHERE c.account=?1)",
        [account.0],
        |row| row.get(0),
    )?)
}

pub(super) fn run_state(
    db: &Connection,
    account: AccountId,
    character: u16,
    dungeon: u32,
) -> Result<Option<String>> {
    db.query_row(
        "SELECT r.state FROM characters c LEFT JOIN solo_runs r ON r.character_id=c.id AND r.dungeon_id=?1
             WHERE c.id=?2 AND c.account=?3",
        params![dungeon, character, account.0],
        |row| row.get(0),
    )
    .map_err(Into::into)
}

pub(super) fn decode_run(state: Option<String>) -> Result<Option<Run>> {
    state
        .map(|state| Ok(serde_json::from_str(&state)?))
        .transpose()
}

pub(super) fn replace_run(
    db: &Connection,
    account: AccountId,
    character: u16,
    before: Option<&Run>,
    next: Option<&Run>,
) -> Result<()> {
    accounts::require_role(db, account, character)?;
    let changed = match (before, next) {
        (None, Some(next)) => db.execute(
            "INSERT INTO solo_runs SELECT id, ?, ? FROM characters WHERE id=? AND account=?
             ON CONFLICT(character_id,dungeon_id) DO NOTHING",
            params![
                next.dungeon_id(),
                serde_json::to_string(next)?,
                character,
                account.0
            ],
        )?,
        (Some(before), Some(next)) => {
            ensure!(before.dungeon_id() == next.dungeon_id(), "副本存档归属变化");
            db.execute(
                "UPDATE solo_runs SET state=? WHERE character_id=? AND dungeon_id=? AND state=?",
                params![
                    serde_json::to_string(next)?,
                    character,
                    before.dungeon_id(),
                    serde_json::to_string(before)?
                ],
            )?
        }
        (Some(before), None) => db.execute(
            "DELETE FROM solo_runs WHERE character_id=? AND dungeon_id=? AND state=?",
            params![
                character,
                before.dungeon_id(),
                serde_json::to_string(before)?
            ],
        )?,
        (None, None) => return Ok(()),
    };
    ensure!(changed == 1, StoreError::SoloRunChanged);
    Ok(())
}

pub(super) fn record_pickup(
    tx: &Transaction<'_>,
    character: u16,
    run_id: u64,
    ground_key: u32,
) -> Result<()> {
    let inserted = tx.execute(
        "INSERT INTO solo_drop_receipts VALUES(?,?,?)
             ON CONFLICT(character_id,run_id,ground_key) DO NOTHING",
        params![character, run_id.to_le_bytes(), ground_key],
    )?;
    ensure!(inserted == 1, "该掉落已拾取");
    Ok(())
}
