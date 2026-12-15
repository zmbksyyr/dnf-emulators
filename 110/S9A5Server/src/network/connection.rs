use crate::runtime::{Runtime, now};
use anyhow::Result;
use application::ClientSession;
use std::{net::TcpStream, time::Duration};
use wire::{Packet, RequestReader, rejected};

fn send(mut io: &TcpStream, packets: Vec<Packet>) -> Result<()> {
    for packet in packets {
        wire::send(&mut io, &packet)?;
    }
    Ok(())
}

pub(super) fn serve(
    rt: &Runtime,
    mut io: &TcpStream,
    id: u64,
    channel: u8,
    port: u16,
) -> Result<()> {
    let mut session = ClientSession::new(channel, port);
    let mut reader = RequestReader::default();
    let mut timeout = None;
    let mut retry_after = 0;
    wire::send(&mut io, &session.bootstrap(&rt.app)?)?;
    loop {
        let at = now();
        if session
            .deadline()
            .is_some_and(|due| at >= due.max(retry_after))
        {
            let before = session.log_context();
            match rt
                .connections
                .in_order(id, &mut session, |s| s.expire(&rt.app, at))?
            {
                Ok(Some(packets)) => {
                    rt.log.write(at, id, session.expiry_log(before))?;
                    send(io, packets)?;
                }
                Ok(None) => {}
                Err(error) => {
                    eprintln!("connection {id} expiry: {error:#}");
                    retry_after = at + 1;
                }
            }
        }
        // Winsock may leave a pending read blocked after shutdown. Even an idle
        // socket must periodically notice that the runtime retired its binding.
        let wake = if session.deadline().is_some() {
            Duration::from_millis(100)
        } else {
            Duration::from_secs(1)
        };
        #[cfg(debug_assertions)]
        let wake = if let Some(lab) = &rt.lab {
            if session.account_id().is_some()
                && let Some((key, packets)) = rt
                    .connections
                    .in_order(id, &mut session, |s| lab.take_push(s.binding(id)))?
            {
                send(io, packets)?;
                lab.sent(&key);
            }
            Duration::from_millis(80)
        } else {
            wake
        };
        if Some(wake) != timeout {
            io.set_read_timeout(Some(wake))?;
            timeout = Some(wake);
        }
        let Some((op, seq, body)) = reader.advance(&mut io)? else {
            if !rt.connections.active(id, &session) {
                return Ok(());
            }
            continue;
        };
        let before = session.log_context();
        let result = rt.connections.in_order(id, &mut session, |s| {
            s.dispatch(&rt.app, op, seq, &body, now())
        })?;
        // 登录必须先取得账号绑定，再让实验接口看到新连接。
        #[cfg(debug_assertions)]
        let (result, experiment) = match (&rt.lab, result) {
            (Some(lab), Ok(packets)) if session.account_id().is_some() => {
                let (packets, key) = rt
                    .connections
                    .in_order(id, &mut session, |s| lab.reply(s.binding(id), op, packets))?;
                (Ok(packets), key)
            }
            (Some(lab), Ok(packets)) => {
                lab.disconnected(id);
                (Ok(packets), None)
            }
            (_, result) => (result, None),
        };
        let (packets, detail) = match result {
            Ok(packets) => (packets, String::new()),
            Err(error) => (rejected(op, &body), error.to_string()),
        };
        rt.log
            .write(now(), id, session.request_log(before, op, detail))?;
        send(io, packets)?;
        #[cfg(debug_assertions)]
        if let (Some(lab), Some(key)) = (&rt.lab, experiment) {
            lab.sent(&key);
        }
    }
}
