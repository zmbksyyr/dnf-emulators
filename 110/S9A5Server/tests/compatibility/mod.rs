use crate::support::{Server, connect};
use std::io::{Read, Write};

#[test]
fn directory_handshake_keeps_response_order_and_lengths() {
    let mut server = Server::start();
    let mut socket = connect(server.directory);
    for op in [11, 9, 17] {
        socket
            .write_all(&[0, op, 11, 0, 0, 0, 0, 0, 0, 0, 1])
            .unwrap();
        let mut header = [0; 11];
        socket.read_exact(&mut header).unwrap();
        assert_eq!(&header[..2], &[1, op + 1]);
        let length = wire::u32at(&header, 2).unwrap() as usize;
        assert!((12..=4096).contains(&length));
        let mut body = vec![0; length - 11];
        socket.read_exact(&mut body).unwrap();
        if op == 11 {
            assert_eq!(length, 47);
        } else {
            assert_eq!(body[0], 0x78);
        }
    }
    server.stop();
}
