use super::{connection, directory::Directory};
use crate::{management, runtime::Runtime};
use anyhow::{Context, Result};
use application::Config;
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
    Game { channel: u8, port: u16 },
    Management(u16),
}

pub(crate) struct Listener(TcpListener, Endpoint);

pub(crate) fn bind(c: &Config) -> Result<Vec<Listener>> {
    let mut listeners = vec![];
    let mut listen = |addr: &str, port: u16, endpoint| -> Result<()> {
        let socket = TcpListener::bind((addr, port)).with_context(|| format!("{addr}:{port}"))?;
        socket.set_nonblocking(true)?;
        listeners.push(Listener(socket, endpoint));
        Ok(())
    };
    for addr in ["127.0.0.2", "127.0.0.1"] {
        listen(addr, c.directory, Endpoint::Directory(Directory::new(c)))?;
        for (channel, port) in [(11, c.ordinary), (91, c.island)] {
            listen(addr, port, Endpoint::Game { channel, port })?;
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
                    eprintln!("{e}");
                    continue;
                }
            };
            let id = counter;
            counter += 1;
            match spawn(runtime, socket, id, *endpoint) {
                Ok(worker) => workers.push(worker),
                Err(error) => {
                    runtime.connections.disconnect(id);
                    eprintln!("connection {id}: {error}");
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
    Ok(thread::Builder::new().spawn(move || {
        let mut socket = socket.as_ref();
        let result = match endpoint {
            Endpoint::Directory(directory) => directory.respond(socket),
            Endpoint::Management(port) => management::handle(
                &mut socket,
                &rt.app,
                port,
                #[cfg(debug_assertions)]
                rt.lab.as_ref(),
            ),
            Endpoint::Game { channel, port } => connection::serve(&rt, socket, id, channel, port),
        };
        rt.connections.disconnect(id);
        #[cfg(debug_assertions)]
        if let Some(lab) = &rt.lab {
            lab.disconnected(id);
        }
        if let Err(error) = result {
            let normal = error.downcast_ref::<std::io::Error>().is_some_and(|error| {
                matches!(
                    error.kind(),
                    ErrorKind::UnexpectedEof
                        | ErrorKind::ConnectionReset
                        | ErrorKind::ConnectionAborted
                )
            });
            if !normal {
                eprintln!("connection {id}: {error}");
            }
        }
    })?)
}
