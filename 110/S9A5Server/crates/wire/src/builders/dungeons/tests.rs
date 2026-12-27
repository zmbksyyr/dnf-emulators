use super::*;
use crate::{u16at, u32at};

#[test]
fn settlement_detail_rows_reconcile_with_the_client_totals() {
    use game::dungeons::experience::Experience;
    let earned = Experience {
        kill: 109,
        boss: 31,
        growth_contract: 2,
        fatigue_burn: 3,
        fatigue_buff: 4,
        equipment: 5,
        guild_kill: 6,
        lucky_kill: 7,
        event_kill: 8,
        clear: 113,
        score: Some(88),
        rating: 10,
        potion: 11,
        clear_potion_bp: Some(5000),
        adventure: 12,
        pc_room: 13,
        black_diamond: 14,
        avatar: 15,
        creature: 16,
        guild: 17,
        returning: 18,
        lucky_clear: 19,
        lucky_party: 20,
        event_clear: 21,
    };
    let info = result::elapsed(20, 23, earned.score);
    assert_eq!(info.body, [0, 184, 11, 0, 0, 0, 88, 0, 0]);
    let body = result::rewards(&earned).body;
    assert_eq!(body.len(), 265);
    let read = |at| u32at(&body, at).unwrap();
    // 从列表计数前进，独立核对每组奖单和末段位置。
    assert_eq!((body[105], read(106), read(110), body[114]), (1, 196, 8, 0));
    let monsters = 115 + 12;
    assert_eq!(
        (read(monsters), read(monsters + 12), read(monsters + 16)),
        (78, 31, 0)
    );
    let tail = monsters + 20 + 8 + 4 + 8 + 8;
    assert!(body[monsters + 20..tail + 10].iter().all(|&v| v == 0));
    let total = read(tail + 10);
    assert_eq!(total, 109 + 2 + 3 + 4 + 5 + 6 + 7 + 8 + 18 + 20);
    assert_eq!(read(tail + 22), 12);
    assert!(body[tail + 26..].iter().all(|&v| v == 0));
    assert_eq!(
        [4, 12, 21, 25, 29, 37, 41, 61].map(read),
        [10, 15, 11, 14, 13, 16, 12, 17]
    );
    assert_eq!(
        [69, 73, 77, 81, 85, 93, 97].map(read),
        [20, 18, 3, 4, 2, 5, 6]
    );
    let clear = [0, 4, 12, 21, 25, 29, 37, 61, tail + 22]
        .map(read)
        .iter()
        .sum::<u32>();
    assert_eq!(
        u64::from(clear + total),
        earned.kill_total() + earned.clear_total()
    );
    assert_eq!(result::rewards(&Experience::default()).body, [0; 257]);
    let capped = result::rewards(&Experience {
        kill: i32::MAX as u64 - 3,
        clear: 20,
        rating: 5,
        ..Default::default()
    })
    .body;
    assert_eq!(
        (u32at(&capped, 0).unwrap(), u32at(&capped, 4).unwrap()),
        (3, 0)
    );
}

#[test]
fn deferred_actor_uses_parent_row_and_only_replays_live_descriptors() {
    let items = ItemCatalog::parse(b"[]").unwrap();
    let mut dungeon = SoloDungeon::parse(
        br#"{
        "id":3,"town":38,"area":2,"rooms":[
            {"cell":[0,0],"map":58550,"monsters":[
                {"ordinal":0,"template":3,"level":3},
                {"ordinal":1,"template":1,"level":5},
                {"ordinal":2,"template":5,"level":5}]},
            {"cell":[1,0],"map":58553,"monsters":[
                {"ordinal":0,"template":12,"level":3,"boss":true}]}]
    }"#,
        &items,
    )
    .unwrap();
    let actors = &mut std::sync::Arc::make_mut(&mut dungeon.rooms[0]).monsters;
    actors[1].deferred_parent = Some(0);
    actors[1].ordinal = 0;
    actors[1].experience = 123;
    actors[2].deferred_parent = Some(0);
    actors[2].ordinal = 1;
    let mut run = Run::new(893112, 1, &dungeon);
    run.loaded = true;
    let keys = run.keys().to_vec();
    let body = map_packet(&run, &dungeon, &items).unwrap().body;
    let rows = &body[37..37 + 3 * 22];
    assert_eq!(body[36], 3);
    assert_eq!(rows[15..17], [0, 255]);
    assert_eq!(rows[22 + 15..22 + 17], [1, 0]);
    assert_eq!(rows[44 + 15..44 + 17], [1, 0]);
    assert_eq!(u32at(rows, 22 + 2).unwrap(), 0);
    assert_eq!(u32at(rows, 44 + 2).unwrap(), 1);

    let defeated = run
        .kill(&dungeon, keys[1], 2, true, false)
        .unwrap()
        .unwrap();
    assert_eq!((defeated.experience, defeated.cleared_map), (123, None));
    assert!(
        run.kill(&dungeon, keys[1], 2, true, false)
            .unwrap()
            .is_none()
    );
    assert!(run.walk(&dungeon, [1, 0]).is_err());
    let body = map_packet(&run, &dungeon, &items).unwrap().body;
    assert_eq!(body[36], 2);
    assert_eq!(u16at(&body, 37 + 22 + 6).unwrap(), keys[2]);

    let defeated = run
        .kill(&dungeon, keys[0], 3, true, false)
        .unwrap()
        .unwrap();
    assert_eq!(defeated.cleared_map, Some(58550));
    run.walk(&dungeon, [1, 0]).unwrap();
    run.resume(&dungeon, 4).unwrap();
    assert_eq!(run.current_map(), 58553);
}

#[test]
fn object_drops_project_parent_and_persist_remaining_keys() {
    use resources::dungeons::ObjectReward;

    let items = ItemCatalog::parse(
        br#"[{"template":3000,"name":"Food","max_stack":1000,
        "client_material":1000,"bag_page":"consumables"}]"#,
    )
    .unwrap();
    let mut dungeon = SoloDungeon::parse(br#"{
        "id":1000,"town":38,"area":2,"maze":1,"rooms":[
            {"cell":[0,0],"map":76181,"monsters":[{"ordinal":0,"template":12,"level":12}]},
            {"cell":[1,0],"map":76182,"monsters":[{"ordinal":0,"template":15,"level":12}]},
            {"cell":[2,0],"map":76186,"monsters":[{"ordinal":0,"template":16,"level":12,"boss":true}]}],
        "allow_backtracking":true
    }"#, &items).unwrap();
    std::sync::Arc::make_mut(&mut dungeon.rooms[0])
        .object_rewards
        .push(ObjectReward {
            association: 2,
            attempts: 2,
            pool: vec![(3000, 10_000), (1004, 0)],
        });
    let mut run = Run::new(65, 1, &dungeon);
    let body = map_packet(&run, &dungeon, &items).unwrap().body;
    assert_eq!((body[36], body[59]), (1, 2));
    assert_eq!((body[60], body[81]), (2, 2));
    let first = u32at(&body, 61).unwrap();
    let second = u32at(&body, 82).unwrap();
    assert_ne!(first, second);
    assert_eq!(u32at(&body, 65).unwrap(), 1000);
    assert_eq!(u32at(&body, 69).unwrap(), 1);
    assert!(run.pickup(first).is_err());
    run.loaded = true;
    assert_eq!(run.pickup(first).unwrap().template, 3000);
    run.collected(first);
    let actor = run.keys()[0];
    run.kill(&dungeon, actor, 2, true, false).unwrap();
    assert_eq!(run.defeated().next().unwrap().1.len(), 0);
    run.walk(&dungeon, [1, 0]).unwrap();
    run.resume(&dungeon, 3).unwrap();
    run.loaded = true;
    let actor = run.keys()[0];
    run.kill(&dungeon, actor, 4, true, false).unwrap();
    run.walk(&dungeon, [0, 0]).unwrap();
    let body = map_packet(&run, &dungeon, &items).unwrap().body;
    assert_eq!(body[59], 1);
    assert_eq!(u32at(&body, 61).unwrap(), second);
    run.loaded = true;
    assert!(run.pickup(first).is_err());
    assert_eq!(run.pickup(second).unwrap().key, second);
}
