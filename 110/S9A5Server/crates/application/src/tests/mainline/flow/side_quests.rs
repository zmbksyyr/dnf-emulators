use super::*;
use wire::inventory::visible_bag_quantity;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
fn side_quest_rewards_follow_prerequisites_and_claim_once() -> Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    for (slot, steps, prerequisite) in [
        (1, &[2903u16, 2904][..], None),
        (2, &[9179][..], None),
        (3, &[6404][..], Some(6352)),
        (4, &[22751][..], Some(26560)),
    ] {
        let first = steps[0];
        let mut history: Vec<u32> =
            sweep::prior(&app.resources.quests.native_quests, first, 16, slot)
                .into_iter()
                .map(u32::from)
                .collect();
        let enter = |app: &mut App, history: &[u32]| -> Result<Session> {
            *app.wire.characters[usize::from(slot)]
                .town
                .iter_mut()
                .find(|p| p.id == 342)
                .context("缺少任务历史")? = quests::completed(history)?;
            Ok(login(app, 11, slot.into()).0)
        };
        // 两次登录只改变指定前置的完成历史，目标任务仍由正式请求接交。
        if let Some(required) = prerequisite {
            let index = history
                .iter()
                .position(|&id| id == required)
                .context("缺少预期前置")?;
            history.remove(index);
            let mut blocked = enter(&mut app, &history)?;
            let character = blocked.selected.context("未选角")?;
            let role = app.db.get(character)?;
            let assets = app.db.assets(character)?;
            let state = app.character_quests(&role)?;
            assert!(
                !app.available_quests(&role, &state, Some(&assets))?
                    .contains(&first)
            );
            let key = resources::quests::quest_progress_id(first);
            let progress = app.db.progress(character, key)?;
            assert_eq!(
                command(&app, &mut blocked, 31, first, &[])
                    .unwrap_err()
                    .to_string(),
                "角色当前不满足任务条件"
            );
            assert_eq!(app.db.progress(character, key)?, progress);
            assert_eq!(app.db.assets(character)?, assets);
            history.insert(index, required);
        }
        // 22751 的直接前置是 26560，目标区域 202/0 还要求 22580 已交。
        // 先在区域未开放时接取并尝试确认，随后只补充独立的区域开放历史。
        let mut session = enter(&mut app, &history)?;
        if first == 22751 {
            let character = session.selected.context("未选角")?;
            let assets = app.db.assets(character)?;
            let key = resources::quests::quest_progress_id(first);
            command(&app, &mut session, 31, first, &[])?;
            let accepted = app.db.progress(character, key)?;
            assert!(accepted.accepted && !accepted.claimed && accepted.completed == 0);
            session.loc = Location::new(202, 0, 580, 75);
            let q = app.resources.quests.native_quests.get(first).unwrap();
            let Objective::ReachTown(range) = &q.objective else {
                anyhow::bail!("22751 缺少城镇目标");
            };
            assert!(range.contains(session.town_position().unwrap()));
            assert!(
                !app.resources
                    .town_shops
                    .allows_region((202, 0), 110, &history, &[22751])
            );
            assert!(command(&app, &mut session, 33, first, &[0; 5]).is_err());
            assert_eq!(app.db.progress(character, key)?, accepted);
            assert_eq!(app.db.assets(character)?, assets);
            history.push(22580);
            session = enter(&mut app, &history)?;
            assert_eq!(app.db.progress(character, key)?, accepted);
        }
        let catalog = &app.resources.quests.native_quests;
        let character = session.selected.context("未选角")?;
        if steps[0] == 2903 {
            let assets = app.db.assets(character)?;
            assert!(command(&app, &mut session, 31, 2904, &[]).is_err());
            assert_eq!(app.db.assets(character)?, assets);
            assert!(
                !app.db
                    .progress(
                        character,
                        catalog.get(2904).context("缺少 2904")?.progress.id
                    )?
                    .accepted
            );
        }
        for &id in steps {
            let quest = catalog
                .get(id)
                .with_context(|| format!("未装配任务 {id}"))?;
            let [reward] = quest.progress.items.as_slice() else {
                anyhow::bail!("任务 {id} 奖励不符")
            };
            match id {
                6404 => assert_eq!((reward.template, reward.quantity), (490014161, 2)),
                22751 => assert_eq!((reward.template, reward.quantity), (10356150, 1)),
                _ => (),
            }
            let role = app.db.get(character)?;
            let state = app.character_quests(&role)?;
            let before = app.db.assets(character)?;
            let available = app.available_quests(&role, &state, Some(&before))?;
            let count =
                |assets| visible_bag_quantity(assets, &app.resources.items, reward.template);
            if id == 22751 {
                assert!(state.active.contains(&22751) && !available.contains(&id));
                session.loc = Location::new(202, 0, 579, 75);
                assert!(command(&app, &mut session, 33, id, &[0; 5]).is_err());
                session.loc = Location::new(202, 0, 580, 75);
                command(&app, &mut session, 33, id, &[0; 5])?;
                command(&app, &mut session, 34, id, &[255, 255, 1, 0, 255, 255])?;
            } else {
                ensure!(available.contains(&id), "任务 {id} 未开放");
                play(&app, &mut session, id, 0).with_context(|| format!("任务 {id}"))?;
            }
            let saved = app.db.assets(character)?;
            assert_eq!(count(&saved), count(&before) + u64::from(reward.quantity));
            command(&app, &mut session, 34, id, &[255, 255, 1, 0, 255, 255])?;
            assert_eq!(app.db.assets(character)?, saved);
            let (rejoined, packets) = login(&app, 11, slot.into());
            let completed = app.completed_quests(character)?;
            assert!(completed.contains(&u32::from(id)));
            assert!(packets.contains(&quests::completed(&completed)?));
            assert_eq!(app.db.assets(character)?, saved);
            session = rejoined;
            eprintln!("任务 {id} 接交、重发、固定奖励及重登通过");
        }
    }
    Ok(())
}
