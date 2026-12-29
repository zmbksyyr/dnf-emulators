use crate::pvf::Token;

/// 原生疲劳声明。只有玩法指南明确标注了每房用量时，才允许补充 DGN 缺项。
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub enum FatigueRule {
    #[default]
    Unknown,
    Exempt,
    Minimum(u16),
    Start {
        minimum: Option<u16>,
        cost: u16,
    },
    FirstEntry(u16),
    PerRoom(u16),
}

impl FatigueRule {
    pub(super) fn read(fields: &[(&str, &[Token])], selected: u8) -> Self {
        let mut exempt = false;
        let mut without = false;
        let (mut minimum, mut start, mut first) = (None, None, None);
        let mut maze = None;
        let mut next = 0usize;
        for &(tag, values) in fields {
            // DGN 可在迷宫前后声明全局条件。另一迷宫内部的字段不属于当前路线。
            let slot = match tag {
                "[maze info]" => {
                    maze = Some(next);
                    next += 1;
                    continue;
                }
                "[/maze info]" => {
                    maze = None;
                    continue;
                }
                _ if maze.is_some_and(|index| index != usize::from(selected)) => continue,
                "[no fatigue]" if values.is_empty() => {
                    exempt = true;
                    continue;
                }
                "[enter without fatigue]" if matches!(values, [v] if v.kind == 0 && v.value == 1) =>
                {
                    without = true;
                    continue;
                }
                "[minimum enter fatigue]" => &mut minimum,
                "[use fatigue only start dungeon]" => &mut start,
                "[use fatigue only first enter]" => &mut first,
                // 大会按轮次处理。经验、奖励等其他疲劳字段不改变入场门槛。
                "[no fatigue]" | "[enter without fatigue]" | "[tournament round fatigue]" => {
                    return Self::Unknown;
                }
                _ => continue,
            };
            let [value] = values else {
                return Self::Unknown;
            };
            let Ok(amount) = u16::try_from(value.value) else {
                return Self::Unknown;
            };
            if value.kind != 0
                || amount == 0
                || slot.replace(amount).is_some_and(|old| old != amount)
            {
                return Self::Unknown;
            }
        }
        match (exempt, without, minimum, start, first) {
            (true, _, None, None, None) => Self::Exempt,
            (false, false, Some(value), None, None) => Self::Minimum(value),
            (false, false, minimum, Some(cost), None) => Self::Start { minimum, cost },
            (false, false, None, None, Some(cost)) => Self::FirstEntry(cost),
            _ => Self::Unknown,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::dungeons::{PvfDungeon, SoloDungeon};
    use crate::items::ItemCatalog;
    use crate::pvf::{
        Archive,
        tokens::{resource_path, sections},
    };

    fn number(value: i32) -> Token {
        Token {
            kind: 0,
            value,
            text: None,
        }
    }

    #[test]
    fn solo_fatigue_distinguishes_flags_thresholds_and_maze_scope() {
        let minimum = ("[minimum enter fatigue]", &[number(1)][..]);
        let start = ("[use fatigue only start dungeon]", &[number(6)][..]);
        let without = ("[enter without fatigue]", &[number(1)][..]);
        let exempt = ("[no fatigue]", &[][..]);
        assert_eq!(FatigueRule::read(&[minimum], 0), FatigueRule::Minimum(1));
        assert_eq!(
            FatigueRule::read(&[start], 0),
            FatigueRule::Start {
                minimum: None,
                cost: 6
            }
        );
        assert_eq!(
            FatigueRule::read(&[exempt, without], 0),
            FatigueRule::Exempt
        );
        assert_eq!(FatigueRule::read(&[without], 0), FatigueRule::Unknown);
        let bonus = ("[accel fatigue bonus exp rate]", &[number(100)][..]);
        assert_eq!(
            FatigueRule::read(&[exempt, without, bonus, exempt, without], 0),
            FatigueRule::Exempt
        );
        assert_eq!(
            FatigueRule::read(&[start, minimum, bonus, start, minimum], 0),
            FatigueRule::Start {
                minimum: Some(1),
                cost: 6
            }
        );
        let fields = [
            ("[maze info]", &[][..]),
            exempt,
            ("[/maze info]", &[]),
            ("[maze info]", &[]),
            start,
            ("[/maze info]", &[]),
            minimum,
        ];
        assert_eq!(FatigueRule::read(&fields, 0), FatigueRule::Unknown);
        assert_eq!(
            FatigueRule::read(&fields, 1),
            FatigueRule::Start {
                minimum: Some(1),
                cost: 6
            }
        );
    }

    #[test]
    fn solo_fatigue_never_infers_free_entry_from_ambiguous_costs() {
        let start = ("[use fatigue only start dungeon]", &[number(6)][..]);
        let first = ("[use fatigue only first enter]", &[number(30)][..]);
        assert_eq!(
            FatigueRule::read(&[first, first], 0),
            FatigueRule::FirstEntry(30)
        );
        let cases: &[&[(&str, &[Token])]] = &[
            &[],
            &[start, first],
            &[start, ("[use fatigue only start dungeon]", &[number(8)])],
            &[start, ("[no fatigue]", &[])],
            &[("[no fatigue]", &[number(0)])],
            &[
                ("[no fatigue]", &[]),
                ("[tournament round fatigue]", &[number(1)]),
            ],
            &[
                ("[enter without fatigue]", &[number(0)]),
                ("[no fatigue]", &[]),
            ],
            &[("[minimum enter fatigue]", &[number(1), number(2)])],
            &[("[minimum enter fatigue]", &[number(-1)])],
            &[("[minimum enter fatigue]", &[number(65536)])],
            &[("[use fatigue only start dungeon]", &[number(0)])],
            &[(
                "[use fatigue only first enter]",
                &[Token {
                    kind: 6,
                    ..number(1)
                }],
            )],
        ];
        for fields in cases {
            assert_eq!(FatigueRule::read(fields, 0), FatigueRule::Unknown);
        }
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本原始 PVF"]
    fn v50_solo_fatigue_reads_native_declarations_without_opening_special_modes()
    -> anyhow::Result<()> {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let list = archive.shared_list("list/dungeon.lst")?;
        for (id, expected) in [
            (3, FatigueRule::Unknown),
            (11, FatigueRule::Unknown),
            (100003221, FatigueRule::FirstEntry(30)),
            (
                100003295,
                FatigueRule::Start {
                    minimum: Some(1),
                    cost: 6,
                },
            ),
            (
                100004006,
                FatigueRule::Start {
                    minimum: Some(1),
                    cost: 8,
                },
            ),
            (100003315, FatigueRule::Exempt),
        ] {
            let tokens = archive.read_tokens(&resource_path("dungeon", &list[&id]))?;
            let fields = sections(&tokens).collect::<Vec<_>>();
            assert_eq!(FatigueRule::read(&fields, 0), expected, "副本 {id}");
        }
        let config = PvfDungeon {
            id: 100003221,
            town: 162,
            area: 1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let route = SoloDungeon::from_pvf(
            &mut archive,
            &config,
            &mut ItemCatalog::parse(b"[]")?,
            None,
            None,
        )?;
        assert_eq!(route.fatigue, FatigueRule::FirstEntry(30));
        assert_eq!(route.rooms[0].map, 100007920);
        Ok(())
    }
}
