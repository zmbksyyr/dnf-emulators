//! Resolve quest NPCs and ordinary town doors using the same phase and admission
//! rules as the shop catalog. No changes to the character or the archive.
use super::*;

type Region = (u32, u32);

// TWN 的区域类别是独立字符串，不能把 [gate] 私人入口和 [dungeon gate] 混用。
pub(super) fn street_type(area: &[Token]) -> bool {
    let mut public = false;
    for token in area {
        if !matches!(token.kind, 3 | 6) {
            continue;
        }
        match token.text.as_deref() {
            Some("[gate]") => return false,
            Some("[normal]" | "[dungeon gate]") => public = true,
            _ => {}
        }
    }
    public
}

pub(super) fn street_exits(tokens: &[Token]) -> Option<BTreeSet<Region>> {
    if field(tokens, "[type]").first().and_then(word) != Some("[normal]")
        || !matches!(field(tokens, "[player number]"), [_, max] if number(max)? > 1)
    {
        return None;
    }
    Some(doors(tokens, &[], &[]).0.into_iter()
        .map(|[_, _, _, _, town, area]| (town as u32, area as u32))
        .collect())
}

// 从本版室外公共落点沿同城双向步行出口扩展。单有 [normal] 的公会、婚礼等
// 独立场景没有公共街道的连通证据，不随城镇编号一起开放。
pub(super) fn public_streets<'a>(
    links: &BTreeMap<Region, BTreeSet<Region>>,
    outdoors: impl Iterator<Item = &'a TownSpawn>,
) -> BTreeSet<Region> {
    let mut pending: Vec<_> = outdoors.map(|point| (point.town, point.area)).collect();
    let mut public = BTreeSet::new();
    while let Some(region) = pending.pop() {
        let Some(exits) = links.get(&region) else { continue };
        if region == STARTING_ROOM || !public.insert(region) {
            continue;
        }
        for &other in exits {
            if other.0 == region.0 && links.get(&other).is_some_and(|back| back.contains(&region)) {
                pending.push(other);
            }
        }
    }
    public
}

pub struct TownMap {
    pub area: u32,
    pub npcs: BTreeSet<u32>,
    pub npc_positions: BTreeMap<u32, BTreeSet<[i32; 2]>>,
    pub walkable: Vec<[i32; 4]>,
    /// Left, top, width, height, destination town and area.
    pub exits: Vec<[i32; 6]>,
    /// 当前阶段选图门的左、上、宽、高。仅包含目标为 (-1, -1) 的城镇移动区域。
    pub dungeon_exits: Vec<[i32; 4]>,
}

pub fn town_maps(
    archive: &mut Archive,
    town: u32,
    level: u8,
    completed: &[u32],
    active: &[u32],
) -> Result<Vec<TownMap>> {
    let list = archive.read_list("list/town.lst")?;
    let Some(path) = list.get(&i32::try_from(town)?) else {
        anyhow::bail!("Missing town {town}");
    };
    let data = archive.read_tokens(&resource_path("town", path))?;
    let mut maps = Vec::new();
    for entry in town_areas(town, &data) {
        if level < entry.level || !entry.quests.allows(completed, active) {
            continue;
        }
        let index = match entry.phases {
            Some(phases) => phases
                .iter()
                .rev()
                .find_map(|(i, ids)| {
                    (i + 1 < entry.maps.len() && ids.iter().all(|id| completed.contains(id)))
                        .then_some(i + 1)
                })
                .unwrap_or(0),
            None if entry.maps.len() > 1 => continue,
            None => 0,
        };
        let tokens = archive.read_tokens(&entry.maps[index])?;
        let (mut npc_positions, story) = placed_npcs(&tokens);
        merge_actors(&mut npc_positions, &story);
        if imports_seria(&tokens) {
            merge_actors(&mut npc_positions, &seria_actors(archive)?);
        }
        let (exits, dungeon_exits) = doors(&tokens, completed, active);
        maps.push(TownMap {
            area: entry.area,
            npcs: npc_positions.keys().copied().collect(),
            npc_positions,
            walkable: movement_rows::<4>(
                &tokens,
                "[virtual movable area]",
                "[/virtual movable area]",
                completed,
                active,
            )
            .into_iter()
            .filter(|[_, _, w, h]| *w > 0 && *h > 0)
            .collect(),
            exits,
            dungeon_exits,
        });
    }
    Ok(maps)
}

fn movement_rows<const N: usize>(
    tokens: &[Token],
    open: &str,
    close: &str,
    completed: &[u32],
    active: &[u32],
) -> Vec<[i32; N]> {
    let mut rows = Vec::new();
    for mut block in blocks(tokens, open, close) {
        'rows: while let Some((row, rest)) = block.split_first_chunk::<N>() {
            if row.iter().any(|v| number(v).is_none()) {
                break;
            }
            block = rest;
            let mut open = true;
            while let Some((t, rest)) = block.split_first().filter(|(t, _)| t.kind == 3) {
                if tag(t, "[level acc level condition]") || tag(t, "[path guide offset]") {
                    let [a, b, tail @ ..] = rest else { break 'rows };
                    if number(a).is_none() || number(b).is_none() {
                        break 'rows;
                    }
                    block = tail;
                    continue;
                }
                let closing = match t.text.as_deref() {
                    Some("[quest condition]") => "[/quest condition]",
                    Some("[close quest condition]") => "[/close quest condition]",
                    Some("[in progress]") => "[/in progress]",
                    Some("[check condition]") => "[/check condition]",
                    Some("[move dungeon info]") => "[/move dungeon info]",
                    _ => break 'rows,
                };
                let Some(end) = rest.iter().position(|token| tag(token, closing)) else {
                    break 'rows;
                };
                let ids = &rest[..end];
                block = &rest[end + 1..];
                open &= match closing {
                    "[/quest condition]" => ids
                        .iter()
                        .all(|v| positive(v).is_some_and(|q| completed.contains(&q))),
                    "[/close quest condition]" => ids
                        .iter()
                        .all(|v| positive(v).is_some_and(|q| !completed.contains(&q))),
                    "[/in progress]" => ids
                        .iter()
                        .any(|v| positive(v).is_some_and(|q| active.contains(&q))),
                    "[/move dungeon info]" => true,
                    _ => false, // 活动专用条件没有普通频道的通行状态。
                };
            }
            if open {
                rows.push(row.each_ref().map(|v| v.value));
            }
        }
    }
    rows
}

fn doors(tokens: &[Token], completed: &[u32], active: &[u32]) -> (Vec<[i32; 6]>, Vec<[i32; 4]>) {
    let mut exits = movement_rows::<6>(
        tokens,
        "[town movable area]",
        "[/town movable area]",
        completed,
        active,
    );
    let dungeon_exits = exits
        .iter()
        .filter_map(|&[x, y, w, h, town, area]| {
            (w > 0 && h > 0 && (town, area) == (-1, -1)).then_some([x, y, w, h])
        })
        .collect();
    for animated in blocks(
        tokens,
        "[town movable area with animation]",
        "[/town movable area with animation]",
    ) {
        for door in blocks(animated, "[movable area]", "[/movable area]") {
            if let [x, y, w, h] = field(door, "[area]")
                && let [town, area] = field(door, "[move town]")
                && let [Some(x), Some(y), Some(w), Some(h), Some(town), Some(area)] =
                    [x, y, w, h, town, area].map(number)
                && fields(door, "[quest condition]")
                    .flatten()
                    .all(|v| positive(v).is_some_and(|q| completed.contains(&q)))
            {
                exits.push([x, y, w, h, town, area]);
            }
        }
    }
    exits.retain(|[_, _, w, h, town, area]| *w > 0 && *h > 0 && *town >= 0 && *area >= 0);
    (exits, dungeon_exits)
}

// 零尺寸门只标记出房间时的落点，不能作为步行出口。
pub(super) fn room_arrival(tokens: &[Token], area: u32) -> Option<TownSpawn> {
    movement_rows::<6>(
        tokens,
        "[town movable area]",
        "[/town movable area]",
        &[],
        &[],
    )
    .into_iter()
    .find_map(|[x, y, w, h, town, room]| {
        if (w, h) != (0, 0) || (town as u32, room as u32) != STARTING_ROOM {
            return None;
        }
        Some(TownSpawn {
            town: STARTING_ROOM.0,
            area,
            x: x.try_into().ok()?,
            y: y.try_into().ok()?,
        })
    })
}

pub(super) fn seria_warps(
    archive: &mut Archive,
    areas: &BTreeMap<(u32, u32), Area>,
) -> Result<BTreeMap<u32, TownSpawn>> {
    const PATH: &str = "etc/seriaroom/seriaroomwarpinfo.etc";
    let mut exits = BTreeMap::new();
    if archive.contains(PATH)? {
        for values in fields(&archive.read_tokens(PATH)?, "[warp town]") {
            let [town, area, x, y] = values else { continue };
            let (Some(town), Some(area), Some(x), Some(y)) = (
                positive(town),
                number(area).and_then(|v| u32::try_from(v).ok()),
                number(x).and_then(|v| u16::try_from(v).ok()),
                number(y).and_then(|v| u16::try_from(v).ok()),
            ) else {
                continue;
            };
            if areas.contains_key(&(town, area)) {
                exits.entry(town).or_insert(TownSpawn { town, area, x, y });
            }
        }
    }
    Ok(exits)
}
