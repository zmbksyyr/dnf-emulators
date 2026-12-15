use crate::Store;
use anyhow::{Context, Result, ensure};
use game::{Repository, Role, accounts::AccountId, equipment::EquippedEnhancement};
use rusqlite::{Connection, OptionalExtension, TransactionBehavior, params};

pub type RosterEntry = (u16, Role, Vec<EquippedEnhancement>);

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

impl Store {
    pub fn roster_assets(&self) -> Result<Vec<RosterEntry>> {
        let mut db = self.conn()?;
        let tx = db.transaction()?;
        let entries = roster_assets(&tx, self.account_id())?;
        tx.commit()?;
        Ok(entries)
    }

    pub fn create_role<T>(
        &self,
        mut role: Role,
        capacity: u16,
        starter_weapon: Option<u32>,
        project: impl FnOnce(u16, &Role, &[RosterEntry]) -> Result<T>,
    ) -> Result<T> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let current = roster(&tx, self.account_id())?;
        let slot = (0..capacity)
            .find(|slot| current.binary_search_by_key(slot, |row| row.0).is_err())
            .context("角色名册已满")?;
        ensure!(
            !current
                .iter()
                .any(|(_, entry)| entry.name.eq_ignore_ascii_case(&role.name)),
            "角色名已使用"
        );
        let last: u16 = tx.query_row(
            "SELECT last_id FROM character_id_sequence WHERE account_id=?",
            [self.account_id().0],
            |row| row.get(0),
        )?;
        role.id = last.checked_add(1).context("角色编号已用尽")?;
        tx.execute(
            "UPDATE character_id_sequence SET last_id=? WHERE account_id=?",
            [role.id, self.account_id().0],
        )?;
        tx.execute(
            "INSERT INTO characters(id,account,slot,state) VALUES(?,?,?,?)",
            params![
                role.id,
                self.account_id().0,
                slot,
                serde_json::to_string(&role)?
            ],
        )?;
        tx.execute(
            "INSERT INTO character_assets(character_id) VALUES(?)",
            [role.id],
        )?;
        if let Some(template) = starter_weapon {
            let original = crate::inventory::load(&tx, self.account_id(), role.id)?;
            let mut assets = original.clone();
            assets.add_starter_weapon(template)?;
            crate::inventory::save(&tx, self.account_id(), role.id, original, assets)?;
        }
        let output = project(slot, &role, &roster_assets(&tx, self.account_id())?)?;
        tx.commit()?;
        Ok(output)
    }

    pub fn delete_role<T>(
        &self,
        slot: u16,
        name: &str,
        project: impl FnOnce(&[RosterEntry]) -> Result<T>,
    ) -> Result<T> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let id = roster(&tx, self.account_id())?
            .into_iter()
            .find(|(index, role)| *index == slot && role.name == name)
            .map(|(_, role)| role.id)
            .context("角色槽位或名字不符")?;
        tx.execute("DELETE FROM character_items WHERE character_id=?", [id])?;
        tx.execute("DELETE FROM character_progress WHERE character_id=?", [id])?;
        tx.execute("DELETE FROM character_options WHERE character_id=?", [id])?;
        tx.execute(
            "DELETE FROM character_quick_chat WHERE character_id=?",
            [id],
        )?;
        tx.execute("DELETE FROM island_runs WHERE character_id=?", [id])?;
        tx.execute("DELETE FROM solo_runs WHERE character_id=?", [id])?;
        tx.execute("DELETE FROM solo_drop_receipts WHERE character_id=?", [id])?;
        tx.execute("DELETE FROM vendor_purchases WHERE character_id=?", [id])?;
        tx.execute(
            "DELETE FROM scoped_vendor_purchases WHERE scope=0 AND owner=?",
            [id],
        )?;
        tx.execute("DELETE FROM character_assets WHERE character_id=?", [id])?;
        tx.execute(
            "DELETE FROM characters WHERE account=? AND id=?",
            [self.account_id().0, id],
        )?;
        let output = project(&roster_assets(&tx, self.account_id())?)?;
        tx.commit()?;
        Ok(output)
    }
}

fn roster_assets(db: &Connection, account: AccountId) -> Result<Vec<RosterEntry>> {
    let mut query = db.prepare(
        "SELECT template,metadata FROM character_items
         WHERE character_id=? AND container IN (1,10)",
    )?;
    roster(db, account)?
        .into_iter()
        .map(|(slot, role)| {
            let mut rows = query.query([role.id])?;
            let mut items = Vec::new();
            while let Some(row) = rows.next()? {
                let metadata: String = row.get(1)?;
                items.push(EquippedEnhancement::from_metadata(
                    row.get(0)?,
                    &serde_json::from_str(&metadata)?,
                ));
            }
            Ok((slot, role, items))
        })
        .collect()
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

pub(crate) fn save_role(db: &Connection, account: AccountId, role: &Role) -> Result<()> {
    ensure!(
        db.execute(
            "UPDATE characters SET state=?,revision=revision+1 WHERE id=? AND account=?",
            params![serde_json::to_string(role)?, role.id, account.0],
        )? == 1,
        "角色不存在"
    );
    Ok(())
}

impl Store {
    pub fn import(&self, rows: &[Role]) -> Result<usize> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let mut count = 0;
        for r in rows {
            let current = load_role(&tx, self.account_id(), r.id)?;
            ensure!(
                !current.created
                    && !r.created
                    && current.id == r.id
                    && current.name == r.name
                    && current.job == r.job
                    && current.grow == r.grow,
                "旧技能档与目标角色不符"
            );
            count += tx.execute(
                "UPDATE characters SET state=?,imported=1,revision=1
                 WHERE id=? AND account=? AND imported=0 AND revision=0",
                params![serde_json::to_string(r)?, r.id, self.account_id().0],
            )?;
        }
        tx.commit()?;
        Ok(count)
    }
}
impl Repository for Store {
    fn roles(&self) -> Result<Vec<Role>> {
        Ok(self.roster()?.into_iter().map(|(_, role)| role).collect())
    }
    fn roster(&self) -> Result<Vec<(u16, Role)>> {
        let db = self.conn()?;
        roster(&db, self.account_id())
    }
    fn role_at_slot(&self, slot: u16) -> Result<Role> {
        let db = self.conn()?;
        let (id, state): (u16, String) = db
            .query_row(
                "SELECT id,state FROM characters WHERE account=? AND slot=?",
                [self.account_id().0, slot],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .optional()?
            .context("角色槽不存在")?;
        decode_role(id, &state)
    }
    fn get(&self, id: u16) -> Result<Role> {
        let db = self.conn()?;
        load_role(&db, self.account_id(), id)
    }
    fn change<T>(&self, id: u16, edit: impl FnOnce(&mut Role) -> Result<T>) -> Result<T> {
        let mut db = self.conn()?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        let mut role = load_role(&tx, self.account_id(), id)?;
        let output = edit(&mut role)?;
        ensure!(role.id == id, "角色编号不可变更");
        save_role(&tx, self.account_id(), &role)?;
        tx.commit()?;
        Ok(output)
    }
}
