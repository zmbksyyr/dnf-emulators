use crate::runtime;
use anyhow::{Result, bail};
use application::{App, Config};
use std::path::Path;

pub(super) fn run(args: &[String]) -> Result<()> {
    match args {
        [op, config] if op == "serve" => {
            let c = Config::load(Path::new(config))?;
            let app = App::from_config(&c)?;
            runtime::run(app, c)
        }
        [op, config] if op == "stop" => runtime::stop(&Config::load(Path::new(config))?),
        [op, config, source] if op == "import" => {
            let c = Config::load(Path::new(config))?;
            let app = App::from_config(&c)?;
            println!("已导入 {} 个角色存档", app.import(Path::new(source))?);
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
