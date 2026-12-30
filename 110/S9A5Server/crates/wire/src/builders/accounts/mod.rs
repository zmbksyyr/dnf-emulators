use crate::{Channel, Packet, a, n, u32at};
use anyhow::{Context, Result};

pub fn login(channel: &Channel, port: u16) -> Result<Packet> {
    let mut body = channel.login.clone();
    let len = u32at(&body, 9)? as usize;
    let ports = body[13..]
        .get_mut(len..)
        .and_then(|tail| tail.get_mut(..8))
        .context("登录应答缺少频道端口")?;
    for field in ports.chunks_exact_mut(4) {
        field.copy_from_slice(&u32::from(port).to_le_bytes());
    }
    Ok(a(1, body))
}

pub fn leave_character(op: u16) -> Packet {
    a(op, [1, 0, 0, 0, 0])
}

pub fn event() -> Packet {
    let mut b = vec![0; 18];
    b[0] = 1;
    b[2..4].copy_from_slice(&642u16.to_le_bytes());
    n(108, b)
}

pub const SERVER_TIME: u16 = crate::CmdPacketType::REQUEST_SERVER_TIME as u16;

pub fn server_time(now: u64, kind: u8) -> Packet {
    let mut b = vec![1];
    b.extend((now as u32).to_le_bytes());
    Packet {
        kind,
        id: SERVER_TIME,
        body: b,
    }
}

#[test]
fn login_fills_both_ports_without_overwriting_template() {
    let mut channel = Channel {
        bootstrap: Vec::new(),
        login: vec![0; 24],
    };
    channel.login[9] = 2;
    channel.login[23] = 7;
    let packet = login(&channel, 0x1234).unwrap();
    assert_eq!((packet.kind, packet.id), (1, 1));
    assert_eq!(&packet.body[15..], &[0x34, 0x12, 0, 0, 0x34, 0x12, 0, 0, 7]);
    assert_eq!(&channel.login[15..23], &[0; 8]);
    channel.login.truncate(22);
    assert!(login(&channel, 0x1234).is_err());
}
