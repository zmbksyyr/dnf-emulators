use anyhow::{Result, ensure};

pub type AccountOptions = [u8; 510];
pub type CharacterOptions = [u8; 1024];
pub type QuickChat = [u8; 300];
pub const QUICK_CHAT_SLOTS: usize = 2;
pub const HOTKEY_MAX_BYTES: usize = 1399;

pub fn validate_quick_chat_slot(slot: u8) -> Result<()> {
    ensure!(usize::from(slot) < QUICK_CHAT_SLOTS, "快捷聊天槽位无效");
    Ok(())
}

pub fn validate_hotkey_options(hotkeys: &[u8]) -> Result<()> {
    ensure!((1..=HOTKEY_MAX_BYTES).contains(&hotkeys.len()), "热键设置长度不符");
    Ok(())
}
