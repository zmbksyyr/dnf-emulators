//! Immutable snapshots. The host supplies connection metadata and owns all I/O.
#[cfg(debug_assertions)]
pub mod experiment;

use crate::ClientSession;
use serde::Serialize;

pub struct LogContext {
    run: u64,
    room: Option<usize>,
}

#[derive(Serialize)]
pub struct SessionLog {
    event: &'static str,
    channel: u8,
    role: Option<u16>,
    run: u64,
    phase: usize,
    #[serde(skip_serializing_if = "Option::is_none")]
    solo_room: Option<usize>,
    card: Option<u16>,
    cell: [u8; 2],
    boss_key: u16,
    command: u16,
    state: String,
    detail: String,
}

impl ClientSession {
    pub fn log_context(&self) -> LogContext {
        let s = &self.session;
        LogContext {
            run: s.solo.as_ref().map_or(s.island.run, |run| run.id),
            room: s.solo.as_ref().map(|run| run.room),
        }
    }

    pub fn request_log(&self, before: LogContext, command: u16, detail: String) -> SessionLog {
        let s = &self.session;
        SessionLog {
            event: "request",
            channel: s.channel,
            role: s.selected,
            run: s
                .solo
                .as_ref()
                .map(|run| run.id)
                .or((s.island.run != 0).then_some(s.island.run))
                .unwrap_or(before.run),
            phase: s.island.phase,
            solo_room: s.solo.as_ref().map(|run| run.room).or(before.room),
            card: s.island.selected[s.island.phase].map(|c| c.id),
            cell: s.island.cell,
            boss_key: s.island.object,
            command,
            state: format!("{:?}/{:?}", s.scene, s.island.stage),
            detail,
        }
    }

    pub fn expiry_log(&self, before: LogContext) -> SessionLog {
        SessionLog {
            event: "solo_death_timeout",
            card: None,
            run: before.run,
            solo_room: before.room,
            ..self.request_log(before, 0, String::new())
        }
    }
}
