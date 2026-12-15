use crate::{Store, accounts, characters, inventory, quests};
use anyhow::{Context, Result, ensure};
use game::{Role, accounts::AccountId, dungeons::Run, inventory::Assets, quests::Progress};
use rusqlite::{Connection, TransactionBehavior, params};
use std::collections::BTreeMap;

fn replace_run(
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
    ensure!(changed == 1, "单人副本存档已变化");
    Ok(())
}

impl Store {
    pub fn has_pending_tutorial_or_solo(
        path: &std::path::Path,
        account: AccountId,
    ) -> Result<bool> {
        let db = Connection::open_with_flags(path, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)?;
        Ok(db.query_row(
            "SELECT EXISTS(SELECT 1 FROM characters
                WHERE account=?1 AND json_extract(state,'$.pending_tutorial') IS NOT NULL)
                OR EXISTS(SELECT 1 FROM solo_runs r JOIN characters c ON c.id=r.character_id
                          WHERE c.account=?1)",
            [account.0],
            |row| row.get(0),
        )?)
    }

    pub fn solo_run(&self, character: u16, dungeon: u32) -> Result<Option<Run>> {
        let state: Option<String> = self.conn()?.query_row(
            "SELECT r.state FROM characters c LEFT JOIN solo_runs r ON r.character_id=c.id AND r.dungeon_id=?1
             WHERE c.id=?2 AND c.account=?3",
            params![dungeon, character, self.account_id().0],
            |row| row.get(0),
        )?;
        state
            .map(|state| Ok(serde_json::from_str(&state)?))
            .transpose()
    }

    pub fn checkpoint_solo(
        &self,
        character: u16,
        before: Option<&Run>,
        next: Option<&Run>,
    ) -> Result<()> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        replace_run(&tx, self.account_id(), character, before, next)?;
        tx.commit()?;
        Ok(())
    }

    pub fn revive_solo_with_coin<T>(
        &self,
        character: u16,
        before: &Run,
        next: &Run,
        project: impl FnOnce(u32) -> Result<T>,
    ) -> Result<T> {
        ensure!(
            before.loaded
                && before.dead
                && before.cleared.is_none()
                && next.loaded
                && !next.dead
                && next.cleared.is_none()
                && before.id == next.id
                && before.room == next.room
                && before.current_map() == next.current_map(),
            "单人副本复活状态无效"
        );
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let wallet = inventory::load(&tx, self.account_id(), character)?;
        let mut remaining = wallet.clone();
        remaining.revival_coins = wallet
            .revival_coins
            .checked_sub(1)
            .context("复活币余额不足")?;
        replace_run(&tx, self.account_id(), character, Some(before), Some(next))?;
        let saved = inventory::save(&tx, self.account_id(), character, wallet, remaining)?;
        let output = project(saved.revival_coins)?;
        tx.commit()?;
        Ok(output)
    }

    pub fn finish_tutorial<T>(
        &self,
        character: u16,
        before: &Run,
        complete: impl FnOnce(&mut Role) -> Result<T>,
    ) -> Result<T> {
        ensure!(
            before.loaded && before.cleared.is_some(),
            "职业教程尚未清场"
        );
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let mut role = characters::load_role(&tx, self.account_id(), character)?;
        ensure!(
            role.pending_tutorial == Some(before.dungeon_id()),
            "当前角色没有此教程"
        );
        replace_run(&tx, self.account_id(), character, Some(before), None)?;
        role.pending_tutorial = None;
        let result = complete(&mut role)?;
        ensure!(role.id == character, "角色编号不可变更");
        characters::save_role(&tx, self.account_id(), &role)?;
        tx.commit()?;
        Ok(result)
    }

    pub fn settle_solo<T>(
        &self,
        character: u16,
        before: &Run,
        next: &Run,
        award: impl FnOnce(&mut Role) -> Result<T>,
    ) -> Result<(Role, T)> {
        ensure!(
            !before.settled && before.cleared.is_some() && next.settled && before.id == next.id,
            "单人副本结算状态无效"
        );
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        replace_run(&tx, self.account_id(), character, Some(before), Some(next))?;
        let mut role = characters::load_role(&tx, self.account_id(), character)?;
        let output = award(&mut role)?;
        ensure!(role.id == character, "角色编号不可变更");
        characters::save_role(&tx, self.account_id(), &role)?;
        tx.commit()?;
        Ok((role, output))
    }

    pub fn checkpoint_solo_with_progress<T>(
        &self,
        character: u16,
        before: &Run,
        next: &Run,
        milestones: &[(u32, u32, bool)],
        visible_quests: &[u32],
        has_collection_rewards: bool,
        award: Option<impl FnOnce(&mut Role) -> Result<T>>,
        is_collection: impl Fn(u32) -> bool,
        grant: impl FnOnce(&BTreeMap<u32, Progress>, &mut Assets) -> Result<()>,
        project: impl FnOnce(&BTreeMap<u32, Progress>, Option<(&Assets, &Assets)>) -> Result<T>,
    ) -> Result<(Option<(Role, T)>, Option<T>)> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        replace_run(&tx, self.account_id(), character, Some(before), Some(next))?;
        let advanced = quests::advance(&tx, self.account_id(), character, milestones)?;
        let output = if advanced || has_collection_rewards {
            let states = quests::load_all(
                &tx,
                self.account_id(),
                character,
                visible_quests.iter().copied(),
            )?;
            let active_collection = states
                .iter()
                .any(|(&id, state)| state.accepted && !state.claimed && is_collection(id));
            if active_collection {
                let before = inventory::load(&tx, self.account_id(), character)?;
                let mut next = before.clone();
                grant(&states, &mut next)?;
                let changed = next != before;
                let saved =
                    inventory::save(&tx, self.account_id(), character, before.clone(), next)?;
                (advanced || changed)
                    .then(|| project(&states, Some((&before, &saved))))
                    .transpose()?
            } else if advanced && !visible_quests.is_empty() {
                Some(project(&states, None)?)
            } else {
                None
            }
        } else {
            None
        };
        let growth = if let Some(award) = award {
            let mut role = characters::load_role(&tx, self.account_id(), character)?;
            let packets = award(&mut role)?;
            ensure!(role.id == character, "角色编号不可变更");
            characters::save_role(&tx, self.account_id(), &role)?;
            Some((role, packets))
        } else {
            None
        };
        tx.commit()?;
        Ok((growth, output))
    }
    pub fn collect_solo_drop<T>(
        &self,
        character: u16,
        run: &Run,
        next: &Run,
        ground_key: u32,
        grant: impl FnOnce(&mut Assets, &game::Role) -> Result<T>,
    ) -> Result<T> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let before = inventory::load(&tx, self.account_id(), character)?;
        let role = characters::load_role(&tx, self.account_id(), character)?;
        let inserted = tx.execute(
            "INSERT INTO solo_drop_receipts VALUES(?,?,?)
             ON CONFLICT(character_id,run_id,ground_key) DO NOTHING",
            params![character, run.id.to_le_bytes(), ground_key],
        )?;
        ensure!(inserted == 1, "该掉落已拾取");
        let mut after = before.clone();
        let output = grant(&mut after, &role)?;
        inventory::save(&tx, self.account_id(), character, before, after)?;
        replace_run(&tx, self.account_id(), character, Some(run), Some(next))?;
        tx.commit()?;
        Ok(output)
    }
}
