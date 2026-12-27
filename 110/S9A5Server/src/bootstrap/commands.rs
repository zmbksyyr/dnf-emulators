use crate::runtime;
use anyhow::{Result, bail, ensure};
use application::{App, Config};
use std::path::Path;

pub(super) fn run(args: &[String]) -> Result<()> {
    match args {
        [op, config] if op == "serve" => runtime::run(Path::new(config)),
        [op, config] if op == "stop" => runtime::stop(&Config::load(Path::new(config))?),
        [op, config, source] if op == "import" => {
            let mut c = Config::load(Path::new(config))?;
            let source = Path::new(source);
            ensure!(source.is_dir(), "存档目录不存在");
            ensure!(c.database.is_file(), "导入前需要已有角色存档");
            // 导入只面向主账号，不装配第二个账号或触发其背包转换。
            c.secondary = None;
            let app = App::from_config(&c)?;
            println!("已导入 {} 个角色存档", app.import(source)?);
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
