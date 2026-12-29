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
