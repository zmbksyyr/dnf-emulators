use crate::{Packet, protocol::from_hex, u16at};
use anyhow::{Context, Result, ensure};
use serde::Deserialize;
use std::collections::BTreeMap;

#[derive(Deserialize)]
pub struct Templates {
    pub channels: BTreeMap<u8, Channel>,
    pub characters: Vec<CharacterTemplate>,
    #[serde(deserialize_with = "from_hex")]
    pub roster: Vec<u8>,
    pub login_aux: Vec<Packet>,
}
impl Templates {
    pub fn load() -> Result<Self> {
        serde_json::from_slice(include_bytes!("../../../../resources/v50-wire.json"))
            .context("读取协议模板")
    }

    pub fn character(&self, id: u16) -> Result<&CharacterTemplate> {
        id.checked_sub(1)
            .and_then(|index| self.characters.get(usize::from(index)))
            .context("缺少角色协议资料")
    }

    pub fn role_template(&self, role: &game::Role) -> Result<&CharacterTemplate> {
        self.character(if role.created { 1 } else { role.id })
    }
}
#[derive(Deserialize)]
pub struct Channel {
    #[serde(deserialize_with = "from_hex")]
    pub bootstrap: Vec<u8>,
    #[serde(deserialize_with = "from_hex")]
    pub login: Vec<u8>,
}
#[derive(Deserialize)]
pub struct CharacterTemplate {
    pub select: Vec<Packet>,
    pub town: Vec<Packet>,
}

pub fn capacity(templates: &Templates) -> Result<u16> {
    u16at(&templates.roster, 3)
}
pub fn known_completed(body: &[u8]) -> Result<Vec<u32>> {
    let count = usize::try_from(crate::u32at(body, 0)?)?;
    ensure!(body.len() == 4 + count * 4, "任务完成基础包长度不符");
    Ok(body[4..]
        .as_chunks::<4>()
        .0
        .iter()
        .copied()
        .map(u32::from_le_bytes)
        .collect())
}
