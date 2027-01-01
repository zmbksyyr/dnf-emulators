use super::*;
use wire::consumables::UseItem;

impl App {
    pub(crate) fn guided_consumable(&self, template: u32) -> bool {
        self.resources.items.get(template).is_ok_and(|item| {
            item.client_material == Some(template)
                && item.use_recipe.as_ref().is_some_and(|recipe| recipe.scene.guided())
        })
    }

    pub(crate) fn use_guide_consumable(
        &self, session: &Session, character: u16, request: UseItem, now: u64,
    ) -> Result<Vec<Packet>> {
        let combat = session.in_active_combat() || session.scene == Scene::Training;
        ensure!(session.selected == Some(character) && session.account.is_some()
            && session.role.as_ref().is_some_and(|role| role.id == character)
            && (session.scene == Scene::Town || combat), "当前角色无法使用引导道具");
        if let Some(run) = &session.solo {
            ensure!(self.db.solo_run(character, run.dungeon_id())?.as_ref() == Some(run),
                "当前引导战局已变化");
        }
        self.db.with_quest(character, |tx| {
            let mut role = tx.role()?;
            let before = tx.assets()?;
            let mut state = self.quest_state(&role, tx.quest_progress(self.quest_progress_ids())?)?;
            let targets: Vec<_> = state.active.iter().filter_map(|id| {
                self.resources.quests.native_quests.get(u16::try_from(*id).ok()?)
            })
                .filter(|quest| {
                    matches!(&quest.objective, Objective::UseStackable(items) if items.contains(&request.template))
                        && state.states.get(&quest.progress.id).is_some_and(|p| {
                            p.accepted && !p.claimed && p.completed < quest.progress.target
                        })
                        && self.native_quest_available(quest, &role, &state.completed, &state.states)
                        && (quest.minimum_fame == 0 || self.quest_fame(&role, &before) >= quest.minimum_fame)
                })
                .map(|quest| (quest.progress.id, quest.progress.target))
                .collect();
            ensure!(!targets.is_empty(), "没有匹配的未完成引导任务");
            let assets = tx.edit_assets(before.revision, |assets| {
                // 元素效果由原生客户端执行。本事务只确认实际消费与任务目标，不伪造服务器属性。
                assets.use_guided_item(&self.resources.items, &mut role, request.source, request.template, combat, now)?;
                assets.items.sort_by_key(|item| item.position);
                Ok(())
            })?;
            for (id, target) in targets {
                let progress = tx.record_progress(id, |p| {
                    ensure!(p.accepted && !p.claimed && p.completed < target, "引导任务已变化");
                    p.advance(target);
                    Ok(())
                })?;
                state.states.insert(id, progress);
            }
            let state = self.quest_state(&role, state.states)?;
            let mut packets = vec![request.ack(true), inventory::bag_slot_update(
                request.slot, request.source, &assets, &self.resources.items,
            )?];
            packets.extend(self.project_quest_snapshots(&role, &state, Some(&assets))?);
            Ok(packets)
        })
    }
}
