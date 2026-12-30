use super::*;

const CONFIG: &str = "contents/2024/asrahanraid/etc/asrahan.etc";
pub const CHANNEL: u8 = 93;
pub const WORLD: u32 = 363;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub struct RoomIdentity {
    pub dungeon: u32,
    pub maze: u8,
    pub map: u32,
    /// DGN 难度序号，与团本难度模式独立。
    pub difficulty: u8,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct Entrance {
    pub waiting: (u32, u32),
    pub return_to: (u32, u32),
    pub minimum_members: u32,
    pub maximum_members: u32,
    pub minimum_level: u8,
    pub guide_dungeon: u32,
    pub channel_fame: u32,
    pub normal_fame: u32,
    pub expert_fame: u32,
    cost: (u32, u32),
}

impl Entrance {
    /// 普通模式入场费用（票模板、数量）。实例期限和可用库存由调用方核对。
    pub fn cost(&self) -> (u32, u32) {
        self.cost
    }
}

/// 仅校验已选中的专用房间资源。它不能决定本阶段可选择哪张图。
pub struct Room {
    identity: RoomIdentity,
    entrance: Entrance,
}

impl Room {
    pub fn identity(&self) -> RoomIdentity {
        self.identity
    }

    pub fn entrance(&self) -> &Entrance {
        &self.entrance
    }
}

fn entry_cost(fields: &[(String, String)], phase: usize) -> Result<(u32, u32)> {
    let [template, quantity] = *integers(fields, "[entry cost]")?.as_slice() else {
        bail!("雾神普通入场费用需要一项票模板和数量");
    };
    ensure!(
        integers(fields, "[/entry cost]")?.is_empty()
            && fields[..phase].windows(2).any(|pair| {
                pair[0].0 == "[entry cost]" && pair[1].0 == "[/entry cost]"
            }),
        "雾神普通入场费用未在阶段前闭合"
    );
    ensure!(
        (template, quantity) == (10356501, 1),
        "雾神普通入场票或数量与本版已确认配置不符"
    );
    Ok((template, quantity))
}

fn phase_directory(fields: &[(String, String)], start: &str, end: &str) -> Result<BTreeSet<u32>> {
    let mut starts = fields
        .iter()
        .enumerate()
        .filter(|(_, (tag, _))| tag == start);
    let (offset, _) = starts.next().context("雾神阶段目录缺失")?;
    ensure!(starts.next().is_none(), "雾神阶段目录重复");
    let tail = &fields[offset + 1..];
    let finish = tail
        .iter()
        .position(|(tag, _)| tag == end)
        .context("雾神阶段目录未闭合")?;
    let mut ids = BTreeSet::new();
    let mut entries = tail[..finish].split(|(tag, _)| tag == "[dungeon info]");
    for entry in entries.by_ref().skip(1) {
        let last = entry
            .iter()
            .position(|(tag, _)| tag == "[/dungeon info]")
            .context("雾神图目录未闭合")?;
        let id = scalar(&entry[..last], "[index]")?;
        ensure!(ids.insert(id), "雾神图目录重复");
    }
    ensure!(!ids.is_empty(), "雾神图目录为空");
    Ok(ids)
}

fn fame(tokens: &[Token]) -> Result<(u32, u32, u32, u32)> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut blocks = fields
        .split(|(tag, _)| *tag == "[specific info]")
        .skip(1)
        .filter(|block| {
            block.iter().any(|(tag, row)| {
                *tag == "[channel kind]"
                    && matches!(*row, [v] if positive(v) == Some(u32::from(CHANNEL)))
            })
        });
    let first = blocks.next().context("雾神频道名望缺失")?;
    ensure!(blocks.next().is_none(), "雾神频道名望重复");
    let end = first
        .iter()
        .position(|(tag, _)| *tag == "[/specific info]")
        .context("雾神频道名望未闭合")?;
    let block = &first[..end];
    ensure!(
        number(block, "[channel kind]")? == u32::from(CHANNEL)
            && !block.iter().any(|(key, _)| *key == "[mode]")
            && values(block, "[/difficult]")?.is_empty()
            && block
                .windows(2)
                .any(|p| p[0].0 == "[difficult]" && p[1].0 == "[/difficult]"),
        "雾神频道或难度范围错误"
    );
    let index = number(block, "[dungeon index]")?;
    let minimum = number(block, "[channel enter min fame]")?;
    let (pairs, rest) = values(block, "[difficult]")?.as_chunks::<2>();
    ensure!(rest.is_empty() && pairs.len() == 2, "雾神名望档位不符");
    let mut requirements = BTreeMap::new();
    for [kind, required] in pairs {
        let name = word(kind).context("雾神名望档名无效")?;
        let value = positive(required).context("雾神名望值无效")?;
        ensure!(
            requirements.insert(name, value).is_none(),
            "雾神名望档位重复"
        );
    }
    let normal = *requirements.get("normal").context("雾神 normal 名望缺失")?;
    let expert = *requirements.get("expert").context("雾神 expert 名望缺失")?;
    ensure!(
        minimum > 0 && index > 0 && normal >= minimum && expert >= minimum,
        "雾神频道名望或图号无效"
    );
    Ok((index, minimum, normal, expert))
}

fn room_identity(dungeon: u32, fields: Fields<'_>) -> Result<(RoomIdentity, u8)> {
    ensure!(
        matches!(values(fields, "[dungeon type]")?, [v] if word(v) == Some("asrahan"))
            && number(fields, "[raid dungeon]")? == 1,
        "非雾神攻坚专用地图"
    );
    let difficulty = u8::try_from(number(fields, "[designate dungeon difficulty]")?)?;
    ensure!(
        number(fields, "[difficulty]")? == u32::from(difficulty),
        "雾神地图难度声明冲突"
    );
    let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]").skip(1);
    let maze = mazes.next().context("雾神地图缺少迷宫")?;
    ensure!(
        mazes.next().is_none()
            && pair(values(maze, "[size]")?) == Some([1, 1])
            && pair(values(maze, "[start map]")?) == Some([0, 0])
            && field(maze, "[quest connection]").is_empty(),
        "非已支持的单格团战地图"
    );
    let [kind, x, y, map] = values(maze, "[map specification]")? else {
        bail!("雾神单格地图编号不完整");
    };
    ensure!(
        word(kind) == Some("map") && coordinates(x, y) == Some([0, 0]),
        "雾神地图坐标无效"
    );
    let map = positive(map).context("雾神地图编号无效")?;
    let level = u8::try_from(number(fields, "[minimum required level]")?)?;
    ensure!(level > 0, "雾神地图等级无效");
    Ok((
        RoomIdentity {
            dungeon,
            maze: 0,
            map,
            difficulty,
        },
        level,
    ))
}

impl DungeonLoader<'_> {
    /// 从当前归档核对外部已授权的选图。只接收两种团本配置共有的单格图。
    pub fn asrahan_room(&mut self, dungeon: u32) -> Result<Room> {
        let fields = text_fields(&self.archive.read_text(CONFIG)?)?;
        let phase = fields
            .iter()
            .position(|(tag, _)| tag == "[phase]")
            .context("雾神阶段缺失")?;
        let header = &fields[..phase];
        let cost = entry_cost(&fields, phase)?;
        ensure!(
            self.archive
                .shared_list("list/stackable.lst")?
                .contains_key(&i32::try_from(cost.0)?),
            "雾神普通入场票未登记"
        );
        let [town, area] = *integers(header, "[waiting room]")?.as_slice() else {
            bail!("雾神候战区定位不完整");
        };
        let minimum_members = scalar(header, "[raid start minimum member]")?;
        let maximum_members = scalar(header, "[raid member max]")?;
        ensure!(
            minimum_members <= maximum_members && area > 0,
            "雾神候战区或人数配置无效"
        );
        let directory = phase_directory(&fields, "[phase]", "[/phase]")?;
        let hard = phase_directory(
            &fields,
            "[raid phase of hardmode]",
            "[/raid phase of hardmode]",
        )?;
        let (guide_dungeon, channel_fame, normal_fame, expert_fame) = fame(
            &self
                .archive
                .read_tokens("etc/dungeonetc/antievilinfo.etc")?,
        )?;
        ensure!(
            directory.contains(&dungeon)
                && hard.contains(&dungeon)
                && directory.contains(&guide_dungeon)
                && hard.contains(&guide_dungeon),
            "地图不属于雾神攻坚共用目录"
        );
        let source = PvfDungeon {
            id: dungeon,
            town,
            area,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let rules = Rules::load(self.archive, &source, &mut self.worlds)?;
        ensure!(rules.gate == WORLD, "雾神候战区世界地图不符");
        // 已观察到放弃后的城镇区域，核对原生存在性；坐标仍由调用方城镇业务确定。
        let return_to = (town, 1);
        let towns = self.archive.shared_list("list/town.lst")?;
        let town_path = towns.get(&i32::try_from(town)?).context("雾神城镇未登记")?;
        let town_tokens = self
            .archive
            .read_tokens(&resource_path("town", town_path))?;
        crate::towns::area(&town_tokens, return_to.1)?;
        let paths = self.archive.shared_list("list/dungeon.lst")?;
        let path = paths
            .get(&i32::try_from(dungeon)?)
            .context("雾神副本未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let (identity, level) = room_identity(dungeon, &sections(&tokens).collect::<Vec<_>>())?;
        let maps = self.archive.shared_list("list/map.lst")?;
        let path = maps
            .get(&i32::try_from(identity.map)?)
            .context("雾神 MAP 未登记")?;
        let map_tokens = self.archive.read_tokens(&crate::towns::map_path(path))?;
        let fields = sections(&map_tokens).collect::<Vec<_>>();
        ensure!(
            matches!(values(&fields, "[dungeon]")?, [v] if positive(v) == Some(dungeon)),
            "MAP 不归属当前雾神副本"
        );
        Ok(Room {
            identity,
            entrance: Entrance {
                waiting: (town, area),
                return_to,
                minimum_members,
                maximum_members,
                minimum_level: rules.minimum_level.max(level),
                guide_dungeon,
                channel_fame,
                normal_fame,
                expert_fame,
                cost,
            },
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn asrahan_entry_cost_requires_confirmed_normal_ticket_and_closed_unique_section() -> Result<()> {
        let parse = |text: &str| -> Result<(u32, u32)> {
            let fields = text_fields(text)?;
            let phase = fields
                .iter()
                .position(|(tag, _)| tag == "[phase]")
                .context("缺少阶段")?;
            entry_cost(&fields, phase)
        };
        let normal = "[ENTRY COST]\n10356501\t1\n[/ENTRY COST]\n[PHASE]\n[/PHASE]";
        assert_eq!(parse(normal)?, (10356501, 1));
        assert_eq!(
            parse(&format!("{normal}\n[HARD ENTRY COST]\n10356502 2\n[/HARD ENTRY COST]"))?,
            (10356501, 1)
        );
        for invalid in [
            "[PHASE]\n[/PHASE]\n[HARD ENTRY COST]\n10356501 1\n[/HARD ENTRY COST]",
            "[ENTRY COST]\n10356502 1\n[/ENTRY COST]\n[PHASE]",
            "[ENTRY COST]\n10356501 0\n[/ENTRY COST]\n[PHASE]",
            "[ENTRY COST]\n10356501 2\n[/ENTRY COST]\n[PHASE]",
            "[ENTRY COST]\n10356501\n[/ENTRY COST]\n[PHASE]",
            "[ENTRY COST]\n10356501 1 10356502 1\n[/ENTRY COST]\n[PHASE]",
            "[ENTRY COST]\n10356501 1\n[PHASE]",
            "[ENTRY COST]\n10356501 1\n[PHASE]\n[/ENTRY COST]",
            "[ENTRY COST]\n10356501 1\n[/ENTRY COST] 2\n[PHASE]",
            "[PHASE]\n[/PHASE]\n[ENTRY COST]\n10356501 1\n[/ENTRY COST]",
            "[ENTRY COST]\n10356501 1\n[/ENTRY COST]\n[ENTRY COST]\n10356502 1\n[/ENTRY COST]\n[PHASE]",
            "[ENTRY COST]\n10356501 1\n[/ENTRY COST]\n[PHASE]\n[ENTRY COST]\n10356501 1\n[/ENTRY COST]",
        ] {
            assert!(parse(invalid).is_err(), "{invalid}");
        }
        Ok(())
    }

    #[test]
    fn asrahan_directory_keeps_modes_and_rejects_duplicate_or_unclosed_entries() -> Result<()> {
        let data = "[phase]\n[dungeon info]\n[index] 11\n[/dungeon info]\n[/phase]
            [raid phase of hardmode]\n[dungeon info]\n[index] 22\n[/dungeon info]\n[/raid phase of hardmode]";
        let fields = text_fields(data)?;
        assert_eq!(
            phase_directory(&fields, "[phase]", "[/phase]")?,
            BTreeSet::from([11])
        );
        assert_eq!(
            phase_directory(
                &fields,
                "[raid phase of hardmode]",
                "[/raid phase of hardmode]"
            )?,
            BTreeSet::from([22])
        );
        for invalid in [
            "[phase]\n[dungeon info]\n[index] 11\n[/phase]",
            "[phase]\n[dungeon info]\n[index] 11\n[/dungeon info]\n[dungeon info]\n[index] 11\n[/dungeon info]\n[/phase]",
            "[phase]\n[dungeon info]\n[index] 11\n[/dungeon info]",
        ] {
            assert!(phase_directory(&text_fields(invalid)?, "[phase]", "[/phase]").is_err());
        }
        Ok(())
    }

    #[test]
    fn asrahan_fame_requires_both_channel_tiers_and_no_mode() -> Result<()> {
        let text = |kind, value: &str| Token {
            kind,
            value: 0,
            text: Some(value.into()),
        };
        let tag = |key| text(3, key);
        let n = |value| Token {
            kind: 0,
            value,
            text: None,
        };
        let rows = vec![
            tag("[specific info]"),
            tag("[dungeon index]"),
            n(2),
            tag("[channel kind]"),
            n(93),
            tag("[channel enter min fame]"),
            n(5),
            tag("[difficult]"),
            text(6, "normal"),
            n(5),
            text(6, "expert"),
            n(8),
            tag("[/difficult]"),
            tag("[/specific info]"),
        ];
        assert_eq!(fame(&rows)?, (2, 5, 5, 8));
        for i in [8, 10] {
            let mut low = rows.clone();
            low[i] = n(4);
            assert!(fame(&low).is_err());
        }
        let mut scoped = rows.clone();
        scoped.splice(3..3, [tag("[mode]"), n(1)]);
        assert!(fame(&scoped).is_err());
        let mut incomplete = rows;
        incomplete.remove(11);
        assert!(fame(&incomplete).is_err());
        Ok(())
    }

    #[test]
    #[ignore = "需要本版原始资源"]
    fn v50_asrahan_room_uses_raid_directory_native_location_and_map_owner() -> Result<()> {
        let mut archive = Archive::open(std::path::Path::new(&std::env::var("S9A5_PVF_INPUT")?))?;
        let mut loader = DungeonLoader::new(&mut archive, None, None);
        let room = loader.asrahan_room(100003657)?;
        assert_eq!(
            room.identity(),
            RoomIdentity {
                dungeon: 100003657,
                maze: 0,
                map: 100010466,
                difficulty: 4
            }
        );
        let entrance = room.entrance();
        assert_eq!(entrance.cost(), (10356501, 1));
        assert_eq!((entrance.waiting, entrance.return_to), ((186, 2), (186, 1)));
        assert_eq!(
            (
                entrance.minimum_members,
                entrance.maximum_members,
                entrance.minimum_level
            ),
            (1, 12, 110)
        );
        assert_eq!(
            (
                entrance.guide_dungeon,
                entrance.channel_fame,
                entrance.normal_fame,
                entrance.expert_fame
            ),
            (100003667, 58087, 58087, 63800)
        );
        assert_ne!(room.identity().dungeon, entrance.guide_dungeon);
        let source = PvfDungeon {
            id: room.identity().dungeon,
            town: entrance.waiting.0,
            area: entrance.waiting.1,
            selection: 0,
            maze: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let Err(error) = loader.configured(&source, &mut ItemCatalog::default()) else {
            panic!("雾神攻坚不应走普通入口");
        };
        assert_eq!(error.to_string(), "高级图需要专用入口，不能按普通迷宫装配");
        assert!(loader.asrahan_room(100003689).is_err());
        assert!(loader.asrahan_room(100003307).is_err());
        Ok(())
    }
}
