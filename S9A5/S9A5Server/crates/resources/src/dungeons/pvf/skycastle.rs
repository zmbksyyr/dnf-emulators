#[cfg(test)]
mod tests {
    use crate::{items::ItemCatalog, pvf::Archive, dungeons::{PvfDungeon, SoloDungeon}};

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_map_scripts_reuse_and_eviction() -> anyhow::Result<()> {
        use super::super::maps::MapCache;
        use std::sync::Arc;

        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path)?;
        let maps = archive.shared_list("list/map.lst")?;
        let [a, b] = [58597, 58598].map(|id| crate::towns::map_path(&maps[&id]));
        let mut cache = MapCache::default();
        archive.take_stats();
        let first = cache.load(&mut archive, [&a, &b, &a].into_iter())?;
        assert_eq!(archive.take_stats().scripts, 2);
        let reused = cache.load(&mut archive, [&a].into_iter())?;
        assert_eq!(archive.take_stats().scripts, 0);
        assert!(Arc::ptr_eq(&first[a.as_str()], &reused[a.as_str()]));
        cache.evict_one();
        let next = cache.load(&mut archive, [&a, &b].into_iter())?;
        assert_eq!(archive.take_stats().scripts, 1);
        assert!(Arc::ptr_eq(&next[a.as_str()], &first[a.as_str()]));
        assert_eq!(next[b.as_str()], first[b.as_str()]);
        assert!(!Arc::ptr_eq(&next[b.as_str()], &first[b.as_str()]));
        let mut scene = super::super::maps::SceneScripts {
            archive: &mut archive,
            cache: &mut cache,
        };
        assert!(Arc::ptr_eq(&scene.read(&b)?, &next[b.as_str()]));
        assert_eq!(scene.archive.take_stats().scripts, 0);
        Ok(())
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_skycastle_draconian_tower_is_repeatable_and_uses_original_experience() {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path).unwrap();
        let mut items = ItemCatalog::parse(b"[]").unwrap();
        items.merge_from_pvf(&mut archive).unwrap();
        let quests = crate::quests::Catalog::load(&mut archive, &items).unwrap();
        let clear = crate::dungeons::ClearExperience::load(&mut archive, &quests).unwrap().unwrap();
        let monster = crate::dungeons::MonsterExperience::load(&mut archive).unwrap().unwrap();
        let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id: 11, town: 40, area: 7, selection: 0, maze: 0,
            drops: Default::default(), clear_experience: None,
        }, &mut items, Some(&clear), Some(&monster)).unwrap();
        assert_eq!(dungeon.story_quest(), None);
        assert!(dungeon.matches_selection(0) && dungeon.matches_selection(185));
        assert!(dungeon.allows_entry(15, &[3160, 3168], &[]));
        assert!(!dungeon.allows_entry(15, &[3160], &[3168]));
        assert!(!dungeon.allows_entry(15, &[3168], &[]));
        assert!(!dungeon.allows_entry(14, &[3160, 3168], &[]));
        assert_eq!(dungeon.rooms[0].map, 58597);
        let mut room = 0;
        for (cell, map) in [([1,4],58598), ([1,3],58599), ([2,3],58601), ([1,3],58599),
            ([1,2],58602), ([1,1],58603), ([1,0],58604), ([2,0],58605)] {
            room = dungeon.destination(room, cell).unwrap();
            assert_eq!(dungeon.rooms[room].map, map);
        }
        let enemies = || dungeon.rooms.iter().flat_map(|room| room.enemies());
        assert_eq!(enemies().count(), 78);
        assert_eq!(enemies().map(|monster| monster.experience).sum::<u32>(), 37_752);
        assert_eq!(dungeon.clear_experience, 7_512);
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_skycastle_3168_keeps_original_route_and_rewarded_cinematic_kill() {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path).unwrap();
        let mut items = ItemCatalog::parse(b"[]").unwrap();
        items.merge_from_pvf(&mut archive).unwrap();
        let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id: 11, town: 40, area: 7, selection: 0, maze: 3,
            drops: Default::default(), clear_experience: None,
        }, &mut items, None, None).unwrap();
        assert_eq!(dungeon.story_quest(), Some(3168));
        assert!(dungeon.matches_selection(185) && dungeon.matches_selection(0));
        assert!(!dungeon.matches_selection(3) && !dungeon.matches_selection(5000));
        assert!(dungeon.allows_entry(15, &[3160], &[3168]));
        assert!(!dungeon.allows_entry(14, &[3160], &[3168]));
        assert!(!dungeon.allows_entry(15, &[], &[3168]));
        assert!(!dungeon.allows_entry(15, &[3160, 3168], &[]));
        assert_eq!(dungeon.rooms[0].map, 57888);
        let mut room = 0;
        for (cell, map) in [([3, 1], 57889), ([3, 0], 57890), ([2, 0], 57891), ([1, 0], 57893), ([0, 0], 57894)] {
            room = dungeon.destination(room, cell).unwrap();
            assert_eq!(dungeon.rooms[room].map, map);
        }
        let actors = &dungeon.rooms.iter().find(|room| room.map == 57890).unwrap().monsters;
        assert_eq!(actors.iter().map(|actor| (actor.template, actor.nonblocking, actor.cinematic_retirement)).collect::<Vec<_>>(),
            [(109011650, true, true), (109014969, false, false)]);
        assert!(dungeon.rooms[room].can_clear_map(57894));
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_skycastle_3169_keeps_original_route_and_boss_retirements() {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path).unwrap();
        let mut items = ItemCatalog::parse(b"[]").unwrap();
        items.merge_from_pvf(&mut archive).unwrap();
        let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id: 12, town: 40, area: 7, selection: 0, maze: 4,
            drops: Default::default(), clear_experience: None,
        }, &mut items, None, None).unwrap();
        assert_eq!(dungeon.story_quest(), Some(3169));
        assert!(dungeon.matches_selection(185) && dungeon.matches_selection(0));
        assert!(!dungeon.matches_selection(3) && !dungeon.matches_selection(5000));
        assert!(dungeon.allows_entry(16, &[3160, 21094], &[3169]));
        assert!(!dungeon.allows_entry(16, &[21094], &[3169]));
        assert!(!dungeon.allows_entry(16, &[3160, 21094, 3169], &[]));
        assert_eq!(dungeon.rooms[0].map, 57903);
        let mut room = 0;
        for (cell, map) in [([1, 1], 57910), ([0, 1], 57906), ([0, 0], 57907), ([1, 0], 57909), ([2, 0], 57911)] {
            room = dungeon.destination(room, cell).unwrap();
            assert_eq!(dungeon.rooms[room].map, map);
        }
        let ending = &dungeon.rooms[room];
        assert_eq!(ending.boss_retirements, [0, 1, 3, 4, 5, 6, 7, 8, 9]);
        assert!(ending.monsters[10].nonblocking && ending.monsters[10].cinematic_retirement);
        assert!(ending.can_clear_map(57911));
    }

    #[test]
    #[ignore = "需要 S9A5_PVF_INPUT 指向本地雾神版本 PVF"]
    fn v50_skycastle_3170_uses_only_its_original_story_maze() {
        let path = std::path::PathBuf::from(std::env::var_os("S9A5_PVF_INPUT").unwrap());
        let mut archive = Archive::open(&path).unwrap();
        let mut items = ItemCatalog::parse(b"[]").unwrap();
        items.merge_from_pvf(&mut archive).unwrap();
        let dungeon = SoloDungeon::from_pvf(&mut archive, &PvfDungeon {
            id: 13, town: 40, area: 7, selection: 0, maze: 2,
            drops: Default::default(), clear_experience: None,
        }, &mut items, None, None).unwrap();
        assert_eq!(dungeon.story_quest(), Some(3170));
        assert!(dungeon.matches_selection(185) && dungeon.matches_selection(0));
        assert!(dungeon.allows_entry(16, &[3160, 3169], &[3170]));
        assert!(!dungeon.allows_entry(16, &[3169], &[3170]));
        assert!(!dungeon.allows_entry(16, &[3160, 3170], &[3171]));
        assert!(!dungeon.allows_entry(15, &[3160, 3169], &[3170]));
        assert_eq!((dungeon.rooms[0].map, dungeon.rooms[0].enemies().count()), (57912, 2));
        let mut room = 0;
        for (cell, map) in [([1, 1], 57914), ([0, 1], 57915), ([0, 0], 57916), ([1, 0], 57917), ([2, 0], 57918)] {
            room = dungeon.destination(room, cell).unwrap();
            assert_eq!(dungeon.rooms[room].map, map);
        }
        let ending = &dungeon.rooms[room];
        assert_eq!(ending.enemies().count(), 5);
        assert_eq!(ending.enemies().filter(|actor| actor.boss).map(|actor| actor.template).collect::<Vec<_>>(), [109015032]);
        assert!(ending.boss_retirements.is_empty() && ending.can_clear_map(57918));
    }
}
