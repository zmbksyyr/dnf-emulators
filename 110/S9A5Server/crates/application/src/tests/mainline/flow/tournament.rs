use super::*;
use wire::{Packet, u16at, u32at};

// 对阵和战斗对象均从 N372 读取。四轮共用 N373 场地，末轮清场后用 C46 结算。
pub(super) fn rounds(
    app: &App,
    s: &mut Session,
    id: u16,
    d: &SoloDungeon,
    entry: &[Packet],
) -> Result<()> {
    let character = s.selected.context("未选角")?;
    let q = app
        .resources
        .quests
        .native_quests
        .get(id)
        .context("缺少武斗任务")?;
    let room = &d.rooms[0];
    let bracket = room.tournament.as_ref().context("缺少签表")?;
    let start = &entry
        .iter()
        .find(|p| p.kind == 0 && p.id == 372)
        .context("缺少 N372")?
        .body;
    let map = &entry
        .iter()
        .find(|p| p.kind == 0 && p.id == 373)
        .context("缺少 N373")?
        .body;
    ensure!(!entry.iter().any(|p| p.kind == 0 && matches!(p.id, 28 | 29)));
    ensure!(start.len() == 260 && u32at(start, 0)? == d.id);
    ensure!(map.len() == 15 && u32at(map, 8)? == room.map);
    let mut offset = 6;
    let mut opponents = Vec::new();
    for count in [16, 8, 4, 2] {
        ensure!(usize::from(start[offset + 1]) == count);
        offset += 2;
        ensure!(u32at(start, offset + 1)? == 0);
        opponents.push(u32at(start, offset + 8)?);
        if count == 16 {
            for (i, &code) in bracket.iter().enumerate() {
                ensure!(u32at(start, offset + (i + 1) * 7 + 1)? == code);
            }
        }
        offset += count * 7;
    }
    let experience = || {
        app.db
            .get(character)?
            .cumulative_experience(&app.resources.catalog)
    };
    let before = experience()?;
    app.dispatch(s, 37, &[], 101)?;
    for (i, row) in start[offset..].chunks_exact(9).enumerate() {
        let key = u16at(row, 1)?;
        ensure!(u32at(row, 3)? == opponents[i] && opponents[i] == room.monsters[i].template);
        let mut death = [0; 70];
        death[..4].copy_from_slice(&u32::from(key).to_le_bytes());
        death[4..6].copy_from_slice(&character.to_le_bytes());
        let replies = app.dispatch(s, 39, &death, 102)?;
        ensure!(
            replies
                .iter()
                .any(|p| p.kind == 1 && p.id == 39 && p.body == [1])
        );
        ensure!(
            !replies
                .iter()
                .any(|p| p.kind == 0 && matches!(p.id, 29 | 35 | 115 | 373 | 374))
        );
        let won = i + 1 == opponents.len();
        ensure!(replies.iter().filter(|p| p.id == 31).count() == usize::from(won));
        let result = if won {
            let result = app.dispatch(s, 46, &[], 103)?;
            ensure!(result[0] == wire::a(46, [1]) && result[1].id == 34);
            ensure!(!result.iter().any(|p| p.id == 35));
            result
        } else {
            ensure!(command(app, s, 33, id, &[0; 5]).is_err());
            Vec::new()
        };
        let run = app
            .db
            .solo_run(character, d.id)?
            .context("武斗战局未落库")?;
        let progress = app.db.progress(character, q.progress.id)?;
        ensure!(run.defeated_actor(key) && run.can_confirm_result() == won);
        ensure!(progress.completed == if won { q.progress.target } else { 0 });
        let mut results = result.iter().filter(|p| p.kind == 0 && p.id == 374);
        if won {
            let body = &results.next().context("缺少 N374")?.body;
            ensure!(body.len() == 8 && body[0] == 4 && body[5..] == [0; 3]);
            ensure!(u64::from(u32at(body, 1)?) == run.experience.clear_total());
            let cap = *app
                .resources
                .catalog
                .experience
                .last()
                .context("缺少经验上限")?;
            let free = cap.saturating_sub(before + run.experience.kill_total());
            ensure!(run.experience.clear == u64::from(d.clear_reward(run.difficulty)).min(free));
        }
        ensure!(results.next().is_none());
        let repeat = app.dispatch(s, 39, &death, 102)?;
        ensure!(!repeat.iter().any(|p| p.id == 374));
        ensure!(app.db.solo_run(character, d.id)?.as_ref() == Some(&run));
        ensure!(app.db.progress(character, q.progress.id)? == progress);
        ensure!(
            experience()? - before == run.experience.kill_total() + run.experience.clear_total()
        );
    }
    let revision = app.db.asset_revision(character)?;
    ensure!(app.dispatch(s, 449, &[], 103)? == [wire::a(449, [1, 0, 0, 0, 0, 0, 0, 0, 0])]);
    ensure!(app.dispatch(s, 450, &[0, 0], 103)? == [wire::a(450, [0, 0, 0])]);
    ensure!(app.db.asset_revision(character)? == revision);
    Ok(())
}

#[test]
fn tournament_card_failure_keeps_member_slots() {
    let replies = wire::rejected(449, &[1]);
    assert_eq!(replies.len(), 1);
    assert_eq!(replies[0].body.len(), 11);
    assert_eq!(replies[0].body[0], 0);
    assert_eq!(replies[0].body[3..], [0; 8]);
}

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，连续验证武斗赛两场接交与直接返城"]
fn v50_tournament_epics() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT")
        .context("缺少 PVF")?
        .into();
    let mut app = App::fixture_from_config(&Config {
        database: ":memory:".into(),
        pvf: Some(PvfConfig { path }),
        ..Config::default()
    })?;
    // 素喃 11/2 的 [need quest] 是 3616，武斗主线的直接前置是 3617。
    *app.wire.characters[1]
        .town
        .iter_mut()
        .find(|p| p.id == 342)
        .context("缺少任务历史")? = quests::completed(&[3616, 3617])?;
    let (mut s, _) = login(&app, 11, 1);
    let character = s.selected.unwrap();
    s.refresh_role(app.db.change(character, |role| {
        role.level = app
            .resources
            .quests
            .native_quests
            .get(13784)
            .unwrap()
            .level
            .0;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    for id in [13784, 13785] {
        play(&app, &mut s, id, 0).with_context(|| format!("武斗任务 {id}"))?;
        ensure!(s.scene == crate::session::Scene::Town && s.solo.is_none());
    }
    Ok(())
}
