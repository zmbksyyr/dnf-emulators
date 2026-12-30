use anyhow::{Context, Result, ensure};
use std::collections::{BTreeMap, BTreeSet};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Drag {
    pub mode: u8,
    pub direction: u8,
    pub source_area: u8,
    pub source_index: u32,
    pub destination_area: u8,
    pub destination_index: u32,
}

impl Drag {
    /// 输入及输出是名册显示次序中的角色 ID 和常用格号。普通列表的格号为零。
    pub fn apply(self, current: &[(u16, u8)]) -> Result<Vec<(u16, u8)>> {
        ensure!(
            self.mode <= 1
                && self.direction <= 1
                && self.source_area <= 1
                && self.destination_area <= 1,
            "角色拖动字段无效"
        );
        ensure!(
            self.mode == 0
                || (self.direction == 0 && (self.source_area != 0 || self.destination_area != 0)),
            "交换需要常用展示栏参与"
        );
        let mut positions: BTreeMap<_, _> = current.iter().copied().collect();
        let mut showcases = BTreeSet::new();
        ensure!(
            positions.len() == current.len()
                && current.len() <= 100
                && positions
                    .values()
                    .all(|&show| show == 0 || showcases.insert(show)),
            "名册位置冲突"
        );
        let mut ordinary: Vec<u16> = current
            .iter()
            .filter_map(|&(id, show)| (show == 0).then_some(id))
            .collect();
        let resolve = |area, index| -> Result<Option<u16>> {
            if area == 0 {
                let &(id, show) = current
                    .get(usize::try_from(index)?)
                    .context("角色排序行不存在")?;
                ensure!(show == 0, "该行位于常用展示栏");
                Ok(Some(id))
            } else {
                let show = u8::try_from(index)?;
                ensure!(show != 0, "常用展示格号无效");
                Ok(positions
                    .iter()
                    .find_map(|(&id, &value)| (value == show).then_some(id)))
            }
        };
        let source = resolve(self.source_area, self.source_index)?.context("常用栏源格为空")?;
        let empty_ordinary = self.mode == 0
            && self.source_area == 1
            && self.destination_area == 0
            && ordinary.is_empty()
            && self.destination_index == 0
            && self.direction == 1;
        let target = if empty_ordinary {
            None
        } else {
            resolve(self.destination_area, self.destination_index)?
        };
        ensure!(target != Some(source), "源与目标相同");
        if self.mode == 1 {
            let target = target.context("交换需要两个已占位置")?;
            let (from, to) = (positions[&source], positions[&target]);
            for id in &mut ordinary {
                if *id == source {
                    *id = target;
                } else if *id == target {
                    *id = source;
                }
            }
            positions.insert(source, to);
            positions.insert(target, from);
        } else if self.destination_area == 1 {
            ensure!(target.is_none(), "常用展示格已经占用");
            ordinary.retain(|&id| id != source);
            positions.insert(source, u8::try_from(self.destination_index)?);
        } else {
            ordinary.retain(|&id| id != source);
            let at = match target {
                Some(id) => {
                    ordinary
                        .iter()
                        .position(|&entry| entry == id)
                        .context("普通列表目标不存在")?
                        + usize::from(self.direction == 1)
                }
                None => 0,
            };
            ordinary.insert(at, source);
            positions.insert(source, 0);
        }
        let mut pinned: Vec<_> = positions
            .into_iter()
            .filter(|&(_, show)| show != 0)
            .collect();
        pinned.sort_unstable_by_key(|&(_, show)| show);
        Ok(ordinary
            .into_iter()
            .map(|id| (id, 0))
            .chain(pinned)
            .collect())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn roster_drag_native_direction_and_position_validation() -> Result<()> {
        let input = [(11, 0), (27, 0), (93, 2)];
        let before = Drag {
            mode: 0,
            direction: 0,
            source_area: 0,
            source_index: 1,
            destination_area: 0,
            destination_index: 0,
        };
        assert_eq!(before.apply(&input)?, [(27, 0), (11, 0), (93, 2)]);
        let after = Drag {
            direction: 1,
            source_index: 0,
            destination_index: 1,
            ..before
        };
        assert_eq!(after.apply(&input)?, [(27, 0), (11, 0), (93, 2)]);
        assert!(
            Drag {
                source_index: 2,
                ..before
            }
            .apply(&input)
            .is_err()
        );
        assert!(
            Drag {
                destination_area: 1,
                destination_index: 2,
                ..before
            }
            .apply(&input)
            .is_err()
        );
        assert!(Drag { mode: 1, ..before }.apply(&input).is_err());
        assert!(before.apply(&[(11, 0), (11, 0)]).is_err());
        assert!(before.apply(&[(11, 2), (27, 2)]).is_err());
        Ok(())
    }
}
