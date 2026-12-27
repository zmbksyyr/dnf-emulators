mod persistence;

use crate::{Store, characters, inventory, quests};
use anyhow::{Result, ensure};
use game::dungeons::experience::Experience;
use game::{Role, accounts::AccountId, dungeons::Run, inventory::Assets, quests::Progress};
use persistence::replace_run;
use std::collections::BTreeMap;

/// 仅升级时使用当前战局事务内的任务进度，避免重入仓储或读取旧快照。
pub struct BattleQuests<'a> {
    db: &'a rusqlite::Connection,
    scope: inventory::AssetScope,
    character: u16,
}

impl BattleQuests<'_> {
    pub fn progress(&self, ids: impl IntoIterator<Item = u32>) -> Result<BTreeMap<u32, Progress>> {
        quests::load_all(self.db, self.scope.account, self.character, ids)
    }

    pub fn assets(&self) -> Result<Assets> {
        inventory::load(self.db, self.scope, self.character)
    }
}

fn award_experience<T>(
    tx: &rusqlite::Transaction<'_>,
    scope: inventory::AssetScope,
    character: u16,
    ledger: &mut Experience,
    read_equipment: bool,
    award: impl FnOnce(&mut Role, &mut Experience, &[(u8, u32)], BattleQuests<'_>) -> Result<T>,
) -> Result<(Role, T)> {
    let account = scope.account;
    let mut role = characters::load_role(tx, account, character)?;
    let mut worn = Vec::new();
    if read_equipment {
        let mut query = tx.prepare_cached(
            "SELECT slot,template FROM character_items WHERE character_id=? AND container=1 AND quantity=1"
        )?;
        for row in query.query_map([character], |r| Ok((r.get(0)?, r.get(1)?)))? {
            worn.push(row?);
        }
    }
    let previous = role.experience;
    let output = award(
        &mut role,
        ledger,
        &worn,
        BattleQuests {
            db: tx,
            scope,
            character,
        },
    )?;
    ensure!(role.id == character, "角色编号不可变更");
    if role.experience != previous {
        characters::save_role(tx, account, &role)?;
    }
    Ok((role, output))
}

impl Store {
    pub fn has_pending_tutorial_or_solo(
        path: &std::path::Path,
        account: AccountId,
    ) -> Result<bool> {
        let db = crate::database::open_read_only(path)?;
        persistence::has_pending_tutorial_or_solo(&db, account)
    }

    pub fn solo_run(&self, character: u16, dungeon: u32) -> Result<Option<Run>> {
        // 取出原文后即释放连接锁，反序列化不占用连接。
        let state = persistence::run_state(&*self.conn()?, self.account_id(), character, dungeon)?;
        persistence::decode_run(state)
    }

    pub fn checkpoint_solo(
        &self,
        character: u16,
        before: Option<&Run>,
        next: Option<&Run>,
    ) -> Result<()> {
        self.write(|tx| replace_run(tx, self.account_id(), character, before, next))
    }

    pub fn revive_solo_with_coin<T>(
        &self,
        character: u16,
        before: &Run,
        next: &Run,
        project: impl FnOnce(u32) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let scope = self.asset_scope();
            let wallet = inventory::load(tx, scope, character)?;
            let mut remaining = wallet.clone();
            before.charge_revival(next, &mut remaining)?;
            replace_run(tx, self.account_id(), character, Some(before), Some(next))?;
            let saved = inventory::save(tx, scope, character, wallet, remaining)?;
            project(saved.revival_coins)
        })
    }

    pub fn finish_tutorial<T>(
        &self,
        character: u16,
        before: &Run,
        complete: impl FnOnce(&mut Role) -> Result<T>,
    ) -> Result<T> {
        self.finish_solo(character, before, |role| {
            before.finish_tutorial(role)?;
            complete(role)
        })
    }

    /// 角色落点与本次战局一同提交，旧战局已变化时两者都不写入。
    pub fn finish_solo<T>(
        &self,
        character: u16,
        before: &Run,
        complete: impl FnOnce(&mut Role) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let mut role = characters::load_role(tx, self.account_id(), character)?;
            replace_run(tx, self.account_id(), character, Some(before), None)?;
            let result = complete(&mut role)?;
            ensure!(role.id == character, "角色编号不可变更");
            characters::save_role(tx, self.account_id(), &role)?;
            Ok(result)
        })
    }

    pub fn settle_solo<T>(
        &self,
        character: u16,
        before: &Run,
        next: &mut Run,
        read_equipment: bool,
        award: impl FnOnce(&mut Role, &mut Experience, &[(u8, u32)], BattleQuests<'_>) -> Result<T>,
    ) -> Result<(Role, T)> {
        before.require_new_settlement(next)?;
        self.write(|tx| {
            let result = award_experience(
                tx,
                self.asset_scope(),
                character,
                &mut next.experience,
                read_equipment,
                award,
            )?;
            replace_run(tx, self.account_id(), character, Some(before), Some(next))?;
            Ok(result)
        })
    }

    pub fn checkpoint_solo_with_progress<T>(
        &self,
        character: u16,
        before: &Run,
        next: &mut Run,
        milestones: &[(u32, u32, bool)],
        visible_quests: &[u32],
        has_collection_rewards: bool,
        read_equipment: bool,
        award: Option<
            impl FnOnce(&mut Role, &mut Experience, &[(u8, u32)], BattleQuests<'_>) -> Result<T>,
        >,
        is_collection: impl Fn(u32) -> bool,
        grant: impl FnOnce(&Run, &BTreeMap<u32, Progress>, &mut Assets) -> Result<()>,
        project: impl FnOnce(&BTreeMap<u32, Progress>, Option<(&Assets, &Assets)>) -> Result<T>,
    ) -> Result<(Option<(Role, T)>, Option<T>)> {
        self.write(|tx| {
            let advanced = quests::advance(tx, self.account_id(), character, milestones)?;
            let output = if advanced || has_collection_rewards {
                let states = quests::load_all(
                    tx,
                    self.account_id(),
                    character,
                    visible_quests.iter().copied(),
                )?;
                let active_collection = states
                    .iter()
                    .any(|(&id, state)| state.accepted && !state.claimed && is_collection(id));
                if active_collection {
                    let scope = self.asset_scope();
                    let before = inventory::load(tx, scope, character)?;
                    let mut candidate = before.clone();
                    grant(next, &states, &mut candidate)?;
                    let changed = candidate != before;
                    let saved = inventory::save(
                        tx,
                        scope,
                        character,
                        before.clone(),
                        candidate,
                    )?;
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
            let growth = award
                .map(|f| {
                    award_experience(
                        tx,
                        self.asset_scope(),
                        character,
                        &mut next.experience,
                        read_equipment,
                        f,
                    )
                })
                .transpose()?;
            replace_run(tx, self.account_id(), character, Some(before), Some(next))?;
            Ok((growth, output))
        })
    }
    pub fn collect_solo_drop<T>(
        &self,
        character: u16,
        run: &Run,
        next: &Run,
        ground_key: u32,
        grant: impl FnOnce(&Assets, &mut Assets, &Role) -> Result<T>,
    ) -> Result<T> {
        self.write(|tx| {
            let scope = self.asset_scope();
            let before = inventory::load(tx, scope, character)?;
            let role = characters::load_role(tx, self.account_id(), character)?;
            persistence::record_pickup(tx, character, run.id, ground_key)?;
            let mut after = before.clone();
            let output = grant(&before, &mut after, &role)?;
            inventory::save(tx, scope, character, before, after)?;
            replace_run(tx, self.account_id(), character, Some(run), Some(next))?;
            Ok(output)
        })
    }
}
