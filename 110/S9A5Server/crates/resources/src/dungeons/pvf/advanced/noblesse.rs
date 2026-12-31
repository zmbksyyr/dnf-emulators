//! 贵族机要独立招募资格。资源名望供后续编队资格使用。
use super::*;

const GUIDE: &str = "contents/2022/noblessecode/etc/noblessecode.etc";
const CHANNEL: u32 = 80;
const WORLDMAP: u32 = 325;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Area {
    Recruiting,
    Waiting,
}

pub struct Entrance {
    pub recruiting: (u32, u32),
    pub waiting: (u32, u32),
    pub difficulty: u8,
    pub quest: u32,
    pub minimum_level: u8,
    pub minimum_fame: u32,
}

impl Entrance {
    /// 频道及区域身份查询。等待区仅验证身份，不表示已完成编队。
    pub fn area(&self, channel: u32, town: u32, area: u32) -> Option<Area> {
        if channel != CHANNEL {
            return None;
        }
        if (town, area) == self.recruiting {
            Some(Area::Recruiting)
        } else {
            ((town, area) == self.waiting).then_some(Area::Waiting)
        }
    }

    /// 招募仅选择难度；等待区和内部地图均不作为普通选图入口。
    pub fn matches_selection(&self, town: u32, area: u32, difficulty: u8) -> bool {
        (town, area) == self.recruiting && difficulty == self.difficulty
    }

    pub fn allows(&self, level: u8, completed: &[u32]) -> bool {
        level >= self.minimum_level && completed.contains(&self.quest)
    }
}

fn town_area(fields: &[(String, String)], tag: &str) -> Result<(u32, u32)> {
    let [town, area] = *integers(fields, tag)?.as_slice() else {
        bail!("贵族机要 {tag} 地区声明无效");
    };
    ensure!(town > 0, "贵族机要城镇编号无效");
    Ok((town, area))
}

fn area_level(tokens: &[Token], id: u32) -> Result<u8> {
    let tokens = crate::towns::area(tokens, id)?;
    ensure!(
        !tokens.iter().any(|token| {
            matches!(token.kind, 3 | 6) && token.text.as_deref() == Some("[dungeon gate]")
        }),
        "贵族机要招募或等待区域不应是普通副本门"
    );
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut permissions = fields.iter().enumerate().filter(|(_, (tag, _))| *tag == "[permission]");
    let (start, _) = permissions.next().context("贵族机要城镇地区缺少许可")?;
    let end = fields[start + 1..]
        .iter()
        .position(|(tag, _)| *tag == "[/permission]")
        .context("贵族机要城镇地区许可未闭合")? + start + 1;
    ensure!(
        permissions.next().is_none() && end == start + 2,
        "贵族机要城镇地区含未支持的许可条件"
    );
    let level = u8::try_from(number(&fields[start + 1..end], "[need level]")?)?;
    ensure!(level > 0, "贵族机要城镇等级无效");
    Ok(level)
}

fn read_fame(tokens: &[Token], scope: &str, id: u32) -> Result<[u32; 3]> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut result = None;
    for block in fields.split(|(tag, _)| *tag == "[specific info]").skip(1) {
        let end = block.iter().position(|(tag, _)| *tag == "[/specific info]");
        let block = &block[..end.unwrap_or(block.len())];
        if block.iter().any(|(tag, _)| *tag == "[dungeon index]")
            || !block.iter().any(|(tag, row)| *tag == scope
                && row.iter().any(|v| positive(v) == Some(id)))
        {
            continue;
        }
        ensure!(
            end.is_some() && number(block, scope)? == id
                && !block.iter().any(|(tag, _)| {
                    *tag == "[mode]"
                        || (*tag != scope && matches!(*tag, "[channel kind]" | "[wolrdmap index]"))
                })
                && values(block, "[/difficult]")?.is_empty(),
            "贵族机要名望声明的范围或边界无效"
        );
        let row = values(block, "[difficult]")?;
        let (pairs, rest) = row.as_chunks::<2>();
        ensure!(rest.is_empty() && pairs.len() == 3, "贵族机要名望档位不完整");
        let mut fame = [0; 3];
        for [name, required] in pairs {
            let slot = match word(name) {
                Some("normal") => &mut fame[0],
                Some("expert") => &mut fame[1],
                Some("master") => &mut fame[2],
                _ => bail!("贵族机要名望档位无效"),
            };
            ensure!(*slot == 0, "贵族机要名望档位重复");
            *slot = positive(required).context("贵族机要名望值无效")?;
        }
        ensure!(result.replace(fame).is_none(), "贵族机要名望范围重复");
    }
    result.context("缺少贵族机要专用名望声明")
}

impl DungeonLoader<'_> {
    pub fn noblesse_entrance(&mut self, difficulty: u8) -> Result<Entrance> {
        let fields = text_fields(&self.archive.read_text(GUIDE)?)?;
        let recruiting = town_area(&fields, "[recruiting area]")?;
        let waiting = town_area(&fields, "[waiting area]")?;
        ensure!(
            recruiting.0 == waiting.0 && recruiting != waiting,
            "贵族机要招募与等待地区不符"
        );
        let declared = integers(&fields, "[enterance info]")?;
        let (rows, rest) = declared.as_chunks::<3>();
        let mut seen = BTreeSet::new();
        ensure!(
            rest.is_empty() && rows.len() == 3
                && rows.iter().all(|row| row[0] <= 2 && seen.insert(row[0]))
                && seen.contains(&u32::from(difficulty)),
            "贵族机要难度未开放或重复"
        );
        let level = u8::try_from(scalar(&fields, "[enterance level]")?)?;
        let towns = self.archive.shared_list("list/town.lst")?;
        let path = towns.get(&i32::try_from(recruiting.0)?).context("贵族机要城镇未登记")?;
        let town = self.archive.read_tokens(&resource_path("town", path))?;
        let minimum_level = level.max(area_level(&town, recruiting.1)?)
            .max(area_level(&town, waiting.1)?);

        let channels = self.archive.read_tokens("etc/enterablespecialchannel.etc")?;
        let quest = number(&sections(&channels).collect::<Vec<_>>(), "[noblesse code]")?;
        ensure!(quest > 0 && self.archive.shared_list("list/quest.lst")?
            .contains_key(&i32::try_from(quest)?), "贵族机要频道任务未登记");
        ensure!(self.archive.shared_list("list/worldmap.lst")?.contains_key(&(WORLDMAP as i32)),
            "贵族机要世界地图未登记");
        let tokens = self.archive.read_tokens("etc/dungeonetc/antievilinfo.etc")?;
        let fame = read_fame(&tokens, "[channel kind]", CHANNEL)?;
        ensure!(fame == read_fame(&tokens, "[wolrdmap index]", WORLDMAP)?,
            "贵族机要频道与世界地图名望不一致");
        Ok(Entrance {
            recruiting,
            waiting,
            difficulty,
            quest,
            minimum_level,
            minimum_fame: fame[usize::from(difficulty)],
        })
    }
}

#[cfg(test)]
mod tests;
