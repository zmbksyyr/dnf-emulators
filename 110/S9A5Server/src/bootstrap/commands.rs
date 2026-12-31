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
        [op, config, letter] if op == "deliver-mail" => {
            let c = Config::load(Path::new(config))
                .map_err(|_| anyhow::anyhow!("系统信件配置无法读取或校验"))?;
            let fresh = App::deliver_mail_file(&c, Path::new(letter))?;
            println!(
                "{}",
                if fresh {
                    "系统信件已投递"
                } else {
                    "同来源系统信件投递记录已存在"
                }
            );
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
            "用法: s9a5 serve|stop CONFIG / import CONFIG SAVE_DIR / deliver-mail CONFIG LETTER_JSON / prepare PVF_TEXT_DIR CATALOG_JSON / check [CONFIG]"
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

#[cfg(test)]
#[test]
fn deliver_mail_command_rejects_bad_input_and_missing_or_wrong_database() -> Result<()> {
    use std::{
        fs,
        time::{SystemTime, UNIX_EPOCH},
    };
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let root = std::env::temp_dir().join(format!("s9-deliver-mail-command-{nonce}"));
    let config = root.join("test.json");
    let letter = root.join("letter.json");
    let database = root.join("absent.sqlite");
    fs::create_dir(&root)?;
    fs::write(
        &config,
        serde_json::json!({
            "directory": 40701, "ordinary": 40702, "gm": 40703, "island": 40704,
            "database": "absent.sqlite", "run_directory": "unused"
        })
        .to_string(),
    )?;
    let args = [
        "deliver-mail".into(),
        config.display().to_string(),
        letter.display().to_string(),
    ];
    assert!(run(&args[..2]).is_err());
    fs::write(&letter, b"{\"private-field\":\"not-display\"}")?;
    let error = run(&args).unwrap_err().to_string();
    assert!(!error.contains("private-field") && !error.contains("not-display"));
    fs::write(
        &letter,
        serde_json::json!({
            "source": "command-test", "account_id": 10001, "character_id": 1,
            "sender_code": 0, "sender_name": "服务通知", "message": "测试内容",
            "display_time": 123, "expires_at": u64::from(u32::MAX), "gold": 0, "gifts": []
        })
        .to_string(),
    )?;
    let error = run(&args).unwrap_err().to_string();
    assert!(error.contains("已有正式存档"));
    assert!(!error.contains("absent.sqlite") && !database.exists());
    fs::write(&database, b"not a database")?;
    assert!(run(&args).is_err());
    assert_eq!(fs::read(&database)?, b"not a database");
    assert!(!root.join("unused").exists());
    fs::remove_file(database)?;
    fs::remove_file(letter)?;
    fs::remove_file(config)?;
    fs::remove_dir(root)?;
    Ok(())
}

#[cfg(test)]
#[cfg(debug_assertions)]
#[test]
fn deliver_mail_command_persists_once_and_notifies_on_town_entry() -> Result<()> {
    use application::ClientSession;
    use serde_json::json;
    use std::{
        fs,
        time::{SystemTime, UNIX_EPOCH},
    };
    use wire::mailbox;

    let time = SystemTime::now().duration_since(UNIX_EPOCH)?;
    let now = time.as_secs();
    let root = std::env::temp_dir().join(format!("s9-mail-delivery-{}", time.as_nanos()));
    let config = root.join("本地 配置.json");
    let letter = root.join("系统 信件.json");
    let database = root.join("test.sqlite");
    fs::create_dir(&root)?;
    fs::write(
        &config,
        json!({
            "directory": 40701, "ordinary": 40702, "gm": 40703, "island": 40704,
            "database": "test.sqlite", "run_directory": "unused"
        })
        .to_string(),
    )?;
    let settings = Config::load(&config)?;
    assert_eq!(settings.database, database);
    let login = |app: &App| -> Result<ClientSession> {
        let mut client = ClientSession::new(11, settings.ordinary);
        client.dispatch(app, 1, 1, b"\x05\0\0\x0010001", now)?;
        client.dispatch(app, 8, 2, &[], now)?;
        Ok(client)
    };
    let (app, _) = App::local_accounts(&settings, &mut |_| {})?;
    let mut client = login(&app)?;
    let name = b"Cloud";
    let mut create = vec![16];
    create.extend((name.len() as u32).to_le_bytes());
    create.extend(name);
    create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
    client.dispatch(&app, wire::character::CREATE, 3, &create, now)?;
    let roles = app.roles()?;
    assert_eq!(roles.len(), 1);
    let character = roles[0].id;
    drop((client, app));

    let args = [
        "deliver-mail".into(),
        config.display().to_string(),
        letter.display().to_string(),
    ];
    let mut draft = json!({
        "source": "command-delivery-test", "account_id": 10001, "character_id": character,
        "sender_code": 0, "sender_name": "服务通知", "message": "投递测试",
        "display_time": 123, "expires_at": now + 3600, "gold": 0, "gifts": []
    });
    fs::write(&letter, draft.to_string())?;
    run(&args)?;
    run(&args)?;
    draft["message"] = json!("冲突正文");
    fs::write(&letter, draft.to_string())?;
    assert!(run(&args).is_err());

    let (app, _) = App::local_accounts(&settings, &mut |_| {})?;
    let mut client = login(&app)?;
    client.dispatch(&app, 4, 3, &[0, 0], now)?;
    let entered = client.dispatch(&app, 666, 4, &[], now)?;
    assert!(entered.contains(&mailbox::alarm(1)?));
    let opened = client.dispatch(&app, mailbox::OPEN, 5, &[0], now)?;
    assert!(opened.contains(&mailbox::open_ack()));
    let list = opened
        .iter()
        .find(|packet| packet.id == mailbox::LIST)
        .expect("邮箱列表");
    // 无附件、无后续页、恰好一封，且冲突投递没有改写原正文。
    assert_eq!(list.body[..6], [0, 0, 0, 0, 1, 0]);
    let original = mailbox::encode_text("投递测试")?;
    assert!(
        list.body
            .windows(original.len())
            .any(|part| part == original)
    );
    drop((client, app));

    assert!(!root.join("unused").exists());
    fs::remove_file(database)?;
    fs::remove_file(letter)?;
    fs::remove_file(config)?;
    fs::remove_dir(root)?;
    Ok(())
}
