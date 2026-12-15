mod training;
use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::dungeons::Run;
use game::{Repository, Role, inventory::Assets};
use resources::{Catalog, dungeons::SoloDungeon, items::ItemCatalog};
use std::collections::BTreeMap;
use wire::{
    Packet, a, inventory, n, solo as solo_wire,
    solo::{EntryRequest, add_permission, death_identity, map_packet, monster_drops},
    solo_result,
    town::{Location, book, crystals, permission, scene},
    u16at, u32at,
};

// The client displays ten seconds. Whole-second server timestamps reserve the full window.
const DEATH_RETURN_SECONDS: u64 = 11;

#[derive(Default)]
pub struct BattleProgress {
    pub killed: Option<(u16, u32)>,
    pub experience: u32,
    pub cleared: bool,
    pub cleared_map: Option<u32>,
}

impl Session {
    pub fn solo_death_deadline(&self) -> Option<u64> {
        self.solo_death_deadline.filter(|_| {
            self.scene == Scene::Solo
                && self.solo.as_ref().is_some_and(|run| run.loaded && run.dead)
        })
    }

    pub fn exit_solo(&mut self, catalog: &Catalog) -> Result<Vec<Packet>> {
        let role = self.role.as_ref().context("缺少返城角色")?;
        let skill_book = book(role, catalog)?;
        let id = role.id;
        self.scene = Scene::Town;
        self.solo = None;
        self.solo_choices.clear();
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
        let role = self.role.as_ref().context("教程缺少当前角色")?;
        let skill_book = book(role, catalog)?;
        self.loc = Location::new(
            destination.town,
            destination.area,
            destination.x,
            destination.y,
        );
        self.scene = Scene::Town;
        self.solo = None;
        self.solo_choices.clear();
        self.solo_death_deadline = None;
        let mut packets = vec![scene(role.id, 0)];
        packets.extend(crate::projection::towns::location(self.loc, role.id));
        packets.push(skill_book);
        Ok(packets)
    }

    pub fn standard_solo_permissions(catalog: &Catalog, routes: &[(u32, u8)]) -> Packet {
        let mut allowed = permission(catalog, false);
        for &(dungeon, maximum) in routes {
            add_permission(&mut allowed, dungeon, maximum);
        }
        allowed
    }

    pub fn solo_choices(&self) -> &[u32] {
        &self.solo_choices
    }

    pub fn solo_selection_region(&self) -> Option<(u32, u32)> {
        (self.scene == Scene::SoloSelection).then_some((self.loc.town, self.loc.area))
    }

    pub fn open_solo(&mut self, catalog: &Catalog, routes: Vec<(u32, u8)>) -> Result<Vec<Packet>> {
        let character = self.selected.context("缺少选图角色")?;
        let allowed = Self::standard_solo_permissions(catalog, &routes);
        self.scene = Scene::SoloSelection;
        self.solo_death_deadline = None;
        self.solo_choices = routes.into_iter().map(|(id, _)| id).collect();
        let mut packets = vec![a(15, [1]), allowed, scene(character, 1)];
        packets.extend(crate::projection::towns::loading());
        Ok(packets)
    }

    pub fn solo_request(
        &mut self,
        op: u16,
        body: &[u8],
        definition: Option<&SoloDungeon>,
        catalog: &Catalog,
        items: &ItemCatalog,
        now: u64,
    ) -> Result<Option<(Vec<Packet>, BattleProgress)>> {
        let Some(role) = self.role.clone() else {
            return Ok(None);
        };
        if self.channel != 11 {
            return Ok(None);
        }
        let id = role.id;
        if op == 16 && self.scene == Scene::SoloSelection {
            if body.len() == 25 && u32at(body, 0)? == 5000 && body[4] == 0 {
                self.scene = Scene::Gate;
                self.solo_choices.clear();
                return Ok(None);
            }
            let definition = definition.context("副本不在本次选图列表")?;
            let request = EntryRequest::parse(body)?;
            ensure!(
                request.dungeon == definition.id
                    && self.solo_choices.contains(&definition.id)
                    && request.difficulty <= definition.maximum_difficulty()
                    && (request.quest == 0 || definition.story_quest() == Some(request.quest)),
                "入场请求与选图不匹配"
            );
            let run = match self.solo.take() {
                Some(mut run) => {
                    ensure!(run.difficulty == request.difficulty, "续局需选择原难度");
                    run.resume(definition, now)?;
                    run
                }
                None => {
                    let mut run = Run::new(Self::serial(), now, definition);
                    run.difficulty = request.difficulty;
                    run
                }
            };
            let packets = vec![
                a(16, [1]),
                solo_wire::dungeon_start(definition, run.difficulty),
                map_packet(&run, definition, items)?,
            ];
            self.solo = Some(run);
            self.scene = Scene::Solo;
            self.solo_choices.clear();
            self.solo_death_deadline = None;
            return Ok(Some((packets, BattleProgress::default())));
        }
        if op == 42 && matches!(self.scene, Scene::SoloSelection | Scene::Solo) {
            ensure!(body.is_empty(), "返回请求长度");
            let mut packets = vec![a(op, [1])];
            packets.extend(self.exit_solo(catalog)?);
            return Ok(Some((packets, BattleProgress::default())));
        }
        let Some(run) = self.solo.as_mut() else {
            return Ok(None);
        };
        let definition = definition.context("缺少当前普通副本配置")?;
        let mut progress = BattleProgress::default();
        let packets = match op {
            37 => {
                let mut packets = vec![a(37, [1])];
                if !run.loaded {
                    run.loaded = true;
                    packets.extend([book(&role, catalog)?, n(30, [0; 5])]);
                    for (key, drops) in run.defeated() {
                        packets.push(monster_drops(id, key, &drops, items)?);
                    }
                    if run.dead {
                        if definition.tutorial.is_none() && run.cleared.is_none() {
                            self.solo_death_deadline =
                                Some(now.saturating_add(DEATH_RETURN_SECONDS));
                        }
                        let [lo, hi] = id.to_le_bytes();
                        packets.push(n(32, [lo, hi, 0, 0]));
                    }
                    if run.cleared.is_some() {
                        packets.extend(crate::projection::dungeons::clear_packets(run, definition));
                    }
                }
                packets
            }
            38 if run.loaded && !run.dead => vec![],
            18 if run.loaded && !run.dead => vec![crystals(body)?],
            45 => {
                let (cell, next_layer) = solo_wire::room_destination(body)?;
                let mut packets = vec![a(op, [1])];
                if next_layer {
                    if run.switch_layer(definition, cell)? {
                        packets.push(map_packet(run, definition, items)?);
                    }
                } else {
                    run.walk(definition, cell)?;
                    packets.push(map_packet(run, definition, items)?);
                }
                packets
            }
            39 => {
                let (key, grants_drops) = death_identity(body, id)?;
                let key = u16::try_from(key)?;
                let reporter = u16at(body, 4)?;
                let cinematic = !grants_drops && reporter == u16::MAX;
                let defeat = run.kill(definition, key, now, grants_drops, cinematic)?;
                let drops = defeat.as_ref().map_or(&[][..], |defeat| &defeat.drops);
                let mut packets = vec![a(39, [1]), monster_drops(id, key, drops, items)?];
                if let Some(defeat) = defeat {
                    progress.killed = grants_drops.then_some((key, defeat.template));
                    if reporter == id {
                        progress.experience = defeat.experience;
                    }
                    progress.cleared = defeat.cleared;
                    progress.cleared_map = defeat.cleared_map;
                    if defeat.cleared {
                        packets.extend(crate::projection::dungeons::clear_packets(run, definition));
                    }
                }
                packets
            }
            40 | 41 => {
                ensure!(run.loaded && run.cleared.is_none(), "当前不在战斗");
                let [lo, hi] = id.to_le_bytes();
                if op == 40 {
                    let mut packets = vec![a(40, [1])];
                    if !run.dead {
                        run.dead = true;
                        if definition.tutorial.is_none() {
                            self.solo_death_deadline =
                                Some(now.saturating_add(DEATH_RETURN_SECONDS));
                        }
                        packets.push(n(32, [lo, hi, 0, 0]));
                    }
                    packets
                } else {
                    ensure!(run.dead, "角色尚未死亡");
                    if definition.tutorial.is_none() {
                        ensure!(
                            u16at(wire::checked(body, 2)?, 0)? == id,
                            "复活目标与当前角色不符"
                        );
                        ensure!(
                            self.solo_death_deadline
                                .is_some_and(|deadline| now < deadline),
                            "复活倒计时已结束"
                        );
                    }
                    run.dead = false;
                    self.solo_death_deadline = None;
                    vec![a(41, [1, lo, hi]), n(32, [lo, hi, 1, 0])]
                }
            }
            46 => {
                ensure!(definition.tutorial.is_none(), "职业教程清场后直接返回城镇");
                let end = run.cleared.filter(|_| run.loaded).context("尚未通关")?;
                run.settled = true;
                crate::projection::dungeons::settlement(run.started, end).into()
            }
            69 if run.loaded && run.settled => vec![a(69, [1])],
            70 | 71 => {
                ensure!(
                    definition.tutorial.is_none() && run.loaded && run.settled,
                    "当前没有可确认的结算"
                );
                if op == 70 {
                    wire::checked(body, 0)?;
                } else {
                    ensure!(
                        wire::checked(body, 2)? == [0, 0],
                        "只能确认本地角色的免费牌"
                    );
                }
                vec![solo_result::card_ack(op, true)]
            }
            72 => {
                ensure!(
                    run.loaded
                        && run.settled
                        && body.len() == 3
                        && matches!(body[0], 1 | 2)
                        && body[1] <= 3
                        && body[2] == 1,
                    "结果请求无效"
                );
                let mut packets = vec![a(op, [1, body[0], body[1]])];
                if body[0] == 1 {
                    packets.extend(self.exit_solo(catalog)?);
                }
                packets
            }
            _ => return Ok(None),
        };
        Ok(Some((packets, progress)))
    }
}

impl App {
    pub(crate) fn expire_solo_death(
        &self,
        session: &mut Session,
        now: u64,
    ) -> Result<Option<Vec<Packet>>> {
        if !session
            .solo_death_deadline()
            .is_some_and(|deadline| now >= deadline)
        {
            return Ok(None);
        }
        let character = session.selected.context("缺少死亡返城角色")?;
        let mut next = session.clone();
        let packets = next.exit_solo(&self.resources.catalog)?;
        self.db
            .checkpoint_solo(character, session.solo.as_ref(), None)?;
        *session = next;
        Ok(Some(packets))
    }

    pub(crate) fn pickup_solo(&self, s: &mut Session, b: &[u8], now: u64) -> Result<Vec<Packet>> {
        let character = s.selected.context("缺少拾取角色")?;
        let run = s.solo.as_mut().context("缺少当前副本")?;
        let drop = run.pickup(solo_wire::pickup_key(b)?)?;
        let mut next = run.clone();
        next.collected(drop.key);
        next.mark_checkpoint(now);
        let packets =
            self.db
                .collect_solo_drop(character, run, &next, drop.key, |assets, role| {
                    if drop.template == 0 {
                        let limit = self
                            .resources
                            .account_warehouse_rules
                            .as_ref()
                            .map(|rules| rules.carry_limit(role.level))
                            .transpose()?;
                        assets.credit_pickup(drop.quantity, limit)?;
                        return Ok(vec![
                            wire::a(43, [1]),
                            solo_wire::gold_picked_up(drop.key, character, drop.quantity),
                            inventory::gold_update(assets),
                        ]);
                    }
                    let before = assets.clone();
                    assets.grant(
                        self.resources.items.get(drop.template)?,
                        drop.quantity,
                        drop.fixed_growth
                            .map_or(serde_json::Value::Null, |options| {
                                Assets::growth_metadata(
                                    options,
                                    drop.growth_exp.unwrap_or_default(),
                                )
                            }),
                    )?;
                    if let Some(durability) = drop.durability {
                        let item = assets
                            .items
                            .iter_mut()
                            .find(|item| item.identity() == (character, before.next_item_id))
                            .context("掉落装备缺少背包实例")?;
                        item.durability = Some(durability);
                    }
                    assets.items.sort_by_key(|entry| entry.position);
                    let (update, slot) = inventory::pickup_inventory(
                        &before,
                        assets,
                        &self.resources.items,
                        drop.template,
                        drop.quantity,
                    )?;
                    Ok(vec![
                        wire::a(43, [1]),
                        solo_wire::picked_up(drop.key, character, slot),
                        update,
                    ])
                })?;
        *run = next;
        Ok(packets)
    }

    pub(crate) fn solo_tutorial(&self, dungeon: u32) -> Option<&SoloDungeon> {
        self.resources
            .solo_dungeons
            .get(&dungeon)?
            .iter()
            .find(|route| route.tutorial.is_some())
    }

    pub(crate) fn frozen_solo_route(&self, run: &game::dungeons::Run) -> Option<&SoloDungeon> {
        let maze = run.maze()?;
        self.resources
            .solo_dungeons
            .get(&run.dungeon_id())?
            .iter()
            .find(|route| route.maze == maze)
    }

    pub(crate) fn solo_routes_here(
        &self,
        session: &Session,
        selection: Option<u32>,
    ) -> Vec<&SoloDungeon> {
        if session.channel != 11 {
            return Vec::new();
        }
        let Some(location) = session.town_region() else {
            return Vec::new();
        };
        self.resources
            .solo_dungeons
            .values()
            .flatten()
            .filter(|route| {
                route.tutorial.is_none()
                    && (route.town, route.area) == location
                    && selection.is_none_or(|key| route.matches_selection(key))
            })
            .collect()
    }

    fn eligible_solo_routes<'a>(
        &self,
        session: &Session,
        routes: &[&'a SoloDungeon],
    ) -> Result<Vec<&'a SoloDungeon>> {
        if routes.is_empty() {
            return Ok(Vec::new());
        }
        let level = session.level().context("缺少普通副本角色等级")?;
        let (completed, active) = if routes.iter().any(|route| route.has_entry_quests()) {
            self.entry_quest_states(session.selected.context("缺少普通副本角色")?)?
        } else {
            (Vec::new(), Vec::new())
        };
        Ok(routes
            .iter()
            .copied()
            .filter(|route| route.allows_entry(level, &completed, &active))
            .collect())
    }

    pub(crate) fn select_solo_maze(
        &self,
        session: &Session,
        request: &solo_wire::EntryRequest,
        saved: Option<&game::dungeons::Run>,
    ) -> Result<&SoloDungeon> {
        let variants = self
            .resources
            .solo_dungeons
            .get(&request.dungeon)
            .context("副本不在当前目录")?;
        let region = session.solo_selection_region();
        let routes: Vec<_> = variants
            .iter()
            .filter(|route| route.tutorial.is_some() || region == Some((route.town, route.area)))
            .collect();
        let mut allowed = self
            .eligible_solo_routes(session, &routes)?
            .into_iter()
            .filter(|route| {
                request.difficulty <= route.maximum_difficulty()
                    && (request.quest == 0 || route.story_quest() == Some(request.quest))
            });
        if let Some(saved) = saved {
            ensure!(saved.difficulty == request.difficulty, "续局需选择原难度");
            let mut matching = allowed.filter(|route| saved.validate_route(route).is_ok());
            let route = matching.next().context("入场请求与已保存的迷宫不匹配")?;
            ensure!(matching.next().is_none(), "旧存档无法唯一确定迷宫");
            return Ok(route);
        }
        let mut story = allowed
            .clone()
            .filter(|route| route.story_quest().is_some());
        if let Some(route) = story.next() {
            ensure!(
                story.next().is_none(),
                "当前任务对应多个迷宫，请在客户端选择具体任务"
            );
            return Ok(route);
        }
        let route = allowed
            .next()
            .context("未达到副本入场条件或任务选图不匹配")?;
        ensure!(allowed.next().is_none(), "选图请求无法确定唯一迷宫");
        Ok(route)
    }

    pub(crate) fn solo_route_permissions(
        &self,
        session: &Session,
        routes: &[&SoloDungeon],
    ) -> Result<Vec<(u32, u8)>> {
        let mut allowed = BTreeMap::<u32, u8>::new();
        for route in self.eligible_solo_routes(session, routes)? {
            let difficulty = route.maximum_difficulty();
            allowed
                .entry(route.id)
                .and_modify(|maximum| *maximum = (*maximum).max(difficulty))
                .or_insert(difficulty);
        }
        Ok(allowed.into_iter().collect())
    }

    pub(crate) fn solo_permissions(&self, session: &Session) -> Result<Packet> {
        let routes = self.solo_routes_here(session, None);
        let allowed = self.solo_route_permissions(session, &routes)?;
        Ok(Session::standard_solo_permissions(
            &self.resources.catalog,
            &allowed,
        ))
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
        let mut resumed_solo = None;
        let gate = if op == 15 && b.len() == 4 {
            Some(wire::u32at(b, 0)?)
        } else {
            None
        };
        let tutorial_gate = gate.filter(|&requested| {
            next.channel == 11
                && next.scene == Scene::Town
                && (requested == resources::tutorial::GATE
                    || self.solo_tutorial(requested).is_some())
        });
        let selection = gate
            .filter(|_| tutorial_gate.is_none())
            .map_or_else(Vec::new, |requested| {
                self.solo_routes_here(s, Some(requested))
            });
        let response = if let Some(requested) = tutorial_gate {
            let role = self.db.get(next.selected.context("缺少职业教程角色")?)?;
            let id = role.pending_tutorial.context("职业教程已经完成或未开放")?;
            ensure!(
                requested == resources::tutorial::GATE || requested == id,
                "职业教程副本与当前角色不符"
            );
            let tutorial = self.solo_tutorial(id).context("缺少当前职业教程副本")?;
            Some((
                next.open_solo(
                    &self.resources.catalog,
                    vec![(id, tutorial.maximum_difficulty())],
                )?,
                BattleProgress::default(),
            ))
        } else if !selection.is_empty() {
            let allowed = self.solo_route_permissions(s, &selection)?;
            ensure!(!allowed.is_empty(), "未达到此入口的副本等级或任务条件");
            Some((
                next.open_solo(&self.resources.catalog, allowed)?,
                BattleProgress::default(),
            ))
        } else {
            let chosen = match (s.scene, op, s.solo_choices()) {
                (Scene::SoloSelection, 16, choices) => {
                    wire::u32at(b, 0).ok().filter(|id| choices.contains(id))
                }
                (Scene::SoloSelection, 42, [only]) if b.is_empty() => Some(*only),
                _ => None,
            };
            let mut definition = s.solo.as_ref().and_then(|run| self.frozen_solo_route(run));
            if let Some(id) = chosen {
                let character = s.selected.context("缺少副本角色")?;
                resumed_solo = self.db.solo_run(character, id)?;
                if op == 16 {
                    let request = solo_wire::EntryRequest::parse(b)?;
                    definition = Some(self.select_solo_maze(s, &request, resumed_solo.as_ref())?);
                }
                next.solo.clone_from(&resumed_solo);
            }
            let (scene_op, scene_body) = if guide_complete {
                (42, &[][..])
            } else {
                (op, b)
            };
            next.solo_request(
                scene_op,
                scene_body,
                definition,
                &self.resources.catalog,
                &self.resources.items,
                now,
            )?
        };
        let (packets, progress) = response.map_or_else(
            || (None, BattleProgress::default()),
            |(packets, progress)| (Some(packets), progress),
        );
        Ok(SoloRequest {
            packets,
            progress,
            resumed: resumed_solo,
        })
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
        if let Some((before, destination)) = tutorial_return {
            let character = s.selected.context("缺少职业教程角色")?;
            let role = self.db.finish_tutorial(character, before, |role| {
                role.remember_town(destination);
                Ok(role.clone())
            })?;
            next.refresh_role(role);
            return Ok(());
        }
        let settlement = if op == 46 {
            previous_solo
                .zip(next.solo.as_ref())
                .and_then(|(before, after)| {
                    self.frozen_solo_route(after)
                        .filter(|dungeon| after.settled && dungeon.clear_experience != 0)
                        .map(|dungeon| (before, after, dungeon.clear_experience))
                })
        } else {
            None
        };
        if let Some((before, after, experience)) = settlement {
            let character = next.selected.context("缺少结算角色")?;
            if before.settled {
                let role = self.db.get(character)?;
                packets.extend(crate::projection::experience::experience(
                    &role,
                    &self.resources.catalog,
                    false,
                )?);
                next.refresh_role(role);
            } else {
                let (role, updates) = self.db.settle_solo(character, before, after, |role| {
                    let old_level = role.level;
                    role.gain_experience(&self.resources.catalog, u64::from(experience))?;
                    crate::projection::experience::experience(
                        role,
                        &self.resources.catalog,
                        old_level != role.level,
                    )
                })?;
                next.refresh_role(role);
                packets.extend(updates);
                return Ok(());
            }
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
                self.solo_quest_advances(run.dungeon_id(), &battle_progress)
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
            let experience = battle_progress.experience;
            if advances.is_empty() && collections.is_empty() && experience == 0 {
                self.db
                    .checkpoint_solo(character, previous_solo, next.solo.as_ref())?;
            } else {
                let run = next.solo.as_ref().context("缺少击杀后的副本存档")?;
                let (growth, update) = self.db.checkpoint_solo_with_progress(
                    character,
                    previous_solo.context("缺少击杀前的副本存档")?,
                    run,
                    &advances,
                    &self.resources.quests.client_quests,
                    !collections.is_empty(),
                    (experience != 0).then_some(|role: &mut Role| {
                        let old_level = role.level;
                        let old_experience = role.cumulative_experience(&self.resources.catalog)?;
                        role.gain_experience(&self.resources.catalog, u64::from(experience))?;
                        if role.cumulative_experience(&self.resources.catalog)? == old_experience {
                            return Ok(Vec::new());
                        }
                        crate::projection::experience::experience(
                            role,
                            &self.resources.catalog,
                            old_level != role.level,
                        )
                    }),
                    |id| self.is_collection_quest(id),
                    |states, assets| {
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

pub(crate) struct SoloRequest {
    pub packets: Option<Vec<Packet>>,
    progress: BattleProgress,
    resumed: Option<Run>,
}
