use crate::migrations;
use anyhow::Result;
use game::{Role, accounts::AccountId};
use rusqlite::{Connection, Transaction, TransactionBehavior, params};
use std::{
    path::Path,
    sync::{Arc, Mutex, MutexGuard},
};

#[derive(Clone)]
pub struct Database {
    connection: Arc<Mutex<Connection>>,
}

pub struct Store {
    account: AccountId,
    database: Database,
}

impl Database {
    /// 初始化实例时指定首个账号。已有库必须包含该账号，不能借此创建账号。
    pub fn open(
        path: &Path,
        account: AccountId,
        initial_roles: &[(Role, Option<u32>)],
        shared_materials: bool,
    ) -> Result<Self> {
        let mut db = Connection::open(path)?;
        db.busy_timeout(std::time::Duration::from_secs(5))?;
        db.execute_batch("PRAGMA foreign_keys=ON;")?;
        let tx = db.transaction_with_behavior(TransactionBehavior::Immediate)?;
        if migrations::apply(&tx)? {
            seed(&tx, account, initial_roles)?;
        }
        crate::accounts::require_account(&tx, account)?;
        tx.commit()?;
        db.execute_batch("CREATE TEMP TABLE runtime_assets(shared_materials INTEGER NOT NULL);")?;
        db.execute("INSERT INTO runtime_assets VALUES(?)", [shared_materials])?;
        Ok(Self {
            connection: Arc::new(Mutex::new(db)),
        })
    }

    /// 仅供持有数据库的装配方传入已认证身份。业务层只持有返回的账号仓储。
    pub fn bind(&self, account: AccountId) -> Result<Store> {
        let db = self.conn()?;
        crate::accounts::require_account(&db, account)?;
        Ok(Store {
            account,
            database: self.clone(),
        })
    }

    fn conn(&self) -> Result<MutexGuard<'_, Connection>> {
        self.connection
            .lock()
            .map_err(|_| anyhow::anyhow!("database mutex poisoned"))
    }
}

impl Store {
    pub const SCHEMA_VERSION: i32 = migrations::VERSION;

    pub fn open(
        path: &Path,
        account: AccountId,
        initial_roles: &[(Role, Option<u32>)],
        shared_materials: bool,
    ) -> Result<Self> {
        let database = Database::open(path, account, initial_roles, shared_materials)?;
        Ok(Self { account, database })
    }

    pub fn account_id(&self) -> AccountId {
        self.account
    }

    pub(crate) fn conn(&self) -> Result<MutexGuard<'_, Connection>> {
        self.database.conn()
    }
}

fn seed(
    tx: &Transaction<'_>,
    account: AccountId,
    initial_roles: &[(Role, Option<u32>)],
) -> Result<()> {
    tx.execute("INSERT INTO accounts(id) VALUES(?)", [account.0])?;
    tx.execute(
        "INSERT INTO account_warehouse(account_id) VALUES(?)",
        [account.0],
    )?;
    // 正常启动传入空名册。测试角色与初装只在首次建库时写入。
    for (slot, (role, weapon)) in initial_roles.iter().enumerate() {
        tx.execute(
            "INSERT INTO characters(id,account,slot,state) VALUES(?,?,?,?)",
            params![role.id, account.0, slot, serde_json::to_string(role)?],
        )?;
        tx.execute(
            "INSERT INTO character_assets(character_id,next_item_id) VALUES(?,?)",
            params![role.id, if weapon.is_some() { 2 } else { 1 }],
        )?;
        if let Some(template) = weapon {
            tx.execute(
                "INSERT INTO character_items(character_id,origin_character,id,template,quantity,container,slot,metadata)
                 VALUES(?1,?1,1,?2,1,1,0,'null')",
                params![role.id, template],
            )?;
        }
    }
    Ok(())
}
