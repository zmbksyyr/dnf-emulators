use super::{Catalog, Objective};
use std::collections::{BTreeMap, BTreeSet};

impl Catalog {
    /// 已装配主线的固定任务道具，按模板记录发奖任务、携物交付任务和交付数量。
    pub fn story_delivery_materials(&self) -> BTreeMap<u32, (u16, u16, u32)> {
        let mut grants = BTreeMap::new();
        let mut deliveries = BTreeMap::new();
        let mut ambiguous = BTreeSet::new();
        let mut skipped = BTreeSet::new();
        for (&id, quest) in self.definitions() {
            skipped.extend(quest.cascade_ids());
            for item in &quest.progress.items {
                if !quest.epic || grants.insert(item.template, (id, item.quantity)).is_some() {
                    ambiguous.insert(item.template);
                }
            }
            ambiguous.extend(
                quest
                    .character_rewards
                    .iter()
                    .map(|(_, _, item)| item.template),
            );
            match &quest.objective {
                Objective::Deliver(items) => {
                    for item in items {
                        if !quest.epic
                            || deliveries
                                .insert(item.template, (id, item.quantity))
                                .is_some()
                        {
                            ambiguous.insert(item.template);
                        }
                    }
                }
                Objective::Collect { items, .. } => {
                    ambiguous.extend(items.iter().map(|item| item.template))
                }
                Objective::UseItem(template) => {
                    ambiguous.insert(*template);
                }
                Objective::UseStackable(templates) => ambiguous.extend(templates),
                _ => {}
            }
        }
        deliveries
            .into_iter()
            .filter_map(|(template, (delivery, needed))| {
                let &(grant, amount) = grants.get(&template)?;
                (amount >= needed
                    && !ambiguous.contains(&template)
                    && self.linear_delivery(grant, delivery, &skipped))
                .then_some((template, (grant, delivery, needed)))
            })
            .collect()
    }

    fn linear_delivery(&self, grant: u16, mut current: u16, skipped: &BTreeSet<u16>) -> bool {
        let mut chain = BTreeSet::new();
        while current != grant {
            let Some(quest) = self.get(current) else {
                return false;
            };
            // 仅接取互斥可随放弃解除，不等同于已交付即封闭的剧情分支。
            if !chain.insert(current)
                || !quest.epic
                || skipped.contains(&current)
                || !quest.required_answers.is_empty()
                || quest.question_choices != 0
                || !quest.collisions.is_empty()
                || !quest.character_targets.is_empty()
                || !quest.excluded_characters.is_empty()
                || quest.awakening.is_some()
                || quest.minimum_stage.is_some()
            {
                return false;
            }
            let [group] = quest.prerequisites.as_slice() else {
                return false;
            };
            let [parent] = group.as_slice() else {
                return false;
            };
            if self
                .successors(*parent)
                .iter()
                .any(|&other| other != current && self.get(other).is_some_and(|q| q.epic))
            {
                return false;
            }
            current = *parent;
        }
        if chain.is_empty() || skipped.contains(&grant) {
            return false;
        }
        // 发奖任务本身不得再依赖这段交付链，即使中间隔有其他前置。
        let mut pending = vec![grant];
        let mut seen = BTreeSet::new();
        while let Some(id) = pending.pop() {
            if chain.contains(&id) {
                return false;
            }
            if seen.insert(id)
                && let Some(q) = self.get(id)
            {
                pending.extend(q.prerequisites.iter().flatten().copied());
                pending.extend(q.required_answers.iter().map(|&(parent, _)| parent));
            }
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::super::*;

    fn story() -> Catalog {
        let mut catalog = Catalog::default();
        let items = ItemCatalog::parse(br#"[{"template":91,"name":"Seal","max_stack":8,"bag_page":"quest","client_material":91}]"#).unwrap();
        let field = |name: &str| Token {
            kind: 3,
            value: 0,
            text: Some(name.into()),
        };
        let word = |name: &str| Token {
            kind: 6,
            value: 0,
            text: Some(name.into()),
        };
        let int = |value| Token {
            kind: 0,
            value,
            text: None,
        };
        for id in 1u16..=3 {
            let mut data = vec![
                field("[grade]"),
                word("[epic]"),
                field("[name]"),
                word("Story"),
                field("[level]"),
                int(1),
                int(110),
                field("[npc index]"),
                int(8),
            ];
            if id == 3 {
                data.extend([
                    field("[type]"),
                    word("[seek n meet npc]"),
                    field("[complete npc index]"),
                    int(9),
                    field("[int data]"),
                    int(91),
                    int(2),
                    int(9),
                ]);
            } else {
                data.extend([
                    field("[type]"),
                    word("[meet npc]"),
                    field("[int data]"),
                    int(9),
                ]);
            }
            if id == 1 {
                data.extend([
                    field("[reward type]"),
                    word("[item]"),
                    field("[reward int data]"),
                    int(91),
                    int(3),
                ]);
            } else {
                data.extend([field("[pre required quest]"), int(i32::from(id - 1))]);
                catalog.successors.insert(id - 1, vec![id]);
            }
            let quest = Quest::parse(id, &data, &items, &BTreeMap::new()).unwrap();
            catalog.quests.insert(id, quest);
        }
        catalog
    }

    #[test]
    fn story_delivery_materials_only_reserve_the_needed_quantity() {
        let mut catalog = story();
        catalog
            .quests
            .get_mut(&2)
            .unwrap()
            .accept_collisions
            .push(8);
        assert_eq!(
            catalog.story_delivery_materials(),
            BTreeMap::from([(91, (1, 3, 2))])
        );
        catalog.quests.get_mut(&1).unwrap().progress.items[0].quantity = 1;
        assert!(catalog.story_delivery_materials().is_empty());
        let mut catalog = story();
        catalog.quests.remove(&2);
        assert!(catalog.story_delivery_materials().is_empty());
    }

    #[test]
    fn story_delivery_materials_exclude_multiple_sources_and_consumers() {
        let item = RewardItem {
            template: 91,
            quantity: 2,
        };
        for alternative in 0..4 {
            let mut catalog = story();
            let middle = catalog.quests.get_mut(&2).unwrap();
            match alternative {
                0 => middle.progress.items.push(item.clone()),
                1 => middle
                    .character_rewards
                    .push((Some(16), None, item.clone())),
                2 => {
                    middle.objective = Objective::Collect {
                        items: vec![item.clone()],
                        sources: vec![],
                    }
                }
                _ => middle.objective = Objective::Deliver(vec![item.clone()]),
            }
            assert!(catalog.story_delivery_materials().is_empty());
        }
    }

    #[test]
    fn story_delivery_materials_exclude_unproven_branches_and_cycles() {
        for condition in 0..8 {
            let mut catalog = story();
            let middle = catalog.quests.get_mut(&2).unwrap();
            match condition {
                0 => middle.prerequisites.clear(),
                1 => middle.prerequisites.push(vec![4]),
                2 => middle.prerequisites = vec![vec![3]],
                3 => middle.collisions.push(4),
                4 => middle.required_answers.push((1, 1)),
                5 => middle.character_targets.push((16, Some(1), None)),
                6 => catalog
                    .quests
                    .get_mut(&1)
                    .unwrap()
                    .prerequisites
                    .push(vec![3]),
                _ => catalog.quests.get_mut(&1).unwrap().cascades.push((None, 2)),
            }
            assert!(catalog.story_delivery_materials().is_empty());
        }
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地原始 PVF"]
    fn v50_story_delivery_materials_follow_fixed_quest_rewards() -> Result<()> {
        let input = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&input)?;
        archive.prepare_index();
        let mut items = ItemCatalog::default();
        items.merge_from_pvf(&mut archive)?;
        let (catalog, _) = items.load_quests(&mut archive)?;
        let materials = catalog.story_delivery_materials();
        for (grant, delivery) in [(3169, 3173), (3171, 3173), (3178, 3181), (3181, 3193)] {
            let Objective::Deliver(required) = &catalog.get(delivery).unwrap().objective else {
                panic!("Q{delivery} 应为携物交付");
            };
            let rewards = &catalog.get(grant).unwrap().progress.items;
            let cost = required
                .iter()
                .find(|item| rewards.iter().any(|r| r.template == item.template))
                .unwrap();
            let expected = (grant, delivery, cost.quantity);
            assert_eq!(
                materials.get(&cost.template),
                Some(&expected),
                "模板 {}",
                cost.template
            );
        }
        Ok(())
    }
}
