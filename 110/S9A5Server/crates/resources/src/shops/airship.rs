use super::{Catalog, field, fields, number, word};
use crate::{
    TownSpawn,
    pvf::{Archive, Token, tokens::resource_path},
    quests::{self, Objective},
};
use anyhow::Result;

pub struct AirshipItem {
    pub minimum_level: u8,
    pub cooldown_seconds: u32,
}

impl Catalog {
    /// 只准备任务实际引用的飞船道具，其他 [use item] 仍按各自的动作处理。
    pub fn prepare_airship(
        &mut self,
        archive: &mut Archive,
        quests: &quests::Catalog,
    ) -> Result<()> {
        self.airship_items.clear();
        for (_, quest) in quests.definitions() {
            let Objective::UseItem(template) = quest.objective else {
                continue;
            };
            let list = archive.shared_list("list/stackable.lst")?;
            if let Some(path) = list.get(&(template as i32)) {
                let path = resource_path("stackable", path);
                if let Some(item) = travel_item(&archive.read_tokens(&path)?) {
                    self.airship_items.insert(template, item);
                }
            }
        }
        Ok(())
    }

    pub fn airship_arrival(
        &self,
        level: u8,
        completed: &[u32],
        active: &[u32],
    ) -> Option<TownSpawn> {
        let mut points = self.areas.iter().filter_map(|(&(town, area), entry)| {
            let [x, y] = entry.layout(level, completed, active)?.airship?;
            Some(TownSpawn { town, area, x, y })
        });
        let point = points.next()?;
        points.next().is_none().then_some(point)
    }
}

// 同一张图可以同时有 dock 和 airship，宽高为零的标记才是落点。
pub(super) fn landing(tokens: &[Token]) -> Option<[u16; 2]> {
    let mut point = None;
    for values in fields(tokens, "[teleport area option]") {
        let (rows, rest) = values.as_chunks::<5>();
        if !rest.is_empty() {
            return None;
        }
        for [name, x, y, width, height] in rows {
            if word(name) == Some("airship") && number(width)? == 0 && number(height)? == 0 {
                if point.is_some() {
                    return None;
                }
                point = Some([number(x)?.try_into().ok()?, number(y)?.try_into().ok()?]);
            }
        }
    }
    point
}

fn travel_item(tokens: &[Token]) -> Option<AirshipItem> {
    let one = |tag| match field(tokens, tag) {
        [value] => Some(value),
        _ => None,
    };
    let [kind, flag] = field(tokens, "[stackable type]") else {
        return None;
    };
    if word(kind)? != "[unlimited waste]"
        || number(flag)? != 0
        || word(one("[action type]")?)? != "[move to airship]"
        || number(one("[use action packet]")?)? != 1
        || word(one("[action usable place]")?)? != "[village]"
        || number(one("[disable special channel]")?)? != 1
        || word(one("[usable job]")?)? != "[all]"
    {
        return None;
    }
    Some(AirshipItem {
        minimum_level: number(one("[minimum level]")?)?.try_into().ok()?,
        cooldown_seconds: u32::try_from(number(one("[cool time]")?)?)
            .ok()?
            .div_ceil(1000),
    })
}
