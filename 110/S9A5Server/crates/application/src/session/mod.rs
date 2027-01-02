use anyhow::{Context, Result};
use game::{
    Role,
    legions::{Island, Stage},
};
use resources::Catalog;
use std::sync::atomic::{AtomicU64, Ordering};
use wire::{
    Packet, Templates, n,
    town::{Location, actor},
};

#[derive(Clone, Copy, PartialEq, Debug)]
pub enum Scene {
    Selection,
    Town,
    Gate,
    Loading,
    Training,
    Island,
    SoloSelection,
    Solo,
}

#[derive(Clone, Copy)]
pub(crate) struct SoloRetry {
    pub character: u16,
    pub dungeon: u32,
    pub maze: u8,
    pub difficulty: u8,
}

#[derive(Clone)]
pub struct Session {
    /// 同一连接重选同一角色也会得到新绑定，候选会话的克隆保留原值。
    pub(crate) binding: u64,
    pub(crate) role: Option<std::sync::Arc<Role>>,
    pub channel: u8,
    pub port: u16,
    pub account: Option<crate::AccountId>,
    pub(crate) instance: Option<std::sync::Arc<()>>,
    pub selected: Option<u16>,
    pub(crate) roster_view: Option<std::sync::Arc<Vec<(u16, u8)>>>,
    pub(crate) switch_skill: Option<u16>,
    pub scene: Scene,
    pub equipment_slot_unlocks: u8,
    // 当前城镇临时神器装扮形态，按真实穿戴套装复核。
    pub(crate) unique_avatar_action: Option<(resources::items::UniqueAvatarSet, u8)>,
    // 仅供当前主线的角色显示使用，不进入角色存档或其他玩法的准入计算。
    pub(crate) epic_fame_floor: u32,
    pub island_fame: u32,
    pub island_admitted: bool,
    // C4 仅校验旧局，C666 用入城快照核对准入后才恢复。
    pub(crate) pending_island: Option<std::sync::Arc<Island>>,
    pub island: Island,
    pub solo: Option<game::dungeons::Run>,
    pub(crate) solo_choices: Vec<u32>,
    pub(crate) solo_retry: Option<SoloRetry>,
    // 从同格子层直接进图时，新客户端尚未建立原房缓存。
    pub(crate) solo_rebuild_original: bool,
    pub(crate) solo_hunt_room_seen: bool,
    pub(crate) solo_room_loaded_at: Option<u64>,
    pub(crate) solo_death_deadline: Option<u64>,
    pub(crate) trade_unlock_deadline: Option<u64>,
    pub(crate) tutorial_skip: Option<u32>,
    pub(crate) tutorial_boss: Option<u16>,
    pub(crate) loc: Location,
    // 已提交的入城、任务接取和交付结果。会话候选共享列表，走路不查库。
    pub(crate) town_quests: Option<std::sync::Arc<(Vec<u32>, Vec<u32>)>>,
    // 同一角色在本次城镇按等级完成主线后，允许再次同步的首个可接任务。
    pub(crate) batch_offer: Option<u16>,
    // 本次进房前的实际位置。出房后保留至下一次真实移动，以确认迟到的原生返程点请求。
    pub(super) seria_return_origin: Option<resources::TownSpawn>,
}
impl Session {
    pub fn town_region(&self) -> Option<(u32, u32)> {
        (self.scene == Scene::Town).then_some((self.loc.town, self.loc.area))
    }

    pub fn town_position(&self) -> Option<resources::TownSpawn> {
        (self.scene == Scene::Town).then_some(resources::TownSpawn {
            town: self.loc.town,
            area: self.loc.area,
            x: self.loc.x,
            y: self.loc.y,
        })
    }

    pub(crate) fn integrated_world_town_channel(&self) -> bool {
        // 本版普通世界频道 type 22。仅用于普通城镇位置，不决定副本或专用玩法准入。
        matches!(self.channel, 11..=17 | 19)
    }

    pub fn saves_town_position(&self) -> bool {
        self.integrated_world_town_channel() && self.role.as_ref().is_some_and(|role| role.created)
    }

    pub fn in_town_region(&self, town: u32, area: u32) -> bool {
        self.scene == Scene::Town && self.loc.town == town && self.loc.area == area
    }

    pub fn in_active_combat(&self) -> bool {
        match self.scene {
            Scene::Solo => self.solo.as_ref().is_some_and(|run| {
                run.loaded && !run.dead && !run.settled && run.cleared.is_none()
            }),
            Scene::Island => {
                self.island.stage == Stage::Fighting
                    && !self.island.dead
                    && !self.island.room_changed
            }
            _ => false,
        }
    }

    pub fn level(&self) -> Option<u8> {
        self.role.as_ref().map(|role| role.level)
    }

    pub fn refresh_role(&mut self, role: Role) {
        debug_assert_eq!(self.selected, Some(role.id));
        self.role = Some(role.into());
    }

    pub fn can_manage_characters(&self) -> bool {
        self.account.is_some() && self.scene == Scene::Selection && self.selected.is_none()
    }

    pub fn town_actors(&self, catalog: &Catalog, templates: &Templates) -> Result<Vec<Packet>> {
        let role = self.role.as_ref().context("尚未绑定角色")?;
        templates
            .role_template(role)?
            .town
            .iter()
            .filter(|packet| packet.kind == 0 && packet.id == 2)
            .cloned()
            .map(|mut packet| {
                actor(&mut packet, role, catalog, self.channel)?;
                wire::equipment::project_slot_unlocks(&mut packet, self.equipment_slot_unlocks)?;
                Ok(packet)
            })
            .collect()
    }

    pub fn new(channel: u8, port: u16) -> Self {
        static NEXT_BINDING: AtomicU64 = AtomicU64::new(1);
        Self {
            binding: NEXT_BINDING.fetch_add(1, Ordering::Relaxed),
            role: None,
            channel,
            port,
            account: None,
            instance: None,
            selected: None,
            roster_view: None,
            switch_skill: None,
            scene: Scene::Selection,
            equipment_slot_unlocks: 0,
            unique_avatar_action: None,
            epic_fame_floor: 0,
            island_fame: 0,
            island_admitted: false,
            pending_island: None,
            island: Island::default(),
            solo: None,
            solo_choices: Vec::new(),
            solo_retry: None,
            solo_rebuild_original: false,
            solo_hunt_room_seen: false,
            solo_room_loaded_at: None,
            solo_death_deadline: None,
            trade_unlock_deadline: None,
            tutorial_skip: None,
            tutorial_boss: None,
            loc: Location::new(39, 0, 1808, 186),
            town_quests: None,
            batch_offer: None,
            seria_return_origin: None,
        }
    }
    pub(crate) fn serial() -> u64 {
        static SERIAL: AtomicU64 = AtomicU64::new(1);
        let t = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .unwrap_or_default()
            .as_nanos() as u64;
        t.wrapping_add(SERIAL.fetch_add(1, Ordering::Relaxed))
    }
    pub fn bootstrap(&self, t: &Templates) -> Packet {
        n(1, t.channels[&self.channel].bootstrap.clone())
    }
}

/// 连接私有的会话及回执。只有应用层可以安装已提交的状态。
pub struct ClientSession {
    pub(crate) session: Session,
    recent: crate::replay::RecentRequests,
    pub(crate) mail_subscription: Option<crate::handlers::mail::notify::MailSubscription>,
}

impl ClientSession {
    pub fn new(channel: u8, port: u16) -> Self {
        Self {
            session: Session::new(channel, port),
            recent: Default::default(),
            mail_subscription: None,
        }
    }

    pub fn account_id(&self) -> Option<crate::AccountId> {
        self.session.account
    }

    pub fn bootstrap(&self, app: &crate::App) -> Result<Packet> {
        anyhow::ensure!(
            app.wire.channels.contains_key(&self.session.channel),
            "频道不存在"
        );
        Ok(self.session.bootstrap(&app.wire))
    }

    pub fn dispatch(
        &mut self,
        app: &crate::App,
        op: u16,
        seq: u16,
        body: &[u8],
        now: u64,
    ) -> Result<Vec<Packet>> {
        // 先让领取事务回滚，拒绝包不进入已提交回执，腾格后允许原请求重试。
        let result = match self.recent.dispatch(app, &mut self.session, op, seq, body, now) {
            Err(err) if op == 34 && err.is::<crate::handlers::quests::QuestEquipmentBagFull>() => {
                crate::diagnostics::reject("validate", "quest_equipment_bag_full");
                Ok(vec![wire::quests::equipment_bag_full()])
            }
            result => result,
        };
        if result.is_ok() {
            self.sync_mail_subscription(app);
        }
        result
    }

    pub fn deadline(&self) -> Option<u64> {
        self.session
            .solo_death_deadline()
            .into_iter()
            .chain(self.session.trade_unlock_deadline)
            .chain(self.mailbox_deadline())
            .min()
    }

    pub fn expire(&mut self, app: &crate::App, now: u64) -> Result<Option<Vec<Packet>>> {
        app.check_account(&self.session)?;
        // 每次只交付一笔已提交的结果，同刻到期的下一项由连接立即继续处理。
        if let Some(packets) = app.expire_solo_death(&mut self.session, now)? {
            return Ok(Some(packets));
        }
        if let Some(packets) = app.expire_trade_unlocks(&mut self.session, now)? {
            return Ok(Some(packets));
        }
        self.take_mailbox_notice(app, now)
    }
}
