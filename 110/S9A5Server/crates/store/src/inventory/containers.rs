use anyhow::Result;
use game::inventory::Container;

pub(super) fn restore(code: u8) -> Result<Container> {
    Ok(match code {
        0 => Container::Bag,
        1 => Container::Worn,
        2 => Container::Warehouse,
        3 => Container::Avatar,
        4 => Container::Pet,
        5 => Container::Talisman,
        6 => Container::Rune,
        7 => Container::MountedRune,
        8 => Container::Jade,
        9 => Container::Medal,
        10 => Container::Shortcut,
        11 => Container::AccountWarehouse,
        12 => Container::SharedMaterial,
        n => anyhow::bail!("未知物品容器 {n}"),
    })
}

pub(super) fn character_code(container: Container) -> u8 {
    match container {
        Container::Bag => 0,
        Container::Worn => 1,
        Container::Warehouse => 2,
        Container::Avatar => 3,
        Container::Pet => 4,
        Container::Talisman => 5,
        Container::Rune => 6,
        Container::MountedRune => 7,
        Container::Jade => 8,
        Container::Medal => 9,
        Container::Shortcut => 10,
        Container::AccountWarehouse | Container::SharedMaterial => {
            unreachable!("account item was saved separately")
        }
    }
}
