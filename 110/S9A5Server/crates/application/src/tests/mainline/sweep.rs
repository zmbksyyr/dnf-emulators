//! 每条任务使用独立内存库，按角色选择一组前置。预置前置只能证明单条可交付。
use super::*;
use crate::{handlers::accounts::LOCAL_ACCOUNT, session::Session};
use game::{Repository, inventory::AssetRepository};
use wire::quests;

pub(super) fn prior(cat: &Catalog, id: u16, job: u8, grow: u8) -> Vec<u16> {
    let mut history = BTreeSet::new();
    let mut pending = vec![id];
    while let Some(key) = pending.pop() {
        if !history.insert(key) {
            continue;
        }
        let Some(script) = cat.scripts().get(&key) else {
            continue;
        };
        let compatible = |key| {
            cat.get(key)
                .is_some_and(|q| (0..=3).any(|s| q.matches_character(job, grow, s)))
        };
        if let Some(group) = script
            .prerequisites
            .iter()
            .find(|group| {
                group
                    .iter()
                    .all(|&p| u16::try_from(p).is_ok_and(compatible))
            })
            .or_else(|| script.prerequisites.first())
        {
            pending.extend(group.iter().filter_map(|&p| u16::try_from(p).ok()));
        }
        pending.extend(script.required_answers.iter().map(|&(p, _)| p));
    }
    history.remove(&id);
    history.into_iter().collect()
}

fn single(
    app: &mut App,
    roles: &[(game::Role, Option<u32>)],
    id: u16,
    job: u8,
    grow: u8,
    stage: u8,
    verify_claim: bool,
) -> Result<()> {
    let cat = &app.resources.quests.native_quests;
    let q = cat.get(id).context("缺少任务")?;
    let level = q.level.0;
    let mut steps = q.required_answers.clone();
    if matches!(q.objective, Objective::UseItem(_)) {
        if let Some(&p) = cat.scripts()[&id]
            .prerequisites
            .first()
            .and_then(|group| group.first())
        {
            steps.push((p.try_into()?, 0));
        }
    }
    steps.push((id, 0));
    let mut history = prior(cat, id, job, grow);
    history.retain(|p| !steps.iter().any(|(key, _)| p == key));
    let slot = if job == 16 { grow } else { 1 };
    *app.wire.characters[usize::from(slot)]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .context("缺少基础任务列表")? =
        quests::completed(&history.into_iter().map(u32::from).collect::<Vec<_>>())?;
    let mut roster = roles.to_vec();
    let (role, weapon) = &mut roster[usize::from(slot)];
    role.job = job;
    role.grow = grow;
    role.level = level;
    role.stage = stage;
    role.experience = None;
    role.skills.clear();
    *weapon = app.resources.starter_weapons.get(&(job, grow)).copied();
    app.db = store::Store::open(
        std::path::Path::new(":memory:"),
        LOCAL_ACCOUNT,
        &roster,
        app.shared_materials,
    )?;
    let mut s = Session::new(11, 33102);
    for (op, body) in [
        (1, &b"\x05\0\0\x0010001"[..]),
        (8, &[][..]),
        (4, &u16::from(slot).to_le_bytes()[..]),
        (666, &[][..]),
    ] {
        app.dispatch(&mut s, op, body, 100)
            .with_context(|| format!("选角 C{op}"))?;
    }
    // 独立用例只还原已完成前置任务确实发放的材料，当前任务的怪物收集仍要实打。
    if let Objective::Deliver(required) = &q.objective {
        let character = s.selected.unwrap();
        app.db
            .edit_assets(character, app.db.asset_revision(character)?, |assets, _| {
                for item in required {
                    let source = prior(cat, id, job, grow)
                        .into_iter()
                        .filter_map(|p| cat.get(p))
                        .flat_map(|p| &p.progress.items)
                        .find(|reward| {
                            reward.template == item.template && reward.quantity >= item.quantity
                        })
                        .with_context(|| format!("前置未发放 {}", item.template))?;
                    assets.grant(
                        app.resources.items.get(item.template)?,
                        source.quantity,
                        serde_json::Value::Null,
                    )?;
                }
                Ok(())
            })?;
    }
    if verify_claim && let Objective::Collect { items, .. } = &q.objective {
        let assets = app.db.assets(s.selected.unwrap())?;
        for target in items {
            let item = app.resources.items.get(target.template)?;
            assert_eq!(game::quests::collection_held(&assets, item), 0);
        }
    }
    for (key, answer) in steps {
        let rejoin = (key == id && verify_claim).then_some(u16::from(slot));
        flow::play_step(app, &mut s, key, answer, rejoin).with_context(|| format!("Q{key}"))?;
    }
    Ok(())
}

#[test]
#[ignore = "原版 PVF，独立内存库逐条接交"]
fn v50_archer_individual_delivery() -> Result<()> {
    sweep(true)
}

#[test]
#[ignore = "原版 PVF，其他职业专属任务"]
fn v50_other_job_delivery() -> Result<()> {
    sweep(false)
}

fn fixture() -> Result<(App, Vec<(game::Role, Option<u32>)>)> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let roles: Vec<_> = app
        .db
        .roster()?
        .into_iter()
        .map(|(_, r)| {
            let weapon = app.resources.starter_weapons.get(&(r.job, r.grow)).copied();
            (r, weapon)
        })
        .collect();
    Ok((app, roles))
}

fn matching_branch(app: &App, q: &resources::quests::Quest) -> Option<(u8, u8, u8)> {
    app.resources
        .starter_weapons
        .keys()
        .copied()
        .flat_map(|(j, g)| (0..=3).map(move |s| (j, g, s)))
        .filter(|&(j, g, s)| q.matches_character(j, g, s))
        .min_by_key(|&(j, g, s)| (j != 16, g == 0, j, g, s))
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，逐条验证剧情战局内收集、携物交付、重发与重登"]
fn v50_story_collection_claims_from_battle() -> Result<()> {
    let (mut app, roles) = fixture()?;
    // 普通副本收集 12485 由风暴入口用例独立覆盖。
    for id in [3292, 3293, 3594, 3634] {
        let q = app
            .resources
            .quests
            .native_quests
            .get(id)
            .context("缺少收集任务")?;
        assert!(
            app.resources.quests.story_room(q).is_some(),
            "Q{id} 缺少剧情入口"
        );
        if id == 3634 {
            assert!(matches!(q.objective, Objective::Deliver(_)));
            assert_eq!(q.delivery_maps, [91798]);
        } else {
            assert!(matches!(q.objective, Objective::Collect { .. }));
        }
        let (job, grow, stage) = matching_branch(&app, q).context("无匹配职业")?;
        let slot = if job == 16 { u16::from(grow) } else { 1 };
        single(&mut app, &roles, id, job, grow, stage, true)
            .with_context(|| format!("任务 {id} 职业 {job}/{grow} 觉醒 {stage}"))?;
        let (mut s, packets) = crate::tests::login(&app, 11, slot);
        let character = s.selected.context("未选角")?;
        if id == 3634 {
            let before = app.db.assets(character)?;
            let mut claim = 34u16.to_le_bytes().to_vec();
            claim.extend(id.to_le_bytes());
            claim.extend([255, 255, 1, 0, 255, 255]);
            let err = app.dispatch(&mut s, 34, &claim, 106).unwrap_err();
            assert_eq!(err.root_cause().to_string(), "任务需在副本内交付");
            assert_eq!(app.db.assets(character)?, before);
        }
        let (completed, active) = app.entry_quest_states(character)?;
        assert_eq!(
            completed
                .iter()
                .filter(|&&key| key == u32::from(id))
                .count(),
            1
        );
        assert!(!active.contains(&u32::from(id)));
        for snapshot in app.quest_snapshots(character)? {
            assert!(packets.contains(&snapshot), "Q{id} 重登任务书不一致");
        }
    }
    Ok(())
}

fn sweep(archer: bool) -> Result<()> {
    let dir = PathBuf::from(std::env::var_os("S9A5_MAINLINE_AUDIT").context("缺少输出目录")?);
    ensure!(dir.is_absolute());
    fs::create_dir_all(&dir)?;
    let (mut app, roles) = fixture()?;
    let filter = std::env::var("S9A5_SWEEP_IDS").unwrap_or_default();
    let only: BTreeSet<u16> = filter.split(',').filter_map(|v| v.parse().ok()).collect();
    let mut cases = Vec::new();
    for (&id, q) in app.resources.quests.native_quests.definitions() {
        if !q.epic || !only.is_empty() && !only.contains(&id) {
            continue;
        }
        if let Some((job, grow, stage)) = matching_branch(&app, q)
            && (job == 16) == archer
        {
            cases.push((id, job, grow, stage));
        }
    }
    let mut rows = Vec::new();
    let mut passed = 0;
    for (id, job, grow, stage) in cases {
        let result = single(&mut app, &roles, id, job, grow, stage, false);
        passed += usize::from(result.is_ok());
        rows.push(json!({"id":id,"job":job,"grow":grow,"stage":stage,"error":result.err().map(|e|format!("{e:#}"))}));
    }
    let file = if archer {
        "delivery.json"
    } else {
        "other_jobs.json"
    };
    fs::write(dir.join(file), serde_json::to_vec(&rows)?)?;
    eprintln!("{file} 单条接交成功 {passed}/{}", rows.len());
    ensure!(
        !rows.is_empty() && passed == rows.len(),
        "尚有未通过的接交，见 {file}"
    );
    Ok(())
}
