use anyhow::{Result, ensure};

pub type AccountOptions = [u8; 510];
pub type CharacterOptions = [u8; 1024];
pub type QuickChat = [u8; 300];
pub const QUICK_CHAT_SLOTS: usize = 2;

pub fn validate_quick_chat_slot(slot: u8) -> Result<()> {
    ensure!(usize::from(slot) < QUICK_CHAT_SLOTS, "快捷聊天槽位无效");
    Ok(())
}
