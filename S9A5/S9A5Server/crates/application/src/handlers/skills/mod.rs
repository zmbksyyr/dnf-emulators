use crate::session::Session;
use anyhow::Result;
use game::Repository;
use resources::Catalog;
use wire::{
    Packet,
    builders::skills,
    parsers::skills::{changes, shortcut},
};

impl Session {
    pub(crate) fn skill_request(
        &mut self,
        id: u16,
        op: u16,
        b: &[u8],
        db: &impl Repository,
        c: &Catalog,
    ) -> Result<Vec<Packet>> {
        let out = match op {
            28 => {
                let (from, to) = crate::diagnostics::parsed(shortcut(b))?;
                self.role = Some(db.change(id, |r| {
                    r.bind(c, from, to)?;
                    Ok(r.clone().into())
                })?);
                vec![skills::moved(from, to)]
            }
            29 => {
                let changes = crate::diagnostics::parsed(changes(b))?;
                let (packet, role) = db.change(id, |r| {
                    r.learn(c, &changes)?;
                    let reply = skills::learned(r, c, &changes)?;
                    Ok((reply, r.clone().into()))
                })?;
                self.role = Some(role);
                vec![packet]
            }
            _ => unreachable!(),
        };
        Ok(out)
    }
}
