pub(crate) mod diagnostics;
mod error;
use crate::migrations;
use anyhow::{Context, Result, ensure};
pub use error::StoreError;
use game::{Role, accounts::AccountId};
use rusqlite::{Connection, Transaction, params};
use std::{
    collections::{BTreeMap, BTreeSet},
    path::Path,
    sync::{Arc, Mutex, MutexGuard},
};

#[derive(Clone)]
pub struct Database {
    connection: Arc<Mutex<Connection>>,
    shared_materials: bool,
}

pub struct Store {
    account: AccountId,
    database: Database,
    pub(crate) skill_milestones: BTreeMap<(u8, u8), BTreeSet<u32>>,
}

pub(crate) fn open_read_only(path: &Path) -> Result<Connection> {
    Ok(Connection::open_with_flags(
        path,
        rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY,
    )?)
}

/// 在建角写事务内预分配 JSON 所需的编号，由随后的插入推进全库序列。
pub(crate) fn next_character_id(tx: &Transaction<'_>) -> Result<u16> {
    let last: u16 = tx.query_row(
        "SELECT coalesce((SELECT seq FROM sqlite_sequence WHERE name='characters'),0)",
        [],
        |row| row.get(0),
    )?;
    last.checked_add(1).context("角色编号已用尽")
}

impl Database {
    /// 导入预检只读，实际连接也禁止创建。写入前在事务内再次核实目标。
    pub fn open_for_skill_import(
        path: &Path,
        account: AccountId,
        shared_materials: bool,
    ) -> Result<Self> {
        Self::open_existing(path, account, shared_materials)
    }

    /// 离线写入只打开已升级且包含目标账号的正式存档，不创建库、账号或执行迁移。
    pub fn open_existing(path: &Path, account: AccountId, shared_materials: bool) -> Result<Self> {
        ensure!(path.is_file(), "需要已有正式存档");
        {
            let db = open_read_only(path)?;
            migrations::require_current(&db)?;
            crate::accounts::require_account(&db, account)?;
        }
        let db = Connection::open_with_flags(path, rusqlite::OpenFlags::SQLITE_OPEN_READ_WRITE)?;
        db.busy_timeout(std::time::Duration::from_secs(5))?;
        // 在最终使用的连接再次检查，不能用先前读到的身份替代当前数据库。
        migrations::require_current(&db)?;
        crate::accounts::require_account(&db, account)?;
        db.execute_batch("PRAGMA foreign_keys=ON;")?;
        Ok(Self {
            connection: Arc::new(Mutex::new(db)),
            shared_materials,
        })
    }

    /// 初始化实例时指定首个账号。已有库必须包含该账号，不能借此创建账号。
    pub fn open(
        path: &Path,
        account: AccountId,
        initial_roles: &[(Role, Option<u32>)],
        shared_materials: bool,
    ) -> Result<Self> {
        Self::open_with_secondary(path, account, initial_roles, shared_materials, None, None)
    }

    /// 仅启动装配可提供第二个预设账号。已有库不补号、不补金库，旧背包转换随开库事务提交。
    pub fn open_with_secondary(
        path: &Path,
        account: AccountId,
        initial_roles: &[(Role, Option<u32>)],
        shared_materials: bool,
        secondary: Option<AccountId>,
        update_bag: Option<&dyn Fn(&mut game::inventory::Assets)>,
    ) -> Result<Self> {
        if let Some(other) = secondary {
            ensure!(account.0 != 0 && other.0 != 0 && account != other, "双账号配置无效");
        }
        let mut db = Connection::open(path)?;
        db.busy_timeout(std::time::Duration::from_secs(5))?;
        db.execute_batch("PRAGMA foreign_keys=ON;")?;
        write_on(&mut db, |tx| {
            if migrations::apply(tx)? {
                seed(tx, account, initial_roles)?;
                if let Some(other) = secondary {
                    seed(tx, other, &[])?;
                }
            }
            let accounts = std::iter::once(account).chain(secondary);
            for id in accounts.clone() {
                crate::accounts::require_account(tx, id)?;
            }
            if let Some(update) = update_bag {
                for id in accounts {
                    crate::inventory::update_legacy_bags(tx, asset_scope(id, shared_materials), update)?;
                }
            }
            Ok(())
        })?;
        Ok(Self {
            connection: Arc::new(Mutex::new(db)),
            shared_materials,
        })
    }

    /// 仅供持有数据库的装配方传入已认证身份。业务层只持有返回的账号仓储。
    pub fn bind(&self, account: AccountId) -> Result<Store> {
        let db = self.conn()?;
        crate::accounts::require_account(&db, account)?;
        Ok(Store {
            account,
            database: self.clone(),
            skill_milestones: BTreeMap::new(),
        })
    }

    fn conn(&self) -> Result<MutexGuard<'_, Connection>> {
        self.connection
            .lock()
            .map_err(|_| StoreError::DatabaseMutexPoisoned.into())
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
        Ok(Self {
            account,
            database,
            skill_milestones: BTreeMap::new(),
        })
    }

    pub fn set_skill_milestones(&mut self, ids: BTreeMap<(u8, u8), BTreeSet<u32>>) {
        self.skill_milestones = ids;
    }

    pub fn account_id(&self) -> AccountId {
        self.account
    }

    pub(crate) fn same_database(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.database.connection, &other.database.connection)
    }

    pub(crate) fn asset_scope(&self) -> crate::inventory::AssetScope {
        asset_scope(self.account, self.database.shared_materials)
    }

    pub(crate) fn conn(&self) -> Result<MutexGuard<'_, Connection>> {
        self.database.conn()
    }

    /// 回调内复用 tx，只在提交成功后返回结果。提前返回时未调用的回调也可能在持锁期间析构。
    /// 回调及捕获对象的 Drop 均不得重新取锁。需在解锁后释放的资源由外层持有，回调借用。
    pub(crate) fn write<T>(&self, action: impl FnOnce(&Transaction<'_>) -> Result<T>) -> Result<T> {
        let mut db = self.conn()?;
        write_on(&mut db, action)
    }

    /// 多条相关查询共用读快照，不计入写事务统计。回调和析构遵守 write 的持锁约束。
    pub(crate) fn snapshot<T>(&self, action: impl FnOnce(&Connection) -> Result<T>) -> Result<T> {
        let mut db = self.conn()?;
        let tx = db.transaction()?;
        let result = action(&tx)?;
        tx.commit()?;
        Ok(result)
    }
}

fn asset_scope(account: AccountId, shared_materials: bool) -> crate::inventory::AssetScope {
    crate::inventory::AssetScope {
        account,
        shared_materials,
        now_secs: std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .expect("系统时钟早于 Unix 纪元")
            .as_secs(),
    }
}

/// 开库或持锁预检后，直接在已有连接上执行一次写事务。回调及其析构不得重新获取连接。
pub(crate) fn write_on<T>(
    db: &mut Connection,
    action: impl FnOnce(&Transaction<'_>) -> Result<T>,
) -> Result<T> {
    let tx = diagnostics::write(db)?;
    let result = action(&tx)?;
    tx.commit()?;
    Ok(result)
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

#[cfg(test)]
mod tests;
