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
    let registered: Vec<_> = [2903, 2904, 6404, 8711, 9179, 12181, 12991, 12993, 22751]
        .into_iter()
        .filter(|&id| app.resources.quests.native_quests.get(id).is_some())
        .collect();
    eprintln!("应用层已装配的固定奖励样例 {registered:?}");
    for (slot, steps) in [(1, &[2903u16, 2904][..]), (2, &[9179][..])] {
        let catalog = &app.resources.quests.native_quests;
        let history = sweep::prior(catalog, steps[0], 16, slot);
        *app.wire.characters[usize::from(slot)]
            .town
            .iter_mut()
            .find(|p| p.id == 342)
            .context("缺少任务历史")? =
            quests::completed(&history.into_iter().map(u32::from).collect::<Vec<_>>())?;
        let (mut session, _) = login(&app, 11, slot.into());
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
            let role = app.db.get(character)?;
            let state = app.character_quests(&role)?;
            let before = app.db.assets(character)?;
            ensure!(
                app.available_quests(&role, &state, Some(&before))?
                    .contains(&id),
                "任务 {id} 未开放"
            );
            let count =
                |assets| visible_bag_quantity(assets, &app.resources.items, reward.template);
            play(&app, &mut session, id, 0).with_context(|| format!("任务 {id}"))?;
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
        }
    }
    Ok(())
}
