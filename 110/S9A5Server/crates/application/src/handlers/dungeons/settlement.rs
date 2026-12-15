use crate::{App, session::Session};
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
                crate::projection::dungeons::settlement(run.started, end).into()
            }
            69 if run.can_confirm_result() => vec![a(69, [1])],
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
                vec![solo_result::card_ack(op, true)]
            }
            72 => {
                ensure!(run.can_confirm_result(), "结果请求无效");
                let [action, card] = solo::result_choice(body)?;
                let mut packets = vec![a(op, [1, action, card])];
                if action == 1 {
                    packets.extend(self.exit_solo(catalog)?);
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
        let after = next.solo.as_ref().context("缺少结算战局")?;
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
        }
        Ok(())
    }
}
