//! Resolve quest NPCs and ordinary town doors using the same phase and admission
//! rules as the shop catalog. No changes to the character or the archive.
use super::*;

pub struct TownMap {
    pub area: u32,
    pub npcs: BTreeSet<u32>,
    pub walkable: Vec<[i32; 4]>,
    /// Left, top, width, height, destination town and area.
    pub exits: Vec<[i32; 6]>,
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
        maps.push(TownMap {
            area: entry.area,
            npcs: placed_npcs(&tokens),
            walkable: fields(&tokens, "[virtual movable area]")
                .flat_map(|values| values.as_chunks::<4>().0)
                .filter_map(|row| {
                    let [Some(x), Some(y), Some(w), Some(h)] = row.each_ref().map(number) else {
                        return None;
                    };
                    (w > 0 && h > 0).then_some([x, y, w, h])
                })
                .collect(),
            exits: doors(&tokens, completed),
        });
    }
    Ok(maps)
}

fn doors(tokens: &[Token], completed: &[u32]) -> Vec<[i32; 6]> {
    let mut exits = Vec::new();
    for mut block in blocks(tokens, "[town movable area]", "[/town movable area]") {
        while let Some((row, rest)) = block.split_first_chunk::<6>() {
            let [Some(x), Some(y), Some(w), Some(h), Some(town), Some(area)] =
                row.each_ref().map(number)
            else {
                break;
            };
            block = rest;
            if block.first().is_some_and(|t| tag(t, "[quest condition]")) {
                let Some(end) = block.iter().position(|t| tag(t, "[/quest condition]")) else {
                    break;
                };
                let ids = &block[1..end];
                block = &block[end + 1..];
                if ids.is_empty()
                    || !ids
                        .iter()
                        .all(|t| positive(t).is_some_and(|id| completed.contains(&id)))
                {
                    continue;
                }
            }
            if w > 0 && h > 0 && town >= 0 && area >= 0 {
                exits.push([x, y, w, h, town, area]);
            }
        }
    }
    exits
}
