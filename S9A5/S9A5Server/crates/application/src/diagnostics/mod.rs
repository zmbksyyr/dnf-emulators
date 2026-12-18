//! 同步用例只采集事实，宿主负责筛选、格式化与输出。
mod config;
#[cfg(debug_assertions)]
pub mod experiment;
mod request;
#[cfg(test)]
mod tests;
pub use config::{Level, Logging};
pub use request::{LogContext, SessionLog};
use serde::Serialize;
use std::{cell::Cell, panic::Location};
pub use store::database_failure;

#[derive(Clone, Copy)]
pub enum Startup {
    Begin(&'static str),
    Complete {
        count: Option<usize>,
        skipped: usize,
        stats: Option<resources::pvf::ReadStats>,
        cache: Option<&'static str>,
        schema: Option<i32>,
    },
}

#[derive(Clone, Copy, Default, Debug, Serialize)]
pub struct Facts {
    pub operation: Option<&'static str>,
    pub reason: Option<&'static str>,
    pub stage: Option<&'static str>,
    pub source: Option<&'static str>,
    pub line: Option<u32>,
    pub replayed: bool,
    pub job: Option<u8>,
    pub grow: Option<u8>,
    pub target: Option<u16>,
    pub item: Option<u32>,
    pub quantity: Option<u32>,
    pub quest: Option<u16>,
    pub required: Option<i64>,
    pub actual: Option<i64>,
    pub gold_delta: Option<i64>,
    pub commits: u32,
    pub rollbacks: u32,
    pub transaction_failures: u32,
    pub database: Option<(i32, i32)>,
}

// 请求从分派到事务结束同步完成。作用域随调用栈恢复，不复制进候选会话或回执。
thread_local! {static CURRENT:Cell<Option<Facts>>=const{Cell::new(None)};}
struct Scope(Option<Facts>);
impl Drop for Scope {
    fn drop(&mut self) {
        CURRENT.set(self.0)
    }
}

pub(crate) fn already_rejected() -> bool {
    CURRENT.get().is_some_and(|f| f.reason.is_some())
}

pub(crate) fn record(change: impl FnOnce(&mut Facts)) {
    if let Some(mut state) = CURRENT.get() {
        change(&mut state);
        CURRENT.set(Some(state));
    }
}

impl Facts {
    fn locate(&mut self, at: &'static Location<'static>) {
        let file = at.file();
        let relative = file
            .rfind("crates/")
            .or_else(|| file.rfind("crates\\"))
            .map(|i| &file[i..]);
        self.source = relative
            .or_else(|| {
                file.rfind("src/")
                    .or_else(|| file.rfind("src\\"))
                    .map(|i| &file[i..])
            })
            .or_else(|| file.rsplit(['/', '\\']).next());
        self.line = Some(at.line());
    }
    pub fn failed(&self) -> bool {
        matches!(self.stage, Some("database" | "handle" | "build"))
    }
}

#[track_caller]
pub(crate) fn route(operation: &'static str) {
    let at = Location::caller();
    record(|f| {
        f.operation = Some(operation);
        f.locate(at);
    });
}

#[track_caller]
pub fn reject(stage: &'static str, reason: &'static str) {
    let at = Location::caller();
    record(|f| {
        f.stage = Some(stage);
        f.reason = Some(reason);
        f.locate(at);
    });
}

#[track_caller]
pub(crate) fn parsed<T>(result: anyhow::Result<T>) -> anyhow::Result<T> {
    if result.is_err() {
        reject("parse", "invalid_body");
    }
    result
}

#[track_caller]
pub fn observe<T>(work: impl FnOnce() -> anyhow::Result<T>) -> (anyhow::Result<T>, Facts) {
    let _scope = Scope(CURRENT.replace(Some(Facts::default())));
    let (result, writes) = store::observe_writes(work);
    let mut f = CURRENT.get().unwrap_or_default();
    f.commits = writes.commits;
    f.rollbacks = writes.rollbacks;
    f.transaction_failures = writes.failures;
    if let Err(e) = &result {
        if f.source.is_none() {
            f.locate(Location::caller());
        }
        f.database = database_failure(e);
        if let Some(gold) = e.downcast_ref::<game::shops::InsufficientGold>() {
            f.required = Some(gold.required);
            f.actual = Some(gold.actual);
        }
        if f.reason.is_none() || f.database.is_some() || writes.failures > 0 {
            // 仅投影白名单原因码。异常原文、姓名、SQL 与文件路径不进入诊断。
            let (stage, reason) = if f.database.is_some() || writes.failures > 0 {
                ("database", "transaction_failed")
            } else if e.is::<std::io::Error>() || e.is::<serde_json::Error>() {
                ("handle", "internal_error")
            } else if let Some(error) = e.downcast_ref::<store::StoreError>() {
                use store::StoreError::*;
                match error {
                    CharacterNameTaken => ("validate", "name_taken"),
                    RosterFull => ("validate", "roster_full"),
                    AssetRevisionConflict
                    | CharacterAssetsChanged
                    | AccountWarehouseChanged
                    | SoloRunChanged => ("validate", "revision_conflict"),
                    AssetWriteMismatch | DatabaseMutexPoisoned => ("database", "storage_invariant"),
                }
            } else {
                match e.root_cause().to_string().as_str() {
                    "未知账号" => ("validate", "unknown_account"),
                    "角色名字无效" => ("validate", "invalid_name"),
                    "职业不存在" => ("validate", "unknown_job"),
                    "职业分支不可创建" => ("validate", "unsupported_growth"),
                    "金币不足"
                    | "随身金币不足"
                    | "修理金币不足"
                    | "装备操作金币不足"
                    | "强化金币不足"
                    | "账号金库金币不足" => ("validate", "insufficient_gold"),
                    "物品数量不足" | "出售数量超出库存" => {
                        ("validate", "insufficient_items")
                    }
                    "角色管理需要位于选角界面" => ("validate", "wrong_scene"),
                    "short word" | "short dword" | "command size" | "command checksum"
                    | "返回请求长度" => ("parse", "invalid_body"),
                    "副本不在本次选图列表" => ("validate", "dungeon_not_allowed"),
                    "需先完成职业教程" => ("validate", "tutorial_incomplete"),
                    s if s.starts_with("缺少当前普通副本配置")
                        || s.starts_with("缺少频道登录模板") =>
                    {
                        ("handle", "missing_resource")
                    }
                    _ => ("validate", "rule_rejected"),
                }
            };
            f.stage = Some(stage);
            f.reason = Some(reason);
        }
    }
    (result, f)
}
