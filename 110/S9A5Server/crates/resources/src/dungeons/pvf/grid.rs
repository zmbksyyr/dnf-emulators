use super::*;

// 同格多图、多入口与普通末房多首领共用。难度及专属玩法的字段也可出现在末个迷宫之后。
pub(super) fn require_normal(
    archive: &mut Archive,
    normal_fame: &mut Option<BTreeMap<u32, Option<u32>>>,
    dungeon: u32,
    fields: &[(&str, &[Token])],
) -> Result<()> {
    ensure!(
        normal_requirement(archive, normal_fame, dungeon, fields)? == 0,
        "普通档名望条件非零"
    );
    Ok(())
}

pub(super) fn normal_requirement(
    archive: &mut Archive,
    normal_fame: &mut Option<BTreeMap<u32, Option<u32>>>,
    dungeon: u32,
    fields: &[(&str, &[Token])],
) -> Result<u32> {
    ensure!(ordinary(fields), "普通档未开放或需要专用副本规则");
    let allowed = match normal_fame {
        Some(ids) => ids,
        None => {
            let tokens = archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
            normal_fame.insert(read_normal_fame(&tokens))
        }
    };
    match allowed.get(&dungeon) {
        Some(Some(required)) => Ok(*required),
        None if !fields
            .iter()
            .any(|(tag, _)| *tag == "[enter limit anti evil]") =>
        {
            Ok(0)
        }
        _ => bail!("普通档名望条件未确认"),
    }
}

fn ordinary(fields: &[(&str, &[Token])]) -> bool {
    let mut declared = false;
    let mut size = None;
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
            "[difficulty size]" => {
                let [count] = row else { return false };
                let Some(n @ 1..=5) = positive(count) else {
                    return false;
                };
                if size.replace(n).is_some_and(|previous| previous != n) {
                    return false;
                }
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
    // 早期普通图只给出一个档位。显式关闭普通档的声明已在上方拒绝。
    declared || size == Some(1)
}

// 记录每个有普通声明的副本。缺项和已声明但不能准入必须分开，剧情、频道和特定模式不能替代普通档。
fn read_normal_fame(tokens: &[Token]) -> BTreeMap<u32, Option<u32>> {
    read_fame(tokens, |row| row[0])
}

// 神界五档必须各有独立且递增的实际名望声明，不用推荐表或普通零门槛补缺。
pub(super) fn read_seon_fame(tokens: &[Token]) -> BTreeMap<u32, Option<[u32; 5]>> {
    read_fame_rows(tokens, false, |row| {
        let [Some(a), Some(b), Some(c), Some(d), Some(e)] = row else { return None };
        let values = [a, b, c, d, e];
        (a > 0 && values.windows(2).all(|pair| pair[0] < pair[1])).then_some(values)
    })
}

pub(super) fn read_fame<T: Copy + Eq>(tokens: &[Token], select: impl Fn([Option<u32>; 5]) -> Option<T>) -> BTreeMap<u32, Option<T>> {
    // 旧普通图有明确的世界地图声明，如白色大地的 324。神界六图只读取无范围行。
    read_fame_rows(tokens, true, select)
}

fn read_fame_rows<T: Copy + Eq>(
    tokens: &[Token],
    allow_world: bool,
    select: impl Fn([Option<u32>; 5]) -> Option<T>,
) -> BTreeMap<u32, Option<T>> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut result = BTreeMap::new();
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let block = &block[..end.unwrap_or(block.len())];
        let count = |key: &str| block.iter().filter(|(tag, _)| *tag == key).count();
        if count("[channel kind]") > 0 || count("[mode]") > 0 || count("[channel enter min fame]") > 0
            || (!allow_world && (count("[worldmap index]") > 0 || count("[wolrdmap index]") > 0))
            || count("[difficult]") == 0 {
            continue;
        }
        let ids = field(block, "[dungeon index]");
        let (pairs, rest) = field(block, "[difficult]").as_chunks::<2>();
        let mut seen = BTreeMap::new();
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
                fame.kind == 0 && fame.value >= 0 && seen.insert(kind, fame.value as u32).is_none()
            });
        let required = if valid {
            select(["normal", "expert", "master", "king", "slayer"].map(|key| seen.get(key).copied()))
        } else { None };
        for id in block
            .iter()
            .filter(|(tag, _)| *tag == "[dungeon index]")
            .flat_map(|(_, ids)| ids.iter().filter_map(positive))
        {
            // 冲突声明不降为零门槛。
            let entry = result.entry(id).or_insert(required);
            if *entry != required {
                *entry = None;
            }
        }
    }
    result
}

#[cfg(test)]
mod tests;
