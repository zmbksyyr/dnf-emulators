use super::*;

#[test]
fn scriptorium_static_wave_parser_rejects_invalid_counts_and_repeated_maps() -> Result<()> {
    let data = "[scriptorium info]\n[map index] 1\n[wave]\n3 2\n5 4\n[/wave]\n[/scriptorium info]";
    let result = floors(&text_fields(data)?)?;
    assert_eq!(
        result,
        [Floor {
            map: 1,
            waves: vec![BTreeMap::from([(3, 2), (5, 4)])]
        }]
    );
    for bad in ["3", "3 0", "0 2", "3 2 3 4", "3 -1", "3 word"] {
        assert!(wave(bad).is_err());
    }
    let repeated = format!("{data}\n{data}");
    assert!(floors(&text_fields(&repeated)?).is_err());
    assert!(floors(&text_fields(&data.replace("[/wave]", ""))?).is_err());
    assert!(floors(&text_fields(&data.replace("[/scriptorium info]", ""))?).is_err());
    Ok(())
}

#[test]
#[ignore = "需要本版原始资源"]
fn v50_scriptorium_native_resources_verify_entrance_waves_and_ordinary_isolation() -> Result<()> {
    let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
    let mut loader = DungeonLoader::new(&mut archive, None, None);
    let config = PvfDungeon {
        id: 100003899,
        town: 184,
        area: 2,
        selection: 0,
        maze: 0,
        drops: Default::default(),
        clear_experience: None,
    };
    let resource = loader.scriptorium(&config)?;
    assert_eq!(
        (
            resource.dungeon,
            resource.gate(),
            resource.quest,
            resource.minimum_level,
            resource.minimum_fame
        ),
        (100003899, 374, 22581, 110, 46203)
    );
    assert_eq!(
        resource.fatigue,
        FatigueRule::Start {
            minimum: None,
            cost: 30
        }
    );
    assert_eq!(
        resource.ticket,
        Ticket {
            template: 10354987,
            quantity: 1,
            condition: 1
        }
    );
    assert_eq!(
        (resource.start_map, resource.clear_map),
        (100011876, 100011880)
    );
    assert_eq!(
        resource
            .floors
            .iter()
            .map(|floor| floor.map)
            .collect::<Vec<_>>(),
        (100011876..=100011880).collect::<Vec<_>>()
    );
    assert_eq!(resource.auxiliary_maps, [100011881, 100011882, 100011883]);
    for floor in &resource.floors {
        assert_eq!(floor.waves.len(), 4);
        assert!(floor.waves.iter().all(|wave| wave.len() == 2));
        assert_eq!(
            floor
                .waves
                .iter()
                .flat_map(|wave| wave.values())
                .sum::<u32>(),
            66
        );
        assert_eq!(floor.waves[0].values().sum::<u32>(), 6);
    }
    assert!(resource.wave(resource.auxiliary_maps[0], 0).is_none());
    assert!(resource.wave(resource.start_map, 4).is_none());
    assert_eq!((resource.ssr.len(), resource.sssr.len()), (1, 2));
    assert_ne!(resource.dreamy, resource.dreamy_no_reward);
    assert!(resource.allows(184, 2, 374, 110, 46203, &[22581], &[]));
    assert!(!resource.allows(184, 2, 374, 110, 46202, &[22581], &[]));
    assert!(!resource.allows(184, 2, 374, 110, 46203, &[], &[22581]));
    assert!(
        loader
            .configured(&config, &mut ItemCatalog::default())
            .is_err()
    );
    let mut wrong = config;
    wrong.id = 100004006;
    assert!(loader.scriptorium(&wrong).is_err());
    wrong.id = 100004455;
    assert!(loader.scriptorium(&wrong).is_err());
    Ok(())
}
