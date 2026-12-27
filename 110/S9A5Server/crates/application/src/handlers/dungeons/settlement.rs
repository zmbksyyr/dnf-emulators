use crate::{
    App,
    session::{Session, SoloRetry},
};
use anyhow::{Context, Result, ensure};
use game::{Repository, dungeons::Run};
use resources::{Catalog, dungeons::SoloDungeon};
use wire::{Packet, a, solo, solo_result};

impl Session {
    pub(super) fn solo_result(
        &mut self,
        op: u16,
        body: &[u8],
        definition: &SoloDungeon,
        catalog: &Catalog,
    ) -> Result<Option<Vec<Packet>>> {
        let run = self.solo.as_mut().context("缺少当前副本")?;
        let packets = match op {
            46 => {
                let end = run.settle(definition)?;
                // 有通关收益时，等候选分项入账再生成结果，不能用清场前的账本。
                if definition.clear_reward(run.difficulty) == 0 {
                    crate::projection::dungeons::settlement(run.started, end, &run.experience)
                        .into()
                } else {
                    Vec::new()
                }
            }
            69 if run.can_confirm_result() => {
                crate::diagnostics::route("fixed_reply");
                vec![a(69, [1])]
            }
            70 | 71 => {
                ensure!(
                    definition.tutorial.is_none() && run.can_confirm_result(),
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
                crate::diagnostics::route("fixed_reply");
                vec![solo_result::card_ack(op, true)]
            }
            72 => {
                ensure!(run.can_confirm_result(), "结果请求无效");
                let [action, option] = solo::result_choice(body)?;
                let mut packets = vec![a(op, [1, action, option])];
                if action == 1 {
                    let difficulty = run.difficulty;
                    packets.extend(self.exit_solo(catalog)?);
                    if option == 0
                        && definition.tutorial.is_none()
                        && definition.story_quest().is_none()
                    {
                        self.solo_retry = Some(SoloRetry {
                            character: self.selected.context("缺少再次挑战角色")?,
                            dungeon: definition.id,
                            maze: definition.maze,
                            difficulty,
                        });
                    }
                } else {
                    crate::diagnostics::route("echo_reply");
                }
                packets
            }
            _ => return Ok(None),
        };
        Ok(Some(packets))
    }
}

impl App {
    pub(super) fn award_solo_clear(
        &self,
        next: &mut Session,
        before: &Run,
        experience: u32,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        let character = next.selected.context("缺少结算角色")?;
        let after = next.solo.as_mut().context("缺少结算战局")?;
        let at = after.cleared.context("缺少清场时间")?;
        let started = after.started;
        if before.settled {
            let role = self.db.get(character)?;
            packets.extend(crate::projection::dungeons::settlement(
                started,
                at,
                &after.experience,
            ));
            packets.extend(crate::projection::experience::experience(
                &role,
                &self.resources.catalog,
                false,
            )?);
            next.refresh_role(role);
        } else {
            let reward = game::dungeons::experience::Reward::Clear {
                base: experience,
                dungeon: after.dungeon_id(),
                difficulty: after.difficulty,
                elapsed_ms: at.saturating_sub(after.started).saturating_mul(1000),
                members: 1,
            };
            let (inspect, award) = self.battle_award(character, at, &mut next.epic_fame_floor, [reward]);
            let (role, updates) =
                self.db
                    .settle_solo(character, before, after, inspect, |role, ledger, worn, quests| {
                        let growth = award(role, ledger, worn, quests)?;
                        let mut result =
                            Vec::from(crate::projection::dungeons::settlement(started, at, ledger));
                        result.extend(growth);
                        Ok(result)
                    })?;
            next.refresh_role(role);
            packets.extend(updates);
        }
        Ok(())
    }
}
