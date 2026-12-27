//! 服务器授予的副本经验权益。保留已过期的时段，允许按清场时间结算。
use super::experience::Benefits;
use crate::accounts::AccountId;
use anyhow::{Result, ensure};
use resources::dungeons::ExperienceTables;
use serde::Deserialize;
use std::collections::BTreeMap;

#[derive(Clone, Copy, Deserialize, PartialEq)]
#[serde(rename_all = "snake_case")]
enum Kind {
    GrowthContract,
    PcRoom,
    BlackDiamond,
    Adventure,
}

#[derive(Clone, Copy, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct Grant {
    account_id: u16,
    character_id: Option<u16>,
    starts_at: u64,
    expires_at: u64,
    kind: Kind,
    tier: u8,
}

pub struct Schedule(BTreeMap<AccountId, Vec<Grant>>);

impl Schedule {
    pub fn new(grants: &[Grant], tables: &ExperienceTables) -> Result<Self> {
        let mut accounts = BTreeMap::<_, Vec<Grant>>::new();
        for (index, &grant) in grants.iter().enumerate() {
            ensure!(
                grant.account_id != 0
                    && grant.character_id != Some(0)
                    && grant.starts_at < grant.expires_at,
                "副本权益第 {} 项的归属或时段无效",
                index + 1
            );
            let rates = match grant.kind {
                Kind::GrowthContract => &tables.growth,
                Kind::PcRoom | Kind::BlackDiamond => &tables.premium,
                Kind::Adventure => {
                    ensure!(
                        grant.character_id.is_none(),
                        "冒险团等级必须授予账号，第 {} 项指定了角色",
                        index + 1
                    );
                    &tables.adventure
                }
            };
            ensure!(
                rates.contains_key(&grant.tier),
                "副本权益第 {} 项缺少对应的经验档位",
                index + 1
            );
            let entries = accounts.entry(AccountId(grant.account_id)).or_default();
            ensure!(
                !entries.iter().any(|old| {
                    old.kind == grant.kind
                        && old.tier != grant.tier
                        && old.starts_at < grant.expires_at
                        && grant.starts_at < old.expires_at
                        && (old.character_id.is_none()
                            || grant.character_id.is_none()
                            || old.character_id == grant.character_id)
                }),
                "副本权益第 {} 项与已有同类档位重叠",
                index + 1
            );
            entries.push(grant);
        }
        Ok(Self(accounts))
    }

    pub fn at(&self, account: AccountId, character: u16, at: u64) -> Benefits {
        let mut result = Benefits::default();
        if let Some(entries) = self.0.get(&account) {
            for grant in entries {
                if grant.character_id.is_some_and(|id| id != character)
                    || !(grant.starts_at..grant.expires_at).contains(&at)
                {
                    continue;
                }
                match grant.kind {
                    Kind::GrowthContract => result.growth_contract = Some(grant.tier),
                    Kind::PcRoom => result.pc_room = Some(grant.tier),
                    Kind::BlackDiamond => result.black_diamond = Some(grant.tier),
                    Kind::Adventure => result.adventure_level = Some(grant.tier),
                }
            }
        }
        result
    }
}
