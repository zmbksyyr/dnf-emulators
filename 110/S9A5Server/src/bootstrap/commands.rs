use crate::runtime;
use anyhow::{Result, bail};
use application::{App, Config};
use std::path::Path;

pub(super) fn run(args: &[String]) -> Result<()> {
    match args {
        [op, config] if op == "serve" => runtime::run(Path::new(config)),
        [op, config] if op == "stop" => runtime::stop(Path::new(config)),
        [op, config, source] if op == "import" => {
            let c = Config::load(Path::new(config))?;
            let count = App::import_legacy(c, Path::new(source))?;
            println!("已导入 {count} 个角色存档");
            Ok(())
        }
        [op, input, out] if op == "prepare" => {
            application::prepare(Path::new(input), Path::new(out))
        }
        [op] if op == "check" => check(&App::open(Path::new(":memory:"), None)?),
        [op, config] if op == "check" => {
            let mut config = Config::load(Path::new(config))?;
            config.database = ":memory:".into();
            check(&App::from_config(&config)?)
        }
        _ => bail!(
            "用法: s9a5 serve|stop CONFIG / import CONFIG SAVE_DIR / prepare PVF_TEXT_DIR CATALOG_JSON / check [CONFIG]"
        ),
    }
}

fn check(app: &App) -> Result<()> {
    println!("{}", app.summary()?);
    Ok(())
}

#[cfg(test)]
#[test]
fn stop_uses_the_original_run_directory_when_next_ports_conflict() -> Result<()> {
    use serde_json::json;
    use std::{
        fs,
        time::{SystemTime, UNIX_EPOCH},
    };

    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let root = std::env::temp_dir().join(format!("stop-target-{nonce}"));
    let dir = root.join("running");
    let config = root.join("server.json");
    let receipt = dir.join("ready.json");
    let stop = ["stop".into(), config.display().to_string()];
    fs::create_dir(&root)?;
    fs::create_dir(&dir)?;
    // 配置文件旁也有其他实例，不能在缺少目标或回执时退回这里。
    fs::write(root.join("ready.json"), br#"{"instance":"200-8"}"#)?;
    for bad in [
        "{}",
        r#"{"run_directory":""}"#,
        r#"{"run_directory":"missing"}"#,
        r#"{"run_directory":".","run_directory":"running"}"#,
        r#"["."]"#,
        r#"{"run_directory":"." "#,
    ] {
        fs::write(&config, bad)?;
        assert!(run(&stop).is_err());
    }
    assert!(!root.join("missing").exists());

    let next = json!({
        "run_directory": "running", "database": "test.sqlite",
        "directory": 40701, "ordinary": 40702, "gm": 40703, "island": 40704,
        "secondary": {"account_id": 42, "directory": 40711, "ordinary": 40702, "island": 40714}
    });
    fs::write(&config, next.to_string())?;
    let err = run(&["check".into(), stop[1].clone()]).unwrap_err();
    assert!(err.to_string().contains("端口冲突"));
    assert!(run(&stop).is_err());
    for bad in ["{}", r#"{"instance":""}"#, r#"{"instance":"../200-8"}"#] {
        fs::write(&receipt, bad)?;
        assert!(run(&stop).is_err());
    }
    assert_eq!(fs::read_dir(&dir)?.count(), 1);
    // 原单账号回执无需包含新配置的副账号。
    fs::write(
        &receipt,
        br#"{"instance":"123-45","pid":45,"ordinary":40702}"#,
    )?;
    run(&stop)?;
    assert!(dir.join("stop-123-45").is_file());
    fs::remove_file(dir.join("stop-123-45"))?;

    fs::write(&config, json!({"run_directory": dir}).to_string())?;
    fs::write(&receipt, br#"{"instance":"987"}"#)?;
    run(&stop)?;
    assert!(dir.join("stop-987").is_file());
    assert!(!root.join("stop-200-8").exists());
    assert!(!root.join("test.sqlite").exists());
    fs::remove_file(dir.join("stop-987"))?;
    fs::remove_file(receipt)?;
    fs::remove_dir(dir)?;
    fs::remove_file(config)?;
    fs::remove_file(root.join("ready.json"))?;
    fs::remove_dir(root)?;
    Ok(())
}

#[cfg(test)]
#[cfg(debug_assertions)]
#[test]
fn import_requires_an_existing_save_and_only_opens_the_primary_account() -> Result<()> {
    use std::{
        fs,
        time::{SystemTime, UNIX_EPOCH},
    };

    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let root = std::env::temp_dir().join(format!("skill-import-{nonce}"));
    let source = root.join("legacy");
    let config = root.join("server.json");
    let database = root.join("test.sqlite");
    fs::create_dir(&root)?;
    let json = serde_json::json!({
        "directory": 40701, "ordinary": 40702, "gm": 40703, "island": 40704,
        "database": "test.sqlite", "run_directory": ".",
        "secondary": {"account_id": 42, "directory": 40711, "ordinary": 40712, "island": 40714}
    });
    fs::write(&config, json.to_string())?;
    let args = [
        "import".into(),
        config.display().to_string(),
        source.display().to_string(),
    ];
    assert!(run(&args).is_err());
    fs::create_dir(&source)?;
    assert!(run(&args).is_err());
    assert!(!database.exists());
    for bytes in [&b""[..], b"not a save"] {
        fs::write(&database, bytes)?;
        assert!(run(&args).is_err());
        assert_eq!(fs::read(&database)?, bytes);
    }
    fs::remove_file(&database)?;
    drop(App::open(&database, None)?);
    run(&args)?;
    // 导入没有自动创建配置中的第二账号。
    assert!(App::local_accounts(&Config::load(&config)?, &mut |_| {}).is_err());
    fs::remove_file(database)?;
    fs::remove_file(config)?;
    fs::remove_dir(source)?;
    fs::remove_dir(root)?;
    Ok(())
}
