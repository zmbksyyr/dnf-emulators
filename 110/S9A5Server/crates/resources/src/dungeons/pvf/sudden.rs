use super::*;

const CONFIG: &str = "contents/2022/110levelextensionsystem/suddendungeonmissionsystem/etc/suddendungeonmissionsystem.etc";

/// 只核对普通迷宫的突发任务占位声明。原始权重不在这里换算为触发率。
fn declaration(tokens: &[Token], dungeon: u32) -> Result<(u32, [u8; 2])> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let row = |name: &str| -> Result<&[Token]> {
        let mut rows = fields.iter().filter(|(tag, _)| *tag == name);
        let (_, row) = rows
            .next()
            .with_context(|| format!("突发任务缺少 {name}"))?;
        ensure!(rows.next().is_none(), "突发任务重复声明 {name}");
        Ok(row)
    };
    let [dummy] = row("[dummy map index]")? else {
        bail!("突发任务占位图数量无效")
    };
    let dummy = positive(dummy).context("突发任务占位图编号无效")?;
    let matching = |key: &str| -> Result<&[Token; 3]> {
        let (rows, rest) = row(key)?.as_chunks::<3>();
        ensure!(rest.is_empty(), "突发任务 {key} 行长度无效");
        let mut found = rows
            .iter()
            .filter(|[id, _, _]| positive(id) == Some(dungeon));
        let entry = found
            .next()
            .with_context(|| format!("突发任务 {key} 缺少本副本"))?;
        ensure!(found.next().is_none(), "突发任务 {key} 重复登记本副本");
        Ok(entry)
    };
    let [_, weight, mode] = matching("[appear dungeon index]")?;
    ensure!(
        positive(weight).is_some() && mode.kind == 0 && mode.value == 0,
        "突发任务出现条件未支持"
    );
    let [_, x, y] = matching("[fixed object by dungeon index]")?;
    Ok((dummy, coordinates(x, y).context("突发任务来源格无效")?))
}

// 解码后的网格按行排列。外向门没有相邻格，普通格向此格的入边另由 check_connections 校验。
fn isolated([x, y]: [u8; 2], width: u8, grid: &[u8]) -> bool {
    let index = usize::from(y) * usize::from(width) + usize::from(x);
    let doors = grid[index];
    (doors & 1 == 0 || x + 1 == width)
        && (doors & 2 == 0 || y == 0)
        && (doors & 4 == 0 || x == 0)
        && (doors & 8 == 0 || index + usize::from(width) >= grid.len())
}

pub(super) fn detach(
    archive: &mut Archive,
    dungeon: u32,
    placements: &mut Vec<(String, [u8; 2], u32)>,
    width: u8,
    grid: &[u8],
    start: [u8; 2],
    boss: [u8; 2],
) -> Result<()> {
    let (dummy, source) = declaration(&archive.read_tokens(CONFIG)?, dungeon)?;
    let index = placements
        .iter()
        .position(|(_, _, id)| *id == dummy)
        .context("迷宫缺少突发任务占位图")?;
    let (path, cell, _) = &placements[index];
    ensure!(
        path.contains("/suddendungeonmissionsystem/")
            && path.ends_with("_dummy.map")
            && archive.contains(path)?,
        "突发任务占位图路径不符"
    );
    ensure!(
        *cell != start
            && *cell != boss
            && *cell != source
            && placements.iter().any(|(_, pos, _)| *pos == source),
        "突发任务占位格与基础迷宫不符"
    );
    ensure!(
        placements
            .iter()
            .enumerate()
            .all(|(i, (p, pos, id))| i == index
                || (*pos != *cell && *id != dummy && !p.contains("/suddendungeonmissionsystem/"))),
        "突发任务房间无法唯一确定"
    );
    ensure!(isolated(*cell, width, grid), "突发任务占位格有网格内出口");
    placements.remove(index);

    // 个别基础迷宫将同一个普通格的同一张图原样重复了一次。异图冲突仍由房间装配拒绝。
    let mut seen = BTreeSet::new();
    placements.retain(|(_, pos, map)| seen.insert((*pos, *map)));
    Ok(())
}

#[cfg(test)]
mod tests;
