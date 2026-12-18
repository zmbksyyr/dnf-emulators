//! 同步仓储调用的写事务结果。只提供数值，不持有连接或执行日志 I/O。
use rusqlite::{Connection, Transaction, TransactionBehavior};
use std::{cell::Cell, ops::Deref};

#[derive(Clone, Copy, Default, Debug)]
pub struct Writes {
    pub commits: u32,
    pub rollbacks: u32,
    pub failures: u32,
}

thread_local! {static WRITES:Cell<Writes>=const{Cell::new(Writes{commits:0,rollbacks:0,failures:0})};}

fn count(f: impl FnOnce(&mut Writes)) {
    let mut n = WRITES.get();
    f(&mut n);
    WRITES.set(n);
}

pub fn observe_writes<T>(work: impl FnOnce() -> T) -> (T, Writes) {
    let before = WRITES.get();
    let result = work();
    let after = WRITES.get();
    (
        result,
        Writes {
            commits: after.commits.wrapping_sub(before.commits),
            rollbacks: after.rollbacks.wrapping_sub(before.rollbacks),
            failures: after.failures.wrapping_sub(before.failures),
        },
    )
}

pub fn database_failure(e: &anyhow::Error) -> Option<(i32, i32)> {
    let err = e.downcast_ref::<rusqlite::Error>()?;
    let ext = err.sqlite_error().map_or(0, |code| code.extended_code);
    Some((ext & 255, ext))
}

pub(super) struct Write<'a>(Option<Transaction<'a>>);
pub(super) fn write(db: &mut Connection) -> rusqlite::Result<Write<'_>> {
    db.transaction_with_behavior(TransactionBehavior::Immediate)
        .map(|tx| Write(Some(tx)))
}

impl<'a> Deref for Write<'a> {
    type Target = Transaction<'a>;
    fn deref(&self) -> &Self::Target {
        self.0.as_ref().unwrap()
    }
}
impl Write<'_> {
    pub(super) fn commit(mut self) -> rusqlite::Result<()> {
        let result = self.0.take().unwrap().commit();
        count(|w| {
            if result.is_ok() {
                w.commits = w.commits.wrapping_add(1)
            } else {
                w.failures = w.failures.wrapping_add(1)
            }
        });
        result
    }
}
impl Drop for Write<'_> {
    fn drop(&mut self) {
        if let Some(tx) = self.0.take() {
            let ok = tx.rollback().is_ok();
            count(|w| {
                if ok {
                    w.rollbacks = w.rollbacks.wrapping_add(1)
                } else {
                    w.failures = w.failures.wrapping_add(1)
                }
            });
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_completed_writes_count() {
        let mut db = Connection::open_in_memory().unwrap();
        let (_, writes) = observe_writes(|| {
            write(&mut db).unwrap().commit().unwrap();
            drop(write(&mut db).unwrap());
            db.transaction().unwrap().commit().unwrap();
        });
        assert_eq!(
            (writes.commits, writes.rollbacks, writes.failures),
            (1, 1, 0)
        );
        let (_, writes) = observe_writes(|| {});
        assert_eq!(writes.commits, 0);
    }
}
