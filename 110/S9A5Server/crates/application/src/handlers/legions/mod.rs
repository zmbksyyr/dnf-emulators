mod bakal;
mod cloister;
mod forest;
mod ispins;

use crate::{
    App,
    session::{Scene, Session},
};
use anyhow::{Context, Result, ensure};
use game::{
    Role,
    legions::{Island, Stage},
};
use resources::Catalog;
use wire::{
    Packet, a, checked,
    island::{card_ack, party, party_header, room, status, vitals},
    n,
    parsers::legions::party_fields,
    town::{Location, book, dungeon, permission, scene},
    u16at, u32at,
};

pub(crate) fn island_location(spawn: resources::TownSpawn) -> Location {
    Location::new(spawn.town, spawn.area, spawn.x, spawn.y)
}

impl Session {
    fn island_return(&self, op: u16, body: &[u8]) -> bool {
        self.scene == Scene::Island && (op == 42 || op == 72 && body.first() == Some(&1))
    }

    pub(crate) fn island_request(
        &mut self,
        op: u16,
        b: &[u8],
        r: &Role,
        c: &Catalog,
        now: u64,
    ) -> Result<Option<Vec<Packet>>> {
        let actor = r.id;
        let recruit = c.island_entrance.recruit;
        let camp = c.island_entrance.camp;
        let at_recruit = (self.loc.town, self.loc.area) == (recruit.town, recruit.area);
        let at_camp = (self.loc.town, self.loc.area) == (camp.town, camp.area);
        if !self.island_admitted {
            // 失去准入后只收尾当前已经恢复的队伍，不触碰选角后尚未恢复的检查点。
            if self.island.stage == Stage::Recruiting {
                return Ok(None);
            }
            let cleanup = matches!(
                (self.scene, op),
                (Scene::Town, 13 | 2044) | (Scene::Island, 2044)
            );
            if !cleanup && !self.island_return(op, b) {
                // 在候战区，已有队伍的零号入口不能落到修炼场的同值入口。
                ensure!(
                    !(op == 15 && self.scene == Scene::Town && at_camp && u32at(b, 0)? == 0),
                    "不满足作战入场资格"
                );
                return Ok(None);
            }
        }
        let s = &mut self.island;
        let out = match op {
            12 if self.scene == Scene::Town && at_recruit => {
                ensure!(self.pending_island.is_none(), "请重选角色恢复已有作战队伍");
                ensure!(
                    self.island_fame >= c.island_required_fame(0),
                    "名望不足以创建作战队伍"
                );
                let fields = party_fields(b)?;
                s.recruit()?;
                s.recruitment = Some(fields);
                let p = party(actor, s.recruitment.as_ref())?;
                self.loc = island_location(c.island_entrance.camp);
                let mut v = vec![a(12, [1]), p, n(11, [0]), n(26, [0]), vitals(actor)];
                v.extend(crate::projection::towns::location(self.loc, actor));
                v.push(status(s, c));
                v
            }
            13 if self.scene == Scene::Town && s.stage != Stage::Recruiting => {
                *s = Island::default();
                self.loc = island_location(recruit);
                let mut v = vec![a(13, [1]), n(9, party_header(actor, 3))];
                v.extend(crate::projection::towns::location(self.loc, actor));
                v.push(status(s, c));
                v
            }
            166 if s.stage != Stage::Recruiting => vec![vitals(actor)],
            2043 => {
                let b = checked(b, 17)?;
                ensure!(
                    u32at(b, 13)? == 103
                        && self.scene == Scene::Town
                        && at_camp
                        && self.island_fame >= c.island_required_fame(0),
                    "无法开始追踪"
                );
                let run = Self::serial();
                self.island.start(c, run, now)?;
                let s = &self.island;
                vec![
                    a(op, [1, 0, 0, 0, 0]),
                    status(s, c),
                    card_ack(s, 1, now + u64::from(c.select_seconds)),
                ]
            }
            2143 => {
                let b = checked(b, 19)?;
                ensure!(
                    self.scene == Scene::Town && matches!(s.stage, Stage::Picking | Stage::Ready),
                    "未在选牌"
                );
                let act = u32at(b, 13)?;
                let val = u16at(b, 17)?;
                match act {
                    1 | 4 if val == 65535 => {
                        if act == 4 {
                            s.redraw(c)?
                        }
                        vec![
                            status(s, c),
                            card_ack(s, act, now + u64::from(c.select_seconds)),
                        ]
                    }
                    2 => {
                        s.pick(c, val, self.island_fame)?;
                        let mut selected = s.selected[s.phase].unwrap().id.to_le_bytes().to_vec();
                        selected.push(1);
                        vec![card_ack(s, 2, 0), status(s, c), n(2475, selected)]
                    }
                    _ => anyhow::bail!("无效作战选择"),
                }
            }
            2045 | 15
                if op == 2045
                    || self.scene == Scene::Town && at_camp && {
                        let gate = u32at(b, 0)?;
                        gate == 0
                            || gate == c.island_entrance.gate
                            || c.dungeons.iter().any(|d| d.id == gate)
                    } =>
            {
                let phase = if op == 2045 {
                    let b = checked(b, 21)?;
                    ensure!(u32at(b, 13)? == 103, "军团类型");
                    match u32at(b, 17)? {
                        u32::MAX => s.phase,
                        phase => phase as usize,
                    }
                } else {
                    s.phase
                };
                ensure!(at_camp, "请前往候战区");
                if op == 15 {
                    if s.stage == Stage::Waiting {
                        s.start(c, Self::serial(), now)?;
                    }
                    if s.stage == Stage::Picking {
                        s.pick(c, s.choices[0].id, self.island_fame)?;
                    }
                }
                let mut ack = vec![1];
                if op == 2045 {
                    ack.extend(0u32.to_le_bytes());
                    ack.extend(103u32.to_le_bytes());
                    ack.extend((phase as u32).to_le_bytes());
                    ack.push(0)
                }
                let mut v = vec![a(op, ack)];
                let tier = s.selected[s.phase].context("请先选牌")?.tier;
                ensure!(
                    self.island_fame >= c.island_required_fame(tier),
                    "名望不足以进入所选作战档位"
                );
                if s.enter(c, phase)? {
                    self.scene = Scene::Island;
                    v.extend([status(s, c), scene(actor, 1)]);
                    v.extend(crate::projection::towns::loading());
                    v.push(dungeon(s.dungeon(c).id, s.dungeon(c).boss, 4));
                    v.push(room(s, c)?);
                }
                v
            }
            2044 => {
                let _ = checked(b, 17)?;
                s.abandon()?;
                self.scene = Scene::Town;
                self.loc = island_location(c.island_entrance.camp);
                let mut v = vec![a(op, [1, 0, 0, 0, 0, 0, 0, 0, 0]), scene(actor, 0)];
                v.extend(crate::projection::towns::location(self.loc, actor));
                v.push(status(s, c));
                v
            }
            2046 => {
                let b = checked(b, 22)?;
                ensure!(
                    u32at(b, 13)? == 103
                        && s.cleared > 0
                        && (u32at(b, 17)? == u32::MAX
                            || u32at(b, 17)? as usize == s.cleared - 1
                            || u32at(b, 17)? as usize == s.cleared),
                    "无效场次"
                );
                crate::diagnostics::route("echo_reply");
                let mut ack = vec![1, 0, 0, 0, 0];
                ack.extend(&b[13..22]);
                vec![a(op, ack), n(2262, [0; 140]), status(s, c)]
            }
            37 if self.scene == Scene::Island => {
                let first = s.loaded()?;
                let mut v = vec![a(op, [1])];
                if first {
                    v.extend([book(r, c)?, n(30, [0; 5])])
                }
                v
            }
            45 if self.scene == Scene::Island => {
                ensure!(b.len() >= 11, "缺少房间坐标");
                let mut packets = vec![a(op, [1])];
                if s.walk(c, [b[0], b[1]])? {
                    // Dungeon scripts consume the latest stage-card slots when instantiating the room.
                    packets.extend([status(s, c), room(s, c)?]);
                }
                packets
            }
            39 if self.scene == Scene::Island => {
                let (object, _) = wire::solo::death_identity(b, actor)?;
                let first = s.kill(c, object, now)?;
                let [lo, hi] = s.object.to_le_bytes();
                let mut v = vec![a(op, [1]), n(38, [lo, hi, 0, 0, 0, 0, 255, 0, 0])];
                if first {
                    v.extend([n(115, [1, 1, lo, hi]), n(31, [0])]);
                    v.extend(crate::projection::legions::clear(s));
                    v.push(status(s, c));
                }
                v
            }
            117 if self.scene == Scene::Island => {
                let valid = b.len() == 39
                    && u32at(b, 4)? == 0
                    && b[12] == 0
                    && [actor, u16::MAX].contains(&u16at(b, 0)?)
                    && u16at(b, 2)? == s.object
                    && s.cell == s.dungeon(c).boss
                    && !s.room_changed
                    && matches!(s.stage, Stage::Fighting | Stage::Cleared);
                if valid {
                    let [lo, hi] = s.object.to_le_bytes();
                    vec![n(115, [1, u8::from(s.stage == Stage::Cleared), lo, hi])]
                } else {
                    crate::diagnostics::reject("validate", "invalid_boss_report");
                    vec![n(115, [0, 0])]
                }
            }
            40 | 41 if self.scene == Scene::Island => {
                ensure!(s.stage == Stage::Fighting, "当前不在战斗");
                let [lo, hi] = actor.to_le_bytes();
                if op == 40 {
                    s.dead = true;
                    vec![a(40, [1]), n(32, [lo, hi, 0, 0])]
                } else {
                    ensure!(s.dead, "角色尚未死亡");
                    s.dead = false;
                    vec![a(41, [1, lo, hi]), n(32, [lo, hi, 1, 0])]
                }
            }
            46 if self.scene == Scene::Island => {
                ensure!(s.stage == Stage::Cleared, "首领尚未击杀");
                vec![a(op, [1]), status(s, c)]
            }
            69 | 70 if self.scene == Scene::Island && s.stage == Stage::Cleared => {
                crate::diagnostics::route("fixed_reply");
                let mut ack = vec![1];
                if op == 70 {
                    ack.extend([255; 16]);
                }
                vec![a(op, ack)]
            }
            42 | 72 if self.scene == Scene::Island => {
                let ack = if op == 42 {
                    ensure!(b.is_empty(), "返回请求长度");
                    a(op, [1])
                } else {
                    ensure!(
                        b.len() == 3 && matches!(b[0], 1 | 2) && b[1] <= 3 && b[2] <= 1,
                        "结果请求"
                    );
                    a(op, [1, b[0], b[1]])
                };
                if op == 72 && b[0] == 2 {
                    crate::diagnostics::route("echo_reply");
                    return Ok(Some(vec![ack]));
                }
                s.camp(c)?;
                self.scene = Scene::Town;
                self.loc = island_location(c.island_entrance.camp);
                let mut v = vec![ack, scene(actor, 0)];
                v.extend(crate::projection::towns::location(self.loc, actor));
                let allowed = self.island_admitted && self.island_fame >= c.island_required_fame(0);
                v.extend([permission(c, allowed), book(r, c)?, status(s, c)]);
                if s.stage == Stage::Picking {
                    v.push(card_ack(s, 1, now + u64::from(c.select_seconds)))
                }
                v
            }
            _ => return Ok(None),
        };
        Ok(Some(out))
    }
}

impl Session {
    pub fn restore_packets(&self, c: &Catalog, id: u16, now: u64) -> Result<Vec<Packet>> {
        if self.island.stage == Stage::Recruiting {
            return Ok(vec![]);
        }
        let mut v = vec![
            party(id, self.island.recruitment.as_ref())?,
            n(11, [0]),
            n(26, [0]),
            vitals(id),
            status(&self.island, c),
        ];
        if self.island.stage == Stage::Picking {
            v.push(card_ack(&self.island, 1, now + u64::from(c.select_seconds)))
        }
        Ok(v)
    }
}

impl App {
    pub(crate) fn prepare_island(
        &self,
        next: &mut Session,
        op: u16,
        body: &[u8],
        entry: Option<&crate::handlers::characters::TownEntry>,
    ) -> Result<()> {
        if let Some(entry) = entry
            && next.saves_town_position()
        {
            return self.restore_town_position(next, entry);
        }
        if next.channel == 91
            && (matches!(op, 12 | 15 | 42 | 666 | 2043 | 2045 | 2143)
                || next.island_return(op, body))
            && let Some(character) = next.selected
        {
            let mut fresh = None;
            let entry = match entry {
                Some(entry) => entry,
                None => fresh.insert(self.town_entry(character)?),
            };
            next.island_admitted = self.resources.catalog.island_entrance.allows_channel_entry(
                entry.role.level,
                &entry.quests.completed,
                &entry.quests.active,
            );
            next.island_fame = entry.fame;
            // 重查准入时让候选同场状态沿用同一次读取的等级和任务，失败随候选丢弃。
            if let Some(entry) = fresh {
                next.role = Some(entry.role);
                next.town_quests = Some((entry.quests.completed, entry.quests.active).into());
            } else if next.island_admitted
                && let Some(run) = next.pending_island.take()
            {
                let c = &self.resources.catalog;
                next.island = std::sync::Arc::unwrap_or_clone(run);
                if matches!(
                    next.island.stage,
                    Stage::Loading | Stage::Fighting | Stage::Cleared
                ) {
                    next.island.camp(c)?;
                }
                next.loc = island_location(c.island_entrance.camp);
            }
        }
        Ok(())
    }

    pub(crate) fn commit_island(
        &self,
        s: &Session,
        next: &mut Session,
        op: u16,
        now: u64,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        if next.channel == 91 {
            if op == 4
                && s.selected.is_none()
                && let Some(mut run) = self.db.resume(next.selected.context("missing actor")?)?
            {
                run.validate_checkpoint(&self.resources.catalog)?;
                if run.stage != Stage::Recruiting {
                    next.pending_island = Some(run.into());
                }
            }
            if op == 666 && s.scene == Scene::Selection && next.scene == Scene::Town {
                packets.extend(next.restore_packets(
                    &self.resources.catalog,
                    next.selected.context("missing actor")?,
                    now,
                )?)
            }
            if next.island != s.island
                && let Some(id) = next.selected
            {
                self.db.checkpoint(id, &next.island)?
            }
        }
        Ok(())
    }
}
