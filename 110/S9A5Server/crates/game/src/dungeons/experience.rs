//! 普通副本的收益分项。角色和战局都是同一事务中的候选，分项只记录实收。
use crate::Role;
use anyhow::Result;
use resources::{Catalog, dungeons::ExperienceTables, items::ItemCatalog};
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
pub struct ClearPotion {
    pub basis_points: u32,
    pub expires_at: u64,
}

/// 权益模块提供结算时仍生效的档位。独立活动的增量用基点，不能由客户端指定。
#[derive(Default, Clone, Copy)]
pub struct Benefits {
    pub growth_contract: Option<u8>,
    pub black_diamond: Option<u8>,
    pub adventure_level: Option<u8>,
    pub fatigue_tier: Option<u8>,
    pub guild_kill_bp: u32,
    pub guild_clear_bp: u32,
    pub guild_npc_bp: u32,
    pub returning_bp: u32,
    pub pc_room: Option<u8>,
    pub fatigue_buff_bp: u32,
    pub avatar_bp: u32,
    pub creature_bp: u32,
    pub lucky_kill_bp: u32,
    pub lucky_clear_bp: u32,
    pub lucky_party_bp: u32,
    pub event_kill_bp: u32,
    pub event_clear_bp: u32,
}

#[derive(Default, Clone, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct Experience {
    pub kill: u64,
    pub boss: u64, // 击杀基础经验的子集
    pub growth_contract: u64,
    pub fatigue_burn: u64,
    pub fatigue_buff: u64,
    pub equipment: u64,
    pub guild_kill: u64,
    pub lucky_kill: u64,
    pub event_kill: u64,
    pub clear: u64,
    pub score: Option<u8>,
    pub rating: u64,
    pub potion: u64,
    /// 普通清场当时的药剂增幅。零表示明确无药效，缺项保留旧档和即时结算语义。
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub clear_potion_bp: Option<u32>,
    pub adventure: u64,
    pub pc_room: u64,
    pub black_diamond: u64,
    pub avatar: u64,
    pub creature: u64,
    pub guild: u64,
    pub returning: u64,
    pub lucky_clear: u64,
    pub lucky_party: u64,
    pub event_clear: u64,
}

#[derive(Clone, Copy)]
pub enum Reward {
    Kill {
        base: u32,
        boss: bool,
        clears_dungeon: bool,
    },
    Clear {
        base: u32,
        dungeon: u32,
        difficulty: u8,
        elapsed_ms: u64,
        members: u8,
    },
}

pub struct Rules<'a> {
    pub catalog: &'a Catalog,
    pub tables: &'a ExperienceTables,
    pub items: &'a ItemCatalog,
}

impl Experience {
    fn potion_at(role: &Role, at: u64) -> u32 {
        role.clear_potion
            .filter(|p| at < p.expires_at)
            .map_or(0, |p| p.basis_points)
    }

    pub fn capture_clear_potion(&mut self, role: &Role, at: u64) {
        self.clear_potion_bp
            .get_or_insert_with(|| Self::potion_at(role, at));
    }

    pub fn empty(&self) -> bool {
        self == &Self::default()
    }

    pub fn kill_total(&self) -> u64 {
        self.kill
            + self.growth_contract
            + self.fatigue_burn
            + self.pc_room
            + self.fatigue_buff
            + self.equipment
            + self.guild_kill
            + self.lucky_kill
            + self.event_kill
    }
    pub fn clear_total(&self) -> u64 {
        self.clear
            + self.rating
            + self.potion
            + self.adventure
            + self.black_diamond
            + self.avatar
            + self.creature
            + self.guild
            + self.returning
            + self.lucky_clear
            + self.lucky_party
            + self.event_clear
    }

    pub fn credit(
        &mut self,
        role: &mut Role,
        rules: Rules<'_>,
        reward: Reward,
        benefits: Benefits,
        worn: &[(u8, u32)],
        at: u64,
    ) -> Result<u64> {
        let base = match reward {
            Reward::Kill { base, .. } | Reward::Clear { base, .. } => base,
        };
        if base == 0 {
            return Ok(0);
        }
        let current = role.cumulative_experience(rules.catalog)?;
        let capacity = rules
            .catalog
            .experience
            .last()
            .copied()
            .unwrap_or_default()
            .saturating_sub(current);
        let mut remaining = capacity;
        let mut credit = |field: &mut u64, bp: u32| {
            let value = (u64::from(base) * u64::from(bp) / 10_000).min(remaining);
            *field += value;
            remaining -= value;
            value
        };
        let mut equipment = 0u32;
        let (mut avatar, mut creature) = (false, false);
        for &(slot, id) in worn {
            let Ok(item) = rules.items.get(id) else {
                continue;
            };
            if !item.can_wear_in_slot(slot, role.level, role.job, role.grow, |id| {
                role.skills.iter().any(|s| s.id == id && s.level > 0)
            }) {
                continue;
            }
            equipment = equipment.saturating_add(item.kill_experience_bp);
            avatar |= item.is_avatar();
            creature |= item.is_creature() && item.minimum_pet_level().is_none();
        }
        let table = rules.tables;
        let lookup = |map: &std::collections::BTreeMap<u8, u32>, key: Option<u8>| {
            key.and_then(|id| map.get(&id)).copied().unwrap_or_default()
        };
        match reward {
            Reward::Kill {
                boss,
                clears_dungeon,
                ..
            } => {
                let credited = credit(&mut self.kill, 10_000);
                if boss {
                    self.boss += credited;
                }
                credit(
                    &mut self.growth_contract,
                    lookup(&table.growth, benefits.growth_contract),
                );
                credit(
                    &mut self.fatigue_burn,
                    lookup(&table.fatigue, benefits.fatigue_tier),
                );
                // 网吧通关奖励以触发清场的这次击杀为基数，不能在结算再按全图加一次。
                if clears_dungeon {
                    credit(&mut self.pc_room, lookup(&table.premium, benefits.pc_room));
                }
                credit(&mut self.equipment, equipment);
                credit(&mut self.fatigue_buff, benefits.fatigue_buff_bp);
                credit(
                    &mut self.guild_kill,
                    benefits.guild_kill_bp.max(benefits.guild_npc_bp),
                );
                credit(&mut self.lucky_kill, benefits.lucky_kill_bp);
                credit(&mut self.event_kill, benefits.event_kill_bp);
            }
            Reward::Clear {
                dungeon,
                difficulty,
                elapsed_ms,
                members,
                ..
            } => {
                credit(&mut self.clear, 10_000);
                let potion_bp = self.clear_potion_bp.unwrap_or_else(|| Self::potion_at(role, at));
                credit(&mut self.potion, potion_bp);
                credit(
                    &mut self.adventure,
                    lookup(&table.adventure, benefits.adventure_level),
                );
                if let Some((score, bp)) = table.rating(dungeon, members, difficulty, elapsed_ms) {
                    self.score = Some(score);
                    credit(&mut self.rating, bp);
                }
                credit(
                    &mut self.black_diamond,
                    lookup(&table.premium, benefits.black_diamond),
                );
                if avatar {
                    credit(&mut self.avatar, benefits.avatar_bp);
                }
                if creature {
                    credit(&mut self.creature, benefits.creature_bp);
                }
                credit(
                    &mut self.guild,
                    benefits.guild_clear_bp.max(benefits.guild_npc_bp),
                );
                credit(&mut self.returning, benefits.returning_bp);
                credit(&mut self.lucky_clear, benefits.lucky_clear_bp);
                if members > 1 {
                    credit(&mut self.lucky_party, benefits.lucky_party_bp);
                }
                credit(&mut self.event_clear, benefits.event_clear_bp);
            }
        }
        let applied = capacity - remaining;
        if applied > 0 {
            role.gain_experience(rules.catalog, applied)?;
        }
        Ok(applied)
    }
}
