//! Stream the private catalog in template order. Shared tables precede the rows.
use super::*;
use crate::pvf::Archive;
use growth::Slot;
use std::{
    collections::HashMap,
    io::{Read, Write},
    sync::Arc,
};

#[derive(Clone, Copy, Serialize, Deserialize)]
enum Choice {
    Fixed(u16),
    Group(i32),
}

type Header = (
    u32,
    BTreeMap<u32, u32>,
    growth::Curves,
    Vec<pvf::WearRequirements>,
    Option<Arc<jade::JadePools>>,
    Vec<EquipmentCreation>,
);
type Row = (
    ItemDefinition,
    Option<EquipmentSale>,
    Option<[Choice; 4]>,
    Option<(usize, Vec<jade::Color>)>,
    Option<u32>,
);

impl ItemCatalog {
    pub fn write_snapshot(&self, mut out: impl Write) -> Result<()> {
        let mut rules = Vec::new();
        let mut ids = HashMap::new();
        let mut jade_pool = None;
        for item in self.0.values() {
            if let Some(rule) = item.pvf_wear.as_deref() {
                ids.entry(rule).or_insert_with(|| {
                    rules.push(rule);
                    rules.len() - 1
                });
            }
            if let Some(jade) = &item.jade {
                let pool = jade_pool.get_or_insert(&jade.0.pools);
                ensure!(Arc::ptr_eq(pool, &jade.0.pools), "unexpected jade pool");
            }
        }
        let groups: HashMap<_, _> = self
            .2
            .pools
            .iter()
            .map(|(&id, pool)| (Arc::as_ptr(pool), id))
            .collect();
        let header = (
            u32::try_from(self.0.len())?,
            &self.1,
            &self.2,
            rules,
            jade_pool,
            &self.4,
        );
        rmp_serde::encode::write_named(&mut out, &header)?;
        for item in self.0.values() {
            let choices = if let Some(options) = &item.custom_options {
                let mut saved = [Choice::Fixed(0); 4];
                for (dst, slot) in saved.iter_mut().zip(options.0.iter()) {
                    *dst = match slot {
                        Slot::Fixed(id) => Choice::Fixed(*id),
                        Slot::Random(pool) => Choice::Group(
                            *groups
                                .get(&Arc::as_ptr(pool))
                                .context("missing growth pool")?,
                        ),
                    };
                }
                Some(saved)
            } else {
                None
            };
            let jade = item.jade.as_ref().map(|j| (j.0.options, &j.0.colors));
            let wear = item.pvf_wear.as_deref().map(|rule| ids[rule]);
            rmp_serde::encode::write_named(
                &mut out,
                &(item, &item.equipment_sale, choices, jade, wear),
            )?;
        }
        Ok(())
    }

    pub fn read_snapshot(archive: &mut Archive, input: impl Read) -> Result<Self> {
        let mut decoder = rmp_serde::Deserializer::new(input);
        let (count, stackables, curves, mut rules, pools, creations) = Header::deserialize(&mut decoder)?;
        pvf::restore_jobs(archive, &mut rules)?;
        let rules: Vec<_> = rules.into_iter().map(Arc::new).collect();
        let mut items = BTreeMap::new();
        for _ in 0..count {
            let (mut item, sale, choices, jade, wear) = Row::deserialize(&mut decoder)?;
            item.equipment_sale = sale;
            if let Some(choices) = choices {
                let mut slots = std::array::from_fn(|_| Slot::Fixed(0));
                for (dst, choice) in slots.iter_mut().zip(choices) {
                    *dst = match choice {
                        Choice::Fixed(id) => Slot::Fixed(id),
                        Choice::Group(id) => Slot::Random(
                            curves
                                .pools
                                .get(&id)
                                .context("invalid growth pool")?
                                .clone(),
                        ),
                    };
                }
                item.custom_options = Some(CustomOptions(Arc::new(slots)));
            }
            if let Some((options, colors)) = jade {
                ensure!(!colors.is_empty(), "invalid jade colors");
                item.jade = Some(JadeDefinition(Arc::new(jade::JadeData {
                    options,
                    colors,
                    pools: pools.clone().context("missing jade pool")?,
                })));
            }
            if let Some(id) = wear {
                item.pvf_wear = Some(rules.get(id as usize).context("invalid wear rule")?.clone());
            }
            ensure!(
                items
                    .last_key_value()
                    .is_none_or(|(&last, _)| last < item.template),
                "unexpected item template"
            );
            items.insert(item.template, item);
        }
        Ok(Self(items, stackables, curves, BTreeMap::new(), creations))
    }
}
