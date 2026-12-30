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

fn expire_for_accounts(
    app: &App,
    secondary: Option<&App>,
    now: u64,
    expire: fn(&App, u64) -> Result<usize>,
) -> Result<usize> {
    std::iter::once(app)
        .chain(secondary)
        .map(|owner| expire(owner, now))
        .sum()
}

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
        let completed = |count| Startup::Complete {
            count,
            skipped: 0,
            stats: None,
            cache: None,
            schema: None,
        };
        progress(completed(None));
        let (app, secondary) = App::local_accounts(&c, &mut progress)?;
        ensure!(
            secondary.is_some() == c.secondary.is_some(),
            "账号入口未正确绑定"
        );
        progress(Startup::Begin("listen"));
        let listeners = network::bind(&c)?;
        progress(completed(None));
        let cutoff = now();
        progress(Startup::Begin("mail_expiry"));
        let expired =
            expire_for_accounts(&app, secondary.as_ref(), cutoff, App::expire_system_mail)?;
        progress(completed(Some(expired)));
        progress(Startup::Begin("player_mail_expiry"));
        let bounced =
            expire_for_accounts(&app, secondary.as_ref(), cutoff, App::expire_player_mail)?;
        progress(completed(Some(bounced)));
        progress(Startup::Begin("mailbox_expiry"));
        let expired_letters =
            expire_for_accounts(&app, secondary.as_ref(), cutoff, App::expire_mailbox)?;
        progress(completed(Some(expired_letters)));
        progress(Startup::Begin("auction_expiry"));
        let returned = expire_for_accounts(&app, secondary.as_ref(), cutoff, App::expire_auctions)?;
        progress(completed(Some(returned)));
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
        let cutoff = now();
        let expired = expire_for_accounts(
            &rt.app,
            rt.secondary.as_ref(),
            cutoff,
            App::expire_system_mail,
        )?;
        let bounced = expire_for_accounts(
            &rt.app,
            rt.secondary.as_ref(),
            cutoff,
            App::expire_player_mail,
        )?;
        let expired_letters =
            expire_for_accounts(&rt.app, rt.secondary.as_ref(), cutoff, App::expire_mailbox)?;
        let returned =
            expire_for_accounts(&rt.app, rt.secondary.as_ref(), cutoff, App::expire_auctions)?;
        log.emit(
            Level::Info,
            "shutdown_complete",
            move || json!({"expired_mail": expired, "returned_player_mail": bounced,
                "expired_mailbox_letters": expired_letters, "expired_auctions": returned}),
        );
        Ok(())
    })();
    if let Err(error) = result {
        let elapsed = since.elapsed().as_millis();
        let total = start.elapsed().as_millis();
        let reason = match stage {
            "database" => "database_initialization_failed",
            "listen" => "bind_failed",
            "mail_expiry" => "mail_expiry_failed",
            "player_mail_expiry" => "player_mail_expiry_failed",
            "mailbox_expiry" => "mailbox_expiry_failed",
            "auction_expiry" => "auction_expiry_failed",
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

#[cfg(test)]
#[cfg(debug_assertions)]
#[test]
fn mail_expiry_is_explicit_and_runs_for_both_configured_accounts() -> Result<()> {
    use application::{
        ClientSession, MailAttachment, MailDraft, MailGift, SecondaryAccount, auction, parties::Peer, player_mail,
    };
    use std::time::{SystemTime, UNIX_EPOCH};

    let expire_system_mail = |app: &App, secondary: Option<&App>, now| {
        expire_for_accounts(app, secondary, now, App::expire_system_mail)
    };
    let nonce = SystemTime::now().duration_since(UNIX_EPOCH)?.as_nanos();
    let dir = std::env::temp_dir().join(format!("mail-expiry-{nonce}"));
    fs::create_dir(&dir)?;
    let items = dir.join("items.json");
    fs::write(&items, br#"[{"template":201,"name":"Tea","max_stack":3,"client_material":810201,"bag_page":"consumables","free_transfer":true}]"#)?;
    let config = || Config {
        database: dir.join("test.sqlite"),
        items: Some(items.clone()),
        directory: 33101,
        ordinary: 33102,
        gm: 33103,
        island: 33104,
        secondary: Some(SecondaryAccount {
            account_id: 10002,
            directory: 33201,
            ordinary: 33202,
            island: 33204,
        }),
        ..Config::default()
    };
    let open = || -> Result<(App, App)> {
        let (primary, secondary) = App::local_accounts(&config(), &mut |_| {})?;
        Ok((primary, secondary.unwrap()))
    };
    let (a, b) = open()?;
    for (app, port, account, name) in [(&a, 33102, "10001", "Cloud"), (&b, 33202, "10002", "Flame")]
    {
        let mut client = ClientSession::new(11, port);
        let mut login = (account.len() as u32).to_le_bytes().to_vec();
        login.extend(account.bytes());
        client.dispatch(app, 1, 1, &login, 1)?;
        client.dispatch(app, 8, 2, &[], 2)?;
        let mut create = vec![16];
        create.extend((name.len() as u32).to_le_bytes());
        create.extend(name.bytes());
        create.extend([0, 0, 1, 0, 255, 1, 3, 0, 0, 0, 0]);
        client.dispatch(app, wire::character::CREATE, 3, &create, 3)?;
        let id = app.roles()?[0].id;
        for expires_at in [100, 101] {
            let parcel = MailAttachment {
                template: 201,
                quantity: 1,
                expires_at,
            };
            app.deliver_system_mail(id, &format!("test-{expires_at}"), parcel, 1)?;
            let draft = MailDraft {
                source: format!("mailbox-{expires_at}"), sender: 0, recipient: id,
                sender_code: 0, sender_name: b"System".to_vec(), recipient_name: Vec::new(),
                message: Vec::new(), display_time: 1, expires_at, postage: 0,
                gold: if expires_at == 101 { 7 } else { 0 },
            };
            let gifts = if expires_at == 100 { vec![MailGift { template: 201, quantity: 1 }] } else { Vec::new() };
            assert!(app.deliver_system_letter(&draft, &gifts, 1)?);
        }
        let parcel = MailAttachment {
            template: 201,
            quantity: if std::ptr::eq(app, &b) { 2 } else { 1 },
            expires_at: 300,
        };
        app.deliver_system_mail(id, "listing", parcel, 3)?;
        let bag = app.claim_system_mail(id, "listing", 3)?;
        let item = bag.items.iter().find(|item| item.template == 201).unwrap();
        client.dispatch(app, 4, 4, &[0, 0], 4)?;
        client.dispatch(app, 666, 5, &[], 5)?;
        let mut travel = [0; 13];
        travel[0] = 38;
        client.dispatch(app, 36, 6, &travel, 6)?;
        let active = |key, current: &ClientSession| key == 11 && std::ptr::eq(current, &client);
        let seller = Peer {
            app,
            session: &client,
            connection: 11,
            active: &active,
        };
        let offer = auction::quote(seller, item.position.slot, 1, 7)?;
        assert!(auction::list(
            seller,
            &format!("order-{id}"),
            offer,
            5,
            101,
            7
        )?);
        if std::ptr::eq(app, &b) {
            let attachment = player_mail::quote(seller, item.position.slot, 1, 8)?;
            assert!(player_mail::send(
                seller,
                a.roles()?[0].id,
                "return-test",
                attachment,
                100,
                8
            )?);
        }
    }
    drop((a, b));

    // 配置装配、检查摘要和旧技能导入均不应按宿主当前时间结清合成时钟的信件。
    App::from_config(&config())?.summary()?;
    assert_eq!(App::import_legacy(config(), &dir)?, 0);
    let (a, b) = open()?;
    assert_eq!(expire_system_mail(&a, None, 99)?, 0);
    assert_eq!(expire_system_mail(&a, None, 100)?, 1);
    assert_eq!(
        expire_for_accounts(&b, None, 100, App::expire_player_mail)?,
        0
    );
    assert_eq!(
        expire_for_accounts(&a, Some(&b), 100, App::expire_player_mail)?,
        1
    );
    assert_eq!(b.pending_system_mail(b.roles()?[0].id, 1)?.len(), 2);
    assert_eq!(expire_system_mail(&a, Some(&b), 100)?, 1);
    assert_eq!(expire_system_mail(&a, Some(&b), 101)?, 2);
    assert_eq!(expire_for_accounts(&a, None, 99, App::expire_mailbox)?, 0);
    assert_eq!(expire_for_accounts(&a, None, 100, App::expire_mailbox)?, 1);
    assert_eq!(expire_for_accounts(&a, Some(&b), 100, App::expire_mailbox)?, 1);
    assert_eq!(expire_for_accounts(&a, Some(&b), 101, App::expire_mailbox)?, 2);
    assert_eq!(
        expire_for_accounts(&a, Some(&b), 100, App::expire_auctions)?,
        0
    );
    assert_eq!(expire_for_accounts(&a, None, 101, App::expire_auctions)?, 1);
    assert_eq!(
        expire_for_accounts(&a, Some(&b), 101, App::expire_auctions)?,
        1
    );
    drop((a, b));
    let (a, b) = open()?;
    assert_eq!(expire_system_mail(&a, Some(&b), 1)?, 0);
    assert_eq!(expire_for_accounts(&a, Some(&b), 101, App::expire_mailbox)?, 0);
    assert_eq!(
        expire_for_accounts(&a, Some(&b), 100, App::expire_player_mail)?,
        0
    );
    assert_eq!(
        expire_for_accounts(&a, Some(&b), 101, App::expire_auctions)?,
        0
    );
    for owner in [&a, &b] {
        let id = owner.roles()?[0].id;
        assert!(owner.pending_system_mail(id, 1)?.is_empty());
        assert!(owner.claim_system_mail(id, "test-100", 1).is_err());
    }
    drop((a, b));
    fs::remove_file(config().database)?;
    fs::remove_file(items)?;
    fs::remove_dir(dir)?;
    Ok(())
}
