use super::*;
use crate::session::Session;
use anyhow::Result;
use game::{Repository, dungeons::experience::ClearPotion};
use std::path::Path;

fn fixture(database: &Path, native: bool) -> Result<App> {
    let files = [981, 982].map(|id| {
        std::env::temp_dir().join(format!("clear-potion-{id}-{}.json", Session::serial()))
    });
    for (id, file) in [981, 982].into_iter().zip(&files) {
        std::fs::write(
            file,
            serde_json::to_vec(&serde_json::json!({
                "id":id,"town":39,"area":0,"rooms":[{
                    "cell":[0,0],"map":1101,"monsters":[{"ordinal":1,"template":7301,"level":1,"boss":true}]
                }]
            }))?,
        )?;
    }
    let loaded = App::fixture_from_config(&Config {
        database: database.into(),
        pvf: native.then(|| crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        solo_dungeon: Some(SoloConfig::Routes(
            files.iter().cloned().map(SoloConfig::File).collect(),
        )),
        ..Config::default()
    });
    for file in files {
        std::fs::remove_file(file)?;
    }
    let mut app = loaded?;
    for id in [981, 982] {
        app.resources.solo_dungeons.get_mut(&id).unwrap()[0].clear_experience = 400;
    }
    if !native {
        app.resources.catalog.experience = (0..110).map(|n| n * 10_000).collect();
        let room = &mut app.resources.solo_dungeons.get_mut(&982).unwrap()[0].rooms[0];
        std::sync::Arc::make_mut(room).monsters[0].experience = 30;
    }
    Ok(app)
}

fn enter(app: &App, id: u32, slot: u16, now: u64) -> Result<Session> {
    let (mut s, _) = login(app, 11, slot);
    let mut entry = [0; 25];
    entry[..4].copy_from_slice(&id.to_le_bytes());
    app.dispatch(&mut s, 15, &[0; 4], now)?;
    app.dispatch(&mut s, 16, &entry, now)?;
    app.dispatch(&mut s, 37, &[], now)?;
    Ok(s)
}

fn death(s: &Session) -> Vec<u8> {
    let mut report = u32::from(s.solo.as_ref().unwrap().keys()[0])
        .to_le_bytes()
        .to_vec();
    report.extend(s.selected.unwrap().to_le_bytes());
    report
}

fn settle(app: &App, s: &mut Session, now: u64, expected: u32) -> Result<()> {
    let result = app.dispatch(s, 46, &[], now)?;
    let n35 = &result.iter().find(|p| p.id == 35).unwrap().body;
    assert_eq!((u32at(n35, 0)?, u32at(n35, 21)?), (400, expected));
    let run = s.solo.as_ref().unwrap();
    assert_eq!(run.experience.potion, u64::from(expected));
    assert_eq!(
        app.db
            .solo_run(s.selected.unwrap(), run.dungeon_id())?
            .as_ref(),
        Some(run)
    );
    let saved = app.db.get(s.selected.unwrap())?.experience;
    assert_eq!(app.dispatch(s, 46, &[], now + 1)?, result);
    assert_eq!(app.db.get(s.selected.unwrap())?.experience, saved);
    Ok(())
}

#[test]
fn solo_clear_potion_stays_with_the_cleared_run_across_rollback_and_relogin() -> Result<()> {
    let database = std::env::temp_dir().join(format!("clear-potion-{}.sqlite", Session::serial()));
    let mut app = fixture(&database, false)?;
    let sql = rusqlite::Connection::open(&database)?;
    let mut first = enter(&app, 981, 0, 100)?;
    let hit = death(&first);
    // 角色药效在会话快照之后变化，必须在写事务中取值。无击杀经验时不读取额外权益。
    app.db.change(1, |role| {
        role.clear_potion = Some(ClearPotion {
            basis_points: 2500,
            expires_at: 102,
        });
        Ok(())
    })?;
    app.set_dungeon_benefits(|_, _, _| panic!("仅冻结药效时不能读取权益"));
    let before = first.solo.clone();
    sql.execute_batch(
        "CREATE TRIGGER reject_potion_save AFTER UPDATE ON solo_runs
        BEGIN SELECT RAISE(ABORT,'potion save rollback'); END;",
    )?;
    let err = app.dispatch(&mut first, 39, &hit, 101).unwrap_err();
    assert!(format!("{err:#}").contains("potion save rollback"));
    assert_eq!(first.solo, before);
    assert_eq!(app.db.solo_run(1, 981)?, before);
    sql.execute_batch("DROP TRIGGER reject_potion_save")?;
    app.dispatch(&mut first, 39, &hit, 101)?;
    app.dispatch(&mut first, 39, &hit, 102)?;
    assert_eq!(
        first.solo.as_ref().unwrap().experience.clear_potion_bp,
        Some(2500)
    );
    app.set_dungeon_benefits(|_, _, _| Default::default());

    // 另一图有击杀经验，清场恰好到期。新药既不能追溯到这一局，也不能替换第一局的药效。
    let mut second = enter(&app, 982, 0, 102)?;
    let hit = death(&second);
    app.dispatch(&mut second, 39, &hit, 102)?;
    assert_eq!(
        second.solo.as_ref().unwrap().experience.clear_potion_bp,
        Some(0)
    );
    assert_eq!(app.db.get(1)?.experience, Some(30));
    app.db.change(1, |role| {
        role.clear_potion = Some(ClearPotion {
            basis_points: 10000,
            expires_at: 300,
        });
        Ok(())
    })?;

    let mut first = enter(&app, 981, 0, 104)?;
    let checkpoint = first.solo.clone();
    let mut altered = checkpoint.clone().unwrap();
    altered.settled = true;
    altered.experience.clear_potion_bp = Some(10000);
    assert!(
        checkpoint
            .as_ref()
            .unwrap()
            .require_new_settlement(&altered)
            .is_err()
    );
    sql.execute_batch(
        "CREATE TRIGGER reject_potion_settle AFTER UPDATE ON solo_runs
        BEGIN SELECT RAISE(ABORT,'potion settle rollback'); END;",
    )?;
    let err = app.dispatch(&mut first, 46, &[], 105).unwrap_err();
    assert!(format!("{err:#}").contains("potion settle rollback"));
    assert_eq!(first.solo, checkpoint);
    assert_eq!(app.db.solo_run(1, 981)?, checkpoint);
    assert_eq!(app.db.get(1)?.experience, Some(30));
    sql.execute_batch("DROP TRIGGER reject_potion_settle")?;
    settle(&app, &mut first, 106, 100)?;
    let mut second = enter(&app, 982, 0, 108)?;
    settle(&app, &mut second, 109, 0)?;
    assert_eq!(app.db.get(1)?.experience, Some(930));
    drop(sql);
    drop(app);
    std::fs::remove_file(database)?;
    Ok(())
}

#[test]
fn solo_clear_potion_legacy_checkpoint_keeps_old_settlement_and_cas() -> Result<()> {
    let app = fixture(Path::new(":memory:"), false)?;
    app.db.change(1, |role| {
        role.clear_potion = Some(ClearPotion {
            basis_points: 5000,
            expires_at: 10,
        });
        Ok(())
    })?;
    let mut s = enter(&app, 982, 0, 1)?;
    let hit = death(&s);
    app.dispatch(&mut s, 39, &hit, 9)?;
    let pending = s.solo.unwrap();
    let mut legacy = serde_json::to_value(&pending)?;
    legacy["experience"]
        .as_object_mut()
        .unwrap()
        .remove("clear_potion_bp");
    let restored = serde_json::from_value(legacy.clone())?;
    app.db.checkpoint_solo(1, Some(&pending), Some(&restored))?;
    assert_eq!(
        serde_json::to_value(app.db.solo_run(1, 982)?.unwrap())?,
        legacy
    );
    let mut resumed = enter(&app, 982, 0, 15)?;
    settle(&app, &mut resumed, 16, 200)?;
    assert_eq!(app.db.get(1)?.experience, Some(630));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn v50_solo_clear_potion_used_in_another_dungeon_is_not_retroactive() -> Result<()> {
    let app = fixture(Path::new(":memory:"), true)?;
    let potion = app.resources.items.get(7377)?;
    app.db.change(4, |role| {
        role.level = 108;
        role.experience = None;
        role.skills.clear();
        role.refresh(&app.resources.catalog, false)
    })?;
    let saved = app
        .db
        .edit_assets(4, app.db.asset_revision(4)?, |assets, _| {
            assets.grant(potion, 1, serde_json::Value::Null)?;
            Ok(())
        })?;
    let slot = saved
        .items
        .iter()
        .find(|item| item.template == potion.template)
        .and_then(wire::inventory::client_bag_slot)
        .unwrap();
    let mut use_item = [0; 15];
    use_item[..2].copy_from_slice(&slot.to_le_bytes());
    use_item[7..11].copy_from_slice(&potion.template.to_le_bytes());
    let mut first = enter(&app, 981, 3, 100)?;
    let hit = death(&first);
    app.dispatch(&mut first, 39, &hit, 101)?;
    assert!(app.dispatch(&mut first, 44, &use_item, 102).is_err());
    let mut second = enter(&app, 982, 3, 103)?;
    app.dispatch(&mut second, 44, &use_item, 104)?;
    let hit = death(&second);
    app.dispatch(&mut second, 39, &hit, 105)?;
    assert_eq!(app.db.get(4)?.clear_potion.unwrap().expires_at, 7304);
    let mut resumed = enter(&app, 981, 3, 106)?;
    settle(&app, &mut resumed, 107, 0)?;
    let mut resumed = enter(&app, 982, 3, 7305)?;
    settle(&app, &mut resumed, 7306, 400)?;
    Ok(())
}
