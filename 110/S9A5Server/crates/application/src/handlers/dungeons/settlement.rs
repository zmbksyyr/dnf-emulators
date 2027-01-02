use crate::{
    App,
    session::{Scene, Session, SoloRetry},
};
use anyhow::{Context, Result, ensure};
use game::{Repository, dungeons::Run};
use resources::dungeons::SoloDungeon;
use wire::{Packet, a, solo, solo_result};

impl App {
    pub(super) fn check_solo_result(&self, character: Option<u16>, run: &Run) -> Result<()> {
        let character = character.context("缺少结算角色")?;
        let current = self.db.solo_run(character, run.dungeon_id())?;
        ensure!(
            current.is_some_and(|r| r.id == run.id && r.can_confirm_result()),
            "当前角色的已结算战局已变化"
        );
        Ok(())
    }

    pub(super) fn solo_result(
        &self,
        next: &mut Session,
        op: u16,
        body: &[u8],
        definition: &SoloDungeon,
    ) -> Result<Option<Vec<Packet>>> {
        let run = next.solo.as_mut().context("缺少当前副本")?;
        if matches!(op, 46 | 69..=71 | 1426) {
            // 武斗大会同样由 C46 结算，但不接受普通翻牌命令。
            ensure!(
                definition.tutorial.is_none()
                    && definition
                        .rooms
                        .get(run.room)
                        .is_some_and(|room| op == 46 || room.tournament.is_none()),
                "当前副本没有普通结算"
            );
            if run.can_confirm_result() {
                // 首次 C46 由战局写事务复核。重发和空奖单确认不写库，也不能只信旧会话。
                self.check_solo_result(next.selected, run)?;
            }
        }
        let packets = match op {
            46 => {
                let end = run.settle(definition)?;
                // 有通关收益时，等候选分项入账再生成结果，不能用清场前的账本。
                if definition.clear_reward(run.difficulty) == 0 {
                    crate::projection::dungeons::settlement(run, definition, end, &run.experience)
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
                ensure!(run.can_confirm_result(), "当前没有可确认的结算");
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
            1426 => {
                wire::checked(body, 0)?;
                ensure!(
                    next.scene == Scene::Solo && run.can_confirm_result(),
                    "当前没有可确认的结算"
                );
                // 跳过界面是单向报告，领取仍由原结算流程独立处理。
                crate::diagnostics::route("card_skip");
                vec![]
            }
            72 => {
                ensure!(run.can_confirm_result(), "结果请求无效");
                let [action, option] = solo::result_choice(body)?;
                let mut packets = vec![a(op, [1, action, option])];
                if action == 1 {
                    let difficulty = run.difficulty;
                    packets.extend(next.exit_solo(&self.resources.catalog)?);
                    if option == 0
                        && definition.tutorial.is_none()
                        && definition.story_quest().is_none()
                    {
                        next.solo_retry = Some(SoloRetry {
                            character: next.selected.context("缺少再次挑战角色")?,
                            dungeon: definition.id,
                            maze: definition.maze,
                            difficulty,
                        });
                    }
                } else {
                    // 离场由删除存档的事务复核。预览没有写事务，须检查是否仍是本局。
                    self.check_solo_result(next.selected, run)?;
                    crate::diagnostics::route("echo_reply");
                }
                packets
            }
            _ => return Ok(None),
        };
        Ok(Some(packets))
    }

    pub(super) fn award_solo_clear(
        &self,
        next: &mut Session,
        before: &Run,
        experience: u32,
        packets: &mut Vec<Packet>,
    ) -> Result<()> {
        let character = next.selected.context("缺少结算角色")?;
        let definition = self.frozen_solo_route(before).context("缺少结算副本配置")?;
        let routes = (!before.settled && next.channel == 11 && next.at_solo_result())
            .then(|| self.solo_routes_here(next, None));
        let after = next.solo.as_mut().context("缺少结算战局")?;
        let at = after.cleared.context("缺少清场时间")?;
        if before.settled {
            let role = self.db.get(character)?;
            packets.extend(crate::projection::dungeons::settlement(
                before,
                definition,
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
            let (inspect, award) = self.battle_award(
                character, at, false, &mut next.epic_fame_floor, routes, [reward],
            );
            let (role, updates) =
                self.db
                    .settle_solo(character, before, after, inspect, |role, ledger, worn, quests| {
                        let growth = award(role, ledger, worn, quests)?;
                        let mut result =
                            Vec::from(crate::projection::dungeons::settlement(before, definition, at, ledger));
                        result.extend(growth);
                        Ok(result)
                    })?;
            next.refresh_role(role);
            packets.extend(updates);
        }
        Ok(())
    }
}
