use super::rotation::Writer;
use application::diagnostics::{Level, Logging};
use serde_json::{Value, json};
use std::{
    io::Write,
    path::Path,
    sync::{
        Arc,
        atomic::{AtomicUsize, Ordering::Relaxed},
        mpsc::{self, SyncSender},
    },
    thread,
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};

const SLOTS: usize = 2048;
const BODY_BUDGET: usize = 8 << 20;
const WINDOW: Duration = Duration::from_secs(30);

struct Event {
    at: u64,
    level: Level,
    event: &'static str,
    site: &'static std::panic::Location<'static>,
    fields: Box<dyn FnOnce() -> Value + Send>,
    body: Option<Vec<u8>>,
}

#[derive(Default)]
struct Budget {
    slots: AtomicUsize,
    bytes: AtomicUsize,
    dropped: AtomicUsize,
}

impl Budget {
    fn reserve(&self, n: usize) -> bool {
        if self.slots.fetch_add(1, Relaxed) >= SLOTS {
            self.slots.fetch_sub(1, Relaxed);
        } else if self.bytes.fetch_add(n, Relaxed) + n <= BODY_BUDGET {
            return true;
        } else {
            self.release(n);
        }
        self.dropped.fetch_add(1, Relaxed);
        false
    }
    fn release(&self, n: usize) {
        self.bytes.fetch_sub(n, Relaxed);
        self.slots.fetch_sub(1, Relaxed);
    }
}

pub(crate) struct Log {
    pub config: Logging,
    sender: Option<SyncSender<Event>>,
    budget: Arc<Budget>,
    done: std::sync::Mutex<mpsc::Receiver<()>>,
}

fn timestamp() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis() as u64
}

impl Log {
    pub fn open(directory: &Path, stamp: &str, config: Logging) -> Self {
        let (sender, queue) = mpsc::sync_channel(SLOTS);
        let (finished, done) = mpsc::channel();
        let budget = Arc::new(Budget::default());
        let stats = budget.clone();
        let writer = Writer::new(directory, stamp, config);
        let instance = stamp.to_owned();
        let worker = thread::Builder::new()
            .name("diagnostics".into())
            .spawn(move || {
                drain(writer, &instance, queue, &stats);
                let _ = finished.send(());
            });
        let sender = match worker {
            Ok(_) => Some(sender),
            Err(_) => {
                let _ = writeln!(
                    std::io::stderr(),
                    "[ERROR] diagnostic_health worker_unavailable"
                );
                None
            }
        };
        Self {
            config,
            sender,
            budget,
            done: std::sync::Mutex::new(done),
        }
    }

    pub fn enabled(&self, level: Level) -> bool {
        level <= self.config.level && self.sender.is_some()
    }

    #[track_caller]
    pub fn emit(
        &self,
        level: Level,
        event: &'static str,
        fields: impl FnOnce() -> Value + Send + 'static,
    ) {
        self.record(level, event, None, fields);
    }

    #[track_caller]
    pub fn record(
        &self,
        level: Level,
        event: &'static str,
        body: Option<&[u8]>,
        fields: impl FnOnce() -> Value + Send + 'static,
    ) {
        if !self.enabled(level) {
            return;
        }
        let len = body.map_or(0, <[u8]>::len);
        if !self.budget.reserve(len) {
            return;
        }
        let entry = Event {
            at: timestamp(),
            level,
            event,
            site: std::panic::Location::caller(),
            fields: Box::new(fields),
            body: body.map(<[u8]>::to_vec),
        };
        if self.sender.as_ref().unwrap().try_send(entry).is_err() {
            self.budget.release(len);
            self.budget.dropped.fetch_add(1, Relaxed);
        }
    }
}

impl Drop for Log {
    fn drop(&mut self) {
        if self.sender.take().is_some()
            && let Ok(done) = self.done.get_mut()
            && done.recv_timeout(Duration::from_secs(2)).is_err()
        {
            let _ = writeln!(
                std::io::stderr(),
                "[WARN] diagnostic_health shutdown_incomplete pending={} dropped={}",
                self.budget.slots.load(Relaxed),
                self.budget.dropped.load(Relaxed)
            );
        }
    }
}

fn hex(bytes: &[u8]) -> String {
    use std::fmt::Write;
    let mut s = String::with_capacity(bytes.len() * 3);
    for &byte in bytes {
        if !s.is_empty() {
            s.push(' ')
        }
        let _ = write!(s, "{byte:02X}");
    }
    s
}

fn line(instance: &str, at: u64, level: Level, event: &str, mut row: Value) -> Vec<u8> {
    let tag = match level {
        Level::Error => "ERROR",
        Level::Warn => "WARN",
        Level::Info => "INFO",
        Level::Debug => "DEBUG",
        Level::Trace => "TRACE",
    };
    if let Some(fields) = row.as_object_mut() {
        fields.retain(|_, v| !v.is_null());
    }
    if level >= Level::Info
        && matches!(
            row["outcome"].as_str(),
            Some("handled" | "silent" | "compatibility")
        )
    {
        if let Some(fields) = row.as_object_mut() {
            fields.remove("source");
            fields.remove("line");
        }
    }
    let summary = match event {
        "startup" => "Server startup started.".into(),
        "startup_stage" => format!(
            "{} completed in {} ms (total {} ms).",
            row["stage"].as_str().unwrap_or_default(),
            row["elapsed_ms"],
            row["total_ms"]
        ),
        "startup_complete" => format!("Server ready. Startup completed in {} ms.", row["total_ms"]),
        "unhandled_packet" => "Unhandled packet".into(),
        _ => event.replace('_', " "),
    };
    let mut message = summary.clone();
    if let Some(fields) = row.as_object() {
        use std::fmt::Write;
        for key in [
            "type",
            "command",
            "sequence",
            "length",
            "body_length",
            "channel",
            "account",
            "role",
            "connection",
            "request",
            "operation",
            "state",
            "outcome",
            "target",
            "reason",
            "source",
            "line",
            "job",
            "grow",
            "item",
            "quantity",
            "required",
            "actual",
            "gold_delta",
            "quest",
            "dungeon",
            "run",
            "solo_room",
            "cache",
            "count",
            "skipped",
            "schema",
            "body_omitted",
            "body",
            "dropped",
            "errors",
        ] {
            if let Some(value) = fields.get(key) {
                if let Some(v) = value.as_str() {
                    let _ = write!(message, " {key}={v}");
                } else {
                    let _ = write!(message, " {key}={value}");
                }
            }
        }
        if matches!(
            event,
            "startup_failed"
                | "slow_request"
                | "operation_failed"
                | "send_failed"
                | "request_rejected"
                | "invalid_packet"
        ) {
            for key in ["stage", "elapsed_ms", "total_ms", "sent_replies"] {
                if let Some(v) = fields.get(key) {
                    let _ = write!(message, " {key}={v}");
                }
            }
        }
    }
    let progress = match event {
        "startup" => Some("start"),
        "startup_stage" | "startup_complete" => row["stage"].as_str(),
        _ => None,
    };
    if let Some(stage) = progress {
        if let Some(us) = row.get("elapsed_us") {
            let _ = writeln!(std::io::stderr(), "resource {stage} {us}");
        }
        let _ = writeln!(std::io::stderr(), "progress {stage} [{tag}] {message}");
    } else {
        let _ = writeln!(std::io::stderr(), "[{tag}] {message}");
    }
    row["message"] = json!(summary);
    row["event"] = json!(event);
    row["level"] = json!(tag);
    row["timestamp_ms"] = json!(at);
    row["unix_time"] = json!(at / 1000);
    row["instance"] = json!(instance);
    row["pid"] = json!(std::process::id());
    let mut buf = serde_json::to_vec(&row).unwrap_or_default();
    buf.push(b'\n');
    buf
}

fn drain(mut writer: Writer, instance: &str, queue: mpsc::Receiver<Event>, budget: &Budget) {
    let mut errors = 0u64;
    let mut lost = 0usize;
    let mut last = None::<Instant>;
    let mut reported = false;
    loop {
        let event = queue.recv();
        let closing = event.is_err();
        let mut failed = false;
        if let Ok(e) = event {
            let len = e.body.as_ref().map_or(0, Vec::len);
            let mut row = (e.fields)();
            if e.level <= Level::Warn && row["source"].is_null() {
                let path = e.site.file().replace('\\', "/");
                let short = path
                    .rfind("src/")
                    .map(|i| &path[i..])
                    .unwrap_or_else(|| path.rsplit('/').next().unwrap_or_default());
                row["source"] = json!(short);
                row["line"] = json!(e.site.line());
            }
            if let Some(bytes) = e.body {
                row["body"] = json!(hex(&bytes));
            }
            let data = line(instance, e.at, e.level, e.event, row);
            failed = writer.write(e.at / 1000, &data).is_err();
            if failed {
                errors += 1;
            }
            budget.release(len);
        }
        let dropped = budget.dropped.swap(0, Relaxed);
        lost = lost.saturating_add(dropped);
        if lost > 0 || failed || reported {
            let recovered = reported && !failed && dropped == 0 && !closing;
            if closing || recovered || last.is_none_or(|t| t.elapsed() >= WINDOW) {
                let at = timestamp();
                let level = if recovered { Level::Info } else { Level::Warn };
                let health = line(
                    instance,
                    at,
                    level,
                    "diagnostic_health",
                    json!({"outcome":if recovered{"recovered"}else{"degraded"},"dropped":lost,"errors":errors}),
                );
                if !failed {
                    let _ = writer.write(at / 1000, &health);
                }
                last = Some(Instant::now());
                reported = !recovered;
                lost = 0;
            }
        }
        if closing {
            break;
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn disk_error_recovers_and_disabled_fields_are_lazy() {
        let dir = std::env::temp_dir().join(format!(
            "log-recovery-{}-{}",
            std::process::id(),
            timestamp()
        ));
        let log = Log::open(&dir, "10-20", Logging::default());
        log.emit(Level::Debug, "filtered", || {
            panic!("filtered fields were evaluated")
        });
        log.emit(Level::Info, "missing_directory", || json!({}));
        let recovered = dir.clone();
        log.emit(Level::Info, "next_request", move || {
            std::fs::create_dir(recovered).unwrap();
            json!({})
        });
        drop(log);
        let text = std::fs::read_to_string(dir.join("10-20.jsonl")).unwrap();
        let rows: Vec<Value> = text
            .lines()
            .map(|v| serde_json::from_str(v).unwrap())
            .collect();
        assert_eq!(rows[0]["event"], "next_request");
        assert_eq!(rows[1]["event"], "diagnostic_health");
        assert_eq!(rows[1]["outcome"], "recovered");
        assert_eq!(rows[1]["errors"], 1);
        std::fs::remove_dir_all(dir).unwrap();
    }
    #[test]
    fn queue_and_payload_are_bounded() {
        let b = Budget::default();
        assert!(b.reserve(BODY_BUDGET));
        assert!(!b.reserve(1));
        b.release(BODY_BUDGET);
        for _ in 0..SLOTS {
            assert!(b.reserve(0))
        }
        assert!(!b.reserve(0));
        assert_eq!(b.dropped.load(Relaxed), 2);
        assert_eq!(hex(&[1, 0, 10, 255]), "01 00 0A FF");
    }
}
