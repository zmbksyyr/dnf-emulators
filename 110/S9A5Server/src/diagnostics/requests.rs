use super::Log;
use application::diagnostics::{Level, SessionLog};
use serde_json::json;
use std::{
    collections::HashMap,
    time::{Duration, Instant},
};
use wire::frame::REQUEST_HEADER;

const WINDOW: Duration = Duration::from_secs(30);
const MAX_KEYS: usize = 256;

#[derive(Hash, Eq, PartialEq, Clone, Copy)]
struct Key {
    kind: u8,
    op: u16,
    reason: &'static str,
    source: Option<&'static str>,
    line: Option<u32>,
}

#[derive(Default)]
struct Counts {
    normal: u64,
    compatibility: u64,
    replayed: u64,
    silent: u64,
    overflow: u64,
}
pub(crate) struct Requests<'a> {
    log: &'a Log,
    id: u64,
    number: u64,
    last: Instant,
    next: Option<Instant>,
    recent: HashMap<Key, (Instant, u64)>,
    counts: Counts,
}

#[derive(Clone, Copy, Default)]
pub(crate) struct Timing {
    pub handler: Duration,
    pub build: Duration,
    pub send: Duration,
    pub elapsed: Duration,
    pub sent: usize,
    pub planned: usize,
    pub send_error: Option<i32>,
}

// 仅终态未匹配的游戏请求可以携带样本。目录、管理及非法帧不进入此入口。
fn sample(op: u16, body: &[u8], limit: usize) -> Result<&[u8], &'static str> {
    if matches!(
        op,
        1 | 3
            | 5
            | 6
            | 197
            | 368
            | 439
            | wire::character::CHECK_NAME
            | wire::character::CONFIRM_NAME
    ) {
        Err("sensitive")
    } else if limit == 0 {
        Err("disabled")
    } else if body.len() + REQUEST_HEADER > limit {
        Err("size_limit")
    } else {
        Ok(body)
    }
}

impl<'a> Requests<'a> {
    pub fn new(log: &'a Log, id: u64) -> Self {
        Self {
            log,
            id,
            number: 0,
            last: Instant::now(),
            next: None,
            recent: HashMap::new(),
            counts: Counts::default(),
        }
    }

    pub fn tick(&mut self, now: Instant) {
        if now.duration_since(self.last) >= WINDOW || self.next.is_some_and(|due| now >= due) {
            self.flush(now, false);
        }
    }

    fn flush(&mut self, now: Instant, closing: bool) {
        let id = self.id;
        let log = self.log;
        if closing || now.duration_since(self.last) >= WINDOW {
            self.last = now;
            let c = std::mem::take(&mut self.counts);
            let count = c.normal + c.compatibility + c.replayed + c.silent;
            if count > 0 || c.overflow > 0 {
                let level = if c.overflow > 0 {
                    Level::Warn
                } else {
                    Level::Info
                };
                log.emit(level, "request_summary", move || {
                    json!({
                        "connection":id,"count":count,"normal":c.normal,"compatibility":c.compatibility,
                        "silent":c.silent,"replayed":c.replayed,"suppression_overflow":c.overflow
                    })
                });
            }
        }
        self.next = None;
        self.recent.retain(|&key, &mut (due, n)| {
            if !closing && now < due {
                self.next = Some(self.next.map_or(due, |t| t.min(due)));
                return true;
            }
            if n > 0 {
                log.emit(Level::Warn, "repeated_event", move || {
                    json!({"connection":id,"type":key.kind,"command":key.op,
                    "reason":key.reason,"source":key.source,"line":key.line,"count":n})
                });
            }
            false
        });
    }

    fn admit(&mut self, key: Key, now: Instant) -> bool {
        if let Some((_, n)) = self.recent.get_mut(&key) {
            *n += 1;
            return false;
        }
        if self.recent.len() >= MAX_KEYS {
            self.counts.overflow += 1;
            return false;
        }
        let due = now + WINDOW;
        self.next.get_or_insert(due);
        self.recent.insert(key, (due, 0));
        true
    }

    pub fn finish(
        &mut self,
        kind: u8,
        op: u16,
        seq: u16,
        body: &[u8],
        session: SessionLog,
        t: Timing,
    ) {
        let now = Instant::now();
        self.tick(now);
        self.number += 1;
        let request = self.number;
        let id = self.id;
        let slow = t.elapsed.as_millis() >= u128::from(self.log.config.slow_request_ms);
        let failed = t.sent < t.planned;
        let (level, event) = match session.outcome {
            "failed" => (Level::Error, "operation_failed"),
            "unhandled" => (Level::Warn, "unhandled_packet"),
            "invalid" => (Level::Warn, "invalid_packet"),
            "rejected" => (Level::Warn, "request_rejected"),
            "replayed" => (Level::Debug, "request_replayed"),
            "compatibility" => (Level::Debug, "request"),
            _ if session.facts.operation.is_some() => (Level::Info, "request"),
            _ => (Level::Debug, "request"),
        };
        let send_detail = failed && self.log.enabled(Level::Error);
        let key = Key {
            kind,
            op,
            reason: session.facts.reason.unwrap_or(event),
            source: session.facts.source,
            line: session.facts.line,
        };
        let detail = self.log.enabled(level) && (level > Level::Warn || self.admit(key, now));
        let slow_detail = slow
            && self.log.enabled(Level::Warn)
            && self.admit(
                Key {
                    reason: "slow_request",
                    ..key
                },
                now,
            );
        if !detail && !send_detail && !slow_detail {
            if level == Level::Debug && self.log.enabled(Level::Info) {
                match session.outcome {
                    "replayed" => self.counts.replayed += 1,
                    "compatibility" => self.counts.compatibility += 1,
                    "silent" => self.counts.silent += 1,
                    _ => self.counts.normal += 1,
                }
            }
            return;
        }
        let body_length = body.len();
        let length = body_length + REQUEST_HEADER;
        let fields = move || {
            let mut row = json!(session);
            let meta = json!({"connection":id,"request":request,"type":kind,"command":op,"sequence":seq,
              "length":length,"body_length":body_length,"handler_returned":true,
              "sent_replies":t.sent,"planned_replies":t.planned,"elapsed_ms":t.elapsed.as_secs_f64()*1000.0,
              "handler_us":t.handler.as_micros(),"send_us":t.send.as_micros(),
              "build_us":(!t.build.is_zero()).then_some(t.build.as_micros())});
            row.as_object_mut()
                .unwrap()
                .extend(meta.as_object().unwrap().clone());
            row
        };
        if detail {
            let sample = if event == "unhandled_packet" {
                Some(sample(op, body, self.log.config.unhandled_packet_max_bytes))
            } else {
                None
            };
            let omitted = sample.and_then(Result::err);
            self.log
                .record(level, event, sample.and_then(Result::ok), move || {
                    let mut row = fields();
                    if let Some(reason) = omitted {
                        row["body_omitted"] = json!(reason);
                    }
                    row
                });
        }
        if slow_detail {
            self.log.emit(Level::Warn, "slow_request", fields);
        }
        if send_detail {
            self.log.emit(Level::Error, "send_failed", move || {
                let mut row = fields();
                row["stage"] = json!("send");
                row["reason"] = json!("socket_write");
                row["socket_code"] = json!(t.send_error);
                row
            });
        }
    }
}
impl Drop for Requests<'_> {
    fn drop(&mut self) {
        self.flush(Instant::now(), true);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn suppression_is_bounded_and_send_failure_keeps_commits() {
        let dir = std::env::temp_dir().join(format!(
            "request-{}-{}",
            std::process::id(),
            crate::runtime::now()
        ));
        std::fs::create_dir(&dir).unwrap();
        let log = Log::open(&dir, "12-34", Default::default());
        let mut requests = Requests::new(&log, 1);
        let now = Instant::now();
        let key = Key {
            kind: 1,
            op: 0,
            reason: "rule_rejected",
            source: None,
            line: None,
        };
        for op in 0..MAX_KEYS as u16 {
            assert!(requests.admit(Key { op, ..key }, now));
        }
        assert!(!requests.admit(key, now));
        assert!(!requests.admit(Key { op: 888, ..key }, now));
        assert_eq!(requests.recent.len(), MAX_KEYS);
        assert_eq!(requests.counts.overflow, 1);
        requests.tick(now + WINDOW);
        assert!(requests.recent.is_empty());
        drop(requests);
        let mut requests = Requests::new(&log, 2);
        let s = application::ClientSession::new(11, 0);
        for (op, operation, replies) in [
            (1959, None, 1),
            (217, None, 0),
            (1554, Some("fixed_reply"), 1),
            (2046, Some("echo_reply"), 3),
        ] {
            let facts = application::diagnostics::Facts {
                operation,
                ..Default::default()
            };
            let state = s.request_log(s.log_context(), op, facts, replies == 0);
            let timing = Timing {
                planned: replies,
                sent: replies,
                ..Default::default()
            };
            requests.finish(1, op, op, &[], state, timing);
        }
        let state = s.request_log(
            s.log_context(),
            5,
            application::diagnostics::Facts {
                commits: 1,
                ..Default::default()
            },
            false,
        );
        requests.finish(
            1,
            5,
            12,
            &[],
            state,
            Timing {
                planned: 2,
                sent: 1,
                elapsed: Duration::from_millis(100),
                ..Default::default()
            },
        );
        drop(requests);
        drop(log);
        let text = std::fs::read_to_string(dir.join("12-34.jsonl")).unwrap();
        let rows: Vec<serde_json::Value> = text
            .lines()
            .map(|v| serde_json::from_str(v).unwrap())
            .collect();
        let summary = rows
            .iter()
            .find(|r| r["event"] == "request_summary" && r["connection"] == 2)
            .unwrap();
        assert_eq!(summary["normal"], 1);
        assert_eq!(summary["silent"], 1);
        assert_eq!(summary["compatibility"], 2);
        assert_eq!(summary["count"], 4);
        assert!(rows.iter().any(|r| r["event"] == "slow_request"));
        let failed = rows.iter().find(|r| r["event"] == "send_failed").unwrap();
        assert_eq!(failed["commits"], 1);
        assert_eq!(failed["sent_replies"], 1);
        assert_eq!(failed["planned_replies"], 2);
        std::fs::remove_dir_all(dir).unwrap();
    }
    #[test]
    fn dungeon_scene_and_reward_transitions_are_key_events() {
        let s = application::ClientSession::new(11, 0);
        for (op, operation) in [
            (46, "dungeon_settlement"),
            (70, "dungeon_reward"),
            (43, "loot_pickup"),
        ] {
            let row = s.request_log(s.log_context(), op, Default::default(), false);
            assert_eq!(row.facts.operation, Some(operation));
        }
    }
    #[test]
    fn frame_limit_includes_header() {
        for len in [255, 256, 257] {
            let body = vec![0xAB; len - REQUEST_HEADER];
            assert_eq!(sample(1234, &body, 256).is_ok(), len <= 256);
        }
        assert_eq!(sample(1, b"secret", 256), Err("sensitive"));
        assert_eq!(sample(368, b"chat", 256), Err("sensitive"));
        assert_eq!(sample(1234, b"", 0), Err("disabled"));
    }
}
