use super::*;

fn field_token(text: &str) -> Token {
    Token { kind: 3, value: 0, text: Some(text.into()) }
}

fn word_token(text: &str) -> Token {
    Token { kind: 6, value: 0, text: Some(text.into()) }
}

fn int(value: i32) -> Token {
    Token { kind: 0, value, text: None }
}

#[test]
fn only_matching_unrewarded_epilogues_move_the_wait_to_the_original_room() -> Result<()> {
    let f = field_token;
    let movie = |map, index, reward| [
        f("[MAP]"), int(map), f("[BEHAVIOR]"), f("[ACTOR]"), f("[TYPE]"),
        f("[MONSTER]"), f("[INDEX]"), int(index), f("[POS]"), int(0), int(0),
        f("[/ACTOR]"), f("[DESTROY]"), f("[IS SHOW DIE]"), int(1),
        f("[IS REWARD]"), int(reward), f("[/DESTROY]"), f("[/BEHAVIOR]"),
    ];
    for (template, reward, extra, expected) in [
        (20, 0, false, true), (21, 0, false, false),
        (20, 1, false, false), (20, 0, true, false),
    ] {
        let mut actors: Vec<Monster> = serde_json::from_str(r#"[
            {"ordinal":0,"template":10,"level":1,"boss":true},
            {"ordinal":2,"template":20,"level":1,"boss":true,"nonblocking":true}
        ]"#)?;
        let mut tail = actors[1].clone();
        tail.ordinal = 0;
        tail.template = template;
        tail.nonblocking = false;
        tail.cinematic_retirement = true;
        let mut layer = Layer { map: 2, monsters: vec![tail], key_offset: 2, object_rewards: vec![] };
        if extra {
            layer.monsters.push(actors[0].clone());
        }
        let retired = cinematic::bind_epilogue(1, &mut actors, &movie(1, 2, 0), &mut layer, &movie(2, 0, reward));
        assert_eq!(retired, expected.then_some(2));
        assert_eq!(actors[1].cinematic_retirement, expected);
        assert_eq!(!actors[1].nonblocking, expected);
        assert_eq!(layer.monsters[0].nonblocking, expected);
        assert!(!actors[0].nonblocking && !actors[0].cinematic_retirement);
    }
    Ok(())
}

#[test]
fn intermediate_display_boss_needs_a_matching_hostile_sweep() -> Result<()> {
    let f = field_token;
    let w = word_token;
    let action = [
        f("[TRIGGER]"), f("[ON START MAP]"), f("[DO BEHAVIOR]"), w("ME"), int(0), f("[/TRIGGER]"),
        f("[BEHAVIOR]"), f("[CINEMATIC]"), int(21), f("[/BEHAVIOR]"),
        f("[TRIGGER]"), f("[LIMIT]"), int(1), f("[WHICH MONSTER]"),
        f("[IS INDEX]"), int(12), f("[/IS INDEX]"), f("[CHECKED NO]"), f("[<]"), int(1),
        f("[DO BEHAVIOR]"), w("ME"), int(1), f("[/TRIGGER]"),
        f("[BEHAVIOR]"), f("[SET TRIGGER ENABLE]"), int(2), w("ON"),
        f("[CINEMATIC]"), int(22), f("[/BEHAVIOR]"),
        f("[TRIGGER]"), f("[LIMIT]"), int(1), f("[ENABLE]"), w("OFF"),
        f("[WHICH MONSTER]"), f("[CHECKUP]"), f("[IS INDEX]"), int(11),
        f("[/IS INDEX]"), f("[/CHECKUP]"), f("[DO BEHAVIOR]"), w("CHECKUP OBJECT"),
        int(2), f("[/TRIGGER]"), f("[BEHAVIOR]"), f("[DESTROY]"), f("[/BEHAVIOR]"),
    ];
    let fields: Vec<_> = sections(&action).collect();
    let blocks: Vec<_> = fields.split_inclusive(|(tag, _)| matches!(*tag, "[/TRIGGER]" | "[/BEHAVIOR]")).collect();
    let catalog = (11..=13).map(|id| (id, String::new())).collect();
    for (team, other, expected) in [(1, 11, true), (0, 11, false), (1, 13, false)] {
        let map = [
            f("[dungeon]"), int(10), f("[monster]"),
            int(other), int(1), int(0), int(1), int(1), int(0), int(1), int(1), w("[fixed]"), w("[normal]"),
            int(12), int(1), int(0), int(1), int(1), int(0), int(1), int(1), w("[fixed]"),
            w("[cinematic]"), w("[displayhuntdummy]"), w("[boss]"),
            f("[monster team]"), int(1), int(team),
        ];
        let mut actors = read_monsters(&map, None, 5, &catalog, None)?;
        assert!(actors[1].nonblocking);
        actors[0].experience = 80;
        actions::encounter_sweep(&map, &blocks, &mut actors);
        assert_eq!(!actors[1].nonblocking, expected);
        assert_eq!(actors[0].experience, if expected { 0 } else { 80 });
        assert!(!actors[0].nonblocking && !actors[1].cinematic_retirement);
    }
    Ok(())
}
