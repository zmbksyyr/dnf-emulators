use super::{Runtime, now};
use crate::{diagnostics::Log, network};
use anyhow::{Context, Result, ensure};
use application::{
    App, Config,
    diagnostics::{Level, Startup},
};
use serde_json::json;
use std::{
    fs,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
};
use std::{path::Path, time::Instant};

pub(crate) fn run(path: &Path) -> Result<()> {
    let start = Instant::now();
    let c = Config::load(path)
        .and_then(|c| {
            fs::create_dir_all(&c.run_directory)?;
            Ok(c)
        })
        .map_err(|_| {
            anyhow::anyhow!(
                "startup_failed stage=configuration reason=invalid_config_or_directory total_ms={}",
                start.elapsed().as_millis()
            )
        })?;
    let stamp = format!("{}-{}", now(), std::process::id());
    let log = Arc::new(Log::open(&c.run_directory, &stamp, c.logging));
    log.emit(Level::Info, "startup", || json!({}));
    let trace = c.logging.level == Level::Trace
        || std::env::var("DNF_RESOURCE_TRACE").as_deref() == Ok("1");
    let mut stage = "configuration";
    let mut since = start;
    let result = (|| -> Result<()> {
        let mut progress = |event| match event {
            Startup::Begin(name) => {
                stage = name;
                since = Instant::now();
            }
            Startup::Complete {
                count,
                cache,
                schema,
                skipped,
                stats,
            } => {
                let now = Instant::now();
                let elapsed = now.duration_since(since).as_millis();
                let total = now.duration_since(start).as_millis();
                let micros = trace.then(|| now.duration_since(since).as_micros());
                let name = stage;
                log.emit(Level::Info, "startup_stage", move || {
                    json!({
                        "stage": name, "elapsed_ms": elapsed, "elapsed_us": micros, "total_ms": total,
                        "count": count, "cache": cache, "skipped": (skipped>0).then_some(skipped),
                        "stats": stats, "schema": schema
                    })
                });
            }
        };
        let completed = Startup::Complete {
            count: None,
            skipped: 0,
            stats: None,
            cache: None,
            schema: None,
        };
        progress(completed);
        let (app, secondary) = App::local_accounts(&c, &mut progress)?;
        ensure!(secondary.is_some() == c.secondary.is_some(), "账号入口未正确绑定");
        progress(Startup::Begin("listen"));
        let listeners = network::bind(&c)?;
        progress(completed);
        progress(Startup::Begin("ready"));
        let ready = c.run_directory.join("ready.json");
        let stop = c.run_directory.join(format!("stop-{stamp}"));
        let rt = Arc::new(Runtime {
            app,
            secondary,
            connections: Default::default(),
            #[cfg(debug_assertions)]
            lab: crate::diagnostics::lab::Lab::configured(&stamp, &c),
            log: log.clone(),
        });
        let running = Arc::new(AtomicBool::new(true));
        let flag = running.clone();
        ctrlc::set_handler(move || flag.store(false, Ordering::Release))?;
        let mut receipt = serde_json::json!({
            "instance":stamp,"pid":std::process::id(),"ordinary":c.ordinary,
            "island":c.island,"gm":c.gm,"directory":c.directory
        });
        if let Some(ports) = c.secondary {
            receipt["secondary"] = json!({
                "directory": ports.directory, "ordinary": ports.ordinary, "island": ports.island,
            });
        }
        let pending = c.run_directory.join(format!("ready-{stamp}.json"));
        fs::write(&pending, serde_json::to_vec(&receipt)?)?;
        fs::rename(pending, &ready)?;
        let ready_at = Instant::now();
        let elapsed = ready_at.duration_since(since).as_millis();
        let total = ready_at.duration_since(start).as_millis();
        log.emit(
            Level::Info,
            "startup_complete",
            move || json!({"stage":"ready","elapsed_ms":elapsed,"total_ms":total}),
        );
        stage = "shutdown";
        since = ready_at;
        network::serve(listeners, &rt, || {
            running.load(Ordering::Acquire) && !stop.exists()
        });
        fs::remove_file(ready)?;
        if stop.exists() {
            fs::remove_file(stop)?
        }
        log.emit(Level::Info, "shutdown_complete", || json!({}));
        Ok(())
    })();
    if let Err(error) = result {
        let elapsed = since.elapsed().as_millis();
        let total = start.elapsed().as_millis();
        let reason = match stage {
            "database" => "database_initialization_failed",
            "listen" => "bind_failed",
            "ready" => "publish_failed",
            "shutdown" => "cleanup_failed",
            _ => "resource_load_failed",
        };
        let code = error
            .downcast_ref::<std::io::Error>()
            .and_then(|e| e.raw_os_error());
        let db = application::diagnostics::database_failure(&error);
        let event = if stage == "shutdown" {
            "shutdown_failed"
        } else {
            "startup_failed"
        };
        log.emit(Level::Error,event,move||json!({"stage":stage,"elapsed_ms":elapsed,"total_ms":total,"reason":reason,"native_code":code,"database":db}));
        anyhow::bail!("{event} stage={stage} reason={reason}");
    }
    Ok(())
}

pub(crate) fn stop(config: &Path) -> Result<()> {
    // 运行中的实例由原目录和就绪回执定位，下一次启动的端口等配置可能尚未改完。
    #[derive(serde::Deserialize)]
    struct Target {
        run_directory: String,
    }
    let bytes = fs::read(config)?;
    // serde 也能按字段顺序将数组解为结构体，停服目标只接受具名路径。
    ensure!(
        bytes.trim_ascii_start().starts_with(b"{"),
        "invalid stop config"
    );
    let target: Target = serde_json::from_slice(&bytes)?;
    ensure!(
        !target.run_directory.trim().is_empty(),
        "invalid run_directory"
    );
    let dir = config
        .parent()
        .unwrap_or(Path::new("."))
        .join(target.run_directory);
    let v: serde_json::Value = serde_json::from_slice(&fs::read(dir.join("ready.json"))?)?;
    let id = v["instance"].as_str().context("invalid ready receipt")?;
    ensure!(
        !id.is_empty() && id.chars().all(|c| c.is_ascii_digit() || c == '-'),
        "invalid instance"
    );
    fs::write(dir.join(format!("stop-{id}")), [])?;
    Ok(())
}
