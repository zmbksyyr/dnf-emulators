use super::*;

pub(super) const GUIDE: &str =
    "contents/2022/110levelextensionsystem/contentsguide/cos/dungeonlistguideinfo.cos";

// 指南的 text info 每项为“槽位 `名称` 参数”。文本解析后换行已合并，
// 下一项的槽位位于两对反引号之间，不能当作上一项的费用。
fn text_info(text: &str, id: u32, level: u32) -> Result<u16> {
    let mut parts = text.split('`').peekable();
    let mut slot = parts.next().unwrap().trim().parse::<u8>()?;
    let mut slots = BTreeSet::new();
    let mut rows = BTreeMap::new();
    while let Some(name) = parts.next() {
        ensure!(slots.insert(slot), "幽城指南显示槽位重复");
        let mut row = parts
            .next()
            .context("幽城指南列名未闭合")?
            .split_whitespace()
            .collect::<Vec<_>>();
        if parts.peek().is_some() {
            slot = row.pop().context("幽城指南缺少显示槽位")?.parse()?;
        }
        ensure!(
            !row.is_empty() && rows.insert(name, row).is_none(),
            "幽城指南条目为空或重复"
        );
    }
    let Some([min, max]) = rows.get("level").map(Vec::as_slice) else {
        bail!("幽城指南缺少等级范围")
    };
    ensure!(
        min.parse::<u32>()? == level && max.parse::<u32>()? >= level,
        "幽城指南等级范围不符"
    );
    let target = |key: &str| matches!(rows.get(key).map(Vec::as_slice), Some([value]) if value.parse() == Ok(id));
    ensure!(
        target("dungeon limit fame")
            && (!rows.contains_key("party dungeon") || target("party dungeon")),
        "幽城指南指向其它副本"
    );
    let Some([value]) = rows.get("room fatigue").map(Vec::as_slice) else {
        bail!("幽城指南缺少明确的每房疲劳")
    };
    let cost = value.parse::<u16>()?;
    ensure!(cost > 0, "幽城每房疲劳无效");
    Ok(cost)
}

pub(super) fn room_cost(
    text: &str,
    id: u32,
    difficulty: u8,
    header: Fields<'_>,
    fields: Fields<'_>,
) -> Result<u16> {
    // Unknown 也可能由无效或冲突的 DGN 字段产生，指南不能覆盖这种声明。
    ensure!(
        !header.iter().chain(fields).any(|(tag, _)| matches!(
            *tag,
            "[no fatigue]"
                | "[enter without fatigue]"
                | "[minimum enter fatigue]"
                | "[use fatigue only start dungeon]"
                | "[use fatigue only first enter]"
                | "[tournament round fatigue]"
        )),
        "幽城 DGN 与指南疲劳声明冲突"
    );
    let level = number(fields, "[minimum required level]")?;
    let count = values(header, "[difficulty another dungeon]")?
        .iter()
        .filter_map(positive)
        .count();
    let rows = text_fields(text)?;
    let mut entries = rows
        .split_inclusive(|(tag, _)| {
            matches!(
                tag.as_str(),
                "[/contents guide info]" | "[/link contents guide info]"
            )
        })
        .filter(|entry| {
            entry
                .iter()
                .any(|(key, value)| key == "[dungeon index]" && value.trim().parse() == Ok(id))
        });
    let entry = entries.next().context("缺少本图幽城指南")?;
    ensure!(entries.next().is_none(), "幽城指南重复");
    let (open, close) = if difficulty == 0 {
        ("[contents guide info]", "[/contents guide info]")
    } else {
        ("[link contents guide info]", "[/link contents guide info]")
    };
    let read = |key: &str| -> Result<&str> {
        let mut values = entry.iter().filter(|(tag, _)| tag == key);
        let value = values
            .next()
            .with_context(|| format!("幽城指南缺少 {key}"))?;
        ensure!(values.next().is_none(), "幽城指南重复 {key}");
        Ok(value.1.trim())
    };
    ensure!(
        entry[0].0 == open
            && entry.last().unwrap().0 == close
            && read(open)?.is_empty()
            && read(close)?.is_empty()
            && read("[dungeon index]")?.parse::<u32>()? == id
            && read("[guide dungeon index]")?.parse::<u32>()? == id
            && read("[open condition level]")?.parse::<u32>()? == level
            && !entry.iter().any(|(key, _)| key == "[open condition quest]"),
        "幽城指南类型、归属或准入条件不符"
    );
    let dots = read("[custom diff dot info]")?
        .split_whitespace()
        .map(str::parse::<usize>)
        .collect::<Result<Vec<_>, _>>()?;
    ensure!(
        read("[using diff control]")? == "1"
            && read("[using custom diff]")?.parse::<u8>()? == difficulty
            && dots == [count, usize::from(difficulty)],
        "幽城指南难度不符"
    );
    ensure!(
        read("[/text info]")?.is_empty()
            && entry
                .windows(2)
                .any(|pair| pair[0].0 == "[text info]" && pair[1].0 == "[/text info]"),
        "幽城指南文本未正确闭合"
    );
    text_info(read("[text info]")?, id, level)
}
