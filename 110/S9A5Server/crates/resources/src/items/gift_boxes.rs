use anyhow::{Context, Result};
use std::collections::BTreeMap;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Reward {
    pub template: u32,
    pub count: u32,
}

#[derive(Clone, Debug)]
pub(crate) enum BoxRule {
    Fixed(Vec<Reward>),
    Selection(BTreeMap<(u8, u8), Vec<Reward>>),
}

#[derive(Default)]
pub struct Catalog(pub(crate) BTreeMap<u32, BoxRule>);

impl Catalog {
    pub fn rewards(&self, template: u32, choice: Option<(u8, u8, u32)>) -> Result<Vec<Reward>> {
        match (self.0.get(&template), choice) {
            (Some(BoxRule::Fixed(rewards)), None) => Ok(rewards.clone()),
            (Some(BoxRule::Selection(categories)), Some((category, sub, template))) => {
                let reward = categories
                    .get(&(category, sub))
                    .and_then(|rows| rows.iter().find(|row| row.template == template))
                    .context("礼盒选择不属于原生类别")?;
                Ok(vec![*reward])
            }
            _ => anyhow::bail!("礼盒或选择模式未登记"),
        }
    }
}

impl BoxRule {
    pub(crate) fn targets(&self) -> Vec<Reward> {
        match self {
            Self::Fixed(rows) => rows.clone(),
            Self::Selection(categories) => categories.values().flatten().copied().collect(),
        }
    }
}
