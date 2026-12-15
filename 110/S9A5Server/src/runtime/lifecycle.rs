use super::{Runtime, now};
use crate::{diagnostics::Log, network};
use anyhow::{Context, Result, ensure};
use application::{App, Config};
use std::{
    fs,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
};

pub(crate) fn run(app: App, c: Config) -> Result<()> {
    fs::create_dir_all(&c.run_directory)?;
    let listeners = network::bind(&c)?;
    let stamp = format!("{}-{}", now(), std::process::id());
    let ready = c.run_directory.join("ready.json");
    let stop = c.run_directory.join(format!("stop-{stamp}"));
    let rt = Arc::new(Runtime {
        app,
        connections: Default::default(),
        #[cfg(debug_assertions)]
        lab: crate::diagnostics::lab::Lab::configured(&stamp, &c),
        log: Log::open(&c.run_directory, &stamp)?,
    });
    let running = Arc::new(AtomicBool::new(true));
    let flag = running.clone();
    ctrlc::set_handler(move || flag.store(false, Ordering::Release))?;
    let receipt = serde_json::json!({
        "instance":stamp,"pid":std::process::id(),"ordinary":c.ordinary,
        "island":c.island,"gm":c.gm,"directory":c.directory
    });
    let pending = c.run_directory.join(format!("ready-{stamp}.json"));
    fs::write(&pending, serde_json::to_vec(&receipt)?)?;
    fs::rename(pending, &ready)?;
    eprintln!("progress ready 服务端已就绪");
    network::serve(listeners, &rt, || {
        running.load(Ordering::Acquire) && !stop.exists()
    });
    fs::remove_file(ready)?;
    if stop.exists() {
        fs::remove_file(stop)?
    }
    Ok(())
}

pub(crate) fn stop(c: &Config) -> Result<()> {
    let v: serde_json::Value =
        serde_json::from_slice(&fs::read(c.run_directory.join("ready.json"))?)?;
    let id = v["instance"].as_str().context("invalid ready receipt")?;
    ensure!(
        id.chars().all(|c| c.is_ascii_digit() || c == '-'),
        "invalid instance"
    );
    fs::write(c.run_directory.join(format!("stop-{id}")), [])?;
    Ok(())
}
