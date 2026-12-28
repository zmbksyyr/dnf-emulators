use crate::{Store, characters, inventory};
use anyhow::{Context, Result, ensure};
use game::{
    accounts::AccountId,
    inventory::Assets,
    quests::{Progress, ProgressRepository},
};
use rusqlite::{Connection, OptionalExtension, Transaction, params};
use std::collections::BTreeMap;

pub(super) fn load(db: &Connection, account: AccountId, character: u16, id: u32) -> Result<Progress> {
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
    let mut states: BTreeMap<_, _> = ids
        .into_iter()
        .map(|id| (id, Progress::default()))
        .collect();
    // The left join distinguishes an empty quest book from a missing or foreign character.
    let mut query = db.prepare_cached(
        "SELECT p.milestone_id,p.completed,p.claimed,p.accepted FROM characters c
         LEFT JOIN character_progress p ON p.character_id=c.id
         WHERE c.id=? AND c.account=?",
    )?;
    let mut rows = query.query(params![character, account.0])?;
    let mut found = false;
    while let Some(row) = rows.next()? {
        found = true;
        if let Some(id) = row.get::<_, Option<u32>>(0)?
            && let Some(progress) = states.get_mut(&id)
        {
            *progress = Progress {
                completed: row.get(1)?,
                claimed: row.get(2)?,
                accepted: row.get(3)?,
            };
        }
    }
    ensure!(found, "角色不存在");
    Ok(states)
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
        let db = self.conn()?;
        load_all(&db, self.account_id(), character, ids)
    }

    /// Build dependent replies in the same transaction before committing the changes.
    pub fn with_quest<T>(
        &self,
        character: u16,
        action: impl FnOnce(&QuestTransaction<'_>) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            action(&QuestTransaction {
                tx,
                store: self,
                scope: self.asset_scope(),
                character,
            })
        })
    }

    pub fn accept_quest(&self, character: u16, id: u32, requires: Option<u32>) -> Result<Progress> {
        self.with_quest(character, |tx| tx.accept_quest(id, requires))
    }

    pub fn record_practice<T>(
        &self,
        character: u16,
        milestones: &[(u32, u32, bool)],
        visible: &[u32],
        history: impl IntoIterator<Item = u32>,
        needs_assets: impl FnOnce(&game::Role, &BTreeMap<u32, Progress>) -> bool,
        project: impl FnOnce(&game::Role, BTreeMap<u32, Progress>, Option<&Assets>) -> Result<T>,
    ) -> Result<Option<T>> {
        if milestones.is_empty() {
            return Ok(None);
        }
        self.write(|tx| {
            advance(tx, self.account_id(), character, milestones)?;
            let packets = if visible.is_empty() {
                None
            } else {
                let role = characters::load_role(tx, self.account_id(), character)?;
                let states = load_all(
                    tx,
                    self.account_id(),
                    character,
                    visible.iter().copied().chain(history),
                )?;
                let assets = needs_assets(&role, &states)
                    .then(|| inventory::load(tx, self.asset_scope(), character))
                    .transpose()?;
                Some(project(&role, states, assets.as_ref())?)
            };
            Ok(packets)
        })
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
        self.with_quest(character, |tx| tx.record_progress(id, edit))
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
        self.with_quest(character, |tx| {
            tx.claim_progress(id, revision, edit, edit_role)
        })
    }
}

pub struct QuestTransaction<'a> {
    tx: &'a Transaction<'a>,
    store: &'a Store,
    scope: inventory::AssetScope,
    character: u16,
}

impl QuestTransaction<'_> {
    pub fn now_secs(&self) -> u64 {
        self.scope.now_secs
    }

    pub fn role(&self) -> Result<game::Role> {
        characters::load_role(self.tx, self.scope.account, self.character)
    }

    pub fn assets(&self) -> Result<Assets> {
        inventory::load(self.tx, self.scope, self.character)
    }

    /// 资产变动影响任务资格时，在同一事务中读回变动结果并预检任务书。
    pub fn edit_assets(
        &self,
        revision: i64,
        edit: impl FnOnce(&mut Assets) -> Result<()>,
    ) -> Result<Assets> {
        inventory::edit_at_revision(self.tx, self.scope, self.character, revision, edit)
    }

    pub fn quest_progress(
        &self,
        ids: impl IntoIterator<Item = u32>,
    ) -> Result<BTreeMap<u32, Progress>> {
        load_all(self.tx, self.scope.account, self.character, ids)
    }

    pub fn accept_quest(&self, id: u32, requires: Option<u32>) -> Result<Progress> {
        let mut progress = load(self.tx, self.scope.account, self.character, id)?;
        let prerequisite_met = match requires {
            Some(previous) => load(self.tx, self.scope.account, self.character, previous)?.claimed,
            None => true,
        };
        progress.accept(prerequisite_met)?;
        let progress = save(self.tx, self.scope.account, self.character, id, progress)?;
        Ok(progress)
    }

    pub fn record_progress(
        &self,
        id: u32,
        edit: impl FnOnce(&mut Progress) -> Result<()>,
    ) -> Result<Progress> {
        let before = load(self.tx, self.scope.account, self.character, id)?;
        let mut after = before;
        edit(&mut after)?;
        if after != before {
            after = save(self.tx, self.scope.account, self.character, id, after)?;
        }
        Ok(after)
    }

    pub fn claim_progress<T>(
        &self,
        id: u32,
        revision: i64,
        edit: impl FnOnce(&mut Progress, &mut Assets) -> Result<()>,
        edit_role: Option<impl FnOnce(&mut game::Role, &Assets) -> Result<T>>,
    ) -> Result<(Progress, Assets, Option<(game::Role, T)>)> {
        let mut progress = load(self.tx, self.scope.account, self.character, id)?;
        if progress.claimed {
            return Ok((progress, self.assets()?, None));
        }
        let saved_assets = self.edit_assets(revision, |assets| edit(&mut progress, assets))?;
        let saved_progress = save(self.tx, self.scope.account, self.character, id, progress)?;
        let updated = if let Some(edit_role) = edit_role {
            ensure!(saved_progress.claimed, "更新角色需要已交付任务");
            let mut role = self.store.skill_role(self.tx, self.character)?;
            let output = edit_role(&mut role, &saved_assets)?;
            ensure!(role.id == self.character, "角色编号不可变更");
            characters::save_role(self.tx, self.scope.account, &role)?;
            Some((role, output))
        } else {
            None
        };
        Ok((saved_progress, saved_assets, updated))
    }
}
