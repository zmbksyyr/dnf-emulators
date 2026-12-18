//! The management thread queues work. Only the owning game thread sends it.
use anyhow::{Context, Result, ensure};
use application::{
    App, Config,
    diagnostics::experiment::{Binding, Frame},
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    collections::HashMap,
    sync::Mutex,
    time::{Duration, Instant},
};
use wire::Packet;

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Request {
    instance: String,
    operation: String,
    task: String,
    #[serde(default)]
    id: String,
    target: Option<Binding>,
    role: Option<u16>,
    mode: Option<String>,
    ttl_ms: Option<u64>,
    request: Option<u16>,
    trailer: Option<[u8; 8]>,
    #[serde(default)]
    frames: Vec<Frame>,
}

struct Job {
    req: Request,
    until: Instant,
    packets: Vec<Packet>,
}
#[derive(Default)]
struct State {
    target: Option<Binding>,
    job: Option<Job>,
    results: HashMap<String, Value>,
}

impl State {
    fn finish(&mut self, status: &str) {
        if let Some(job) = self.job.take() {
            self.results.get_mut(&job.req.id).unwrap()["status"] = json!(status);
        }
    }
    fn update(&mut self, target: Option<Binding>) {
        if self.job.as_ref().is_some_and(|j| Instant::now() >= j.until) {
            self.finish("expired");
        }
        if self.target != target {
            // Only the designated role may consume the first shop query after selection.
            if let Some(j) = &mut self.job {
                if let (Some(a), Some(b)) = (&self.target, &target)
                    && j.req.request == Some(707)
                    && a.connection == b.connection
                    && a.role.is_none()
                    && b.role == j.req.role
                    && a.scene == "Selection"
                    && b.scene == "Selection"
                {
                    j.req.target = target.clone();
                } else {
                    self.finish("invalidated");
                }
            }
            self.target = target;
        }
    }
    fn expire(&mut self) {
        self.update(self.target.clone());
    }
}

pub struct Lab {
    key: String,
    instance: String,
    state: Mutex<State>,
}

fn report(p: &Packet) -> Value {
    json!({"kind":p.kind,"id":p.id,"body":p.body.iter().map(|v|format!("{v:02x}")).collect::<String>()})
}

fn prepare(app: &App, r: &Request, t: &Binding) -> Result<(Vec<Packet>, Vec<Value>)> {
    let role = r.role.context("role required")?;
    ensure!(t.role.is_none() || t.role == Some(role), "wrong role");
    if r.mode.as_deref() == Some("reply") {
        ensure!(
            r.request == Some(707)
                && r.frames.is_empty()
                && (t.scene == "Town" || t.scene == "Selection"),
            "only the registered read-only query"
        );
        return Ok((vec![], vec![]));
    }
    ensure!(
        t.scene == "Town" && t.role == Some(role) && r.request.is_none(),
        "requires matching town"
    );
    ensure!(
        matches!(
            (r.mode.as_deref(), r.frames.len()),
            (Some("push"), 1) | (Some("sequence"), 2..=8)
        ),
        "invalid mode or frame count"
    );
    let (packets, official) = app.preview_inventory(role, &r.frames)?;
    Ok((packets, official.iter().map(report).collect()))
}

impl Lab {
    pub fn configured(stamp: &str, c: &Config) -> Option<Self> {
        let key = std::env::var("DNF_LAB_KEY").ok()?;
        if key.len() != 64
            || !key.bytes().all(|b| b.is_ascii_hexdigit())
            || c.database != c.run_directory.join("fixture.sqlite3")
            || std::env::var_os("DNF_LAB_ROOT").as_deref() != Some(c.run_directory.as_os_str())
        {
            return None;
        }
        Some(Self {
            key,
            instance: stamp.into(),
            state: Mutex::default(),
        })
    }

    pub fn manage(&self, key: &str, body: &[u8], app: &App) -> Result<Value> {
        ensure!(key == self.key, "invalid credential");
        let r: Request = serde_json::from_slice(body)?;
        ensure!(
            r.instance == self.instance && (1..=96).contains(&r.task.len()),
            "wrong instance or task"
        );
        let mut state = self.state.lock().unwrap();
        state.expire();
        if r.operation == "capabilities" {
            return Ok(
                json!({"instance":self.instance,"target":state.target,"modes":["push","sequence","reply"],
                "read_only":[707],"unimplemented":[],"templates":["bag","purchase_counts"],"busy":state.job.is_some()}),
            );
        }
        ensure!((1..=80).contains(&r.id.len()), "missing experiment id");
        if matches!(r.operation.as_str(), "status" | "cancel") {
            ensure!(
                state
                    .results
                    .get(&r.id)
                    .is_some_and(|v| v["task"] == r.task),
                "unknown task"
            );
            if r.operation == "cancel" && state.job.as_ref().is_some_and(|j| j.req.id == r.id) {
                state.finish("cancelled");
            }
            return Ok(state.results[&r.id].clone());
        }
        let t = state.target.as_ref().context("no bound client")?;
        ensure!(r.target.as_ref() == Some(t), "stale target");
        let t = t.clone();
        drop(state);
        let (packets, official) = prepare(app, &r, &t)?;
        let ttl = r.ttl_ms.unwrap_or(10000);
        ensure!((100..=120000).contains(&ttl), "invalid TTL");
        let mut receipt = json!({"id":r.id,"task":r.task,"instance":r.instance,"target":t,
            "mode":r.mode,"packets":packets.iter().map(report).collect::<Vec<_>>(),
            "builder":official,"status":"preview"});
        if r.operation == "preview" {
            return Ok(receipt);
        }
        let mut state = self.state.lock().unwrap();
        state.expire();
        ensure!(state.target.as_ref() == Some(&t), "stale target");
        ensure!(
            r.operation == "submit"
                && state.job.is_none()
                && state.results.len() < 2048
                && !state.results.contains_key(&r.id),
            "duplicate or busy"
        );
        receipt["status"] = json!("queued");
        state.results.insert(r.id.clone(), receipt.clone());
        state.job = Some(Job {
            req: r,
            until: Instant::now() + Duration::from_millis(ttl),
            packets,
        });
        Ok(receipt)
    }

    pub fn disconnected(&self, id: u64) {
        let mut state = self.state.lock().unwrap();
        if state.target.as_ref().is_some_and(|t| t.connection == id) {
            state.update(None);
        }
    }

    fn bind(&self, binding: Binding) -> std::sync::MutexGuard<'_, State> {
        let mut state = self.state.lock().unwrap();
        state.update(Some(binding));
        state
    }

    pub fn take_push(&self, binding: Binding) -> Option<(String, Vec<Packet>)> {
        let mut state = self.bind(binding);
        if !state.job.as_ref().is_some_and(|j| j.req.request.is_none()) {
            return None;
        }
        let job = state.job.take().unwrap();
        state.results.get_mut(&job.req.id).unwrap()["status"] = json!("unknown");
        Some((job.req.id, job.packets))
    }

    pub fn reply(
        &self,
        binding: Binding,
        op: u16,
        mut packets: Vec<Packet>,
    ) -> (Vec<Packet>, Option<String>) {
        let selected = binding.role;
        let eligible = matches!(binding.scene.as_str(), "Selection" | "Town");
        let mut state = self.bind(binding);
        if op != 707
            || !eligible
            || packets.len() != 1
            || packets[0].kind != 1
            || packets[0].id != op
            || packets[0].body.len() < 17
            || !state
                .job
                .as_ref()
                .is_some_and(|j| j.req.request == Some(op) && j.req.role == selected)
        {
            return (packets, None);
        }
        let job = state.job.take().unwrap();
        let row = state.results.get_mut(&job.req.id).unwrap();
        row["status"] = json!("unknown");
        row["builder"] = json!([report(&packets[0])]);
        // Preserve the request-specific count table and replace only the registered trailer.
        if let Some(bytes) = job.req.trailer {
            let offset = packets[0].body.len() - 8;
            packets[0].body[offset..].copy_from_slice(&bytes);
        }
        row["packets"] = json!([report(&packets[0])]);
        (packets, Some(job.req.id))
    }
    pub fn sent(&self, id: &str) {
        self.state.lock().unwrap().results.get_mut(id).unwrap()["status"] = json!("sent");
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::Path;
    #[test]
    fn selection_query_precedes_town() {
        let app = App::open(Path::new(":memory:"), None).unwrap();
        let lab = Lab {
            key: "test".into(),
            instance: "one".into(),
            state: Mutex::default(),
        };
        let mut s = Binding {
            connection: 12,
            scene: "Selection".into(),
            role: None,
        };
        let target = lab.bind(s.clone()).target.clone().unwrap();
        let req = json!({"operation":"submit","id":"shop","task":"x","instance":"one",
                       "mode":"reply","target":target,"role":3,"request":707});
        lab.manage("test", &serde_json::to_vec(&req).unwrap(), &app)
            .unwrap();
        s.role = Some(3);
        assert!(lab.reply(s.clone(), 4, vec![]).1.is_none());
        let pk = vec![wire::a(707, vec![0; 17])];
        assert_eq!(lab.reply(s.clone(), 707, pk).1.as_deref(), Some("shop"));
    }

    #[test]
    fn one_shot_binding_and_expiry() {
        let app = App::open(Path::new(":memory:"), None).unwrap();
        let lab = Lab {
            key: "test".into(),
            instance: "one".into(),
            state: Mutex::default(),
        };
        let mut s = Binding {
            connection: 12,
            scene: "Town".into(),
            role: Some(3),
        };
        let target = lab.bind(s.clone()).target.clone().unwrap();
        let mut req = json!({"operation":"submit","id":"a","task":"x","instance":"one",
                           "mode":"reply","target":target,"role":3,"request":707,
                           "trailer":[1,0,0,0,0,0,0,0]});
        let call = |v: &Value| lab.manage("test", &serde_json::to_vec(v).unwrap(), &app);
        assert!(lab.manage("bad", b"{}", &app).is_err());
        req["instance"] = json!("two");
        assert!(call(&req).is_err());
        req["instance"] = json!("one");
        req["request"] = json!(18);
        assert!(call(&req).is_err());
        req["request"] = json!(707);
        assert_eq!(call(&req).unwrap()["status"], "queued");
        assert!(call(&req).is_err());
        let pk = vec![wire::a(707, vec![0; 17])];
        assert!(lab.reply(s.clone(), 18, pk.clone()).1.is_none());
        let (out, id) = lab.reply(s.clone(), 707, pk.clone());
        assert_eq!(out[0].body[9], 1);
        assert_eq!(id.as_deref(), Some("a"));
        assert!(lab.reply(s.clone(), 707, pk).1.is_none());
        assert!(call(&req).is_err());
        for (key, expected) in [("b", "cancelled"), ("c", "expired"), ("d", "invalidated")] {
            req["operation"] = json!("submit");
            req["id"] = json!(key);
            call(&req).unwrap();
            req["operation"] = json!("status");
            match key {
                "b" => req["operation"] = json!("cancel"),
                "c" => lab.state.lock().unwrap().job.as_mut().unwrap().until = Instant::now(),
                _ => {
                    s.role = Some(4);
                    drop(lab.bind(s.clone()));
                }
            }
            assert_eq!(call(&req).unwrap()["status"], expected);
        }
    }
}
