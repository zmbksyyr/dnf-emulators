use anyhow::{Result, ensure};
use application::{AccountId, ClientSession};
use std::{
    collections::{HashMap, HashSet},
    net::{Shutdown, TcpStream},
    sync::{Arc, Condvar, Mutex, MutexGuard},
};

#[derive(Default)]
struct Directory {
    sockets: HashMap<u64, Arc<TcpStream>>,
    owners: HashMap<AccountId, u64>,
    busy: HashSet<AccountId>,
    stopping: bool,
}

#[derive(Default)]
pub(crate) struct Connections {
    directory: Mutex<Directory>,
    available: Condvar,
}

// 每个账号独立排队。处理请求时不持有连接目录锁。
struct Turn<'a> {
    connections: &'a Connections,
    account: AccountId,
    logout: bool,
}

impl Drop for Turn<'_> {
    fn drop(&mut self) {
        let mut directory = self.connections.directory.lock().unwrap();
        directory.busy.remove(&self.account);
        if self.logout {
            directory.owners.remove(&self.account);
        }
        drop(directory);
        self.connections.available.notify_all();
    }
}

impl Connections {
    pub fn register(&self, id: u64, socket: TcpStream) -> Result<Arc<TcpStream>> {
        let socket = Arc::new(socket);
        let mut directory = self.directory.lock().unwrap();
        ensure!(!directory.stopping, "服务正在停止");
        ensure!(directory.sockets.len() < 128, "已达连接上限");
        directory.sockets.insert(id, socket.clone());
        Ok(socket)
    }

    pub fn disconnect(&self, id: u64) {
        let mut directory = self.directory.lock().unwrap();
        directory.owners.retain(|_, owner| *owner != id);
        let socket = directory.sockets.remove(&id);
        drop(directory);
        drop(socket);
    }

    pub fn active(&self, id: u64, session: &ClientSession) -> bool {
        let directory = self.directory.lock().unwrap();
        !directory.stopping
            && directory.sockets.contains_key(&id)
            && session
                .account_id()
                .is_none_or(|account| directory.owners.get(&account) == Some(&id))
    }

    fn available_for(&self, account: AccountId) -> Result<MutexGuard<'_, Directory>> {
        let directory = self
            .available
            .wait_while(self.directory.lock().unwrap(), |d| {
                !d.stopping && d.busy.contains(&account)
            })
            .unwrap();
        ensure!(!directory.stopping, "服务正在停止");
        Ok(directory)
    }

    fn begin(&self, account: AccountId, id: u64) -> Result<Turn<'_>> {
        let mut directory = self.available_for(account)?;
        ensure!(directory.owners.get(&account) == Some(&id), "频道已交接");
        directory.busy.insert(account);
        Ok(Turn {
            connections: self,
            account,
            logout: false,
        })
    }

    fn take_over(&self, account: Option<AccountId>, id: u64) -> Result<Option<u64>> {
        let Some(account) = account else {
            return Ok(None);
        };
        let mut directory = self.available_for(account)?;
        Ok(directory
            .owners
            .insert(account, id)
            .filter(|old| *old != id))
    }

    /// 只有应用完成认证后才能接管。重选保留绑定，注销只释放本连接。
    pub fn in_order<T>(
        &self,
        id: u64,
        session: &mut ClientSession,
        work: impl FnOnce(&mut ClientSession) -> T,
    ) -> Result<T> {
        self.in_order_with_handoff(id, session, work, |_| {})
    }

    pub fn in_order_with_handoff<T>(
        &self,
        id: u64,
        session: &mut ClientSession,
        work: impl FnOnce(&mut ClientSession) -> T,
        handoff: impl FnOnce(u64),
    ) -> Result<T> {
        if let Some(account) = session.account_id() {
            let mut turn = self.begin(account, id)?;
            let result = work(session);
            match session.account_id() {
                None => turn.logout = true,
                Some(after) => ensure!(after == account, "切换账号需先注销"),
            }
            return Ok(result);
        }
        ensure!(self.active(id, session), "连接已停止");
        let result = work(session);
        if let Some(old) = self.take_over(session.account_id(), id)? {
            handoff(old);
            let socket = self.directory.lock().unwrap().sockets.get(&old).cloned();
            if let Some(socket) = socket {
                let _ = socket.shutdown(Shutdown::Both);
            }
        }
        Ok(result)
    }

    pub fn shutdown(&self) {
        let sockets = {
            let mut directory = self.directory.lock().unwrap();
            directory.stopping = true;
            let mut directory = self
                .available
                .wait_while(directory, |d| !d.busy.is_empty())
                .unwrap();
            directory.owners.clear();
            std::mem::take(&mut directory.sockets)
        };
        for socket in sockets.into_values() {
            let _ = socket.shutdown(Shutdown::Both);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{sync::mpsc, thread, time::Duration};

    #[test]
    fn login_logout_and_stale_disconnect_are_account_scoped() -> Result<()> {
        let connections = Connections::default();
        let (first, second) = (AccountId(7), AccountId(9));
        assert_eq!(connections.take_over(Some(first), 1)?, None);
        assert_eq!(connections.take_over(Some(second), 2)?, None);
        assert!(connections.begin(second, 1).is_err());
        assert!(connections.begin(first, 2).is_err());
        assert_eq!(connections.take_over(None, 3)?, None);
        assert!(connections.begin(first, 3).is_err());
        assert_eq!(connections.take_over(Some(first), 3)?, Some(1));
        connections.disconnect(1);
        assert!(connections.begin(first, 1).is_err());
        assert!(connections.begin(second, 3).is_err());
        drop(connections.begin(second, 2)?);
        connections.begin(first, 3)?.logout = true;
        assert!(connections.begin(first, 3).is_err());
        assert_eq!(connections.take_over(Some(first), 4)?, None);
        drop(connections.begin(second, 2)?);
        connections.disconnect(2);
        connections.disconnect(4);
        let directory = connections.directory.lock().unwrap();
        assert!(directory.owners.is_empty() && directory.busy.is_empty());
        Ok(())
    }

    #[test]
    fn takeover_waits_only_for_work_on_that_account() -> Result<()> {
        let connections = Connections::default();
        let (first, second) = (AccountId(7), AccountId(9));
        connections.take_over(Some(first), 1)?;
        connections.take_over(Some(second), 2)?;
        let in_flight = connections.begin(first, 1)?;
        let (tx, rx) = mpsc::channel();
        thread::scope(|scope| {
            scope.spawn(|| tx.send(connections.take_over(Some(first), 3)).unwrap());
            scope.spawn(|| tx.send(connections.take_over(Some(second), 4)).unwrap());
            let next = rx.recv_timeout(Duration::from_secs(2));
            let pending = rx.try_recv().is_err();
            drop(in_flight);
            assert_eq!(next.unwrap().unwrap(), Some(2));
            assert!(pending);
            assert_eq!(
                rx.recv_timeout(Duration::from_secs(2)).unwrap().unwrap(),
                Some(1)
            );
        });
        connections.shutdown();
        assert!(connections.begin(first, 3).is_err());
        assert!(connections.take_over(Some(second), 5).is_err());
        Ok(())
    }
}
