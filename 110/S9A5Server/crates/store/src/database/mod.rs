use crate::migrations;
use anyhow::Result;
use game::{Role, accounts::AccountId};
use rusqlite::{Connection, TransactionBehavior};
use std::{
    collections::BTreeMap,
    path::Path,
    sync::{Mutex, MutexGuard},
};

pub struct Store {
    account: AccountId,
    connection: Mutex<Connection>,
}

impl Store {
    pub fn open(
        path: &Path,
        account: AccountId,
        initial_roles: &[Role],
        starter_weapons: &BTreeMap<(u8, u8), u32>,
        shared_materials: bool,
    ) -> Result<Self> {
        let mut db = Connection::open(path)?;
        db.busy_timeout(std::time::Duration::from_secs(5))?;
        db.execute_batch("PRAGMA foreign_keys=ON;")?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        migrations::apply(&tx, account, initial_roles, starter_weapons)?;
        tx.commit()?;
        db.execute_batch("CREATE TEMP TABLE runtime_assets(shared_materials INTEGER NOT NULL);")?;
        db.execute("INSERT INTO runtime_assets VALUES(?)", [shared_materials])?;
        Ok(Self {
            account,
            connection: Mutex::new(db),
        })
    }

    pub fn account_id(&self) -> AccountId {
        self.account
    }

    pub(crate) fn conn(&self) -> Result<MutexGuard<'_, Connection>> {
        self.connection
            .lock()
            .map_err(|_| anyhow::anyhow!("database mutex poisoned"))
    }
}
