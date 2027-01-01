use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{Repository, dungeons::Run, inventory::AssetRepository, quests::ProgressRepository};
use resources::{
    Catalog,
    dungeons::{SoloDungeon, arbitrator},
};
use std::collections::BTreeMap;
use wire::{
    Packet, a,
    solo::{self, EntryRequest, add_permission},
    town::{permission, scene},
};

// 每张图的最高展示难度与当前是否有可选档位。仅展示项不能参与入场或退图恢复。
type PermissionRows = BTreeMap<u32, (u8, bool)>;

impl Session {
    fn standard_solo_permissions(
        catalog: &Catalog,
        mut routes: PermissionRows,
        menu: Option<(u32, u8)>,
    ) -> Packet {
        let mut allowed = permission(catalog, false);
        // 专用预览不能挤占已可正常入场的普通及剧情选图。
        if let Some((id, tier)) = menu.filter(|_| routes.len() < solo::MAX_PERMISSION_ROUTES) {
            routes.entry(id).or_insert((tier, false));
        }
        for (dungeon, (maximum, _)) in routes {
            add_permission(&mut allowed, dungeon, maximum);
        }
        allowed
    }

    pub(crate) fn at_solo_result(&self) -> bool {
        self.scene == Scene::Solo && self.solo.as_ref().is_some_and(|run| run.can_confirm_result())
    }

    pub fn solo_choices(&self) -> &[u32] {
        &self.solo_choices
    }

    fn solo_selection_region(&self) -> Option<(u32, u32)> {
        (self.scene == Scene::SoloSelection).then_some((self.loc.town, self.loc.area))
    }

    fn open_solo(
        &mut self,
        catalog: &Catalog,
        routes: PermissionRows,
        menu: Option<(u32, u8)>,
    ) -> Result<Vec<Packet>> {
        let character = self.selected.context("缺少选图角色")?;
        self.scene = Scene::SoloSelection;
        self.solo_death_deadline = None;
        // 只有已接通实际入场的副本才能通过 C16 的本次选图校验。
        self.solo_choices = routes.iter()
            .filter_map(|(&id, &(_, eligible))| eligible.then_some(id))
            .collect();
        let allowed = Self::standard_solo_permissions(catalog, routes, menu);
        let mut packets = vec![a(15, [1]), allowed, scene(character, 1)];
        packets.extend(crate::projection::towns::loading());
        Ok(packets)
    }
}

impl App {
    pub(crate) fn arbitrator_menu_here(
        &self,
        session: &Session,
        selection: Option<u32>,
    ) -> Option<&arbitrator::Menu> {
        let menu = self.resources.arbitrator_menu.as_ref()?;
        (session.channel == 11 && session.town_region().is_some_and(|region| menu.supports_region(region))
            && session.selected.is_some_and(|id| session.role.as_ref().is_some_and(|role| role.id == id))
            && selection.is_none_or(|key| key == 0)).then_some(menu)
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
            .find(|route| route.maze == maze && route.allows_difficulty(run.difficulty))
    }

    pub(crate) fn solo_routes_here(
        &self,
        session: &Session,
        selection: Option<u32>,
    ) -> Vec<&SoloDungeon> {
        if session.channel != 11 {
            return Vec::new();
        }
        let location = if let Some(region) = session.town_region() {
            region
        } else if selection.is_none() && session.at_solo_result() {
            // 结算页只刷新原入口的准入，不在副本内打开选图。
            (session.loc.town, session.loc.area)
        } else {
            return Vec::new();
        };
        self.resources
            .routes_in(location)
            .filter(|route| {
                route.tutorial.is_none()
                    && (route.town, route.area) == location
                    && selection.is_none_or(|key| route.matches_selection(key))
            })
            .collect()
    }

    fn route_admission(
        &self,
        session: &Session,
        routes: &[&SoloDungeon],
        selected_quest: u32,
    ) -> Result<(Vec<u32>, Vec<u32>, u32, Option<u8>)> {
        // 选图和实际入场分别读取。专用菜单采用同一存档快照的等级、任务和装备名望。
        if self.arbitrator_menu_here(session, None).is_some()
            || routes.iter().any(|route| route.minimum_fame != 0) {
            let entry = self.town_entry(session.selected.context("缺少普通副本角色")?)?;
            return Ok((entry.quests.completed, entry.quests.active, entry.fame, Some(entry.role.level)));
        }
        if selected_quest != 0 || routes.iter().any(|route| route.has_entry_quests()) {
            let (completed, active) =
                self.entry_quest_states(session.selected.context("缺少普通副本角色")?)?;
            Ok((completed, active, 0, session.level()))
        } else {
            Ok((Vec::new(), Vec::new(), 0, session.level()))
        }
    }

    fn select_solo_maze(
        &self,
        session: &Session,
        request: &EntryRequest,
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
            // 再次挑战已选定原迷宫，同编号的其他路线不参与剧情优先和歧义判断。
            .filter(|route| session.solo_retry.is_none_or(|retry| route.maze == retry.maze))
            .collect();
        let level = session.level().context("缺少普通副本角色等级")?;
        let (completed, active, fame, _) = self.route_admission(session, &routes, request.quest)?;
        let mut allowed = routes.into_iter().filter(|route| {
            (route.allows_entry_with_fame(level, &completed, &active, fame)
                || saved.is_some_and(|run| {
                    fame >= route.minimum_fame && run.settled_in_last_room(route)
                        && route.allows_quest_result(level, &completed, &active)
                }))
                && route.allows_difficulty(request.difficulty)
                && (request.quest == 0
                    || route.story_quest() == Some(request.quest)
                    || (route.story_quest().is_none()
                        && route.tutorial.is_none()
                        && active.contains(&request.quest)
                        && self.resources.has_collection_source(route, request.quest)))
        });
        if let Some(saved) = saved {
            ensure!(saved.difficulty == request.difficulty, "续局需选择原难度");
            let mut matching = allowed.filter(|route| saved.validate_route(route).is_ok());
            let route = matching.next().context("入场请求与已保存的迷宫不匹配")?;
            ensure!(matching.next().is_none(), "旧存档无法唯一确定迷宫");
            // 断线后可在城镇交付。基础完成列表和联动历史不能代替该角色的接取、清场和领取记录。
            if !route.allows_entry_with_fame(level, &completed, &active, fame) {
                let id = u16::try_from(route.story_quest().context("缺少已交付的迷宫任务")?)?;
                let quest = self
                    .resources
                    .quests
                    .native_quests
                    .get(id)
                    .context("缺少原迷宫任务")?;
                let state = self.db.progress(
                    session.selected.context("缺少原结算角色")?,
                    quest.progress.id,
                )?;
                ensure!(
                    state.accepted && state.claimed && state.completed >= quest.progress.target,
                    "原战局任务尚未交付"
                );
            }
            return Ok(route);
        }
        let mut story = allowed
            .clone()
            .filter(|route| route.story_quest().is_some());
        if let Some(route) = story.next() {
            // PVF 可能把同一任务、同一入口的同一条路线重复登记到不同迷宫号。
            // 新局选第一条。续局已在上方按原迷宫号匹配，不合并存档。
            ensure!(
                story.all(|other| {
                    let mut normalized = other.clone();
                    normalized.maze = route.maze;
                    // 疲劳声明仅供离线核对，尚不参与运行期选图。
                    normalized.fatigue = route.fatigue;
                    &normalized == route
                }),
                "当前任务对应多个迷宫，请在客户端选择具体任务"
            );
            return Ok(route);
        }
        let mut route = allowed
            .next()
            .context("未达到副本入场条件或任务选图不匹配")?;
        for other in allowed {
            ensure!(route.shares_circulation(other), "选图请求无法确定唯一迷宫");
            // 无难度选择器的循环图按 DGN 原序取首条可执行路线，不能依赖装配顺序。
            if other.maze < route.maze {
                route = other;
            }
        }
        Ok(route)
    }

    fn permission_rows(
        level: Option<u8>,
        routes: &[&SoloDungeon],
        completed: &[u32],
        active: &[u32],
        fame: u32,
    ) -> Result<PermissionRows> {
        let mut rows = PermissionRows::new();
        if routes.is_empty() {
            return Ok(rows);
        }
        let level = level.context("缺少普通副本角色等级")?;
        for route in routes {
            let eligible = route.allows_entry_with_fame(level, completed, active, fame);
            if eligible || route.visible_on_seon_menu(level, completed, active) {
                let (maximum, selectable) = rows.entry(route.id).or_default();
                *maximum = (*maximum).max(route.maximum_difficulty());
                *selectable |= eligible;
            }
        }
        Ok(rows)
    }

    pub(crate) fn solo_permissions(&self, session: &Session) -> Result<Packet> {
        let routes = self.solo_routes_here(session, None);
        let (completed, active, fame, level) = self.route_admission(session, &routes, 0)?;
        self.solo_permissions_with_state(session, &completed, &active, fame, level)
    }

    /// 任务和道具事务内直接使用候选状态，不再进入仓储。
    pub(crate) fn solo_permissions_with_state(
        &self,
        session: &Session,
        completed: &[u32],
        active: &[u32],
        fame: u32,
        menu_level: Option<u8>,
    ) -> Result<Packet> {
        let routes = self.solo_routes_here(session, None);
        let rows = Self::permission_rows(session.level(), &routes, completed, active, fame)?;
        let menu = self.arbitrator_menu_here(session, None).and_then(|menu| {
            menu.permission_at(session.town_region()?, menu_level?, completed, active, fame)
        });
        Ok(Session::standard_solo_permissions(&self.resources.catalog, rows, menu))
    }

    pub(super) fn route_permissions(
        &self,
        level: Option<u8>,
        routes: &[&SoloDungeon],
        completed: &[u32],
        active: &[u32],
        fame: u32,
    ) -> Result<Packet> {
        let rows = Self::permission_rows(level, routes, completed, active, fame)?;
        Ok(Session::standard_solo_permissions(
            &self.resources.catalog,
            rows,
            None,
        ))
    }

    pub(super) fn open_solo_gate(
        &self,
        next: &mut Session,
        requested: u32,
    ) -> Result<Option<Vec<Packet>>> {
        // 确认再次挑战后，客户端用上一局的副本号代替选图键。
        next.solo_retry = next
            .solo_retry
            .filter(|retry| next.selected == Some(retry.character) && retry.dungeon == requested);
        let (allowed, menu) =
            if requested == resources::tutorial::GATE || self.solo_tutorial(requested).is_some() {
                let character = next.selected.context("缺少职业教程角色")?;
                let role = self.db.get(character)?;
                let id = role.pending_tutorial.context("职业教程已经完成或未开放")?;
                ensure!(
                    requested == resources::tutorial::GATE || requested == id,
                    "职业教程副本与当前角色不符"
                );
                let tutorial = self.solo_tutorial(id).context("缺少当前职业教程副本")?;
                (PermissionRows::from([(id, (tutorial.maximum_difficulty(), true))]), None)
            } else {
                let routes = if let Some(retry) = next.solo_retry {
                    let mut routes = self.solo_routes_here(next, None);
                    routes.retain(|r| r.id == retry.dungeon && r.maze == retry.maze);
                    ensure!(!routes.is_empty(), "原副本不在当前区域");
                    routes
                } else {
                    self.solo_routes_here(next, Some(requested))
                };
                let menu = self.arbitrator_menu_here(next, Some(requested))
                    .filter(|_| next.solo_retry.is_none());
                if routes.is_empty() && menu.is_none() {
                    return Ok(None);
                }
                let (completed, active, fame, level) = self.route_admission(next, &routes, 0)?;
                let allowed = Self::permission_rows(next.level(), &routes, &completed, &active, fame)?;
                let menu = menu.and_then(|menu| {
                    menu.permission_at(next.town_region()?, level?, &completed, &active, fame)
                });
                ensure!(
                    !allowed.is_empty() || menu.is_some(),
                    "未达到此入口的副本等级、任务或名望条件"
                );
                (allowed, menu)
            };
        let avatar = if next.unique_avatar_action.take().is_some() {
            let entry = self.town_entry(next.selected.context("缺少选图角色")?)?;
            next.role = Some(entry.role);
            Some(self.unique_avatar_actor(next, &entry.assets, entry.fame)?)
        } else {
            None
        };
        let mut packets = next.open_solo(&self.resources.catalog, allowed, menu)?;
        if let Some(avatar) = avatar {
            packets.insert(0, avatar);
        }
        Ok(Some(packets))
    }

    pub(super) fn enter_solo(
        &self,
        next: &mut Session,
        request: EntryRequest,
        saved: Option<&Run>,
        now: u64,
    ) -> Result<Vec<Packet>> {
        let definition = self.select_solo_maze(next, &request, saved)?;
        if let Some(retry) = next.solo_retry.take() {
            ensure!(
                saved.is_none()
                    && next.selected == Some(retry.character)
                    && definition.id == retry.dungeon
                    && definition.maze == retry.maze
                    && request.difficulty == retry.difficulty,
                "再次挑战需要原角色、原迷宫、原难度且无其他存档"
            );
        }
        if saved.is_some() {
            crate::diagnostics::route("dungeon_resume");
        } else if definition.tutorial.is_some() {
            crate::diagnostics::route("tutorial_enter");
        }
        let run = if let Some(saved) = saved {
            let mut run = saved.clone();
            run.resume(definition, now)?;
            run
        } else {
            let id = (0..=u16::MAX).map(|_| Session::serial())
                .find(|&id| !Run::conflicts_with_quest_object(id, definition))
                .context("无法分配与剧情物件分离的战斗对象键")?;
            Run::start(id, now, definition, request.difficulty)?
        };
        let mut packets = vec![a(16, [1])];
        if let Some(bracket) = &definition.rooms[run.room].tournament {
            packets.extend(solo::tournament_start(&run, definition, bracket)?);
        } else {
            packets.push(solo::dungeon_start(definition, run.difficulty));
            packets.push(solo::map_packet(&run, definition, &self.resources.items)?);
        }
        if saved.is_none() && definition.rooms[run.room].tournament.is_none()
            && (definition.tutorial.is_some() || request.quest != 0)
        {
            // 教程和任务入场在 N29 后单独刷新穿戴详情，不重复发送城镇外观和名望。
            let role = next.role.as_ref().context("缺少首图角色")?;
            let assets = self.db.assets(role.id)?;
            let fame = role.fame(&self.resources.catalog, &self.resources.items, assets.fame_equipment());
            let detail = self.equipment_actors(next, &assets, fame)?
                .into_iter()
                .find(|p| p.id == 2 && p.body.first() == Some(&1))
                .context("缺少首图穿戴详情")?;
            packets.push(detail);
        }
        let room = &definition.rooms[run.room];
        next.solo_rebuild_original = room.return_to_original && run.current_map() != room.map;
        next.solo_hunt_room_seen = definition.adjacent_hunt().is_some_and(|hunt| run.room == hunt.boss_room);
        next.solo = Some(run);
        next.scene = Scene::Solo;
        next.solo_choices.clear();
        next.solo_room_loaded_at = None;
        next.solo_death_deadline = None;
        Ok(packets)
    }
}
