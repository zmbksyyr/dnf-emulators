use super::Facts;
use crate::{ClientSession, session::Scene};
use game::legions::Stage;
use serde::{Serialize, Serializer};

#[derive(Clone, Copy, Serialize)]
pub struct LogContext {
    pub account: Option<u16>,
    pub channel: u8,
    pub role: Option<u16>,
    #[serde(serialize_with = "state")]
    state: (Scene, Stage),
    pub run: u64,
    pub phase: usize,
    pub solo_room: Option<usize>,
    pub dungeon: Option<u32>,
    card: Option<u16>,
    cell: [u8; 2],
    boss_key: u16,
    dead: bool,
    cleared: bool,
    settled: bool,
    #[serde(skip)]
    region: Option<(u32, u32)>,
}

fn state<S: Serializer>((scene, stage): &(Scene, Stage), s: S) -> Result<S::Ok, S::Error> {
    s.collect_str(&format_args!("{scene:?}/{stage:?}"))
}

#[derive(Clone, Copy, Serialize)]
pub struct SessionLog {
    #[serde(flatten)]
    pub context: LogContext,
    #[serde(flatten)]
    pub facts: Facts,
    pub outcome: &'static str,
}

impl ClientSession {
    pub fn log_context(&self) -> LogContext {
        let s = &self.session;
        let solo = s.solo.as_ref();
        LogContext {
            account: s.account.map(|a| a.0),
            channel: s.channel,
            role: s.selected,
            state: (s.scene, s.island.stage),
            run: solo.map_or(s.island.run, |run| run.id),
            phase: s.island.phase,
            solo_room: solo.map(|r| r.room),
            dungeon: solo.map(|r| r.dungeon_id()),
            card: s
                .island
                .selected
                .get(s.island.phase)
                .copied()
                .flatten()
                .map(|c| c.id),
            cell: s.island.cell,
            boss_key: s.island.object,
            dead: solo.map_or(s.island.dead, |r| r.dead),
            cleared: solo.map_or(s.island.stage == Stage::Cleared, |r| r.cleared.is_some()),
            settled: solo.map_or(s.island.stage == Stage::Finished, |r| r.settled),
            region: s.town_region(),
        }
    }

    pub fn request_log(
        &self,
        before: LogContext,
        op: u16,
        mut facts: Facts,
        silent: bool,
    ) -> SessionLog {
        let mut after = self.log_context();
        let mut outcome = if facts.failed() {
            "failed"
        } else if facts.replayed {
            "replayed"
        } else if facts.reason == Some("unhandled_packet") {
            "unhandled"
        } else if facts.stage == Some("parse") {
            "invalid"
        } else if facts.reason.is_some() {
            "rejected"
        } else if silent {
            "silent"
        } else {
            "handled"
        };
        if facts.reason.is_none() && !facts.replayed {
            let changed = if before.dead != after.dead && before.state.0 == after.state.0 {
                Some(if after.dead {
                    "player_death"
                } else {
                    "player_revive"
                })
            } else if !before.settled && after.settled {
                Some("dungeon_settlement")
            } else if !before.cleared && after.cleared {
                Some("dungeon_clear")
            } else if before.state.0 != after.state.0 {
                Some(match after.state.0 {
                    Scene::Town if before.state.0 == Scene::Selection => "town_enter",
                    Scene::Town => "town_return",
                    Scene::Solo => "dungeon_enter",
                    Scene::Island => "island_enter",
                    Scene::Training => "training_enter",
                    _ => "scene_change",
                })
            } else if before.state.1 != after.state.1 || before.phase != after.phase {
                Some("island_stage")
            } else if before.solo_room != after.solo_room || before.cell != after.cell {
                Some("room_change")
            } else if before.region != after.region {
                Some("town_change")
            } else {
                None
            };
            // 确认包若同时触发场景变化或写入存档，仍以实际业务为准。
            if matches!(facts.operation, Some("fixed_reply" | "echo_reply")) {
                if changed.is_none() && facts.commits == 0 && outcome == "handled" {
                    outcome = "compatibility";
                } else {
                    facts.operation = None;
                }
            }
            facts.operation = facts.operation.or(changed);
        }
        if facts.operation.is_none() {
            facts.operation = match op {
                1 => Some("login"),
                3 => Some("logout"),
                4 => Some("character_select"),
                5 => Some("character_create"),
                6 => Some("character_delete"),
                7 => Some("character_reselect"),
                28 => Some("skill_shortcut"),
                29 => Some("skill_learn"),
                wire::character::SKILL_INIT => Some("skill_reset"),
                wire::character::SKILL_QUICK_SLOT_SORT => Some("skill_shortcut_refresh"),
                31 => Some("quest_accept"),
                32 => Some("quest_abandon"),
                33 => Some("quest_progress"),
                34 => Some("quest_claim"),
                43 => Some("loot_pickup"),
                46 => Some("dungeon_settlement"),
                70..=72 | 449 | 450 => Some("dungeon_reward"),
                507 => Some("item_use"),
                wire::character::CHANGE_GROW_TYPE => Some("character_first_job"),
                2043..=2046 | 2143 => Some("island_action"),
                _ => None,
            };
        }
        after.account = after.account.or(before.account);
        after.role = after.role.or(before.role);
        if after.run == 0 {
            after.run = before.run;
        }
        after.solo_room = after.solo_room.or(before.solo_room);
        after.dungeon = after.dungeon.or(before.dungeon);
        SessionLog {
            context: after,
            facts,
            outcome,
        }
    }
}
