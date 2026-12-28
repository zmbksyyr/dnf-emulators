use super::*;

const RARITY_SCALE: u32 = 1_000_000;

pub(super) type Pool = Weighted<EquipmentPool>;

impl DropGroups<'_> {
    pub(super) fn allows_creation(&self, dungeon: &Fields<'_>) -> bool {
        // 仅在普通装备代理的生效表没有专属声明时走通用装备通道。
        // 显式空表、零权重、专属怪物和不支持的专属候选都不能触发另一轮抽取。
        !self.ordinary_equipment_rows
            && self.special.is_empty()
            && !self.equipment.is_empty()
            && self.equipment.iter().all(|id| {
                let row = &self.tables[id];
                !row.declares_equipment && row.materials.iter().any(|&(_, weight)| weight > 0)
            })
            && dungeon.iter().all(|(tag, row)| match *tag {
                "[dungeon type]" => matches!(*row, [kind] if matches!(kind.text.as_deref(), Some("normal" | "[normal]"))),
                "[mode script]" | "[disable drop item]" | "[tutorial dungeon]" => false,
                _ => true,
            })
    }
}

pub(super) struct Rules {
    weights: Vec<u32>,
    grades: BTreeMap<u8, std::ops::Range<u32>>,
}

impl Rules {
    pub(super) fn read(fields: &Fields<'_>) -> Option<Self> {
        let thresholds = numbers(field(fields, "[basis of rarity dicision]")).ok()?;
        let width = thresholds.len() / 4;
        if width == 0 || width > 256 || thresholds.len() != width * 4 {
            return None;
        }
        // 四行累计阈值中的第二行对应装备。超出抽取尺度的尾列不再占权重。
        let mut previous = 0;
        let mut weights = Vec::new();
        for &value in &thresholds[width..2 * width] {
            let end = u32::try_from(value).ok()?.min(RARITY_SCALE);
            weights.push(end.checked_sub(previous)?);
            previous = end;
        }
        let refs = numbers(field(fields, "[item drop ref table]")).ok()?;
        let (rows, tail) = refs.as_chunks::<3>();
        if previous != RARITY_SCALE || rows.is_empty() || !tail.is_empty() {
            return None;
        }
        let mut grades = BTreeMap::new();
        for &[level, down, up] in rows {
            let start = level.checked_sub(down)?.max(1) as u32;
            let end = u32::try_from(level.checked_add(up)?).ok()?;
            if grades.insert(u8::try_from(level).ok()?, start..end).is_some() {
                return None;
            }
        }
        Some(Self { weights, grades })
    }

    pub(super) fn pool(&self, level: u8, items: &ItemCatalog) -> Option<Pool> {
        let grades = self.grades.get(&level)?;
        let sources = items.equipment_creations();
        if grades.is_empty() || sources.is_empty() {
            return None;
        }
        let pool = Weighted::new(self.weights.iter().enumerate().map(|(rarity, &weight)| {
            let bound = |grade| sources.partition_point(|row| {
                (usize::from(row.rarity), row.grade) < (rarity, grade)
            });
            let rows = &sources[bound(grades.start)..bound(grades.end)];
            let candidates = Weighted::new(rows.iter().map(|row| {
                let choice = if row.plain {
                    items.get(row.template).ok().and_then(EquipmentChoice::new)
                } else {
                    None
                };
                (row.weight, choice)
            }));
            (weight, candidates)
        }));
        // 品质为空仍消耗它的区间，不能把这一段概率转给其他品质。
        pool.rows.iter().any(|(_, tier)| tier.total != 0).then_some(pool)
    }
}
