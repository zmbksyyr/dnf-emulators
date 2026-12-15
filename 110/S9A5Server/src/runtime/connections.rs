use anyhow::{Result, ensure};
use application::{AccountId, ClientSession};
use std::{
    collections::HashMap,
    net::{Shutdown, TcpStream},
    sync::{Arc, Mutex},
};

#[derive(Default)]
struct Directory {
    sockets: HashMap<u64, Arc<TcpStream>>,
    owner: Option<(AccountId, u64)>,
}

#[derive(Default)]
pub(crate) struct Connections {
    directory: Mutex<Directory>,
    // One admitted account. Its work and successful takeover must be ordered.
    account_turn: Mutex<()>,
}

impl Connections {
    pub fn register(&self, id: u64, socket: TcpStream) -> Result<Arc<TcpStream>> {
        let socket = Arc::new(socket);
        let mut directory = self.directory.lock().unwrap();
        ensure!(directory.sockets.len() < 128, "已达连接上限");
        directory.sockets.insert(id, socket.clone());
        Ok(socket)
    }

    pub fn disconnect(&self, id: u64) {
        let mut directory = self.directory.lock().unwrap();
        if directory.owner.is_some_and(|(_, old)| old == id) {
            directory.owner = None;
        }
        let socket = directory.sockets.remove(&id);
        drop(directory);
        drop(socket);
    }

    pub fn active(&self, id: u64, session: &ClientSession) -> bool {
        let directory = self.directory.lock().unwrap();
        directory.sockets.contains_key(&id)
            && session
                .account_id()
                .is_none_or(|account| directory.owner == Some((account, id)))
    }

    /// The directory is free while work touches storage. Only committed session
    /// transitions change the owner. A stale worker cannot release its successor.
    pub fn in_order<T>(
        &self,
        id: u64,
        session: &mut ClientSession,
        work: impl FnOnce(&mut ClientSession) -> T,
    ) -> Result<T> {
        let turn = self.account_turn.lock().unwrap();
        let before = session.account_id();
        ensure!(self.active(id, session), "频道已交接或停止");
        let result = work(session);
        let after = session.account_id();
        if before != after {
            let old = {
                let mut directory = self.directory.lock().unwrap();
                let old = directory.owner;
                directory.owner = after.map(|account| (account, id));
                old.filter(|(_, old)| *old != id)
                    .and_then(|(_, old)| directory.sockets.get(&old).cloned())
            };
            drop(turn);
            if let Some(socket) = old {
                let _ = socket.shutdown(Shutdown::Both);
            }
        }
        Ok(result)
    }

    pub fn shutdown(&self) {
        let sockets = {
            let _turn = self.account_turn.lock().unwrap();
            std::mem::take(&mut *self.directory.lock().unwrap()).sockets
        };
        for socket in sockets.into_values() {
            let _ = socket.shutdown(Shutdown::Both);
        }
    }
}
