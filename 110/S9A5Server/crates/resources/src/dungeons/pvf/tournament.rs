use super::*;

pub(super) fn opponents(
    tokens: &[Token],
    catalog: &BTreeMap<i32, String>,
    level: u8,
    experience: Option<&MonsterExperienceRoute<'_>>,
    actors: &mut Vec<Monster>,
) -> Result<Box<[u32; 15]>> {
    let tags: Vec<_> = sections(tokens).collect();
    let [group, kind, entries @ ..] = field(&tags, "[tournament enemies]") else {
        bail!("地图缺少武斗大会对手");
    };
    let mut bracket = Box::new([0; 15]);
    ensure!(
        positive(group) == Some(1)
            && word(kind) == Some("[monster]")
            && entries.len() == bracket.len() * 3
            && actors.is_empty(),
        "不支持的武斗大会签表"
    );
    for (code, row) in bracket.iter_mut().zip(entries.chunks_exact(3)) {
        *code = positive(&row[0]).context("大会对手编号无效")?;
        ensure!(
            catalog.contains_key(&(*code as i32)),
            "未登记大会对手 {code}"
        );
    }
    // 单人按 MAP 顺序排签。玩家固定在首位，每轮取相邻晋级组的末位。
    for round in 0..4 {
        actors.push(Monster {
            ordinal: round,
            template: bracket[(2 << round) - 2],
            level,
            boss: false,
            champion: false,
            ai_character: false,
            nonblocking: false,
            cinematic_retirement: false,
            deferred_parent: None,
            experience: experience
                .map(|rules| rules.amount(level, MonsterRank::Normal))
                .transpose()?
                .unwrap_or(0),
            drops: Box::default(),
        });
    }
    Ok(bracket)
}
