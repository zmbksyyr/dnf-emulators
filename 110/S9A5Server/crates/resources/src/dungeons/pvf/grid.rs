use super::*;

// 只有同格多图或多入口触发这项复核。难度及专属玩法的字段也可出现在末个迷宫之后。
pub(super) fn require_normal(
    archive: &mut Archive,
    zero_fame: &mut Option<BTreeSet<u32>>,
    dungeon: u32,
    fields: &[(&str, &[Token])],
) -> Result<()> {
    ensure!(ordinary(fields), "候选地图或入口需要专用副本规则");
    let allowed = match zero_fame {
        Some(ids) => ids,
        None => {
            let tokens = archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
            zero_fame.insert(normal_without_fame(&tokens))
        }
    };
    ensure!(
        allowed.contains(&dungeon),
        "候选地图的普通档名望条件未确认或非零"
    );
    Ok(())
}

fn ordinary(fields: &[(&str, &[Token])]) -> bool {
    let mut declared = false;
    for &(tag, row) in fields {
        match tag {
            "[difficulty level]" => {
                if !matches!(row, [first, _, _, _, _] if positive(first) == Some(1)
                    && row.iter().all(|v| v.kind == 0 && matches!(v.value, 0 | 1)))
                {
                    return false;
                }
                declared = true;
            }
            "[difficulty]"
            | "[designate dungeon difficulty]"
            | "[select dungeon normal disable]"
                if !matches!(row, [v] if v.kind == 0 && v.value == 0) =>
            {
                return false;
            }
            "[dungeon type]" => {
                if !matches!(row, [kind] if matches!(word(kind), Some("normal" | "[normal]"))) {
                    return false;
                }
            }
            "[enter limit anti evil]" if !row.is_empty() => return false,
            "[inferno dungeon]"
            | "[cosmo dungeon]"
            | "[curse of bloodyfruit dungeon]"
            | "[crack of dimension dungeon]"
            | "[guild dungeon]"
            | "[linked dungeon]"
            | "[difficulty maze]"
            | "[difficulty random maze]"
            | "[difficulty another dungeon]"
            | "[tutorial dungeon]"
            | "[tournament dungeon]"
            | "[required item]"
            | "[mode script]"
            | "[maximum required level]"
            | "[enterable count]"
            | "[account enterable max count]" => return false,
            _ => (),
        }
    }
    declared
}

// 只认普通表中明确的 normal 0。剧情、特定频道或模式的名望行不能代替普通档。
fn normal_without_fame(tokens: &[Token]) -> BTreeSet<u32> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut result = BTreeMap::new();
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let block = &block[..end.unwrap_or(block.len())];
        let count = |key: &str| block.iter().filter(|(tag, _)| *tag == key).count();
        if count("[channel kind]") > 0 || count("[mode]") > 0 || count("[difficult]") == 0 {
            continue;
        }
        let ids = field(block, "[dungeon index]");
        let (pairs, rest) = field(block, "[difficult]").as_chunks::<2>();
        let mut seen = BTreeSet::new();
        let valid = end.is_some()
            && rest.is_empty()
            && count("[difficult]") == 1
            && count("[/difficult]") == 1
            && count("[dungeon index]") == 1
            && ids.iter().all(|id| positive(id).is_some())
            && pairs.iter().all(|[name, fame]| {
                let Some(kind @ ("normal" | "expert" | "master" | "king" | "slayer")) = word(name)
                else {
                    return false;
                };
                seen.insert(kind)
                    && fame.kind == 0
                    && fame.value >= 0
                    && (kind != "normal" || fame.value == 0)
            })
            && seen.contains("normal");
        for id in block
            .iter()
            .filter(|(tag, _)| *tag == "[dungeon index]")
            .flat_map(|(_, ids)| ids.iter().filter_map(positive))
        {
            // 冲突声明不降为零门槛。
            *result.entry(id).or_insert(true) &= valid;
        }
    }
    result
        .into_iter()
        .filter_map(|(id, valid)| valid.then_some(id))
        .collect()
}

#[cfg(test)]
mod tests;
