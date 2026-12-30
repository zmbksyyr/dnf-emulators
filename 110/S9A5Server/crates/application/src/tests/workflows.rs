use super::*;

#[test]
fn compatibility_only_for_successful_fixed_replies_without_changes() {
    let app = app();
    let mut s = crate::ClientSession::new(11, 33102);
    for (op, body, expected) in [
        (637, &[][..], "rejected"),
        (1554, &[], "compatibility"),
        (1, b"\x05\0\0\x0010001", "handled"),
        (637, &[], "compatibility"),
        (143, &[], "compatibility"),
        (1960, &[], "handled"),
        (217, &[], "silent"),
    ] {
        let before = s.log_context();
        let (result, facts) = crate::diagnostics::observe(|| s.dispatch(&app, op, op, body, 0));
        let log = s.request_log(before, op, facts, result.unwrap().is_empty());
        assert_eq!(log.outcome, expected, "C{op}");
        assert_eq!(
            log.facts.operation == Some("fixed_reply"),
            expected == "compatibility"
        );
    }
}

#[test]
fn server_time_uses_the_same_command_on_entry_and_request() {
    let app = app();
    let mut session = Session::new(11, 33102);
    assert!(dispatch(&app, &mut session, 1960, &[]).is_empty());
    let (mut session, _) = login(&app, 11, 3);
    let now = 1_800_000_123u32;
    let packets = app.dispatch(&mut session, 1960, &[], now.into()).unwrap();
    let mut expected = vec![1];
    expected.extend(now.to_le_bytes());
    assert_eq!(packets, [wire::a(1960, expected)]);
    assert!(dispatch(&app, &mut session, 1959, &[]).is_empty());
}

#[test]
fn native_handshake_probes_do_not_emit_unsolicited_errors() {
    let app = app();
    for (channel, port) in [(11, 33102), (91, 33104)] {
        let mut session = Session::new(channel, port);
        assert!(dispatch(&app, &mut session, 171, &[0; 39]).is_empty());
        assert_eq!(
            dispatch(&app, &mut session, 1554, &[0; 11])[0].body,
            [1, 0, 0]
        );
        assert_eq!(
            dispatch(&app, &mut session, 1, b"\x05\0\0\x0010001")[1].id,
            1
        );
        for (command, size) in [(171, 39), (468, 16), (2, 31), (666, 0)] {
            assert!(dispatch(&app, &mut session, command, &vec![0; size]).is_empty());
        }
        dispatch(&app, &mut session, 4, &3u16.to_le_bytes());
        for (command, size) in [(433, 7), (1953, 17), (943, 15), (63, 0), (140, 4), (120, 0)] {
            assert!(dispatch(&app, &mut session, command, &vec![0; size]).is_empty());
        }
        // 选角后查询限购次数，角色和账号均无购买记录。
        let mut empty_counts = [0; 25];
        empty_counts[0] = 1;
        assert_eq!(
            dispatch(&app, &mut session, 707, &[0; 4]),
            [wire::a(707, empty_counts)]
        );
        assert_eq!(dispatch(&app, &mut session, 637, &[])[0].body, [1, 0]);
        assert!(
            dispatch(&app, &mut session, 666, &[])
                .iter()
                .any(|p| p.kind == 0 && p.id == 23)
        );
    }
}
struct MemorySocket {
    input: Cursor<Vec<u8>>,
    output: Vec<u8>,
}
impl std::io::Read for MemorySocket {
    fn read(&mut self, b: &mut [u8]) -> std::io::Result<usize> {
        std::io::Read::read(&mut self.input, b)
    }
}
impl std::io::Write for MemorySocket {
    fn write(&mut self, b: &[u8]) -> std::io::Result<usize> {
        std::io::Write::write(&mut self.output, b)
    }
    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}
#[test]
fn directory_game_http_and_training_crystals_over_memory() {
    let a = app();
    assert_eq!(&a.wire.channels[&11].bootstrap[345..354], b"Town Hall");
    let mut directory = vec![];
    for op in [11, 9, 17] {
        directory.extend([0, op, 11, 0, 0, 0, 0, 0, 0, 0, 1]);
    }
    let mut socket = MemorySocket {
        input: Cursor::new(directory),
        output: vec![],
    };
    wire::directory::directory(&mut socket, "127.0.0.2", 33102, 33104).unwrap();
    let mut out = socket.output.as_slice();
    for op in [12, 10, 18] {
        assert_eq!(&out[..2], &[1, op]);
        let len = wire::u32at(out, 2).unwrap() as usize;
        if op == 12 {
            assert_eq!(len, 47)
        } else {
            assert_eq!(out[11], 0x78)
        }
        out = &out[len..];
    }
    assert!(out.is_empty());
    assert_eq!(a.roles().unwrap().len(), 5);
    let (mut s, _) = login(&a, 11, 3);
    for op in [237, 1633] {
        let mut target = vec![0; if op == 237 { 7 } else { 13 }];
        target.extend([178, 0, 0, 0, 5, 91, 0, 77, 0]);
        let v = dispatch(&a, &mut s, op, &target);
        assert_eq!(&v[1].body[2..14], &[178, 0, 0, 0, 5, 0, 0, 0, 91, 0, 77, 0]);
    }
    dispatch(&a, &mut s, 15, &5000u32.to_le_bytes());
    let mut enter = [0; 25];
    enter[..4].copy_from_slice(&5000u32.to_le_bytes());
    dispatch(&a, &mut s, 16, &enter);
    dispatch(&a, &mut s, 37, &[]);
    // type 2, slot 363, item 3033, consume one; N13 stock remains reusable.
    let body = vec![
        12, 0, 0, 0, 26, 10, 8, 2, 16, 0xeb, 2, 24, 0xd9, 0x17, 32, 1,
    ];
    let request = request_frame(18, 10, &body);
    let (op, _, b) = wire::read_request(&mut Cursor::new(request)).unwrap();
    let p = dispatch(&a, &mut s, op, &b);
    let mut frame = vec![];
    wire::send(&mut frame, &p[0]).unwrap();
    assert_eq!(frame[16], 1);
    assert_eq!(wire::u32at(&frame, 11).unwrap(), wire::crc(&frame[16..]));
    assert_eq!(wire::u32at(&frame, 3).unwrap() as usize, frame.len());
}
