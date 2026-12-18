use crate::Role;
use crate::inventory::{Assets, Position, RUNE_CAPACITY};
use anyhow::{Context, Result, ensure};
use resources::items::{ItemCatalog, TALISMAN_SOCKET_COLORS, TALISMAN_WORN_START};

impl Assets {
    pub fn mount_rune(
        &mut self,
        catalog: &ItemCatalog,
        role: &Role,
        socket: u8,
        source: u8,
        template: u32,
    ) -> Result<()> {
        let target = Position::mounted_rune(socket.into())?;
        ensure!(self.index(target).is_none(), "该符文孔已有符文");
        let talisman = self
            .index(Position::worn(u16::from(TALISMAN_WORN_START + socket / 3))?)
            .context("该位置尚未穿戴护石")?;
        ensure!(
            catalog.get(self.items[talisman].template)?.is_talisman(),
            "目标装备不是护石"
        );
        let index = self
            .index(Position::rune(source.into())?)
            .context("符文槽为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        ensure!(
            definition.client_material == Some(template)
                && definition.rune_color == Some(TALISMAN_SOCKET_COLORS[usize::from(socket % 3)])
                && item.metadata.is_null()
                && item.quantity <= definition.max_stack
                && definition.can_wear(role.level, role.job, role.grow, |_| false),
            "符文或护石孔位不匹配"
        );
        if item.quantity == 1 {
            self.items[index].position = target;
        } else {
            let mut mounted = item.clone();
            mounted.id = self.next_item_id;
            mounted.origin_character = self.character;
            self.next_item_id = mounted.id.checked_add(1).context("物品编号耗尽")?;
            mounted.quantity = 1;
            mounted.position = target;
            self.take(index, 1)?;
            self.items.push(mounted);
        }
        Ok(())
    }

    pub fn remove_rune(&mut self, catalog: &ItemCatalog, socket: u8) -> Result<()> {
        let index = self
            .index(Position::mounted_rune(socket.into())?)
            .context("符文孔为空")?;
        let item = &self.items[index];
        let definition = catalog.get(item.template)?;
        ensure!(
            definition.rune_color.is_some() && item.quantity == 1,
            "符文实例无效"
        );
        if let Some(stack) = self.items.iter().position(|entry| {
            entry.position.container == crate::inventory::Container::Rune
                && entry.template == item.template
                && entry.metadata == item.metadata
                && entry.quantity < definition.max_stack
        }) {
            self.items[stack].quantity += 1;
            self.take(index, 1)?;
        } else {
            let position = (0..RUNE_CAPACITY)
                .map(|slot| Position {
                    container: crate::inventory::Container::Rune,
                    slot,
                })
                .find(|&position| self.index(position).is_none())
                .context("符文背包空间不足")?;
            self.items[index].position = position;
        }
        Ok(())
    }

    pub(crate) fn return_talisman_runes(&mut self, catalog: &ItemCatalog, slot: u16) -> Result<()> {
        let first = (u8::try_from(slot)? - TALISMAN_WORN_START) * 3;
        for socket in first..first + 3 {
            if self.index(Position::mounted_rune(socket.into())?).is_some() {
                self.remove_rune(catalog, socket)?;
            }
        }
        Ok(())
    }
}
