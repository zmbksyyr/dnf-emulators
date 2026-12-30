use super::*;
use game::Repository;

/// 合成标题。白海尾字段选用非零测试值，不能据此推断字段业务含义。
pub(super) fn request(name_len: usize, dungeon: u32, kind: u8) -> Vec<u8> {
    let mut body = vec![0, 0];
    body.extend((name_len as u32).to_le_bytes());
    body.resize(6 + name_len, b'a');
    body.push(4);
    body.extend(dungeon.to_le_bytes());
    body.extend([2, 0, 0, 0, kind, 0, 0]);
    body.extend([4, 1, 1, 2, 7, 7, 7, 7]);
    let extra = if kind == 20 { u32::MAX } else { 37 };
    body.extend(extra.to_le_bytes());
    body.push(0);
    body
}

#[test]
#[ignore = "需要本版原生资源，复查已绑定城镇的建队结果"]
fn v50_white_sea_party_mismatch_keeps_town_role_and_original_session() -> anyhow::Result<()> {
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig {
            path: std::env::var_os("S9A5_PVF_INPUT").unwrap().into(),
        }),
        ..Config::default()
    })?;
    app.resources.catalog.fame = 58539;
    let history = app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .unwrap();
    let mut completed = wire::quests::known_completed(&history.body)?;
    for q in [21191u32, 21194, 21237] {
        if !completed.contains(&q) {
            completed.push(q);
        }
    }
    history.body = (completed.len() as u32).to_le_bytes().to_vec();
    history
        .body
        .extend(completed.into_iter().flat_map(u32::to_le_bytes));
    let (mut s, _) = login(&app, 11, 1);
    let id = s.selected.unwrap();
    let role = app.db.get(id)?;
    let assets = app.db.assets(id)?;
    let quests = app.entry_quest_states(id)?;
    assert!(role.level >= 110 && app.quest_fame(&role, &assets) >= 54098);
    assert!(quests.0.contains(&21194) && quests.0.contains(&21237));
    // 仅验证已抵达白海的会话。普通选图与实际入场另走对应入口测试。
    s.loc.town = 168;
    s.loc.area = 5;
    let before = s.clone();
    let mut recent = crate::replay::RecentRequests::default();
    let mut previous = None;
    for (seq, (channel, len, dungeon, kind)) in (40..).zip([
        (11, 15, 100003312, 18),
        (11, 15, 100003318, 19),
        (19, 24, 100003312, 18),
    ]) {
        s.channel = channel;
        let body = request(len, dungeon, kind);
        for now in [100, 101] {
            let (out, facts) =
                crate::diagnostics::observe(|| recent.dispatch(&app, &mut s, 12, seq, &body, now));
            let out = out?;
            assert_eq!(out.len(), 2);
            assert_eq!(out[0], a(12, [0, 19, 0]));
            let notice = &out[1];
            assert_eq!((notice.kind, notice.id, notice.body.len()), (0, 488, 19));
            assert_eq!(notice.body[0], 0);
            assert_eq!(u32at(&notice.body, 1)?, 14);
            assert_eq!(previous.get_or_insert_with(|| notice.clone()), notice);
            assert_eq!(
                (facts.commits, facts.rollbacks, facts.transaction_failures),
                (0, 0, 0)
            );
            assert!(!facts.replayed);
            assert_eq!(s.town_position(), before.town_position());
            assert_eq!(s.binding, before.binding);
            assert_eq!(s.island, before.island);
            assert_eq!(s.solo_choices(), before.solo_choices());
            assert!(s.solo.is_none() && s.pending_island.is_none());
            assert!(app.db.resume(id)?.is_none());
            assert_eq!(app.db.assets(id)?, assets);
            assert_eq!(app.entry_quest_states(id)?, quests);
        }
    }
    s.channel = 11;
    let mut different_body = request(15, 100003312, 18);
    different_body[0] ^= 1;
    assert!(
        recent
            .dispatch(&app, &mut s, 12, 40, &different_body, 102)?
            .is_empty()
    );
    let ask = request(7, 100003312, 18);
    for i in [0, 1, 2, 13, 18, 19, 21, 22, 23, 25, 32, 37] {
        let mut invalid = ask.clone();
        invalid[i] ^= 1;
        assert!(app.dispatch(&mut s, 12, &invalid, 101)?.is_empty());
    }
    for invalid in [
        request(7, 100003318, 18),
        request(7, 100003312, 19),
        request(7, 0, 20),
        request(7, 100003312, 16),
        request(64, 100003312, 18),
    ] {
        assert!(app.dispatch(&mut s, 12, &invalid, 101)?.is_empty());
    }
    s.loc.area = 7;
    assert!(app.dispatch(&mut s, 12, &ask, 102)?.is_empty());
    // 同一序号和原正文在不再满足原待机区时须走当前分派。
    let original = request(15, 100003312, 18);
    assert!(
        recent
            .dispatch(&app, &mut s, 12, 40, &original, 102)?
            .is_empty()
    );
    assert_eq!(s.island, before.island);
    assert_eq!(app.db.assets(id)?, assets);
    // 错区的静默同样没有成功回执，返回原区后同序仍须重新判定。
    s.loc.area = 5;
    let (restored, facts) = crate::diagnostics::observe(|| {
        recent.dispatch(&app, &mut s, 12, 40, &original, 103)
    });
    assert_eq!(restored?, [a(12, [0, 19, 0]), previous.unwrap()]);
    assert!(!facts.replayed);
    assert_eq!((facts.commits, facts.rollbacks, facts.transaction_failures), (0, 0, 0));
    assert_eq!(s.town_position(), before.town_position());
    assert_eq!(s.island, before.island);
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(app.entry_quest_states(id)?, quests);

    // 独立白海候选基线使用已装配的普通入口，确认正常选图及成功回执仍可重放。
    let ordinary = app
        .resources
        .solo_dungeons
        .values()
        .flatten()
        .find(|route| {
            route.tutorial.is_none()
                && route.story_quest().is_none()
                && route.storm().is_none()
                && !route.has_entry_quests()
                && route.matches_selection(0)
                && route.allows_entry(role.level, &quests.0, &quests.1)
        })
        .expect("需要已装配且角色可选的普通副本");
    s.loc.town = ordinary.town;
    s.loc.area = ordinary.area;
    let opened = recent.dispatch(&app, &mut s, 15, 43, &[0; 4], 103)?;
    assert!(opened.contains(&a(15, [1])) && opened.iter().any(|p| p.kind == 0 && p.id == 5));
    assert_eq!(s.scene, Scene::SoloSelection);
    assert!(s.solo_choices().contains(&ordinary.id));
    let choices = s.solo_choices().to_vec();
    assert_eq!(
        recent.dispatch(&app, &mut s, 15, 43, &[0; 4], 104)?,
        [a(15, [1])]
    );
    assert_eq!(s.solo_choices(), choices.as_slice());
    assert!(s.solo.is_none() && app.db.resume(id)?.is_none());
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(app.entry_quest_states(id)?, quests);
    Ok(())
}
