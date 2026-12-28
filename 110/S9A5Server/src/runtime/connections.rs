use anyhow::{Result, ensure};
use application::{AccountId, ClientSession, TownPresence};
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
    town: HashMap<u64, TownPresence>,
    changed: HashMap<u64, Option<u64>>,
    stopping: bool,
}

impl Directory {
    // 双账号各自最多看到一名对端。只标记需重读的连接，不排队保存移动轨迹。
    fn set_town(&mut self, id: u64, next: Option<TownPresence>) {
        let before = self.town.get(&id).copied();
        if before == next {
            return;
        }
        if let Some(actor) = next {
            self.town.insert(id, actor);
        } else {
            self.town.remove(&id);
        }
        let mut nearby = None;
        for (&peer, &actor) in &self.town {
            if peer == id {
                continue;
            }
            if next.is_some_and(|a| a.same_area(actor)) {
                self.changed.insert(peer, Some(id));
                nearby = Some(peer);
            } else if before.is_some_and(|a| a.same_area(actor)) {
                self.changed.insert(peer, None);
            }
        }
        let same_viewer = matches!((before, next), (Some(a), Some(b))
            if a.same_area(b) && a.character == b.character);
        if !same_viewer {
            self.changed.insert(id, nearby);
        }
    }

    fn retire(&mut self, id: u64) {
        self.set_town(id, None);
        self.changed.remove(&id);
    }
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
        if self.logout && let Some(id) = directory.owners.remove(&self.account) {
            directory.retire(id);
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
        directory.retire(id);
        let socket = directory.sockets.remove(&id);
        drop(directory);
        drop(socket);
    }

    pub fn publish_town(&self, id: u64, account: AccountId, next: Option<TownPresence>) {
        let mut directory = self.directory.lock().unwrap();
        if !directory.stopping && directory.owners.get(&account) == Some(&id) {
            directory.set_town(id, next);
        }
    }

    /// 在接收方读取时重新核对当前双方，合并移动，离场时清空旧视图。
    pub fn refresh_town(&self, id: u64, visible: &mut Option<(u64, TownPresence)>) -> bool {
        let mut directory = self.directory.lock().unwrap();
        let pending = directory.changed.remove(&id);
        let Some(me) = directory.town.get(&id).filter(|_| !directory.stopping) else {
            return visible.take().is_some();
        };
        let Some(peer) = pending else {
            return false;
        };
        let next = peer.and_then(|peer| {
            let actor = *directory.town.get(&peer)?;
            (peer != id && me.same_area(actor)).then_some((peer, actor))
        });
        let changed = *visible != next;
        *visible = next;
        changed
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
        let previous = directory.owners.insert(account, id).filter(|old| *old != id);
        if let Some(old) = previous {
            directory.retire(old);
        }
        Ok(previous)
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
            directory.town.clear();
            directory.changed.clear();
            std::mem::take(&mut directory.sockets)
        };
        for socket in sockets.into_values() {
            let _ = socket.shutdown(Shutdown::Both);
        }
    }
}

#[cfg(all(test, debug_assertions))]
mod presence_tests;

#[cfg(test)]
mod tests {
    use super::*;
    use std::{sync::mpsc, thread, time::Duration};

    #[test]
    fn town_presence_coalesces_moves_and_clears_both_sides_on_region_change() -> Result<()> {
        let connections = Connections::default();
        let (a, b) = (AccountId(7), AccountId(9));
        connections.take_over(Some(a), 1)?;
        connections.take_over(Some(b), 2)?;
        let me = TownPresence {
            channel: 11,
            character: 1,
            phase: 0,
            location: wire::town::Location::new(38, 0, 622, 196),
        };
        let (mut first, mut second) = (None, None);
        connections.publish_town(1, a, Some(me));
        assert!(!connections.refresh_town(1, &mut first));
        // 连接归属不同，即便局部角色号相同也不能当作自己。
        let mut other = me;
        other.channel = 91;
        connections.publish_town(2, b, Some(other));
        assert!(!connections.refresh_town(1, &mut first));
        other.channel = 11;
        other.location.area = 2;
        connections.publish_town(2, b, Some(other));
        assert!(!connections.refresh_town(1, &mut first));
        other.location.area = 0;
        other.phase = 1;
        connections.publish_town(2, b, Some(other));
        assert!(!connections.refresh_town(1, &mut first));
        other.phase = 0;
        for x in 0..1024 {
            other.location.x = x;
            other.location.movement = 3;
            connections.publish_town(2, b, Some(other));
        }
        {
            let directory = connections.directory.lock().unwrap();
            assert_eq!((directory.town.len(), directory.changed.len()), (2, 2));
        }
        assert!(connections.refresh_town(1, &mut first));
        assert_eq!(first, Some((2, other)));
        assert!(!connections.refresh_town(1, &mut first));
        assert!(connections.refresh_town(2, &mut second));
        assert_eq!(second, Some((1, me)));
        other.location.movement = 0;
        connections.publish_town(2, b, Some(other));
        assert!(connections.refresh_town(1, &mut first));
        assert_eq!(first, Some((2, other)));
        assert!(!connections.refresh_town(2, &mut second));
        other.location.town = 40;
        connections.publish_town(2, b, Some(other));
        assert!(connections.refresh_town(1, &mut first));
        assert!(connections.refresh_town(2, &mut second));
        assert_eq!((first, second), (None, None));
        Ok(())
    }

    #[test]
    fn town_presence_ignores_retired_owners_and_rechecks_pending_changes() -> Result<()> {
        let connections = Connections::default();
        let (a, b) = (AccountId(7), AccountId(9));
        connections.take_over(Some(a), 1)?;
        connections.take_over(Some(b), 2)?;
        let mut actor = TownPresence {
            channel: 11,
            character: 2,
            phase: 0,
            location: wire::town::Location::new(38, 0, 622, 196),
        };
        let mut view = None;
        connections.publish_town(1, a, Some(actor));
        actor.character = 3;
        connections.publish_town(2, b, Some(actor));
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, Some((2, actor)));
        actor.location.x += 1;
        connections.publish_town(2, b, Some(actor));
        connections.publish_town(2, b, None);
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, None);
        actor.character = 4;
        connections.publish_town(2, b, Some(actor));
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, Some((2, actor)));
        assert_eq!(connections.take_over(Some(b), 3)?, Some(2));
        connections.publish_town(2, b, Some(actor));
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, None);
        connections.publish_town(3, b, Some(actor));
        connections.disconnect(2);
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, Some((3, actor)));
        connections.begin(b, 3)?.logout = true;
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, None);
        connections.take_over(Some(b), 4)?;
        connections.publish_town(4, b, Some(actor));
        assert!(connections.refresh_town(1, &mut view));
        connections.disconnect(4);
        assert!(connections.refresh_town(1, &mut view));
        assert_eq!(view, None);
        connections.shutdown();
        let directory = connections.directory.lock().unwrap();
        assert!(directory.town.is_empty() && directory.changed.is_empty());
        Ok(())
    }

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
