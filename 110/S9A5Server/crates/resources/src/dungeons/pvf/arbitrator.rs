//! 均衡仲裁者。迷宫、末房封印门与天平两阶段共同确定一次有效清场。
use super::*;
use crate::dungeons::FatigueRule;

type Fields<'a> = &'a [(&'a str, &'a [Token])];

fn one<'a>(fields: Fields<'a>, key: &str) -> Result<&'a [Token]> {
    let mut found = fields.iter().filter(|(tag, _)| *tag == key);
    let (_, row) = found.next().with_context(|| format!("仲裁者缺少 {key}"))?;
    ensure!(found.next().is_none(), "仲裁者声明重复 {key}");
    Ok(row)
}

fn single(fields: Fields<'_>, key: &str) -> Result<u32> {
    let [v] = one(fields, key)? else {
        bail!("仲裁者 {key} 需要一个编号")
    };
    positive(v).with_context(|| format!("仲裁者 {key} 数值无效"))
}

fn validate_type(fields: Fields<'_>) -> Result<()> {
    ensure!(
        matches!(one(fields,"[dungeon type]")?,[kind] if word(kind)==Some("arbitrator"))
            && single(fields, "[hell dungeon]")? == 1
            && one(fields, "[disable clear reward]")?.is_empty()
            && one(fields, "[no experience monster and result]")?.is_empty()
            && one(fields, "[enter limit anti evil]")?.is_empty(),
        "副本类型或结算与仲裁者不符"
    );
    Ok(())
}

/// 两处原生共用选图入口。权限仅供展示，不能建立付费战局。
pub const MENU_DUNGEON: u32 = 100003305;
pub const MENU_REGION: (u32, u32) = (78, 0);
pub const MENU_REGIONS: [(u32, u32); 2] = [MENU_REGION, (174, 1)];

pub struct Menu {
    entrances: [Option<Rules>; 2],
    minimum_level: u8,
    minimum_fame: u32,
    maximum_difficulty: u8,
}

impl Menu {
    fn entrance(&self, region: (u32, u32)) -> Option<&Rules> {
        let index = MENU_REGIONS.iter().position(|&candidate| candidate == region)?;
        self.entrances[index].as_ref()
    }

    pub fn supports_region(&self, region: (u32, u32)) -> bool {
        self.entrance(region).is_some()
    }

    /// 两处入口使用各自的城镇及世界地图任务历史。
    pub fn completion_quest_ids(&self) -> impl Iterator<Item = u32> + '_ {
        self.entrances.iter().flatten().flat_map(|rules| {
            rules.town_quests.completed.iter()
                .chain(&rules.town_quests.completed_any)
                .chain(&rules.town_quests.closed)
                .chain(&rules.dungeon_quests)
                .copied()
        })
    }

    /// 原飞船菜单查询继续使用其独立的入口条件。
    pub fn permission(
        &self,
        level: u8,
        completed: &[u32],
        active: &[u32],
        fame: u32,
    ) -> Option<(u32, u8)> {
        self.permission_at(MENU_REGION, level, completed, active, fame)
    }

    pub fn permission_at(
        &self,
        region: (u32, u32),
        level: u8,
        completed: &[u32],
        active: &[u32],
        fame: u32,
    ) -> Option<(u32, u8)> {
        let entrance = self.entrance(region)?;
        (level >= self.minimum_level.max(entrance.minimum_level) && fame >= self.minimum_fame
            && entrance.allows(completed, active))
            .then_some((MENU_DUNGEON, self.maximum_difficulty))
    }
}

fn menu_difficulty(fields: Fields<'_>) -> Result<u8> {
    let levels = one(fields, "[difficulty level]")?;
    ensure!(
        matches!(levels, [first, second, tail @ ..] if tail.len() == 3
            && first.kind == 0 && first.value == 1
            && second.kind == 0 && matches!(second.value, 0 | 1)
            && tail.iter().all(|flag| flag.kind == 0 && flag.value == 0)),
        "仲裁者菜单难度不属于已验证的连续档位"
    );
    Ok(levels[1].value as u8)
}

/// 首领和天平目标由末房的两阶段组指定，不能由普通怪的击杀代替。
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Pillar {
    pub map: u32,
    pub object: u32,
    pub leader: u32,
    pub target: u32,
}

impl Pillar {
    fn layout(maze: Fields<'_>) -> Result<(u32, u32)> {
        let seal = pair(one(maze, "[seal door pos]")?).context("仲裁者封印门位置缺失")?;
        ensure!(
            single(maze, "[arbitrator]")? == 1
                && !maze.iter().any(|(k, _)| *k == "[quest connection]")
                && pair(one(maze, "[boss map]")?) == Some(seal),
            "仲裁者需要独立迷宫的末房封印门"
        );
        let [target, count] = one(maze, "[hunt boss]")? else {
            bail!("仲裁者清场条件不完整")
        };
        ensure!(positive(count) == Some(1), "仲裁者清场目标数量无效");
        Ok((
            single(maze, "[seal door map index]")?,
            positive(target).context("仲裁者目标无效")?,
        ))
    }

    fn phases(row: &[Token]) -> Result<(u32, [u32; 2])> {
        let [id, x, y, z, n, open, first, a, i, second, b, j, end] = row else {
            bail!("仲裁者需要两阶段柱子")
        };
        ensure!(
            x.kind == 0
                && y.kind == 0
                && z.kind == 0
                && positive(n) == Some(1)
                && word(open) == Some("[hellparty]")
                && word(end) == Some("[/hellparty]")
                && positive(i) == Some(1)
                && positive(j) == Some(2)
                && positive(a) == Some(100)
                && positive(b) == Some(100),
            "仲裁者阶段顺序或权重不符"
        );
        let first = positive(first).context("仲裁者首领分组无效")?;
        let second = positive(second).context("仲裁者天平分组无效")?;
        ensure!(first != second, "仲裁者重复使用分组");
        Ok((positive(id).context("仲裁者场景对象无效")?, [first, second]))
    }

    fn actors(tokens: &[Token], groups: [u32; 2]) -> Result<[u32; 2]> {
        let fields = sections(tokens).collect::<Vec<_>>();
        let mut result = [None; 2];
        for (at, &(key, raw)) in fields.iter().enumerate() {
            if key != "[group index]" {
                continue;
            }
            let [id] = raw else { continue };
            let Some(index) = groups.iter().position(|n| positive(id) == Some(*n)) else {
                continue;
            };
            let Some([("[group]", [kind, actor, rank]), ("[/group]", [])]) =
                fields.get(at + 1..at + 3)
            else {
                bail!("仲裁者目标分组不完整");
            };
            ensure!(
                word(kind) == Some("A")
                    && rank.kind == 0
                    && rank.value == [0, 3][index]
                    && result[index].is_none(),
                "仲裁者目标分组重复或类型错误"
            );
            result[index] = Some(positive(actor).context("仲裁者目标怪物无效")?);
        }
        let [Some(first), Some(second)] = result else {
            bail!("仲裁者缺少有效的阶段怪物")
        };
        Ok([first, second])
    }

    fn read(loader: &mut DungeonLoader<'_>, maze: Fields<'_>) -> Result<Self> {
        let (map, target) = Self::layout(maze)?;
        let maps = loader.archive.shared_list("list/map.lst")?;
        let name = maps
            .get(&i32::try_from(map)?)
            .context("仲裁者封印门地图未登记")?;
        let path = crate::towns::map_path(name).to_lowercase();
        let mut scene = maps::SceneScripts {
            archive: loader.archive,
            cache: &mut loader.preparation.maps,
        };
        let tokens = scene.read(&path)?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        let (object, groups) = Self::phases(one(&fields, "[special passive object]")?)?;
        let objects = scene.archive.shared_list("list/passiveobject.lst")?;
        let name = objects
            .get(&i32::try_from(object)?)
            .context("仲裁者场景对象未登记")?;
        scene
            .archive
            .read_tokens(&resource_path("passiveobject", name))?;
        let table = scene.archive.read_tokens("etc/hellparty.etc")?;
        let [leader, finish] = Self::actors(&table, groups)?;
        ensure!(
            finish == target && leader != target,
            "仲裁者第二阶段与清场目标不符"
        );
        Ok(Self {
            map,
            object,
            leader,
            target,
        })
    }

    pub(super) fn place(
        &self,
        map: u32,
        basis: u8,
        monsters: &BTreeMap<i32, String>,
        actors: &mut Vec<Monster>,
    ) -> Result<()> {
        ensure!(
            self.map == map
                && actors.iter().all(|actor| !actor.boss
                    && !actor.ai_character
                    && actor.template != self.target
                    && actor.template != self.leader),
            "仲裁者封印门或首领冲突"
        );
        for template in [self.leader, self.target] {
            ensure!(
                monsters.contains_key(&i32::try_from(template)?),
                "仲裁者怪物未登记"
            );
            actors.push(Monster {
                ordinal: u32::try_from(actors.len())?,
                template,
                level: basis,
                boss: template == self.target,
                champion: false,
                ai_character: false,
                nonblocking: false,
                cinematic_retirement: false,
                experience: 0,
                deferred_parent: None,
                drops: Box::default(),
            });
        }
        Ok(())
    }
}

const GAUGE_PATH: &str = "contents/2023/arbitrator/etc/arbitrator.cos";

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Gauge {
    pub quest: u32,
    pub threshold: u32,
    pub maximum: u32,
    pub base: u32,
    steps: Vec<u32>,
}

impl Gauge {
    fn parse(text: &str) -> Result<Self> {
        let after = |key: &str| -> Result<&str> {
            let (_, rest) = text
                .split_once(key)
                .with_context(|| format!("天平参数缺少 {key}"))?;
            ensure!(!rest.contains(key), "天平参数重复 {key}");
            Ok(rest)
        };
        let number = |key: &str| -> Result<u32> {
            let n = after(key)?
                .lines()
                .next()
                .context("天平数值缺失")?
                .trim()
                .parse::<u32>()?;
            ensure!(n > 0, "天平数值无效");
            Ok(n)
        };
        let quest = number("[arbitrator quest index]")?;
        let threshold = number("[arbitrator guide line value]")?;
        let maximum = number("[arbitrator max value]")?;
        let base = number("[arbitrator base rising value]")?;
        let (rates, _) = after("[arbitrator random rates]")?
            .split_once("[/arbitrator random rates]")
            .context("天平倍率未闭合")?;
        let mut steps = Vec::new();
        for rate in rates.split_whitespace() {
            let value = (rate.parse::<f64>()? * f64::from(base)).round();
            ensure!(value >= 1.0 && value <= f64::from(maximum), "天平增量无效");
            steps.push(value as u32);
        }
        ensure!(
            threshold <= maximum && !steps.is_empty(),
            "天平范围或增量无效"
        );
        Ok(Self {
            quest,
            threshold,
            maximum,
            base,
            steps,
        })
    }

    pub fn steps(&self) -> &[u32] {
        &self.steps
    }
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Pass {
    pub template: u32,
    pub quantity: u32,
    pub fatigue_free: bool,
    pub consume: bool,
    pub usable: bool,
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Requirements {
    pub difficulty: u8,
    pub pillar: Pillar,
    pub gauge: Gauge,
    pub cost: u32,
    pub materials: Vec<u32>,
    pub passes: Vec<Pass>,
}

impl SoloDungeon {
    pub fn arbitrator(&self) -> Option<&Requirements> {
        self.entrance.arbitrator.as_deref()
    }
}

fn bag_material(items: &ItemCatalog, id: u32) -> bool {
    items.get(id).is_ok_and(|item| {
        matches!(item.bag_page, Some(crate::items::BagPage::Materials))
            && item.client_material == Some(id)
            && item.epic_period_days.is_none()
            && item.max_stack > 0
    })
}

fn permanent_pass(tags: Fields<'_>) -> bool {
    !tags.iter().any(|(tag, row)| match *tag {
        "[expiration date]" => true,
        "[usable period]" => !matches!(*row, [n] if n.kind == 0 && n.value == 0),
        _ => false,
    })
}

/// -5 指雾核通道。仅展开主材料直接声明的替代品，合成原料不等同于可直接支付。
fn mist(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Vec<u32>> {
    const CORE: u32 = 10345004;
    let index = archive.shared_list("list/stackable.lst")?;
    let path = index.get(&(CORE as i32)).context("仲裁者雾核未登记")?;
    let tokens = archive.read_tokens(&resource_path("stackable", path))?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    let mut materials = vec![CORE];
    for id in field(&fields, "[alternative materials]") {
        let id = positive(id).context("仲裁者替代材料无效")?;
        ensure!(!materials.contains(&id), "仲裁者替代材料重复");
        materials.push(id);
    }
    items.prepare_reward_items(
        archive,
        materials.iter().copied().collect(),
        &mut None,
        false,
    )?;
    ensure!(bag_material(items, CORE), "雾核不能用于仲裁者");
    materials.retain(|id| bag_material(items, *id));
    Ok(materials)
}

fn read_passes(archive: &mut Archive, items: &mut ItemCatalog) -> Result<Vec<Pass>> {
    let tokens = archive.read_tokens("etc/freepassitem.etc")?;
    let fields = sections(&tokens).collect::<Vec<_>>();
    let stackables = archive.shared_list("list/stackable.lst")?;
    let mut passes = Vec::new();
    let mut ids = BTreeSet::new();
    for (name, fatigue_free) in [
        ("[arbitrator freepass item]", false),
        ("[fatigue free arbitrator freepass item]", true),
    ] {
        let (triples, rest) = one(&fields, name)?.as_chunks::<3>();
        ensure!(rest.is_empty(), "仲裁者通行证字段缺列");
        for [id, quantity, consume] in triples {
            let template = positive(id).context("仲裁者通行证编号无效")?;
            let quantity = positive(quantity).context("仲裁者通行证数量无效")?;
            ensure!(
                ids.insert(template) && consume.kind == 0 && matches!(consume.value, 0 | 1),
                "仲裁者通行证重复或消耗标记无效"
            );
            let path = stackables.get(&id.value).context("仲裁者通行证未登记")?;
            let pass = archive.read_tokens(&resource_path("stackable", path))?;
            let tags = sections(&pass).collect::<Vec<_>>();
            ensure!(
                matches!(one(&tags,"[stackable type]")?,[kind,v] if word(kind)==Some("[material]")&&v.kind==0&&v.value==0),
                "仲裁者通行证类型不符"
            );
            // 已登记物品也需按原始声明拒绝期限券，不能借目录缓存绕过期限校验。
            let usable = permanent_pass(&tags);
            passes.push(Pass {
                template,
                quantity,
                fatigue_free,
                consume: consume.value == 1,
                usable,
            });
        }
    }
    let candidates = passes
        .iter()
        .filter(|p| p.usable)
        .map(|p| p.template)
        .collect();
    items.prepare_reward_items(archive, candidates, &mut None, false)?;
    for pass in &mut passes {
        pass.usable &= bag_material(items, pass.template);
    }
    Ok(passes)
}

impl DungeonLoader<'_> {
    /// 分别读取两个原生门区的资格。无需装配地图、材料、通行证或结算。
    pub fn arbitrator_menu(&mut self) -> Result<Menu> {
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list.get(&(MENU_DUNGEON as i32)).context("仲裁者副本未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        validate_type(&fields)?;
        ensure!(
            !advanced::dedicated(&fields)
                && fields.iter().any(|(tag, _)| *tag == "[maze info]")
                && fields.iter().all(|(tag, row)| *tag != "[quest connection]" || row.is_empty()),
            "仲裁者菜单不能绑定剧情或其他专用入口"
        );
        let minimum_level = u8::try_from(single(&fields, "[minimum required level]")?)?;
        let [first, second] = MENU_REGIONS.map(|(town, area)| -> Result<Rules> {
            let source = PvfDungeon {
                id: MENU_DUNGEON,
                town,
                area,
                selection: 0,
                maze: 0,
                drops: Default::default(),
                clear_experience: None,
            };
            let entrance = Rules::load(self.archive, &source, &mut self.worlds)?;
            ensure!(entrance.active_quests.is_empty() && entrance.maze_quest.is_none(),
                "仲裁者菜单不能使用剧情入口");
            Ok(entrance)
        });
        let entrances = match (first, second) {
            (Ok(first), Ok(second)) => [Some(first), Some(second)],
            (Ok(first), Err(_)) => [Some(first), None],
            (Err(_), Ok(second)) => [None, Some(second)],
            (Err(error), Err(_)) => return Err(error.context("两处仲裁者菜单入口均不可用")),
        };
        Ok(Menu {
            minimum_level,
            minimum_fame: harlem::all_difficulty_fame(self.archive, MENU_DUNGEON)?,
            maximum_difficulty: menu_difficulty(&fields)?,
            entrances,
        })
    }

    /// 从指定的原生门区和迷宫装配离线副本。普通自动选图不发布此入口。
    pub fn arbitrator(
        &mut self,
        source: &PvfDungeon,
        difficulty: u8,
        items: &mut ItemCatalog,
    ) -> Result<SoloDungeon> {
        ensure!(
            source.selection == 0 && source.drops.is_empty() && source.clear_experience.is_none(),
            "仲裁者不能覆盖入口或奖励"
        );
        let mut entrance = Rules::load(self.archive, source, &mut self.worlds)?;
        let list = self.archive.shared_list("list/dungeon.lst")?;
        let path = list
            .get(&i32::try_from(source.id)?)
            .context("仲裁者副本未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        validate_type(&fields)?;
        let levels = one(&fields, "[difficulty level]")?;
        ensure!(
            levels.len() == 5
                && levels
                    .get(usize::from(difficulty))
                    .is_some_and(|v| positive(v) == Some(1)),
            "仲裁者所选难度未开放"
        );
        let [kind, count] = one(&fields, "[hell party required item count add]")? else {
            bail!("仲裁者入场材料声明无效")
        };
        ensure!(kind.kind == 0 && kind.value == -5, "缺少仲裁者入场材料类别");
        let cost = positive(count).context("仲裁者入场材料数量无效")?;
        ensure!(
            single(&fields, "[minimum required level]")? > 0
                && matches!(
                    FatigueRule::read(&fields, source.maze),
                    FatigueRule::Start {
                        minimum: Some(_),
                        ..
                    }
                ),
            "仲裁者入场等级或疲劳未确定"
        );
        let maze = fields
            .split(|(k, _)| *k == "[maze info]")
            .nth(1 + usize::from(source.maze))
            .context("仲裁者迷宫不存在")?;
        let pillar = Pillar::read(self, maze)?;
        let gauge = Gauge::parse(&self.archive.read_text(GAUGE_PATH)?)?;
        ensure!(
            self.archive
                .shared_list("list/quest.lst")?
                .contains_key(&i32::try_from(gauge.quest)?),
            "仲裁者天平任务未登记"
        );
        let minimum_fame = harlem::all_difficulty_fame(self.archive, source.id)?;
        let materials = mist(self.archive, items)?;
        let passes = read_passes(self.archive, items)?;
        entrance.arbitrator = Some(Box::new(Requirements {
            difficulty,
            pillar,
            gauge,
            cost,
            materials,
            passes,
        }));
        let mut dungeon = SoloDungeon::read_pvf(
            self.archive,
            source,
            items,
            &mut self.preparation,
            None,
            entrance,
            Some(&fields),
        )?;
        dungeon.minimum_fame = minimum_fame;
        Ok(dungeon)
    }
}

#[cfg(test)]
mod tests;
