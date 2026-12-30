//! 神界普通六图的原始默认迷宫和五档规则，注视度与其他特殊路线独立处理。
use super::*;

pub(super) fn dedicated(fields: Fields<'_>) -> bool {
    fields.iter().any(|(tag, row)| *tag == "[dungeon type]"
        && row.iter().any(|token| word(token) == Some("seon normal")))
}

/// 只接入六个原生编号对应的普通门，仍从实际城镇和选图表复核任务条件。
pub(super) fn requirements(
    archive: &mut Archive, source: &PvfDungeon, rules: Rules, fields: Fields<'_>,
    cache: &mut Option<BTreeMap<u32, Option<[u32; 5]>>>,
) -> Result<Vec<Rules>> {
    let gate = match source.id {
        100003306 | 100003307 => 352,
        100003308 | 100003309 => 353,
        100003310 | 100003311 => 354,
        _ => bail!("未确认的神界普通副本编号"),
    };
    ensure!(source.maze == 0 && source.selection == 0 && source.drops.is_empty()
        && source.clear_experience.is_none() && rules.gate == gate
        && rules.maze_quest.is_none() && !rules.dungeon_quests.is_empty() && rules.active_quests.is_empty(),
        "神界普通选图需要原生任务门和默认迷宫");
    let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
    let header = mazes.next().unwrap();
    let maze = mazes.next().context("神界缺少普通迷宫")?;
    ensure!(matches!(values(header, "[dungeon type]")?, [kind] if word(kind) == Some("seon normal"))
        && values(header, "[enter limit anti evil]")?.is_empty()
        && matches!(values(header, "[difficulty level]")?, [a, b, c, d, e]
            if [a,b,c,d,e].iter().all(|token| positive(token) == Some(1)))
        && !fields.iter().any(|(tag, _)| matches!(*tag,
            "[difficulty maze]" | "[difficulty random maze]" | "[difficulty another dungeon]" | "[difficulty another dungeon parent]"))
        && !header.iter().chain(maze).any(|(tag, _)| matches!(*tag,
            "[quest connection]" | "[WatchValue]" | "[warp map condition]" | "[hell entrance]" | "[hell dungeon]"
            | "[arbitrator]" | "[clear condition]" | "[tournament dungeon]" | "[tutorial dungeon]" | "[required item]")),
        "神界普通迷宫声明与已核原生规则不符");
    let (placements, tail) = values(maze, "[map specification]")?.as_chunks::<4>();
    ensure!(!placements.is_empty() && tail.is_empty()
        && placements.iter().all(|[kind, _, _, map]| matches!(word(kind), Some("map" | "boss")) && positive(map).is_some())
        && pair(values(maze, "[size]")?).is_some()
        && pair(values(maze, "[start map]")?).is_some()
        && pair(values(maze, "[boss map]")?).is_some(), "神界普通布局需要原生固定地图与唯一入口");
    let fame = match cache {
        Some(fame) => fame,
        None => {
            let tokens = archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
            cache.insert(grid::read_seon_fame(&tokens))
        }
    };
    let fame = fame.get(&source.id).copied().flatten().context("神界普通五档名望未确认")?;
    Ok(fame.into_iter().enumerate().map(|(difficulty, requirement)| {
        let mut rules = rules.clone();
        rules.seon = Some((difficulty as u8, requirement));
        rules
    }).collect())
}

/// 通用掉落装配只读第一组；按本次实际档位选择原分组，保留其他 DGN 声明。
pub(super) fn select_drop_group<'a>(fields: Fields<'a>, difficulty: u8) -> Result<Vec<(&'a str, &'a [Token])>> {
    const START: &str = "[difficulty dropitem group list]";
    const END: &str = "[/difficulty dropitem group list]";
    ensure!(values(fields, START)?.is_empty() && values(fields, END)?.is_empty(), "神界掉落组列表标记无效");
    let begin = fields.iter().position(|(tag, _)| *tag == START).unwrap() + 1;
    let end = fields.iter().position(|(tag, _)| *tag == END).unwrap();
    let mut remaining = fields.get(begin..end).context("神界掉落组顺序无效")?;
    let mut selected = None;
    for index in 0..5 {
        let close = remaining.iter().position(|(tag, _)| *tag == "[/group info]")
            .context("神界缺少完整五档掉落组")?;
        let (group, tail) = remaining.split_at(close + 1);
        let [("[group info]", []), rows @ .., ("[/group info]", [])] = group else {
            bail!("神界掉落组边界无效")
        };
        ensure!(!rows.iter().any(|(tag, _)| *tag == "[group info]")
            && !values(rows, "[item index]")?.is_empty()
            && !values(rows, "[normal group index]")?.is_empty(), "神界掉落组声明不完整");
        if index == difficulty { selected = Some(group); }
        remaining = tail;
    }
    ensure!(matches!(remaining, [] | [("[custom group info]", []), ("[/custom group info]", [])]), "神界掉落组尾部含未支持的自定义条件");
    let selected = selected.context("神界所选难度未登记")?;
    Ok(fields[..begin].iter().chain(selected).chain(&fields[end..]).copied().collect())
}

#[cfg(test)]
impl DungeonLoader<'_> {
    /// 仅供原生掉落缓存定向按指定顺序复用装配；普通 configured 仍需拒绝单个神界档位。
    pub(in crate::dungeons) fn seon_variant_for_test(
        &mut self, source: &PvfDungeon, items: &mut ItemCatalog, difficulty: u8,
    ) -> Result<SoloDungeon> {
        let rules = Rules::load(self.archive, source, &mut self.worlds)?;
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list.get(&i32::try_from(source.id)?).context("缺少神界 DGN")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let rules = requirements(self.archive, source, rules, &fields, &mut self.preparation.seon_fame)?
            .into_iter().find(|rules| rules.seon.is_some_and(|(index, _)| index == difficulty))
            .context("神界难度不存在")?;
        SoloDungeon::read_pvf(self.archive, source, items, &mut self.preparation, None, rules, Some(&fields))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn num(value: i32) -> Token {
        Token { kind: 0, value, text: None }
    }

    fn token(kind: u8, value: &str) -> Token {
        Token { kind, value: 0, text: Some(value.into()) }
    }

    #[test]
    fn seon_fame_requires_all_five_increasing_actual_thresholds() {
        let mut tokens = vec![token(3, "[specific info]"), token(3, "[dungeon index]"), num(7), token(3, "[difficult]")];
        for (name, required) in ["normal", "expert", "master", "king", "slayer"].into_iter().zip([10, 20, 30, 40, 50]) {
            tokens.extend([token(6, name), num(required)]);
        }
        tokens.extend([token(3, "[/difficult]"), token(3, "[/specific info]")]);
        assert_eq!(grid::read_seon_fame(&tokens)[&7], Some([10, 20, 30, 40, 50]));
        let mut incomplete = tokens.clone();
        incomplete.drain(12..14);
        assert_eq!(grid::read_seon_fame(&incomplete)[&7], None);
        let mut unordered = tokens.clone();
        unordered[13] = num(29);
        assert_eq!(grid::read_seon_fame(&unordered)[&7], None);
        let mut conflicting = tokens.clone();
        conflicting[13] = num(51);
        conflicting.extend(tokens.clone());
        assert_eq!(grid::read_seon_fame(&conflicting)[&7], None);
        for scope in ["[mode]", "[channel kind]", "[channel enter min fame]", "[worldmap index]", "[wolrdmap index]"] {
            let mut scoped = tokens.clone();
            scoped[13] = num(51);
            scoped.splice(1..1, [token(3, scope), num(1)]);
            assert!(grid::read_seon_fame(&scoped).is_empty(), "{scope}");
            scoped.extend(tokens.clone());
            assert_eq!(grid::read_seon_fame(&scoped)[&7], Some([10, 20, 30, 40, 50]));
        }
        let mut story = tokens;
        story[3] = token(3, "[story mode difficult]");
        story[14] = token(3, "[/story mode difficult]");
        assert!(grid::read_seon_fame(&story).is_empty());
    }

    #[test]
    fn seon_drop_group_uses_the_selected_column_without_other_groups() -> Result<()> {
        let item = [num(11)];
        let rows: Vec<_> = (0..5).map(|index| [num(1), num(100 + index)]).collect();
        let mut fields: Vec<(&str, &[Token])> = vec![("[difficulty dropitem group list]", &[])];
        for row in &rows {
            fields.extend([("[group info]", &[][..]), ("[item index]", &item[..]),
                ("[normal group index]", &row[..]), ("[/group info]", &[])]);
        }
        fields.extend([("[custom group info]", &[][..]), ("[/custom group info]", &[]), ("[/difficulty dropitem group list]", &[])]);
        for index in 0..5 {
            let selected = select_drop_group(&fields, index)?;
            assert_eq!(selected.iter().filter(|(tag, _)| *tag == "[group info]").count(), 1);
            assert_eq!(field(&selected, "[normal group index]"), &rows[index as usize]);
        }
        assert!(select_drop_group(&fields, 5).is_err());
        fields.insert(fields.len() - 2, ("[normal group index]", &rows[0]));
        assert!(select_drop_group(&fields, 4).is_err());
        Ok(())
    }
}
