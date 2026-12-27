use super::*;
use anyhow::{Context, Result};
use game::{inventory::AssetRepository, quests::ProgressRepository};
use resources::quests::quest_progress_id;

#[test]
#[ignore = "需要 S9A5_PVF_INPUT，按原版主线领取通讯器、登船、交付和重登"]
fn v50_airship_reward_boards_and_delivers_quest() -> Result<()> {
    let path = std::env::var_os("S9A5_PVF_INPUT")
        .context("缺少 PVF")?
        .into();
    let app = App::fixture_from_config(&crate::Config {
        database: ":memory:".into(),
        pvf: Some(crate::PvfConfig { path }),
        ..Default::default()
    })?;
    let (mut s, _) = login(&app, 11, 1);
    let id = s.selected.unwrap();
    // 仅预置前置历史。通讯器、飞船许可和 Q12122 进度均经正式命令获取。
    s.refresh_role(app.db.change(id, |role| {
        role.created = true;
        role.level = 94;
        role.experience = None;
        role.skills.clear();
        Ok(role.clone())
    })?);
    for prior in [3514, 3757, 6352, 13594] {
        app.db
            .record_progress(id, quest_progress_id(prior), |progress| {
                progress.claimed = true;
                Ok(())
            })?;
    }
    let towns = &app.resources.town_shops;
    assert!(towns.airship_arrival(94, &[13594], &[]).is_none());
    assert!(towns.airship_arrival(93, &[13595], &[]).is_none());
    let quest = |s: &mut Session, op: u16, q: u16, tail: &[u8], now| -> Result<()> {
        let mut body = op.to_le_bytes().to_vec();
        body.extend(q.to_le_bytes());
        body.extend(tail);
        let packets = app.dispatch(s, op, &body, now)?;
        assert!(
            packets
                .iter()
                .any(|p| p.kind == 1 && p.id == op && p.body[0] == 1)
        );
        Ok(())
    };
    let visit = |s: &mut Session, town: u32, area: u32, x: u16, y: u16| -> Result<()> {
        let mut body = town.to_le_bytes().to_vec();
        body.extend(area.to_le_bytes());
        body.extend(x.to_le_bytes());
        body.extend(y.to_le_bytes());
        body.push(5);
        app.dispatch(s, 36, &body, 100)?;
        Ok(())
    };
    let claim = [255, 255, 1, 0, 255, 255];
    quest(&mut s, 31, 13595, &[], 100)?;
    visit(&mut s, 20, 2, 531, 243)?;
    quest(&mut s, 33, 13595, &[0; 5], 100)?;
    visit(&mut s, 6, 0, 1328, 191)?;
    quest(&mut s, 34, 13595, &claim, 100)?;
    quest(&mut s, 31, 12122, &[], 100)?;
    let key = quest_progress_id(12122);
    let pending = app.db.progress(id, key)?;
    assert!(pending.accepted && !pending.claimed && pending.completed == 0);
    let assets = app.db.assets(id)?;
    let item = assets
        .items
        .iter()
        .find(|item| item.template == 10312154)
        .context("未获得飞船通讯器")?;
    let slot = wire::inventory::client_bag_slot(item).context("通讯器没有客户端槽")?;
    assert!(quest(&mut s, 33, 12122, &[0; 5], 100).is_err());
    assert_eq!(app.db.progress(id, key)?, pending);
    let mut body = [0; 19];
    body[..2].copy_from_slice(&slot.to_le_bytes());
    body[7..11].copy_from_slice(&236u32.to_le_bytes());
    assert!(app.dispatch(&mut s, 507, &body, 101).is_err());
    assert!(quest(&mut s, 33, 12122, &[0; 5], 101).is_err());
    assert_eq!(app.db.progress(id, key)?, pending);
    assert_eq!(app.db.assets(id)?, assets);
    assert_eq!(s.town_region(), Some((6, 0)));
    body[7..11].copy_from_slice(&233u32.to_le_bytes());
    let packets = app.dispatch(&mut s, 507, &body, 101)?;
    let mut ack = vec![1];
    ack.extend(slot.to_le_bytes());
    ack.push(0);
    ack.extend([233, 0, 0, 0]);
    assert_eq!(packets[0], wire::a(507, ack));
    let destination = resources::TownSpawn {
        town: 76,
        area: 0,
        x: 1783,
        y: 300,
    };
    assert_eq!(s.town_position(), Some(destination));
    assert_eq!(app.db.get(id)?.last_town, Some(destination));
    assert_eq!(packets[1], s.loc.area_update(id));
    assert_eq!(packets[2], s.loc.users(id));
    assert_eq!(packets[3].id, 5);
    assert_eq!(app.db.progress(id, key)?, pending);
    let boarded = app.db.assets(id)?;
    assert_eq!(assets.items, boarded.items);
    assert_eq!(boarded.cooldowns[&10312154], 104);
    assert!(app.dispatch(&mut s, 507, &body, 102).is_err());
    let [lo, hi] = slot.to_le_bytes();
    assert_eq!(
        wire::rejected(507, &body),
        [wire::a(507, [0, 19, 0, lo, hi, 0, 233, 0, 0, 0])]
    );
    assert_eq!(app.db.assets(id)?, boarded);

    // 登船与任务确认之间重登，冷却结束后在船上走动仍可确认。
    let (mut s, _) = login(&app, 11, 1);
    assert_eq!(s.town_position(), Some(destination));
    assert_eq!(app.db.progress(id, key)?, pending);
    let moved = resources::TownSpawn { x: destination.x - 1, ..destination };
    let mut movement = moved.x.to_le_bytes().to_vec();
    movement.extend(moved.y.to_le_bytes());
    movement.push(3);
    app.dispatch(&mut s, 35, &movement, 105)?;
    assert_eq!(s.town_position(), Some(moved));
    quest(&mut s, 33, 12122, &[0; 5], 105)?;
    let confirmed = app.db.progress(id, key)?;
    assert_eq!(confirmed.completed, 1);
    assert!(!confirmed.claimed);
    quest(&mut s, 34, 12122, &claim, 105)?;
    let claimed = app.db.progress(id, key)?;
    assert!(claimed.claimed);
    let rewarded = app.db.assets(id)?;
    let grown = app.db.get(id)?;
    let mut resumed = Session::new(11, 33102);
    dispatch(&app, &mut resumed, 1, b"\x05\0\0\x0010001");
    dispatch(&app, &mut resumed, 4, &1u16.to_le_bytes());
    dispatch(&app, &mut resumed, 666, &[]);
    assert_eq!(resumed.town_position(), Some(destination));
    quest(&mut resumed, 34, 12122, &claim, 106)?;
    assert_eq!(app.db.progress(id, key)?, claimed);
    assert_eq!(app.db.assets(id)?, rewarded);
    let after = app.db.get(id)?;
    assert_eq!((after.level, after.experience), (grown.level, grown.experience));
    Ok(())
}
