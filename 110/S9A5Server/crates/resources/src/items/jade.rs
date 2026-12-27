use crate::pvf::{Archive, Token};
use anyhow::{Result, ensure};
use std::sync::Arc;

const OPTIONS_PATH: &str = "etc/gcontents/200618_miangdevilpalace/odddata.etc";
const ABILITY_NAMES: &str = include_str!("jade-abilities.txt");

#[derive(Clone, Copy, Debug, PartialEq, Eq, serde::Serialize, serde::Deserialize)]
pub(super) enum Color {
    Real,
    Red,
    Blue,
    Green,
}

impl Color {
    fn parse(token: &Token) -> Option<Self> {
        match token.text.as_deref()? {
            "[real]" => Some(Self::Real),
            "[virtual_red]" => Some(Self::Red),
            "[virtual_blue]" => Some(Self::Blue),
            "[virtual_green]" => Some(Self::Green),
            _ => None,
        }
    }
}

#[derive(Clone, Debug, serde::Serialize, serde::Deserialize)]
#[serde(transparent)]
pub struct JadeDefinition(pub(super) Arc<JadeData>);

#[derive(Debug, serde::Serialize, serde::Deserialize)]
pub(super) struct JadeData {
    pub(super) options: usize,
    pub(super) colors: Vec<Color>,
    pub(super) pools: Arc<JadePools>,
}

impl JadeDefinition {
    pub fn bag_start(&self) -> u8 {
        if self.0.colors[0] == Color::Real {
            0
        } else {
            100
        }
    }

    pub fn accepts_slot(&self, slot: u8) -> bool {
        if slot < 200 {
            let start = self.bag_start();
            return (start..start + 100).contains(&slot);
        }
        let color = match slot {
            200 => Color::Real,
            201..=203 => Color::Red,
            204..=206 => Color::Blue,
            207..=208 => Color::Green,
            _ => return false,
        };
        self.0.colors.contains(&color)
    }

    pub fn default_options(&self) -> [u8; 16] {
        let mut bytes = [0; 16];
        let data = &self.0;
        for index in 0..data.options {
            let ability = data
                .pools
                .normal(data.colors[index % data.colors.len()])
                .next()
                .expect("validated jade pool");
            bytes[index] = ability.code;
            bytes[index + 4] = (if ability.max > 0 {
                ability.min.max(1)
            } else {
                ability.max.min(-1)
            }) as u8;
        }
        bytes
    }

    pub fn accepts_options(&self, bytes: &[u8; 16]) -> bool {
        let data = &self.0;
        bytes[data.options..4].iter().all(|&n| n == 0)
            && (0..data.options).all(|index| {
                let color = data.colors[index % data.colors.len()];
                let raw = bytes[index + 4];
                let value = if color == Color::Real {
                    i16::from(raw as i8)
                } else {
                    i16::from(raw)
                };
                value != 0
                    && data.pools.0.iter().any(|ability| {
                        ability.color == color
                            && ability.code == bytes[index]
                            && (ability.min..=ability.max).contains(&value)
                    })
            })
    }
}

#[derive(Debug, serde::Serialize, serde::Deserialize)]
struct Ability {
    color: Color,
    code: u8,
    min: i16,
    max: i16,
    special: bool,
}

#[derive(Debug, serde::Serialize, serde::Deserialize)]
pub(super) struct JadePools(Vec<Ability>);

impl JadePools {
    pub(super) fn load(archive: &mut Archive) -> Result<Option<Arc<Self>>> {
        if !archive.contains(OPTIONS_PATH)? {
            return Ok(None);
        }
        let script = archive.read_tokens(OPTIONS_PATH)?;
        let codes: Vec<_> = ABILITY_NAMES.lines().collect();
        let mut abilities = Vec::new();
        for (tag, data) in crate::pvf::tokens::sections(&script) {
            if !matches!(tag, "[real odd data]" | "[virtual odd data]") {
                continue;
            }
            let (rows, remainder) = data.as_chunks::<10>();
            ensure!(remainder.is_empty(), "PVF 玉石能力行不完整");
            for row in rows {
                let Some(color) = Color::parse(&row[1]) else {
                    continue;
                };
                let Some(code) = codes
                    .iter()
                    .position(|name| Some(*name) == row[0].text.as_deref())
                else {
                    continue;
                };
                let minimum = if color == Color::Real { -128 } else { 0 };
                let maximum = if color == Color::Real { 127 } else { 255 };
                let (min, max) = (row[2].value, row[3].value);
                ensure!(
                    row[2].kind == 0
                        && row[3].kind == 0
                        && row[8].kind == 0
                        && min >= minimum
                        && max <= maximum
                        && min <= max
                        && (min != 0 || max != 0),
                    "PVF 玉石能力值无效"
                );
                abilities.push(Ability {
                    color,
                    code: (code + 1) as u8,
                    min: min as i16,
                    max: max as i16,
                    special: row[8].value != 0,
                });
            }
        }
        Ok(Some(Arc::new(Self(abilities))))
    }

    fn normal(&self, color: Color) -> impl Iterator<Item = &Ability> {
        self.0
            .iter()
            .filter(move |ability| ability.color == color && !ability.special)
    }

    pub(super) fn definition(
        self: &Arc<Self>,
        subtype: i32,
        rarity: i32,
        mounting: &[Token],
    ) -> Option<JadeDefinition> {
        let options = match rarity {
            2 => 1,
            3 => 2,
            6 => 3,
            4 => 4,
            _ => return None,
        };
        let colors = mounting
            .iter()
            .map(Color::parse)
            .collect::<Option<Vec<_>>>()?;
        let valid = match subtype {
            0 => colors == [Color::Real],
            1 => !colors.is_empty() && colors.len() <= options && !colors.contains(&Color::Real),
            _ => false,
        };
        (valid
            && colors
                .iter()
                .all(|&color| self.normal(color).next().is_some()))
        .then(|| {
            JadeDefinition(Arc::new(JadeData {
                options,
                colors,
                pools: self.clone(),
            }))
        })
    }
}

#[test]
fn real_jade_defaults_stay_nonzero_within_range() {
    let mounting = [Token {
        kind: 6,
        value: 0,
        text: Some("[real]".into()),
    }];
    for (min, max, expected) in [(-7, 0, -1), (-7, -3, -3), (-7, 7, 1), (0, 7, 1), (3, 7, 3)] {
        let pool = Arc::new(JadePools(vec![Ability {
            color: Color::Real,
            code: 1,
            min,
            max,
            special: false,
        }]));
        let jade = pool.definition(0, 2, &mounting).unwrap();
        let mut options = jade.default_options();
        assert_eq!(options[4] as i8, expected);
        assert!(jade.accepts_options(&options));
        options[4] = 0;
        assert!(!jade.accepts_options(&options));
    }
}
