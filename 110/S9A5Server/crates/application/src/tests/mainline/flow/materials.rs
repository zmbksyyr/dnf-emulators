use super::*;
use resources::quests::quest_progress_id;

// 每行从实际任务格丢一件，整批成功或整批拒绝。
fn discard(app: &App, session: &mut Session, templates: &[u32], denied: bool) -> Result<()> {
    let id = session.selected.context("未选角")?;
    let progress = app.db.progress(id, quest_progress_id(3173))?;
    let mut expected = app.db.assets(id)?;
    let mut body = vec![0; 4];
    for &template in templates {
        let index = expected
            .items
            .iter()
            .position(|item| item.template == template)
            .context("缺少待丢弃材料")?;
        let slot =
            wire::inventory::client_bag_slot(&expected.items[index]).context("缺少任务格")?;
        let start = body.len();
        body.extend([26, 0, 8, 1, 16]);
        for mut value in [u32::from(slot), 24, template, 32, 1] {
            while value >= 128 {
                body.push(value as u8 | 128);
                value >>= 7;
            }
            body.push(value as u8);
        }
        body[start + 1] = u8::try_from(body.len() - start - 2)?;
        if !denied {
            expected.take(index, 1)?;
        }
    }
    let length = u32::try_from(body.len() - 4)?;
    body[..4].copy_from_slice(&length.to_le_bytes());
    let result = app.dispatch(session, 18, &body, 100);
    if denied {
        assert_eq!(result.unwrap_err().to_string(), "剧情交付所需道具不能丢弃");
    } else {
        assert_eq!(
            result?[0],
            wire::discard::DiscardRequest::parse(&body)?.ack()
        );
        expected.revision += 1;
    }
    assert_eq!(app.db.assets(id)?, expected);
    assert_eq!(app.db.progress(id, quest_progress_id(3173))?, progress);
    Ok(())
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，核对一次性剧情奖励在交付前的丢弃限制"]
fn v50_story_delivery_materials_reserve_only_the_unclaimed_requirement() -> Result<()> {
    let app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT")
                .context("缺少 PVF")?
                .into(),
        }),
        ..Config::default()
    })?;
    let catalog = &app.resources.quests.native_quests;
    let material = |source, target| -> Result<u32> {
        let rewards = &catalog.get(source).context("缺少前置任务")?.progress.items;
        let Objective::Deliver(items) = &catalog.get(target).context("缺少交付任务")?.objective
        else {
            anyhow::bail!("任务 {target} 不是携物交付")
        };
        let item = items
            .iter()
            .find(|item| rewards.contains(item))
            .context("未匹配前置奖励")?;
        assert_eq!(
            app.resources
                .quests
                .story_delivery_materials
                .get(&item.template),
            Some(&(source, target, item.quantity))
        );
        Ok(item.template)
    };
    let first = material(3169, 3173)?;
    let second = material(3171, 3173)?;
    assert_eq!((first, second), (10164787, 10164789));
    material(3178, 3181)?;
    material(3181, 3193)?;

    let (mut session, _) = login(&app, 11, 3);
    let id = session.selected.context("未选角")?;
    // 库存按原生奖励模板预置。来源尚未交付时，已有同种道具允许丢弃。
    let stock = |templates: &[u32]| -> Result<()> {
        app.db
            .edit_assets(id, app.db.asset_revision(id)?, |assets, _| {
                for &template in templates {
                    assets.grant(
                        app.resources.items.get(template)?,
                        1,
                        serde_json::Value::Null,
                    )?;
                }
                Ok(())
            })?;
        Ok(())
    };
    stock(&[first, second])?;
    discard(&app, &mut session, &[first, second], false)?;

    // 旧角色已有 3156。预置到 3172 的已交历史，3173 从正式接取开始。
    for prior in [3160, 3168, 21094, 3169, 3170, 3171, 3172] {
        app.db
            .record_progress(id, quest_progress_id(prior), |state| {
                state.claimed = true;
                Ok(())
            })?;
    }
    stock(&[first, first, second])?;
    let (mut session, _) = login(&app, 11, 3);
    // 首项有余量，末项仅剩交付所需的一件，失败时连同首项一起回滚。
    discard(&app, &mut session, &[first, second], true)?;
    discard(&app, &mut session, &[first], false)?;
    discard(&app, &mut session, &[first], true)?;
    command(&app, &mut session, 31, 3173, &[])?;
    discard(&app, &mut session, &[second], true)?;
    session.loc = Location::new(2, 5, 1, 1);
    command(&app, &mut session, 33, 3173, &[32, 0, 0, 0, 0, 0])?;
    discard(&app, &mut session, &[first], true)?;
    command(&app, &mut session, 32, 3173, &[])?;
    discard(&app, &mut session, &[second], true)?;
    let (mut resumed, _) = login(&app, 11, 3);
    discard(&app, &mut resumed, &[first], true)?;

    // 交付各扣一件，剩余同模板物品可整批丢弃。
    stock(&[first, second])?;
    play(&app, &mut resumed, 3173, 0)?;
    discard(&app, &mut resumed, &[first, second], false)?;
    let after = app.db.assets(id)?;
    assert!(
        !after
            .items
            .iter()
            .any(|item| [first, second].contains(&item.template))
    );
    Ok(())
}
