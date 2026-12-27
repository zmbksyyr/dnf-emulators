use super::{connection, directory::Directory};
use crate::{management, runtime::Runtime};
use anyhow::{Context, Result};
use application::{Config, diagnostics::Level};
use serde_json::json;
use std::{
    io::ErrorKind,
    net::{TcpListener, TcpStream},
    sync::Arc,
    thread::{self, JoinHandle},
    time::Duration,
};

#[derive(Clone, Copy)]
enum Endpoint {
    Directory(Directory),
    Game { channel: u8, port: u16, secondary: bool },
    Management(u16),
}

pub(crate) struct Listener(TcpListener, Endpoint);

// 每组目录只公布本组频道。连接所属账号由监听入口固定，不能由请求切换。
fn game_endpoints(c: &Config) -> Vec<(u16, Endpoint)> {
    let mut endpoints = Vec::new();
    let mut add = |directory, ordinary, island, secondary| {
        endpoints.push((directory, Endpoint::Directory(Directory { ordinary, island })));
        for (channel, port) in [(11, ordinary), (91, island)] {
            endpoints.push((port, Endpoint::Game { channel, port, secondary }));
        }
    };
    add(c.directory, c.ordinary, c.island, false);
    if let Some(other) = c.secondary {
        add(other.directory, other.ordinary, other.island, true);
    }
    endpoints
}

pub(crate) fn bind(c: &Config) -> Result<Vec<Listener>> {
    let mut listeners = vec![];
    let mut listen = |addr: &str, port: u16, endpoint| -> Result<()> {
        let socket = TcpListener::bind((addr, port)).with_context(|| format!("{addr}:{port}"))?;
        socket.set_nonblocking(true)?;
        listeners.push(Listener(socket, endpoint));
        Ok(())
    };
    let endpoints = game_endpoints(c);
    for addr in ["127.0.0.2", "127.0.0.1"] {
        for &(port, endpoint) in &endpoints {
            listen(addr, port, endpoint)?;
        }
    }
    listen("127.0.0.1", c.gm, Endpoint::Management(c.gm))?;
    Ok(listeners)
}

pub(crate) fn serve(listeners: Vec<Listener>, runtime: &Arc<Runtime>, running: impl Fn() -> bool) {
    let mut counter = 0u64;
    let mut workers = vec![];
    while running() {
        for Listener(listener, endpoint) in &listeners {
            let socket = match listener.accept() {
                Ok((socket, _)) => socket,
                Err(e) if e.kind() == ErrorKind::WouldBlock => continue,
                Err(e) => {
                    let code = e.raw_os_error();
                    runtime.log.emit(Level::Error,"accept_failed",move||json!({"stage":"accept","socket_code":code,"reason":"listener_error"}));
                    continue;
                }
            };
            let id = counter;
            counter += 1;
            match spawn(runtime, socket, id, *endpoint) {
                Ok(worker) => workers.push(worker),
                Err(error) => {
                    runtime.connections.disconnect(id);
                    let code = error
                        .downcast_ref::<std::io::Error>()
                        .and_then(|e| e.raw_os_error());
                    runtime.log.emit(Level::Warn,"connection_rejected",move||{
                        json!({"connection":id,"stage":"connect","socket_code":code,"reason":"admission_failed"})
                    });
                }
            }
        }
        workers.retain(|worker| !worker.is_finished());
        thread::sleep(Duration::from_millis(15));
    }
    drop(listeners);
    runtime.connections.shutdown();
    for worker in workers {
        let _ = worker.join();
    }
}

fn spawn(
    runtime: &Arc<Runtime>,
    socket: TcpStream,
    id: u64,
    endpoint: Endpoint,
) -> Result<JoinHandle<()>> {
    // Winsock can carry the listener's nonblocking mode onto a new connection.
    socket.set_nonblocking(false)?;
    socket.set_nodelay(true)?;
    socket.set_write_timeout(Some(Duration::from_secs(5)))?;
    if !matches!(endpoint, Endpoint::Game { .. }) {
        socket.set_read_timeout(Some(Duration::from_secs(10)))?;
    }
    let socket = runtime.connections.register(id, socket)?;
    let rt = runtime.clone();
    let worker=thread::Builder::new().spawn(move || {
        let (kind,channel,level)=match endpoint{
            Endpoint::Game{channel,..}=>("game",Some(channel),Level::Info),
            Endpoint::Directory(_)=>("directory",None,Level::Debug),
            Endpoint::Management(_)=>("management",None,Level::Debug)
        };
        rt.log.emit(level,"connected",move||json!({"connection":id,"endpoint":kind,"channel":channel}));
        let mut socket = socket.as_ref();
        let result = match endpoint {
            Endpoint::Directory(directory) => directory.respond(socket),
            Endpoint::Management(port) => management::handle(
                &mut socket,
                &rt.app,
                port,
                &rt.log,id,
                #[cfg(debug_assertions)]
                rt.lab.as_ref(),
            ),
            Endpoint::Game { channel, port, secondary } => {
                connection::serve(&rt, socket, id, channel, port, secondary)
            }
        };
        rt.connections.disconnect(id);
        #[cfg(debug_assertions)]
        if let Endpoint::Game { secondary: false, .. } = endpoint
            && let Some(lab) = &rt.lab
        {
            lab.disconnected(id);
        }
        let (reason,code,level)=match result{
            Ok(())=>("completed",None,level),
            Err(error)=>match error.downcast_ref::<std::io::Error>(){
                Some(e) if matches!(e.kind(),ErrorKind::UnexpectedEof|ErrorKind::ConnectionReset|ErrorKind::ConnectionAborted)=>("peer_closed",e.raw_os_error(),level),
                Some(e)=>("socket_error",e.raw_os_error(),Level::Warn),
                None=>("session_ended",None,Level::Warn)
            }
        };
        rt.log.emit(level,"disconnected",move||json!({"connection":id,"endpoint":kind,"channel":channel,"reason":reason,"socket_code":code}));
    })?;
    Ok(worker)
}

#[cfg(test)]
mod tests {
    use super::*;
    use application::SecondaryAccount;

    #[test]
    fn directories_advertise_only_their_own_game_endpoints() {
        let mut config = Config {
            directory: 32010,
            ordinary: 32011,
            island: 32012,
            ..Config::default()
        };
        assert_eq!(game_endpoints(&config).len(), 3);
        config.secondary = Some(SecondaryAccount {
            account_id: 7,
            directory: 32020,
            ordinary: 32021,
            island: 32022,
        });
        let endpoints = game_endpoints(&config);
        assert_eq!(endpoints.len(), 6);
        for (base, secondary) in [(32010, false), (32020, true)] {
            let entry = |port| endpoints.iter().find(|(p, _)| *p == port).unwrap().1;
            let Endpoint::Directory(directory) = entry(base) else {
                panic!("缺少频道目录");
            };
            assert_eq!((directory.ordinary, directory.island), (base + 1, base + 2));
            for (expected, port) in [(11, directory.ordinary), (91, directory.island)] {
                let Endpoint::Game { channel, port: bound, secondary: other } = entry(port) else {
                    panic!("目录发布了非游戏端口");
                };
                assert_eq!((channel, bound, other), (expected, port, secondary));
            }
        }
    }
}
