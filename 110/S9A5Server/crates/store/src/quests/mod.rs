use crate::{Store, characters, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    accounts::AccountId,
    inventory::Assets,
    quests::{Progress, ProgressRepository},
};
use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};
use std::collections::BTreeMap;

fn load(db: &Connection, account: AccountId, character: u16, id: u32) -> Result<Progress> {
    db.query_row(
        "SELECT p.completed,p.claimed,p.accepted FROM characters c
         LEFT JOIN character_progress p ON p.character_id=c.id AND p.milestone_id=?
         WHERE c.id=? AND c.account=?",
        params![id, character, account.0],
        |row| {
            Ok(Progress {
                completed: row.get::<_, Option<_>>(0)?.unwrap_or_default(),
                claimed: row.get::<_, Option<_>>(1)?.unwrap_or_default(),
                accepted: row.get::<_, Option<_>>(2)?.unwrap_or_default(),
            })
        },
    )
    .optional()?
    .context("角色不存在")
}

fn save(
    db: &Connection,
    account: AccountId,
    character: u16,
    id: u32,
    progress: Progress,
) -> Result<Progress> {
    db.execute(
        "INSERT INTO character_progress(character_id,milestone_id,completed,claimed,accepted)
         VALUES(?,?,?,?,?) ON CONFLICT(character_id,milestone_id) DO UPDATE SET
         completed=excluded.completed,claimed=excluded.claimed,accepted=excluded.accepted",
        params![
            character,
            id,
            progress.completed,
            progress.claimed,
            progress.accepted
        ],
    )?;
    let saved = load(db, account, character, id)?;
    ensure!(saved == progress, "进度写入结果不一致");
    Ok(saved)
}

pub(super) fn load_all(
    db: &Connection,
    account: AccountId,
    character: u16,
    ids: impl IntoIterator<Item = u32>,
) -> Result<BTreeMap<u32, Progress>> {
    ids.into_iter()
        .map(|id| Ok((id, load(db, account, character, id)?)))
        .collect()
}

pub(super) fn advance(
    db: &Connection,
    account: AccountId,
    character: u16,
    milestones: &[(u32, u32, bool)],
) -> Result<bool> {
    let mut changed = false;
    for &(id, target, requires_acceptance) in milestones {
        let before = load(db, account, character, id)?;
        if requires_acceptance && !before.accepted {
            continue;
        }
        let mut after = before;
        after.advance(target);
        if after != before {
            save(db, account, character, id, after)?;
            changed = true;
        }
    }
    Ok(changed)
}

impl Store {
    pub fn quest_progress(
        &self,
        character: u16,
        ids: impl IntoIterator<Item = u32>,
    ) -> Result<BTreeMap<u32, Progress>> {
        let mut db = self.conn()?;
        let tx = db.transaction()?;
        let states = load_all(&tx, self.account_id(), character, ids)?;
        if states.is_empty() {
            crate::accounts::require_role(&tx, self.account_id(), character)?;
        }
        tx.commit()?;
        Ok(states)
    }

    pub fn accept_quest(&self, character: u16, id: u32, requires: Option<u32>) -> Result<Progress> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let mut progress = load(&tx, self.account_id(), character, id)?;
        let prerequisite_met = match requires {
            Some(previous) => load(&tx, self.account_id(), character, previous)?.claimed,
            None => true,
        };
        progress.accept(prerequisite_met)?;
        let progress = save(&tx, self.account_id(), character, id, progress)?;
        tx.commit()?;
        Ok(progress)
    }

    pub fn record_practice<T>(
        &self,
        character: u16,
        milestones: &[(u32, u32, bool)],
        visible: &[u32],
        unlocks: impl IntoIterator<Item = u32>,
        is_collection: impl Fn(u32) -> bool,
        project: impl FnOnce(
            &game::Role,
            &BTreeMap<u32, Progress>,
            &BTreeMap<u32, Progress>,
            Option<&Assets>,
        ) -> Result<T>,
    ) -> Result<Option<T>> {
        if milestones.is_empty() {
            return Ok(None);
        }
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        advance(&tx, self.account_id(), character, milestones)?;
        let packets = if visible.is_empty() {
            None
        } else {
            let role = characters::load_role(&tx, self.account_id(), character)?;
            let states = load_all(&tx, self.account_id(), character, visible.iter().copied())?;
            let unlocks = load_all(&tx, self.account_id(), character, unlocks)?;
            let assets = states
                .iter()
                .any(|(&id, state)| state.accepted && !state.claimed && is_collection(id))
                .then(|| inventory::load(&tx, self.account_id(), character))
                .transpose()?;
            Some(project(&role, &states, &unlocks, assets.as_ref())?)
        };
        tx.commit()?;
        Ok(packets)
    }
}

impl ProgressRepository for Store {
    fn progress(&self, character: u16, id: u32) -> Result<Progress> {
        let db = self.conn()?;
        load(&db, self.account_id(), character, id)
    }

    fn record_progress(
        &self,
        character: u16,
        id: u32,
        edit: impl FnOnce(&mut Progress) -> Result<()>,
    ) -> Result<Progress> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let before = load(&tx, self.account_id(), character, id)?;
        let mut after = before;
        edit(&mut after)?;
        if after != before {
            after = save(&tx, self.account_id(), character, id, after)?;
        }
        tx.commit()?;
        Ok(after)
    }
}

impl Store {
    pub fn claim_progress<T>(
        &self,
        character: u16,
        id: u32,
        revision: i64,
        edit: impl FnOnce(&mut Progress, &mut Assets) -> Result<()>,
        edit_role: Option<impl FnOnce(&mut game::Role, &Assets) -> Result<T>>,
    ) -> Result<(Progress, Assets, Option<(game::Role, T)>)> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let mut progress = load(&tx, self.account_id(), character, id)?;
        let before = inventory::load(&tx, self.account_id(), character)?;
        if progress.claimed {
            tx.commit()?;
            return Ok((progress, before, None));
        }
        ensure!(before.revision == revision, "资产已更新，请重新读取");
        let mut after = before.clone();
        edit(&mut progress, &mut after)?;
        let saved_assets = inventory::save(&tx, self.account_id(), character, before, after)?;
        let saved_progress = save(&tx, self.account_id(), character, id, progress)?;
        let updated = if let Some(edit_role) = edit_role {
            ensure!(saved_progress.claimed, "更新角色需要已交付任务");
            let mut role = characters::load_role(&tx, self.account_id(), character)?;
            let output = edit_role(&mut role, &saved_assets)?;
            ensure!(role.id == character, "角色编号不可变更");
            characters::save_role(&tx, self.account_id(), &role)?;
            Some((role, output))
        } else {
            None
        };
        tx.commit()?;
        Ok((saved_progress, saved_assets, updated))
    }
}
