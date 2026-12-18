use crate::support::{Channel, Server};
use std::io::{ErrorKind, Read};

#[test]
fn failed_login_preserves_owner_and_channel_takeover_retires_old_socket() {
    let mut server = Server::start();
    let mut first = Channel::open(server.ordinary);
    first.login();
    let mut second = Channel::open(server.island);
    second.request(1, b"\x05\0\0\x0099999");
    assert_eq!(second.receive(1), [0, 19, 0]);
    first.request(8, &[]);
    assert_eq!(&first.receive(2)[13..15], &[0, 0]);
    second.login();
    match first.socket.read(&mut [0]) {
        Ok(0) => {}
        Err(error)
            if matches!(
                error.kind(),
                ErrorKind::ConnectionReset | ErrorKind::ConnectionAborted
            ) => {}
        other => panic!("old socket not retired: {other:?}"),
    }
    second.request(7, &[]);
    assert_eq!(second.receive(7), [1, 0, 0, 0, 0]);
    second.request(8, &[]);
    assert_eq!(&second.receive(2)[13..15], &[0, 0]);
    second.request(3, &[]);
    assert_eq!(second.receive(3), [1, 0, 0, 0, 0]);
    let mut third = Channel::open(server.ordinary);
    third.login();
    // A signed-out socket is no longer the active owner's predecessor.
    second.request(1554, &[]);
    assert_eq!(second.receive(1554), [1, 0, 0]);
    third.request(8, &[]);
    third.receive(2);
    server.stop();
}
