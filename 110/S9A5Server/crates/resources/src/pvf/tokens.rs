use super::Token;

pub(crate) fn resource_path(directory: &str, path: &str) -> String {
    let path = path.trim_matches(['/', '\\']);
    let first = path.split(['/', '\\']).next().unwrap_or_default();
    let absolute = first.len() < path.len()
        && (first.eq_ignore_ascii_case("contents") || first.eq_ignore_ascii_case(directory)
            || directory == "monster" && first.eq_ignore_ascii_case("live")
                && path.split(['/', '\\']).nth(1).is_some_and(|p| p.eq_ignore_ascii_case("event")));
    let mut result =
        String::with_capacity(path.len() + if absolute { 0 } else { directory.len() + 1 });
    if !absolute {
        result.push_str(directory);
        result.push('/');
    }
    if path.contains('\\') {
        result.extend(path.chars().map(|c| if c == '\\' { '/' } else { c }));
    } else {
        result.push_str(path);
    }
    result.make_ascii_lowercase();
    result
}

#[test]
fn resolves_relative_and_content_archive_paths() {
    assert_eq!(resource_path("monster", r"Live\Event\Chn\Boss.mob"), "live/event/chn/boss.mob");
    assert_eq!(resource_path("dungeon", "Live/Event/Chn/Map.dgn"), "dungeon/live/event/chn/map.dgn");
    assert_eq!(resource_path("monster", "Live/Foo.mob"), "monster/live/foo.mob");
    assert_eq!(resource_path("map", "Town/Foo.MAP"), "map/town/foo.map");
    assert_eq!(resource_path("map", "Map/Town/Foo.MAP"), "map/town/foo.map");
    assert_eq!(
        resource_path(
            "npc",
            "Contents/2022/110LevelMiddleDungeon/Npc/100001746_Hugh_Fitzrary.npc"
        ),
        "contents/2022/110levelmiddledungeon/npc/100001746_hugh_fitzrary.npc"
    );
}

pub(crate) fn sections(tokens: &[Token]) -> impl Iterator<Item = (&str, &[Token])> {
    let mut rest = tokens;
    std::iter::from_fn(move || {
        loop {
            let (tag, after_tag) = rest.split_first()?;
            rest = after_tag;
            let Some(tag) = text(Some(tag), 3) else {
                continue;
            };
            let end = rest
                .iter()
                .position(|token| token.kind == 3)
                .unwrap_or(rest.len());
            let (values, next) = rest.split_at(end);
            rest = next;
            return Some((tag, values));
        }
    })
}

pub(crate) fn text(token: Option<&Token>, kind: u8) -> Option<&str> {
    token.filter(|token| token.kind == kind)?.text.as_deref()
}

pub(crate) fn integer(token: Option<&Token>) -> Option<i32> {
    token
        .filter(|token| token.kind == 0)
        .map(|token| token.value)
}
