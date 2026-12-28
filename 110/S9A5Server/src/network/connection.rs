use crate::{
    diagnostics::{Requests, Timing},
    runtime::{Runtime, now},
};
use anyhow::{Context, Result};
use application::ClientSession;
use application::diagnostics::{Level, observe};
use serde_json::json;
use std::time::Instant;
use std::{net::TcpStream, time::Duration};
use wire::{Packet, RequestReader, rejected};

fn send(mut io: &TcpStream, packets: Vec<Packet>, timing: &mut Timing) -> Result<()> {
    timing.planned = packets.len();
    for packet in packets {
        wire::send(&mut io, &packet)?;
        timing.sent += 1;
    }
    Ok(())
}

pub(super) fn serve(
    rt: &Runtime,
    mut io: &TcpStream,
    id: u64,
    channel: u8,
    port: u16,
    secondary: bool,
) -> Result<()> {
    let app = if secondary {
        rt.secondary.as_ref().context("第二账号入口未绑定")?
    } else {
        &rt.app
    };
    #[cfg(debug_assertions)]
    let lab = rt.lab.as_ref().filter(|_| !secondary);
    let mut session = ClientSession::new(channel, port);
    let mut reader = RequestReader::default();
    let mut timeout = None;
    let mut retry_after = 0;
    let mut requests = Requests::new(&rt.log, id);
    let mut published = None;
    let mut publish = |s: &ClientSession| {
        if rt.secondary.is_some() {
            let next = s.town_presence(app);
            if next != published {
                if let Some(account) = s.account_id() {
                    rt.connections.publish_town(id, account, next);
                }
                published = next;
            }
        }
    };
    let mut visible = None;
    let mut next_view = 0;
    let initial = session.bootstrap(app)?;
    wire::send(&mut io, &initial).inspect_err(|_| {
        rt.log.emit(
            Level::Error,
            "send_failed",
            move || json!({"connection":id,"stage":"bootstrap","reason":"socket_write"}),
        )
    })?;
    loop {
        let at = now();
        if session
            .deadline()
            .is_some_and(|due| at >= due.max(retry_after))
        {
            let before = session.log_context();
            let (result, facts) = rt.connections.in_order(id, &mut session, |s| {
                let result = observe(|| s.expire(app, at));
                if result.0.is_ok() {
                    publish(s);
                }
                result
            })?;
            match result {
                Ok(Some(packets)) => {
                    let state = session.request_log(before, 0, facts, false);
                    let mut timing = Timing::default();
                    let sent = send(io, packets, &mut timing);
                    let count = timing.sent;
                    let event = facts.operation.unwrap_or("solo_death_timeout");
                    rt.log.emit(Level::Info, event, move || {
                        let mut row = json!(state);
                        row["connection"] = json!(id);
                        row["sent_replies"] = json!(count);
                        row
                    });
                    sent.inspect_err(|_| {
                        rt.log.emit(Level::Error,"send_failed",move||{
                            json!({"stage":"expiry","connection":id,"sent_replies":count,"reason":"socket_write"})
                        });
                    })?;
                    continue;
                }
                Ok(None) => {}
                Err(_) => {
                    rt.log.emit(Level::Error, "operation_failed", move || {
                        json!({"connection":id,"stage":"expiry","reason":facts.reason,
                               "database":facts.database,"rollbacks":facts.rollbacks})
                    });
                    retry_after = at + 1;
                }
            }
        }
        if rt.secondary.is_some() && at >= next_view && rt.log.enabled(Level::Debug) {
            next_view = at + 1;
            if rt.connections.refresh_town(id, &mut visible) {
                let nearby = visible.map(|(_, actor)| actor.character);
                rt.log.emit(Level::Debug, "town_visibility", move || {
                    json!({"connection":id,"channel":channel,"nearby_character":nearby})
                });
            }
        }
        // Winsock may leave a pending read blocked after shutdown. Even an idle
        // socket must periodically notice that the runtime retired its binding.
        let wake = if session.deadline().is_some_and(|due| due <= at.saturating_add(1)) {
            Duration::from_millis(100)
        } else {
            Duration::from_secs(1)
        };
        #[cfg(debug_assertions)]
        let wake = if let Some(lab) = lab {
            if session.account_id().is_some()
                && let Some((key, packets)) = rt
                    .connections
                    .in_order(id, &mut session, |s| lab.take_push(s.binding(id)))?
            {
                send(io, packets, &mut Timing::default()).inspect_err(|_| {
                    rt.log.emit(
                        Level::Error,
                        "send_failed",
                        move || json!({"stage":"push","connection":id,"reason":"socket_write"}),
                    )
                })?;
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
        let Some((op,seq,body))=reader.advance(&mut io).inspect_err(|err|{
            if err.downcast_ref::<std::io::Error>().is_none(){
                let reason=if err.to_string()=="invalid CRC"{"invalid_crc"}else{"invalid_frame"};
                rt.log.emit(Level::Warn,"invalid_packet",move||json!({"connection":id,"channel":channel,"stage":"frame","reason":reason}));
            }
        })? else{
            requests.tick(Instant::now());
            if !rt.connections.active(id, &session) {
                return Ok(());
            }
            continue;
        };
        let start = Instant::now();
        let before = session.log_context();
        let mut timing = Timing::default();
        let (result, facts) = rt.connections.in_order_with_handoff(
            id,
            &mut session,
            |s| {
                let began = Instant::now();
                let result = observe(|| s.dispatch(app, op, seq, &body, now()));
                if result.0.is_ok() {
                    publish(s);
                }
                timing.handler = began.elapsed();
                result
            },
            |old| {
                rt.log.emit(
                    Level::Info,
                    "channel_handoff",
                    move || json!({"connection":id,"previous_connection":old,"channel":channel}),
                )
            },
        )?;
        // 登录必须先取得账号绑定，再让实验接口看到新连接。
        #[cfg(debug_assertions)]
        let (result, experiment) = match (lab, result) {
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
        let packets = match result {
            Ok(packets) => packets,
            Err(_) => {
                let began = Instant::now();
                let packets = rejected(op, &body);
                timing.build = began.elapsed();
                packets
            }
        };
        let began = Instant::now();
        let sent = send(io, packets, &mut timing);
        timing.send = began.elapsed();
        timing.elapsed = start.elapsed();
        if let Err(e) = &sent {
            timing.send_error = e
                .downcast_ref::<std::io::Error>()
                .and_then(|io| io.raw_os_error());
        }
        let state = session.request_log(before, op, facts, timing.planned == 0);
        requests.finish(reader.packet_type(), op, seq, &body, state, timing);
        sent?;
        #[cfg(debug_assertions)]
        if let (Some(lab), Some(key)) = (lab, experiment) {
            lab.sent(&key);
        }
    }
}
