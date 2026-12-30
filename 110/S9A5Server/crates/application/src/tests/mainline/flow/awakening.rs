use super::*;
use crate::session::Scene;
use resources::quests::quest_progress_id;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对3355结算后的觉醒接取"]
fn v50_first_awakening_requires_town_after_claim() -> Result<()> {
    let (app, mut s, slot) = before_settlement_awakening(3355, 50, 0)?;
    settle_and_claim(&app, &mut s, 3355)?;
    assert_awakening_acceptance(&app, &mut s, slot, 3355, 21096, 1, 50)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对3354结算后普通后继3355仍可接取"]
fn v50_ordinary_successor_accepts_after_claim() -> Result<()> {
    let (app, mut s, _) = before_settlement_awakening(3354, 50, 0)?;
    let cat = &app.resources.quests.native_quests;
    let ordinary = cat.get(3355).context("缺少普通后继3355")?;
    assert!(ordinary.epic && ordinary.awakening.is_none() && ordinary.requires_quest(3354));
    settle_and_claim(&app, &mut s, 3354)?;
    command(&app, &mut s, 31, 3355, &[])?;
    let character = s.selected.context("未选角")?;
    assert!(app.db.progress(character, ordinary.progress.id)?.accepted);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对22467结算后的三觉接取"]
fn v50_third_awakening_requires_town_after_claim() -> Result<()> {
    let (app, mut s, slot) = before_settlement_awakening(22467, 101, 2)?;
    settle_and_claim(&app, &mut s, 22467)?;
    assert_awakening_acceptance(&app, &mut s, slot, 22467, 22468, 3, 101)
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对21115是否进入现有剧情结算索引"]
fn v50_episode_successor_has_no_story_predecessor() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Config::default()
    })?;
    let index = &app.resources.quests;
    let cat = &index.native_quests;
    assert_eq!(cat.scripts()[&21115].grade, "[episode]");
    let successor = &cat.scripts()[&21116];
    assert_eq!(successor.grade, "[episode]");
    assert_eq!(successor.prerequisites, [vec![21115]]);
    assert!(successor.required_answers.is_empty());
    assert!(cat.get(21115).is_none_or(|q| index.story_room(q).is_none()));
    Ok(())
}

fn before_settlement_awakening(previous: u16, level: u8, stage: u8) -> Result<(App, Session, u16)> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").context("缺少 PVF")?.into(),
        }),
        ..Config::default()
    })?;
    let mut creation = Session::new(11, 33102);
    app.dispatch(&mut creation, 1, b"\x05\0\0\x0010001", 1)?;
    let mut request = vec![16];
    request.extend(b"\x07\0\0\0Awakens");
    request.extend([0, 0, 0, 0, 255, 0, 1, 0, 0, 0, 0]);
    let created = app.dispatch(&mut creation, wire::character::CREATE, &request, 1)?;
    let slot = wire::u16at(&created[0].body, 1)?;
    let role = app.db.role_at_slot(slot)?;
    assert_eq!((role.job, role.grow, role.stage), (16, 1, 0));
    // 只准备结算前所需的角色与前置历史；本次要交付及接取的任务不预置进度。
    app.db.change(role.id, |r| {
        r.pending_tutorial = None;
        r.level = level;
        r.experience = None;
        r.set_awakening(&app.resources.catalog, stage)
    })?;
    let cat = &app.resources.quests.native_quests;
    for prior in sweep::prior(cat, previous, role.job, role.grow) {
        app.db.record_progress(role.id, quest_progress_id(prior), |p| {
            p.claimed = true;
            Ok(())
        })?;
    }
    let (s, _) = login(&app, 11, slot);
    assert_eq!(s.selected, Some(role.id));
    Ok((app, s, slot))
}

fn settle_and_claim(app: &App, s: &mut Session, previous: u16) -> Result<()> {
    command(app, s, 31, previous, &[])?;
    let quest = app.resources.quests.native_quests.get(previous).context("缺少前项")?;
    let (dungeon, _) = app.resources.quests.story_room(quest).context("缺少前项剧情迷宫")?;
    let character = s.selected.context("未选角")?;
    battle(app, s, previous, dungeon).with_context(|| format!("清场 Q{previous}"))?;
    assert!(s.at_solo_result());
    command(app, s, 34, previous, &[255, 255, 1, 0, 255, 255])?;
    assert!(s.at_solo_result());
    assert!(app.db.progress(character, quest.progress.id)?.claimed);
    Ok(())
}

fn assert_awakening_acceptance(app: &App, s: &mut Session, slot: u16, previous: u16, next: u16, stage: u8, level: u8) -> Result<()> {
    let character = s.selected.context("未选角")?;
    let cat = &app.resources.quests.native_quests;
    let quest = cat.get(next).context("缺少觉醒后继")?;
    let role = app.db.get(character)?;
    let state = app.character_quests(&role)?;
    let assets = app.db.assets(character)?;
    assert_eq!((role.job, role.grow, role.stage, role.level), (16, 1, stage - 1, level));
    assert_eq!(quest.awakening, Some(stage));
    assert!(quest.epic && quest.requires_quest(previous));
    assert!(state.completed.contains(&u32::from(previous)));
    assert!(app.available_quests(&role, &state, Some(&assets))?.contains(&next));
    assert!(!state.active.contains(&u32::from(next)) && !state.completed.contains(&u32::from(next)));
    let run = s.solo.clone().context("缺少已结算的战局")?;
    assert!(s.at_solo_result());
    assert_eq!(app.db.solo_run(character, run.dungeon_id())?, Some(run.clone()));
    let progress = app.db.quest_progress(character, app.quest_progress_ids())?;
    let revision = app.db.asset_revision(character)?;
    let snapshots = app.quest_snapshots(character)?;
    let [lo, hi] = next.to_le_bytes();
    let body = [31, 0, lo, hi];
    let reply = app.dispatch(s, 31, &body, 104).unwrap_or_else(|_| wire::rejected(31, &body));
    assert!(reply == [wire::a(31, [0, 19, 0])], "Q{next} 结算现场接取，首个回包 {:?}，共 {} 包", reply.first(), reply.len());
    assert_eq!(app.db.quest_progress(character, app.quest_progress_ids())?, progress);
    assert_eq!(app.db.assets(character)?, assets);
    assert_eq!(app.db.asset_revision(character)?, revision);
    assert_eq!(serde_json::to_value(app.db.get(character)?)?, serde_json::to_value(&role)?);
    assert_eq!(app.quest_snapshots(character)?, snapshots);
    assert_eq!(s.solo, Some(run.clone()));
    assert_eq!(app.db.solo_run(character, run.dungeon_id())?, Some(run));
    assert_eq!(s.scene, Scene::Solo);
    assert_eq!(s.selected, Some(character));

    // 原正文在返城后的同一角色可正常接取；失败回执不能留下已接或奖励状态。
    app.dispatch(s, 72, &[1, 2, 1], 105)?;
    assert_eq!(s.scene, Scene::Town);
    let reply = app.dispatch(s, 31, &body, 106)?;
    assert!(reply.iter().any(|p| p.kind == 1 && p.id == 31 && p.body.first() == Some(&1)));
    let accepted = app.db.progress(character, quest.progress.id)?;
    assert!(accepted.accepted && !accepted.claimed && accepted.completed == 0);
    let saved = app.db.get(character)?;
    assert_eq!((saved.stage, saved.level, &saved.skills), (role.stage, role.level, &role.skills));
    assert_eq!(app.db.assets(character)?, assets);
    let (restored, _) = login(app, 11, slot);
    assert_eq!(restored.selected, Some(character));
    assert_eq!(app.db.progress(character, quest.progress.id)?, accepted);
    assert!(app.character_quests(&app.db.get(character)?)?.active.contains(&u32::from(next)));
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，按原版分支建角，连续验证三段觉醒和重登"]
fn v50_archer_awakening_rejoins_each_stage() -> Result<()> {
    check_stages(
        16,
        1,
        21096,
        [3678, 22204, 22205, 22206, 22207],
        [12422, 22465, 22466, 22467, 22468],
    )
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，直接创建猎人，核对一觉到三觉均沿用建角分支"]
fn v50_hunter_creation_rejoins_each_awakening() -> Result<()> {
    check_stages(
        16,
        3,
        22606,
        [3678, 22608, 22609, 22610, 22611],
        [12422, 22616, 22617, 22618, 22619],
    )
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对其他建角分支和无需转职的职业在三段觉醒后的接续"]
fn v50_creation_branches_rejoin_after_awakening() -> Result<()> {
    for (job, grow, first, second, third) in [
        (
            16,
            2,
            21137,
            [3678, 22208, 22209, 22210, 22211],
            [12422, 22469, 22470, 22471, 22472],
        ),
        (
            16,
            4,
            22607,
            [3678, 22612, 22613, 22614, 22615],
            [12422, 22620, 22621, 22622, 22623],
        ),
        (
            9,
            0,
            3423,
            [3678, 22112, 22113, 22114, 22115],
            [12422, 22373, 22374, 22375, 22376],
        ),
        (
            10,
            0,
            3424,
            [3678, 22116, 22117, 22118, 22119],
            [12422, 22377, 22378, 22379, 22380],
        ),
    ] {
        check_stages(job, grow, first, second, third)
            .with_context(|| format!("建角分支 {job}/{grow}"))?;
    }
    Ok(())
}

fn check_stages(job: u8, grow: u8, first: u16, second: [u16; 5], third: [u16; 5]) -> Result<()> {
    let mut config = Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    };
    config.features.debug_epic_level_top_up = true;
    let app = App::fixture_from_config(&config)?;
    let mut creation = Session::new(11, 33102);
    app.dispatch(&mut creation, 1, b"\x05\0\0\x0010001", 1)?;
    let mut request = vec![job];
    request.extend(b"\x07\0\0\0Awakens");
    request.extend([0, 0, 0, 0, 255, 0, grow, 0, 0, 0, 0]);
    let created = app.dispatch(&mut creation, wire::character::CREATE, &request, 1)?;
    let slot = wire::u16at(&created[0].body, 1)?;
    let role = app.db.role_at_slot(slot)?;
    assert_eq!((role.job, role.grow, role.stage), (job, grow, 0));
    let cat = &app.resources.quests.native_quests;
    // 直接用当前创建的角色重选，读回 C4 和 C666。
    let rejoin = || -> Result<_> {
        let mut session = Session::new(11, 33102);
        app.dispatch(&mut session, 1, b"\x05\0\0\x0010001", 1)?;
        app.dispatch(&mut session, 8, &[], 1)?;
        app.dispatch(&mut session, 4, &slot.to_le_bytes(), 1)?;
        let town = app.dispatch(&mut session, 666, &[], 1)?;
        assert_eq!(session.selected, Some(role.id));
        Ok((session, town))
    };

    // 只预置各段起点所需的等级、教程状态和前置历史，不写职业、觉醒阶段或目标任务进度。
    for (stage, history, steps, next) in [
        // 一觉入口位于 39/5，该区域按 TOWN 的 [need quest] 核对 3332。
        (1, &[3156, 3332, 3355][..], &[first][..], 21095),
        // 3514 开放猎人要去的 6/0，3618 开放黑暗武士、缔造者使用的 12/0。
        (2, &[3514, 3618, 3677][..], &second[..], 3697),
        (3, &[12421][..], &third[..], 12876),
    ] {
        app.db.change(role.id, |r| {
            r.pending_tutorial = None;
            r.level = cat.get(steps[0]).unwrap().level.0;
            r.experience = None;
            r.refresh(&app.resources.catalog, false)
        })?;
        for &prior in history {
            app.db
                .record_progress(role.id, quest_progress_id(prior), |p| {
                    p.claimed = true;
                    Ok(())
                })?;
        }
        let (mut s, _) = rejoin()?;
        for &id in steps {
            assert_eq!(s.role.as_ref().unwrap().stage, stage - 1);
            // 缪斯在一觉时已能购买二觉将赠予的被动技能。
            let learned = if id == 22207 {
                let reply = app.dispatch(&mut s, 29, &[0, 1, 61, 0, 0, 1, 0], 99)?;
                let slot = u16::from(reply[0].body[7]);
                let paid = app.db.get(role.id)?;
                let row = paid.skills.iter().find(|r| r.id == 61).unwrap();
                assert_eq!((row.floor, row.level, row.slot), (0, 1, slot));
                Some(slot)
            } else {
                None
            };
            play(&app, &mut s, id, 0).with_context(|| format!("觉醒 Q{id}"))?;
            if let Some(slot) = learned {
                let saved = app.db.get(role.id)?;
                let row = saved.skills.iter().find(|r| r.id == 61).unwrap();
                assert_eq!((row.floor, row.level, row.slot), (1, 1, slot));
                let catalog = &app.resources.catalog;
                let expected = catalog.sp[usize::from(saved.level)] + saved.bonus_sp;
                assert_eq!(i32::from(saved.points(catalog)?.0), expected);
            }
        }
        let saved = app.db.get(role.id)?;
        assert_eq!((saved.job, saved.grow, saved.stage), (job, grow, stage));
        assert_eq!(s.role.as_ref().unwrap().stage, stage);
        let (mut resumed, packets) = rejoin()?;
        let loaded = resumed.role.as_ref().unwrap();
        assert_eq!((loaded.job, loaded.grow, loaded.stage), (job, grow, stage));
        assert_eq!(loaded.skills, saved.skills);
        assert!(packets.contains(&wire::character::skill_book(
            &saved,
            &app.resources.catalog
        )?));
        let state = app.character_quests(&saved)?;
        assert!(
            steps
                .iter()
                .all(|&id| state.completed.contains(&u32::from(id)))
        );
        assert!(!state.completed.contains(&22212) && !state.completed.contains(&22473));
        let available = app.available_quests(&saved, &state, Some(&app.db.assets(role.id)?))?;
        assert!(available.contains(&next));
        assert!(packets.contains(&quests::completed(&state.completed)?));
        assert!(packets.contains(&quests::active_progress(&[])?));
        assert!(packets.contains(&quests::available(saved.level, &available)?));
        command(&app, &mut resumed, 31, next, &[])?;
        command(&app, &mut resumed, 32, next, &[])?;
    }
    Ok(())
}
