pub mod asrahan;
mod borderline;
mod classic_advanced;
mod combat;
mod entrance;
mod experience;
mod gaebolg;
mod library;
mod lost_land;
mod mist;
#[cfg(test)]
mod quest_chain;
mod settlement;
mod solidaris;
mod storm;
mod training;
mod warpath;
mod white_sea;

use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{Repository, dungeons::{Run, experience::Reward}};
use resources::Catalog;
use wire::{
    Packet, a, inventory,
    solo::EntryRequest,
    town::{Location, book, scene},
};

#[derive(Default)]
pub struct BattleProgress {
    pub boss: bool,
    pub killed: Option<(u16, u32)>,
    pub collection_retirements: Vec<(u16, u32)>,
    pub retired_actor: Option<u32>,
    tutorial_exit: Option<(resources::TownSpawn, u16)>,
    pub experience: u32,
    capture_clear_potion: bool,
    pub cleared: bool,
    pub cleared_map: Option<u32>,
}

#[derive(Default)]
pub(crate) struct SoloRequest {
    pub packets: Option<Vec<Packet>>,
    progress: BattleProgress,
    resumed: Option<Run>,
    clear_experience: u32,
    story_return: Option<resources::TownSpawn>,
}

impl Session {
    pub fn exit_solo(&mut self, catalog: &Catalog) -> Result<Vec<Packet>> {
        let role = self.role.as_ref().context("缺少返城角色")?;
        let skill_book = book(role, catalog)?;
        let id = role.id;
        self.scene = Scene::Town;
        self.solo = None;
        self.solo_choices.clear();
        self.solo_retry = None;
        self.solo_rebuild_original = false;
        self.solo_hunt_room_seen = false;
        self.solo_room_loaded_at = None;
        self.solo_death_deadline = None;
        let mut packets = vec![scene(id, 0)];
        packets.extend(crate::projection::towns::location(self.loc, id));
        packets.push(skill_book);
        Ok(packets)
    }

    pub fn finish_tutorial(
        &mut self,
        destination: resources::TownSpawn,
        catalog: &Catalog,
    ) -> Result<Vec<Packet>> {
        self.loc = Location::new(
            destination.town,
            destination.area,
            destination.x,
            destination.y,
        );
        self.exit_solo(catalog)
    }
}

impl App {
    /// 只处理已核实的建队失败场景，既不创建队伍，也不改写普通选图权限。
    pub(crate) fn advanced_party_mismatch(
        &self,
        s: &Session,
        body: &[u8],
    ) -> Result<Option<Vec<Packet>>> {
        let Some((map, kind)) = wire::parsers::legions::advanced_party_request(body) else {
            return Ok(None);
        };
        let Some(who) = s.selected.filter(|id| s.role.as_ref().is_some_and(|r| r.id == *id)) else {
            return Ok(None);
        };
        if s.solo.is_some() || s.solo_retry.is_some() || s.pending_island.is_some()
            || s.island.stage != game::legions::Stage::Recruiting || s.island.recruitment.is_some()
        {
            return Ok(None);
        }
        let (notice, reason) = match (s.channel, s.town_region(), map, kind) {
            (11 | 19, Some((168, 5)), 100003312, 18)
            | (11, Some((168, 5)), 100003318, 19) => {
                let role = self.db.get(who)?;
                if role.level < 110 || role.pending_tutorial.is_some() {
                    return Ok(None);
                }
                let quests = self.character_quests(&role)?;
                if !quests.completed.contains(&21194) || !quests.completed.contains(&21237) {
                    return Ok(None);
                }
                ("组队模式不匹配", "white_sea_party_mode")
            }
            (95, Some((199, 1)), 0, 20) => {
                let Some(entry) = &self.resources.borderline_admission else {
                    return Ok(None);
                };
                if entry.channel != u32::from(s.channel)
                    || !s.in_town_region(entry.recruiting.town, entry.recruiting.area)
                {
                    return Ok(None);
                }
                let role = self.db.get(who)?;
                if role.level < entry.guide_level || role.pending_tutorial.is_some() {
                    return Ok(None);
                }
                let quests = self.character_quests(&role)?;
                if !quests.completed.contains(&entry.guide_quest)
                    || !quests.completed.contains(&entry.join_quest)
                    || self.db.solo_run(who, entry.dungeon)?.is_some()
                {
                    return Ok(None);
                }
                ("当前队伍类型不符合异面边界的要求!", "borderline_party_mode")
            }
            _ => return Ok(None),
        };
        crate::diagnostics::route("advanced_party");
        crate::diagnostics::reject("validate", reason);
        Ok(Some(wire::solo::party_refused(notice)?))
    }

    /// 已见异面增益选择拒绝。尚无成功状态或费用合同。
    pub(crate) fn borderline_buff_request(&self, session: &Session, body: &[u8]) -> Result<Option<Vec<Packet>>> {
        let Some(admission) = &self.resources.borderline_admission else {
            return Ok(None);
        };
        if session.channel != 95 || admission.channel != 95
            || session.town_region() != Some((199, 0))
            || (admission.recruiting.town, admission.recruiting.area) != (199, 1)
            || (admission.waiting.town, admission.waiting.area) != (199, 2)
            || session.solo.is_some() || session.solo_retry.is_some()
            || session.pending_island.is_some() || session.island.stage != game::legions::Stage::Recruiting
            || session.island.recruitment.is_some()
        {
            return Ok(None);
        }
        let Some(character) = session.selected.filter(|id| session.role.as_ref().is_some_and(|r| r.id == *id)) else {
            return Ok(None);
        };
        // 命令和场景确认后，只接受已观察到的长度。正文各字段暂不解释。
        if body.len() != 21 {
            return Ok(None);
        }
        let role = self.db.get(character)?;
        if role.level < admission.guide_level || role.pending_tutorial.is_some() {
            return Ok(None);
        }
        let quests = self.character_quests(&role)?;
        if !quests.completed.contains(&admission.guide_quest)
            || quests.completed.contains(&admission.join_quest)
            || self.db.solo_run(character, admission.dungeon)?.is_some()
        {
            return Ok(None);
        }
        crate::diagnostics::route("borderline_buff");
        // 任务状态是这次已见拒绝的前置条件，尚不能确定它就是拒绝的唯一原因。
        crate::diagnostics::reject("validate", "borderline_buff_precondition");
        Ok(Some(vec![a(wire::CmdPacketType::SELECT_HIGHER_DUNGEON_BUFF as u16, [0, 19, 0])]))
    }

    pub(crate) fn prepare_solo(
        &self,
        s: &Session,
        next: &mut Session,
        op: u16,
        b: &[u8],
        now: u64,
        guide_complete: bool,
    ) -> Result<SoloRequest> {
        let mut request = SoloRequest::default();
        if next.channel != 11 || next.role.is_none() {
            return Ok(request);
        }
        let (op, body) = if guide_complete {
            (42, &[][..])
        } else {
            (op, b)
        };
        // 只在离场时切到剧情落点。预览、再次挑战和重选沿用原入口。
        if !guide_complete
            && matches!((op, body), (42, []) | (72, [1, 2, 1]))
            && let Some(destination) = self.story_return(s)?
        {
            next.loc = Location::new(destination.town, destination.area, destination.x, destination.y);
            next.seria_return_origin = None;
            request.story_return = Some(destination);
        }
        request.packets = match op {
            15 if next.scene == Scene::Town && body.len() == 4 => {
                self.open_solo_gate(next, wire::u32at(body, 0)?)?
            }
            863 if matches!(next.scene, Scene::Town | Scene::SoloSelection) => {
                wire::checked(body, 4)?;
                // 连续副本信息查询可以指向其他世界地图，本次普通流程没有返回数据。
                crate::diagnostics::route("sequential_dungeon_query");
                Some(vec![])
            }
            16 if next.scene == Scene::SoloSelection => {
                if EntryRequest::is_training(body) {
                    ensure!(s.solo_retry.is_none(), "再次挑战不能切换到修炼场");
                    next.scene = Scene::Gate;
                    next.solo_choices.clear();
                    return Ok(request);
                }
                let entry = crate::diagnostics::parsed(EntryRequest::parse(body))?;
                ensure!(
                    s.solo_choices().contains(&entry.dungeon),
                    "副本不在本次选图列表"
                );
                request.resumed = self
                    .db
                    .solo_run(s.selected.context("缺少副本角色")?, entry.dungeon)?;
                Some(self.enter_solo(next, entry, request.resumed.as_ref(), now)?)
            }
            42 | 132
                if next.scene == Scene::SoloSelection || (op == 42 && next.scene == Scene::Solo) =>
            {
                ensure!(body.is_empty(), "返回请求长度");
                // C132 仅取消选图，不能把未进入的旧战局作为退图对象。
                if op == 42
                    && s.scene == Scene::SoloSelection
                    && s.solo_retry.is_none()
                    && let [only] = s.solo_choices()
                {
                    request.resumed = self
                        .db
                        .solo_run(s.selected.context("缺少副本角色")?, *only)?;
                }
                let mut packets = vec![a(op, [1])];
                packets.extend(next.exit_solo(&self.resources.catalog)?);
                Some(packets)
            }
            _ => {
                let Some(run) = s.solo.as_ref() else {
                    return Ok(request);
                };
                let route = self
                    .frozen_solo_route(run)
                    .context("缺少当前普通副本配置")?;
                if matches!(op, 46 | 69..=72 | 1426) {
                    let packets = self.solo_result(next, op, body, route)?;
                    if op == 46 {
                        request.clear_experience = route.clear_reward(run.difficulty);
                    }
                    packets
                } else {
                    self.solo_combat(next, op, body, route, now, &mut request.progress)?
                }
            }
        };
        Ok(request)
    }

    pub(crate) fn commit_solo(
        &self,
        s: &Session,
        next: &mut Session,
        solo: SoloRequest,
        tutorial_return: Option<(&Run, resources::TownSpawn)>,
        op: u16,
        now: u64,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        let previous_solo = s.solo.as_ref().or(solo.resumed.as_ref());
        let battle_progress = solo.progress;
        if let Some((destination, key)) = battle_progress.tutorial_exit {
            let character = next.selected.context("缺少教程角色")?;
            let before = s.solo.as_ref().context("缺少撤场前的战局")?;
            let cleared = next.solo.take().context("缺少已清场教程")?;
            let entry = self.town_entry(character)?;
            let catalog = &self.resources.catalog;
            // CAS 使用撤场前的检查点。清场验证、成长、落点和删除战局共用一次提交。
            self.db.finish_solo(character, before, |role| {
                cleared.finish_tutorial(role)?;
                role.remember_town(destination);
                let target = *catalog.experience.get(1).context("缺少教程二级经验门槛")?;
                let current = role.cumulative_experience(catalog)?;
                if current < target {
                    role.gain_experience(catalog, target - current)?;
                }
                next.refresh_role(role.clone());
                let mut town = next.finish_tutorial(destination, catalog)?;
                let fame = role.fame(catalog, &self.resources.items, entry.assets.fame_equipment());
                let mut updates = self.equipment_actors(next, &entry.assets, fame)?;
                updates.push(wire::character::experience(role, catalog)?);
                // 放在返城位置之后、技能书之前。
                town.splice(town.len() - 1..town.len() - 1, updates);
                town.push(self.solo_permissions_with_state(
                    next, &entry.quests.completed, &entry.quests.active, fame, Some(role.level),
                )?);
                packets.extend(town);
                Ok(())
            })?;
            next.tutorial_boss = Some(key);
            return Ok(());
        }
        if let Some((before, destination)) = tutorial_return {
            let character = s.selected.context("缺少职业教程角色")?;
            let role = self.db.finish_tutorial(character, before, |role| {
                role.remember_town(destination);
                Ok(role.clone())
            })?;
            next.refresh_role(role);
            return Ok(());
        }
        if let Some(destination) = solo.story_return {
            let character = s.selected.context("缺少剧情返城角色")?;
            let before = s.solo.as_ref().context("缺少剧情返城战局")?;
            let role = self.db.finish_solo(character, before, |role| {
                if role.created {
                    role.remember_town(destination);
                }
                Ok(role.clone())
            })?;
            next.refresh_role(role);
            return Ok(());
        }
        if solo.clear_experience != 0 {
            return self.award_solo_clear(
                next,
                previous_solo.context("缺少结算前的副本存档")?,
                solo.clear_experience,
                packets,
            );
        }
        if let Some(character) = next.selected
            && previous_solo != next.solo.as_ref()
        {
            if let Some(run) = next.solo.as_mut() {
                run.mark_checkpoint(now);
            }
            if op == 41 && s.solo_death_deadline().is_some() {
                self.db.revive_solo_with_coin(
                    character,
                    previous_solo.context("缺少复活前的副本存档")?,
                    next.solo.as_ref().context("缺少复活后的副本存档")?,
                    |coins| {
                        packets.push(inventory::revival_coin_update(coins));
                        Ok(())
                    },
                )?;
                return Ok(());
            }
            let advances = next.solo.as_ref().map_or_else(Vec::new, |run| {
                self.solo_quest_advances(run, &battle_progress)
            });
            let collections = next
                .solo
                .as_ref()
                .zip(battle_progress.killed)
                .and_then(|(run, (_, monster))| {
                    self.resources
                        .quests
                        .collection_kills
                        .get(&(run.dungeon_id(), monster))
                })
                .map_or(&[][..], Vec::as_slice);
            let linked_collections = next.solo.as_ref().map_or_else(Vec::new, |run| {
                battle_progress.collection_retirements.iter().filter_map(|&(key, monster)| {
                    self.linked_collection_quest(run, monster).map(|quest| (key, monster, quest))
                }).collect::<Vec<_>>()
            });
            let has_collections = !collections.is_empty() || !linked_collections.is_empty();
            let kill = (battle_progress.experience != 0).then_some(Reward::Kill {
                base: battle_progress.experience,
                boss: battle_progress.boss,
                clears_dungeon: battle_progress.cleared,
            });
            let award = (kill.is_some() || battle_progress.capture_clear_potion).then(|| {
                self.battle_award(
                    character,
                    now,
                    battle_progress.capture_clear_potion,
                    &mut next.epic_fame_floor,
                    None,
                    kill,
                )
            });
            if advances.is_empty() && !has_collections && award.is_none() {
                self.db
                    .checkpoint_solo(character, previous_solo, next.solo.as_ref())?;
            } else {
                let run = next.solo.as_mut().context("缺少击杀后的副本存档")?;
                let (growth, update) = self.db.checkpoint_solo_with_progress(
                    character,
                    previous_solo.context("缺少击杀前的副本存档")?,
                    run,
                    &advances,
                    &self.resources.quests.client_quests,
                    has_collections,
                    award.as_ref().is_some_and(|(inspect, _)| *inspect),
                    award.map(|(_, apply)| apply),
                    |id| self.is_collection_quest(id),
                    |run, states, assets| {
                        if let Some((key, monster)) = battle_progress.killed {
                            self.grant_collection_items(
                                run,
                                key,
                                monster,
                                collections,
                                states,
                                assets,
                            )?;
                        }
                        for &(key, monster, quest) in &linked_collections {
                            self.grant_collection_items(run, key, monster, &[quest], states, assets)?;
                        }
                        Ok(())
                    },
                    |states, pair| {
                        let mut updates = Vec::new();
                        if let Some((before, after)) = pair
                            && let Some(update) =
                                inventory::acquired_bag_items(before, after, &self.resources.items)?
                        {
                            updates.push(update);
                        }
                        updates.push(wire::quests::active_progress(
                            &self.active_quest_rows(states, pair.map(|(_, after)| after))?,
                        )?);
                        Ok(updates)
                    },
                )?;
                if let Some((role, updates)) = growth {
                    next.refresh_role(role);
                    packets.extend(updates);
                }
                packets.extend(update.into_iter().flatten());
            }
        }
        Ok(())
    }
}

impl App {
    pub(super) fn entrance_snapshot(
        &self,
        s: &Session,
    ) -> Result<Option<super::characters::TownEntry>> {
        let Some(character) = s.selected.filter(|&id| {
            s.account.is_some() && s.role.as_ref().is_some_and(|role| role.id == id)
        }) else {
            return Ok(None);
        };
        if s.solo.is_some() || s.tutorial_skip.is_some() {
            return Ok(None);
        }
        let current = self.town_entry(character)?;
        Ok(current.role.pending_tutorial.is_none().then_some(current))
    }
}
