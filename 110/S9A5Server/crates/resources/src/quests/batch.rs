use super::{Catalog, Quest};

impl Catalog {
    /// 只计算已接主线到本级首项之间的连续历史。本级首项留给任务书接取。
    pub fn previous_epic_segment(
        &self, level: u8, job: u8, grow: u8, stage: u8,
        completed: &[u32], active: &[u32], answer: impl Fn(u16) -> Option<u8>,
    ) -> Option<(Vec<(u16, Option<u8>)>, u16)> {
        let previous = level.checked_sub(1)?;
        let mut starts = active.iter().filter_map(|&id| u16::try_from(id).ok())
            .filter(|&id| self.get(id).is_some_and(|q| q.epic));
        let mut id = starts.next()?;
        if starts.next().is_some() || self.get(id)?.level.0 != previous {
            return None;
        }
        let others: Vec<_> = active.iter().copied().filter(|&q| q != u32::from(id)).collect();
        let mut done = completed.to_vec();
        let mut plan = Vec::new();
        let mut pending_stage = false;
        let mut passed_stage = false;
        let mut question = None;
        let mut meetings = Vec::new();
        let choice = |pending, parent| if pending == Some(parent) { Some(0) } else { answer(parent) };
        loop {
            let quest = self.get(id)?;
            if done.contains(&u32::from(id)) || others.contains(&u32::from(id))
                || u32::from(level) > quest.level.1 || quest.conflicts_with_active(&others)
                || !quest.prerequisites_with_answers(&done, |q| choice(question, q))
            {
                return None;
            }
            if quest.level.0 == level {
                // 反向索引只是候选。替换最后一次会面，确认每条路线都能按实际前置汇合。
                if let Some(parent) = question {
                    done.pop()?;
                    for (index, &child) in meetings.iter().enumerate() {
                        let selected = |q| if q == parent { Some(index as u8) } else { answer(q) };
                        if !self.get(child)?.prerequisites_with_answers(&done, selected) {
                            return None;
                        }
                        done.push(u32::from(child));
                        if !quest.completed_prerequisite_groups(&done).any(|group| group.contains(&child))
                            || !quest.prerequisites_with_answers(&done, selected)
                        {
                            return None;
                        }
                        done.pop();
                    }
                }
                return (!pending_stage && quest.matches_character(job, grow, stage))
                    .then_some((plan, id));
            }
            if quest.level.0 != previous || quest.cascade_ids().next().is_some() {
                return None;
            }
            // 仅处理段内未接的问答，各选项都须经一次同级会面汇入本级首项。
            if quest.question_choices != 0 {
                if plan.is_empty() || question.is_some() || answer(id).is_some() {
                    return None;
                }
                question = Some(id);
                meetings = self.batch_meetings(id, quest, &done, &others)?;
            } else if question.is_some() && meetings.first() != Some(&id) {
                return None;
            }
            // 只补已取得的同一觉醒阶段的历史。旧阶段限定必须在本段遇到对应终项。
            if let Some(target) = quest.awakening {
                if passed_stage || target != stage || !quest.matches_character(job, grow, stage.checked_sub(1)?) {
                    return None;
                }
                passed_stage = true;
                pending_stage = false;
            } else if !quest.matches_character(job, grow, stage) {
                if passed_stage || !quest.previous_stage_matches(job, grow, stage) {
                    return None;
                }
                pending_stage = true;
            }
            plan.push((id, (question == Some(id)).then_some(0)));
            done.push(u32::from(id));
            if question == Some(id) {
                id = *meetings.first()?;
                continue;
            }
            let mut successor = None;
            for &next in self.successors(id) {
                let script = self.scripts.get(&next)?;
                // 问答会面也是更晚章节的前置，不能把后续章节当作本级的直接汇合点。
                if script.grade != "[epic]" || question.is_some() && script.level?.0 > i32::from(level) {
                    continue;
                }
                let candidate = self.get(next)?;
                if !candidate.completed_prerequisite_groups(&done).any(|group| group.contains(&id))
                    || !candidate.prerequisites_with_answers(&done, |q| choice(question, q))
                    || candidate.conflicts_with_active(&others)
                {
                    continue;
                }
                if successor.replace(next).is_some() {
                    return None;
                }
            }
            id = successor?;
        }
    }

    fn batch_meetings(&self, id: u16, quest: &Quest, done: &[u32], active: &[u32]) -> Option<Vec<u16>> {
        let mut meetings = vec![None; usize::from(quest.question_choices)];
        for &next in self.successors(id) {
            let script = self.scripts.get(&next)?;
            if script.grade != "[epic]" || script.level?.0 != i32::from(quest.level.0) {
                continue;
            }
            let child = self.get(next)?;
            let &[(parent, index)] = child.required_answers.as_slice() else { return None };
            if parent != id || !child.is_plain_epic_meeting()
                || done.contains(&u32::from(next)) || active.contains(&u32::from(next))
                || meetings.get_mut(usize::from(index))?.replace(next).is_some()
            {
                return None;
            }
        }
        meetings.into_iter().collect()
    }
}

impl Quest {
    fn previous_stage_matches(&self, job: u8, grow: u8, stage: u8) -> bool {
        self.minimum_stage.is_some_and(|prior| {
            prior.checked_add(1) == Some(stage) && self.matches_character(job, grow, prior)
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{items::ItemCatalog, pvf::Token, quests::QuestScript};
    use std::collections::BTreeMap;

    fn chapter() -> Catalog {
        let field = |s: &str| Token { kind: 3, value: 0, text: Some(s.into()) };
        let word = |s: &str| Token { kind: 6, value: 0, text: Some(s.into()) };
        let int = |value| Token { kind: 0, value, text: None };
        let mut catalog = Catalog::default();
        for (id, parent, level) in [
            (51, 50, 7), (52, 51, 7), (53, 52, 7), (54, 53, 8), (55, 54, 8),
            (56, 48, 7), (57, 48, 7),
        ] {
            let data = [
                field("[grade]"), word("[epic]"), field("[level]"), int(level), int(110),
                field("[type]"), word("[meet npc]"), field("[npc index]"), int(11),
                field("[int data]"), int(12), field("[name]"), word("meeting"),
            ];
            let mut q = Quest::parse(id, &data, &ItemCatalog::default(), &BTreeMap::new()).unwrap();
            q.prerequisites = vec![vec![parent]];
            catalog.quests.insert(id, q);
            catalog.scripts.insert(id, QuestScript::read("", &data));
            catalog.successors.entry(parent).or_default().push(id);
        }
        catalog
    }

    #[test]
    fn epic_segment_starts_at_active_and_stops_before_current_level() {
        let mut catalog = chapter();
        let plan = |c: &Catalog, level, done: &[u32], active: &[u32]| {
            c.previous_epic_segment(level, 1, 2, 2, done, active, |_| None)
        };
        assert_eq!(plan(&catalog, 8, &[50, 51], &[52, 89]), Some((vec![(52, None), (53, None)], 54)));
        assert_eq!(plan(&catalog, 8, &[50, 51, 52, 53], &[89]), None);
        assert_eq!(plan(&catalog, 7, &[50], &[51]), None);
        assert_eq!(plan(&catalog, 9, &[50], &[51]), None);
        assert_eq!(plan(&catalog, 8, &[50], &[51, 52]), None);
        assert_eq!(plan(&catalog, 8, &[50], &[51, 55]), None);
        assert_eq!(plan(&catalog, 8, &[], &[51]), None);
        catalog.quests.get_mut(&53).unwrap().accept_collisions.push(89);
        assert_eq!(plan(&catalog, 8, &[50], &[51, 89]), None);
        catalog.quests.get_mut(&53).unwrap().prerequisites.push(vec![51]);
        catalog.successors.get_mut(&51).unwrap().push(53);
        assert_eq!(plan(&catalog, 8, &[50], &[51]), None);
        catalog.successors.get_mut(&51).unwrap().pop();
        catalog.quests.get_mut(&52).unwrap().question_choices = 2;
        assert_eq!(plan(&catalog, 8, &[50], &[51]), None);
    }

    #[test]
    fn epic_batch_keeps_only_the_first_meeting_of_a_complete_converging_question() {
        let mut catalog = chapter();
        catalog.quests.get_mut(&52).unwrap().question_choices = 3;
        catalog.successors.insert(52, vec![56, 53, 57]);
        // 三个后继中有一个依赖普通前置，另两个只依赖已交答案。
        for (index, child) in [53, 56, 57].into_iter().enumerate() {
            let q = catalog.quests.get_mut(&child).unwrap();
            q.required_answers = vec![(52, index as u8)];
            q.prerequisites.clear();
            catalog.successors.insert(child, vec![54]);
        }
        catalog.quests.get_mut(&56).unwrap().prerequisites = vec![vec![52]];
        catalog.quests.get_mut(&54).unwrap().prerequisites = vec![vec![53], vec![56], vec![57]];
        let plan = |c: &Catalog| c.previous_epic_segment(8, 1, 2, 2, &[50], &[51], |_| None);
        assert_eq!(plan(&catalog), Some((vec![(51, None), (52, Some(0)), (53, None)], 54)));
        catalog.quests.get_mut(&53).unwrap().prerequisites = vec![vec![52, 88]];
        assert_eq!(plan(&catalog), None);
        catalog.quests.get_mut(&53).unwrap().prerequisites = vec![vec![52]];
        assert!(plan(&catalog).is_some());
        assert_eq!(catalog.previous_epic_segment(8, 1, 2, 2, &[50, 51], &[52], |_| None), None);
        assert_eq!(catalog.previous_epic_segment(8, 1, 2, 2, &[50], &[51], |_| Some(1)), None);
        catalog.quests.get_mut(&54).unwrap().prerequisites[1].push(88);
        assert_eq!(plan(&catalog), None);
        catalog.quests.get_mut(&54).unwrap().prerequisites[1].pop();
        assert!(plan(&catalog).is_some());
        catalog.quests.get_mut(&57).unwrap().required_answers = vec![(52, 0)];
        assert_eq!(plan(&catalog), None);
        catalog.successors.get_mut(&52).unwrap().pop();
        assert_eq!(plan(&catalog), None);
    }

    #[test]
    fn epic_segment_never_awards_a_missing_stage_or_switches_branch() {
        let mut catalog = chapter();
        let q = catalog.quests.get_mut(&51).unwrap();
        q.minimum_stage = Some(1);
        q.character_targets = vec![(1, Some(2), Some(1))];
        let plan = |c: &Catalog, grow, stage| {
            c.previous_epic_segment(8, 1, grow, stage, &[50], &[51], |_| None)
        };
        assert_eq!(plan(&catalog, 2, 2), None);
        catalog.quests.get_mut(&52).unwrap().awakening = Some(2);
        assert_eq!(plan(&catalog, 2, 2), Some((vec![(51, None), (52, None), (53, None)], 54)));
        assert_eq!(plan(&catalog, 1, 2), None);
        assert_eq!(plan(&catalog, 2, 1), None);
        assert_eq!(plan(&catalog, 2, 3), None);
        catalog.quests.get_mut(&51).unwrap().cascades.push((Some((2, 1)), 67));
        assert_eq!(plan(&catalog, 2, 2), None);
    }
}
