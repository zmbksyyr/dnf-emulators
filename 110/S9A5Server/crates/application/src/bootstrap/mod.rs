mod equipment;
mod import;
mod letters;
mod profile;
mod quests;
mod resource_cache;
use crate::{App, Config, SoloConfig, handlers::accounts::LOCAL_ACCOUNT};
use anyhow::{Context, Result, ensure};
use game::{Repository, Role, shops::Vendor};
use resources::{
    Catalog,
    collection_box,
    dungeons::{ClearExperience, MonsterExperience, SoloDungeon},
    items::ItemCatalog,
    items::account_warehouse,
    pvf::Archive,
    quests::milestones::{MilestoneCatalog, SoloObjective},
};
use wire::Templates;

use std::{collections::BTreeMap, fs, path::Path, sync::Arc};
use store::Database;

/// 账号视图共享启动时的只读数据。单实例测试可独占修改自己的样本。
pub(crate) struct Shared<T>(Arc<T>);

impl<T> std::ops::Deref for Shared<T> {
    type Target = T;

    fn deref(&self) -> &T {
        &self.0
    }
}

#[cfg(test)]
impl<T> std::ops::DerefMut for Shared<T> {
    fn deref_mut(&mut self) -> &mut T {
        Arc::get_mut(&mut self.0).expect("已有其他账号共享测试资源")
    }
}

pub(crate) struct Resources {
    pub(crate) experience: resources::dungeons::ExperienceTables,
    pub(crate) equipment_experience: bool,
    pub(crate) catalog: Catalog,
    pub(crate) items: ItemCatalog,
    pub(crate) milestones: MilestoneCatalog,
    pub(crate) quests: quests::QuestIndex,
    pub(crate) cloister: Option<resources::dungeons::advanced::cloister::Entrance>,
    pub(crate) forest: Option<[resources::dungeons::advanced::forest::Entrance; 2]>,
    pub(crate) ispins: Option<resources::dungeons::advanced::ispins::Entrance>,
    pub(crate) warpath: Option<resources::dungeons::advanced::warpath::Entrance>,
    pub(crate) gaebolg: Option<resources::dungeons::advanced::gaebolg::Entrance>,
    pub(crate) library: Option<resources::dungeons::library::Library>,
    pub(crate) lost_land: Option<resources::dungeons::lost_land::Entrance>,
    pub(crate) scriptorium: Option<resources::dungeons::scriptorium::Scriptorium>,
    pub(crate) white_cloud: Option<[resources::dungeons::advanced::Entrance; 3]>,
    pub(crate) solidaris: Option<[resources::dungeons::advanced::Entrance; 3]>,
    pub(crate) solidaris_routes: [Option<resources::dungeons::advanced::solidaris::Route>; 3],
    pub(crate) classic_advanced: BTreeMap<u32, [resources::dungeons::advanced::Entrance; 3]>,
    pub(crate) noblesse: Option<[resources::dungeons::advanced::noblesse::Entrance; 3]>,
    pub(crate) synopses: BTreeMap<u32, u32>,
    pub(crate) mist: Option<resources::dungeons::advanced::mist::Entrance>,
    pub(crate) storm_entrances: Vec<resources::dungeons::storm::Entrance>,
    pub(crate) account_warehouse_rules: Option<account_warehouse::Catalog>,
    pub(crate) cash_shop: Option<resources::cash_shop::Catalog>,
    pub(crate) collection_boxes: Option<collection_box::Catalog>,
    pub(crate) gift_boxes: resources::items::gift_boxes::Catalog,
    pub(crate) vendor: Option<Vendor>,
    pub(crate) town_shops: resources::shops::Catalog,
    pub(crate) equipment: equipment::EquipmentRules,
    pub(crate) solo_dungeons: BTreeMap<u32, Vec<SoloDungeon>>,
    pub(crate) bakal: Option<resources::dungeons::advanced::bakal::Entrance>,
    pub(crate) borderline_admission: Option<resources::dungeons::advanced::borderline::Admission>,
    pub(crate) arbitrator_menu: Option<resources::dungeons::arbitrator::Menu>,
    // 只存副本编号和路线下标，入口共享同一份迷宫与房间定义。
    routes_by_region: BTreeMap<(u32, u32), Vec<(u32, usize)>>,
    pub(crate) tutorials: resources::tutorial::Catalog,
    #[cfg(debug_assertions)]
    pub(crate) light: bool,
    pub(crate) starter_weapons: BTreeMap<(u8, u8), u32>,
}

impl Resources {
    pub(crate) fn routes_in(&self, region: (u32, u32)) -> impl Iterator<Item = &SoloDungeon> {
        self.routes_by_region
            .get(&region)
            .into_iter()
            .flatten()
            .map(|(id, index)| &self.solo_dungeons[id][*index])
    }
}

pub fn prepare(input: &Path, out: &Path) -> Result<()> {
    let catalog = resources::prepare(input)?;
    fs::write(out, serde_json::to_vec(&catalog)?)?;
    Ok(())
}

impl App {
    pub fn open(database: &Path, catalog: Option<&Path>) -> Result<Self> {
        Self::from_config(&Config {
            database: database.into(),
            catalog: catalog.map(Path::to_path_buf),
            ..Config::default()
        })
    }

    pub fn from_config(config: &Config) -> Result<Self> {
        Self::load(config, |_, _| Ok(Vec::new()), false)
    }

    pub(crate) fn load(
        config: &Config,
        initial_roles: impl FnOnce(
            &Catalog,
            &BTreeMap<(u8, u8), u32>,
        ) -> Result<Vec<(Role, Option<u32>)>>,
        isolated_routes: bool,
    ) -> Result<Self> {
        Ok(Self::load_observed(config, initial_roles, isolated_routes, None, None)?.0)
    }

    pub fn from_config_observed(
        config: &Config,
        report: &mut dyn FnMut(crate::diagnostics::Startup),
    ) -> Result<Self> {
        Ok(Self::local_accounts(config, report)?.0)
    }

    /// 仅在启动时按本机配置装配。各入口固定使用自己的账号仓储。
    pub fn local_accounts(
        config: &Config,
        report: &mut dyn FnMut(crate::diagnostics::Startup),
    ) -> Result<(Self, Option<Self>)> {
        Self::load_observed(config, |_, _| Ok(Vec::new()), false, Some(report), None)
    }

    fn load_observed(
        config: &Config,
        initial_roles: impl FnOnce(
            &Catalog,
            &BTreeMap<(u8, u8), u32>,
        ) -> Result<Vec<(Role, Option<u32>)>>,
        isolated_routes: bool,
        report: Option<&mut dyn FnMut(crate::diagnostics::Startup)>,
        import_database: Option<Database>,
    ) -> Result<(Self, Option<Self>)> {
        if config.secondary.is_some() {
            config.validate_local_accounts()?;
        }
        if let Some(policy) = config.mail_policy {
            anyhow::ensure!(policy.lifetime_seconds > 0 && policy.gold_percent <= 100,
                "玩家信件有效期或邮费比例无效");
            policy.postage(0, i32::MAX as u32)?;
            policy.postage(10, i32::MAX as u32)?;
        }
        let mode = config.resource_mode(cfg!(any(debug_assertions, test)), isolated_routes)?;
        if report.is_none() {
            eprintln!("resource mode={mode}");
        }
        let mut profile = profile::Timings::new(
            report,
            config.logging.level == crate::diagnostics::Level::Trace,
        );
        if config.pvf.is_some() {
            profile.begin("pvf_open");
        }
        let cache_dir = resource_cache::Cache::directory(config);
        let (mut archive, digest) = if let Some(pvf) = &config.pvf {
            let (archive, digest) = Archive::open_with_digest(&pvf.path, cache_dir.is_some())?;
            (Some(archive), digest)
        } else {
            (None, None)
        };
        if config.pvf.is_some() {
            profile.mark("pvf_open");
        }
        profile.begin("cache");
        profile.cache(if cache_dir.is_some() && digest.is_some() {
            "enabled"
        } else if std::env::var_os("DNF_RESOURCE_CACHE").is_some() {
            "unavailable"
        } else {
            "disabled"
        });
        let mut cache = resource_cache::Cache::open(cache_dir, digest);
        profile.mark("cache");
        if let Some(archive) = &mut archive {
            profile.begin("index");
            cache.prepare_index(archive);
            profile.cache_result("index", cache.status("index"));
            profile.resources("index", Some(archive));
        }
        profile.begin("careers");
        let c: Catalog = if let Some(archive) = &mut archive {
            match cache.catalog() {
                Some(c) => c,
                None => {
                    resources::prepare_pvf(archive).context("读取 PVF 职业、技能与幽暗岛目录")?
                }
            }
        } else {
            #[cfg(any(debug_assertions, test))]
            match &config.catalog {
                Some(path) => serde_json::from_slice(&fs::read(path)?)?,
                None => {
                    serde_json::from_slice(include_bytes!("../../../../resources/catalog.json"))?
                }
            }
            #[cfg(not(any(debug_assertions, test)))]
            anyhow::bail!("Release 需要配置 pvf.path");
        };
        c.validate()?;
        cache.publish_catalog(&c);
        profile.count(c.jobs.len());
        profile.cache_result("careers", cache.status("careers"));
        profile.resources("careers", archive.as_mut());
        let mut items = ItemCatalog::default();
        let (account_warehouse_rules, town_shops, native_quests, quest_rewards) = if let Some(archive) =
            &mut archive
        {
            profile.begin("equipment");
            if let Some(restored) = cache.restore(archive) {
                items = restored;
            } else {
                items.merge_from_pvf(archive).context("读取 PVF 装备目录")?;
                cache.publish(&items);
            }
            profile.count(items.definitions().len());
            profile.cache_result("equipment", cache.status("equipment"));
            profile.resources("equipment", Some(archive));
            profile.begin("quests_shops");
            let (quests, rewards) = items.load_quests(archive).context("读取 PVF 任务目录与奖励道具")?;
            items.register_system_mail_gifts(archive).context("读取 PVF 系统单件礼盒目录")?;
            let mut shops = resources::shops::Catalog::load(archive).context("读取 PVF 城镇商店")?;
            shops.prepare_airship(archive, &quests).context("读取 PVF 飞船通讯器")?;
            (
                account_warehouse::Catalog::load(archive).context("读取 PVF 账号金库档位")?,
                shops,
                quests,
                rewards,
            )
        } else {
            profile.begin("quests_shops");
            (
                None,
                resources::shops::Catalog::fixture(),
                resources::quests::Catalog::default(),
                ItemCatalog::default(),
            )
        };
        profile.count(native_quests.definitions().len());
        let synopses = archive.as_mut().map(resources::quests::load_synopses)
            .transpose()?.unwrap_or_default();
        profile.resources("quests_shops", archive.as_mut());
        profile.begin("workshop");
        let equipment = equipment::EquipmentRules::load(archive.as_mut(), &mut items)?;
        let collection_boxes = archive.as_mut().map(collection_box::Catalog::load).transpose()?.flatten();
        let gift_boxes = archive.as_mut().map(|source| items.prepare_gift_boxes(source))
            .transpose()?.unwrap_or_default();
        let cash_shop = archive.as_mut().and_then(|archive| {
            optional_entrance(&mut profile, "cash_shop", resources::cash_shop::Catalog::load(archive))
        });
        if let (Some(source), Some(boxes)) = (archive.as_mut(), collection_boxes.as_ref()) {
            items.prepare_collection_box_items(source, boxes).context("装配收集箱实物目录")?;
        }
        profile.resources("workshop", archive.as_mut());
        profile.begin("dungeons");
        let use_native_routes = archive.is_some() && !isolated_routes;
        let sources = match &config.solo_dungeon {
            Some(SoloConfig::Routes(routes)) => routes.as_slice(),
            Some(single) => std::slice::from_ref(single),
            None => &[],
        };
        ensure!(
            sources.len() <= wire::solo::MAX_PERMISSION_ROUTES,
            "离线副本目录超过选图列表容量"
        );
        let clear_experience = if !c.experience.is_empty() && (use_native_routes
            || sources.iter().any(|source| matches!(source, SoloConfig::Pvf(source) if source.clear_experience.is_none())))
        {
            archive.as_mut().map(|archive| ClearExperience::load(archive, &native_quests)).transpose()?.flatten()
        } else {
            None
        };
        let monster_experience = if !c.experience.is_empty()
            && (use_native_routes
                || sources
                    .iter()
                    .any(|source| matches!(source, SoloConfig::Pvf(_))))
        {
            archive
                .as_mut()
                .map(MonsterExperience::load)
                .transpose()?
                .flatten()
        } else {
            None
        };
        let experience = archive
            .as_mut()
            .map(resources::dungeons::ExperienceTables::load)
            .transpose()?
            .unwrap_or_default();
        let benefits = if config.dungeon_benefits.is_empty() {
            None
        } else {
            Some(Arc::new(game::dungeons::benefits::Schedule::new(
                &config.dungeon_benefits,
                &experience,
            )?))
        };
        let mut solo_dungeons = BTreeMap::<u32, Vec<SoloDungeon>>::new();
        let mut loader = archive.as_mut().map(|archive| {
            resources::dungeons::DungeonLoader::new(
                archive,
                clear_experience.as_ref(),
                monster_experience.as_ref(),
            )
        });
        if let Some(loader) = loader.as_mut().filter(|_| use_native_routes) {
            let discovered = loader.discover(&mut items)?;
            profile.skipped(loader.skipped_count());
            let mut selections = BTreeMap::<_, std::collections::BTreeSet<_>>::new();
            for route in &discovered {
                selections
                    .entry((route.town, route.area))
                    .or_default()
                    .insert(route.id);
            }
            for (region, ids) in &selections {
                if ids.len() > wire::solo::MAX_PERMISSION_ROUTES {
                    profile.skipped(1);
                    if profile.details() {
                        eprintln!("跳过入口 {:?}，{} 个副本超过选图容量", region, ids.len());
                    }
                }
            }
            for route in discovered {
                if selections[&(route.town, route.area)].len() <= wire::solo::MAX_PERMISSION_ROUTES
                {
                    solo_dungeons.entry(route.id).or_default().push(route);
                }
            }
        }
        profile.count(solo_dungeons.len());
        profile.resources("dungeons", loader.as_mut().map(|loader| loader.archive()));
        profile.begin("tutorial");
        #[cfg(debug_assertions)]
        let light = profile::light(config)?;
        #[cfg(not(debug_assertions))]
        let light = false;
        let tutorials = if let Some(loader) = loader.as_mut().filter(|_| !light) {
            let mut catalog = resources::tutorial::Catalog::load(loader.archive())?;
            let mut opened = std::collections::BTreeSet::new();
            let mut attempted = std::collections::BTreeSet::new();
            for route in catalog
                .routes()
                .filter(|route| attempted.insert(route.dungeon))
            {
                match loader.tutorial(route, &mut items) {
                    Ok(dungeon) if !solo_dungeons.contains_key(&route.dungeon) => {
                        solo_dungeons.insert(route.dungeon, vec![dungeon]);
                        opened.insert(route.dungeon);
                    }
                    Ok(_) => {
                        profile.skipped(1);
                        if profile.details() {
                            eprintln!("跳过教程 {}，编号与正式副本冲突", route.dungeon);
                        }
                    }
                    Err(error) => {
                        profile.skipped(1);
                        if profile.details() {
                            eprintln!("跳过教程 {}: {error:#}", route.dungeon);
                        }
                    }
                }
            }
            profile.count(opened.len());
            catalog.retain(|route| opened.contains(&route.dungeon));
            catalog
        } else {
            resources::tutorial::Catalog::default()
        };
        profile.resources("tutorial", loader.as_mut().map(|loader| loader.archive()));
        profile.begin("archive_release");
        // Only append explicit debug data after the native catalog and routes have been built.
        #[cfg(any(debug_assertions, test))]
        let milestones = {
            if config.items.is_some()
                && let Some(loader) = &mut loader
            {
                loader.reset_items();
            }
            config.debug_content(&mut items)?
        };
        #[cfg(not(any(debug_assertions, test)))]
        let milestones = MilestoneCatalog::default();
        if let Some(vendor) = &config.vendor {
            ensure!(
                !town_shops.has_shop(vendor.shop),
                "调试商店 {} 与原生商店冲突",
                vendor.shop
            );
        }
        let native_ids: std::collections::BTreeSet<_> = if sources.is_empty() {
            Default::default()
        } else {
            solo_dungeons.keys().copied().collect()
        };
        for source in sources {
            let dungeon = match source {
                SoloConfig::File(path) => {
                    let bytes = fs::read(path).with_context(|| path.display().to_string())?;
                    SoloDungeon::parse(&bytes, &items)
                        .with_context(|| path.display().to_string())?
                }
                SoloConfig::Pvf(source) => loader
                    .as_mut()
                    .context("普通副本需要原始 PVF")?
                    .configured(source, &mut items)
                    .with_context(|| {
                        format!("读取 PVF 普通副本 {} 迷宫 {}", source.id, source.maze)
                    })?,
                SoloConfig::Routes(_) => anyhow::bail!("单人副本配置应为平面列表"),
            };
            ensure!(
                dungeon.clear_experience == 0 || !c.experience.is_empty(),
                "副本 {} 配置了结算经验，但缺少累计经验表",
                dungeon.id
            );
            ensure!(
                !native_ids.contains(&dungeon.id),
                "调试副本 {} 与原生副本冲突",
                dungeon.id
            );
            if !solo_dungeons.contains_key(&dungeon.id) {
                let occupied = solo_dungeons
                    .values()
                    .filter(|routes| {
                        routes.iter().any(|r| {
                            r.tutorial.is_none() && (r.town, r.area) == (dungeon.town, dungeon.area)
                        })
                    })
                    .count();
                ensure!(
                    occupied < wire::solo::MAX_PERMISSION_ROUTES,
                    "副本 {} 所在区域超过选图列表容量",
                    dungeon.id
                );
            }
            let variants = solo_dungeons.entry(dungeon.id).or_default();
            ensure!(
                variants.iter().all(|route| route.maze != dungeon.maze),
                "单人副本 {} 迷宫 {} 重复",
                dungeon.id,
                dungeon.maze
            );
            ensure!(
                variants
                    .first()
                    .is_none_or(|route| route.shares_entrance(&dungeon)),
                "单人副本 {} 的迷宫入口不一致",
                dungeon.id
            );
            variants.push(dungeon);
        }
        let borderline_admission = loader.as_mut().and_then(|loader| {
            optional_entrance(&mut profile, "borderline", loader.borderline_admission().map(Some))
        });
        let lost_land = loader.as_mut().and_then(|loader| {
            optional_entrance(&mut profile, "lost_land", loader.lost_land_entrance().map(Some))
        });
        let cloister = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "cloister", d.cloister_entrance())
        });
        let forest = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "forest", d.forest_entrances().map(Some))
        });
        let ispins = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "ispins", d.ispins_entrance())
        });
        let warpath = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "warpath", d.warpath_entrance().map(Some))
        });
        let bakal = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "bakal", d.bakal_entrance().map(Some))
        });
        let gaebolg = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "gaebolg", d.gaebolg_entrance())
        });
        let mut classic_advanced = BTreeMap::new();
        if let Some(d) = loader.as_mut() {
            use resources::dungeons::advanced::Kind;
            for (name, kind) in [("dusk", Kind::Dusk), ("castle", Kind::Castle), ("meister", Kind::Meister)] {
                let entries = (|| Ok(Some([
                    d.advanced_entrance(kind, 0)?,
                    d.advanced_entrance(kind, 1)?,
                    d.advanced_entrance(kind, 2)?,
                ])))();
                if let Some(entries) = optional_entrance(&mut profile, name, entries) {
                    classic_advanced.insert(entries[0].dungeon, entries);
                }
            }
        }
        let noblesse = loader.as_mut().and_then(|d| {
            let entries = (|| Ok(Some([
                d.noblesse_entrance(0)?,
                d.noblesse_entrance(1)?,
                d.noblesse_entrance(2)?,
            ])))();
            optional_entrance(&mut profile, "noblesse", entries)
        });
        let mist = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "mist", d.mist_curtain().map(Some))
        });
        let library = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "library", d.library_entrance().map(Some))
        });
        let scriptorium = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "scriptorium", d.scriptorium_entrance().map(Some))
        });
        let white_cloud = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "white_cloud", d.white_sea_entrances(
                resources::dungeons::advanced::Kind::WhiteCloudValley,
            ).map(Some))
        });
        let solidaris = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "solidaris", d.white_sea_entrances(
                resources::dungeons::advanced::Kind::Solidaris,
            ).map(Some))
        });
        let solidaris_routes = std::array::from_fn(|difficulty| {
            let d = loader.as_mut().filter(|_| solidaris.is_some())?;
            optional_entrance(&mut profile, "solidaris route", d.solidaris(difficulty as u8).map(Some))
        });
        let storm_entrances = loader.as_mut().and_then(|d| {
            optional_entrance(&mut profile, "storm", d.storm_entrances().map(Some))
        }).unwrap_or_default();
        let arbitrator_menu = loader.as_mut().filter(|_| {
            use_native_routes
                && !solo_dungeons.contains_key(&resources::dungeons::arbitrator::MENU_DUNGEON)
        }).and_then(|loader| match loader.arbitrator_menu() {
            Ok(menu) => Some(menu),
            Err(error) => {
                if profile.details() {
                    eprintln!("跳过仲裁者菜单：{error:#}");
                }
                None
            }
        });
        drop(loader);
        drop(archive);
        profile.mark("archive_release");
        profile.begin("milestones");
        for entry in milestones.definitions() {
            ensure!(
                native_quests.by_progress_id(entry.id).is_none(),
                "进度编号 {} 与 PVF 任务冲突",
                entry.id
            );
            if let Some(id) = entry.client_quest {
                ensure!(
                    native_quests.get(id).is_none(),
                    "调试任务 {id} 与 PVF 任务冲突"
                );
            }
            ensure!(
                entry.experience == 0 || !c.experience.is_empty(),
                "任务 {} 配置了经验，但缺少累计经验表",
                entry.id
            );
            let Some(objective) = entry.solo else {
                continue;
            };
            let variants = solo_dungeons
                .get(&objective.dungeon())
                .with_context(|| format!("进度 {} 缺少对应的单人副本", entry.id))?;
            if let SoloObjective::Kill { monster, .. } = objective {
                ensure!(
                    quests::has_kill_target(variants, monster),
                    "进度 {} 的怪物不在副本路线内",
                    entry.id
                );
            }
            if let SoloObjective::ClearMap { map, .. } = objective {
                ensure!(
                    variants
                        .iter()
                        .flat_map(|dungeon| &dungeon.rooms)
                        .any(|room| room.can_clear_map(map)),
                    "进度 {} 的有效目标地图不在副本路线内",
                    entry.id
                );
            }
        }
        profile.count(milestones.definitions().len());
        profile.mark("milestones");
        profile.begin("validation");
        let mut routes_by_region = BTreeMap::<_, Vec<_>>::new();
        for (&id, routes) in &solo_dungeons {
            for (index, route) in routes.iter().enumerate() {
                if route.tutorial.is_none() {
                    routes_by_region
                        .entry((route.town, route.area))
                        .or_default()
                        .push((id, index));
                }
            }
        }
        let wire = Templates::load()?;
        let mut quests = quests::QuestIndex::build(
            native_quests,
            &milestones,
            &solo_dungeons,
            &town_shops,
            &wire,
        )?;
        // 专用入口只引用历史交付记录。已有可接任务或里程碑记录时沿用原索引。
        for id in [
            cloister.as_ref().map(|v| v.guide.quest),
            forest.as_ref().map(|v| v[0].quest),
            ispins.as_ref().map(|v| v.guide.quest),
            warpath.as_ref().map(|v| v.quest),
            bakal.as_ref().map(|v| v.guide.quest),
            gaebolg.as_ref().map(|v| v.quest),
            mist.as_ref().map(|v| v.channel_quest),
            borderline_admission.as_ref().map(|v| v.channel_quest),
            borderline_admission.as_ref().map(|v| v.join_quest),
            borderline_admission.as_ref().map(|v| v.guide_quest),
            library.as_ref().map(|v| v.quest()),
            scriptorium.as_ref().map(|v| v.quest),
        ].into_iter().flatten().chain(
            white_cloud.iter().chain(solidaris.iter())
                .flat_map(|entries| entries.iter().flat_map(|entry| entry.completion_quest_ids()))
        ).chain(
            arbitrator_menu.iter().flat_map(|menu| menu.completion_quest_ids())
        ).chain(
            classic_advanced.values().flat_map(|entries| entries.iter().map(|entry| entry.quest))
        ).chain(
            noblesse.iter().flat_map(|entries| entries.iter().map(|entry| entry.quest))
        ).chain(
            storm_entrances.iter().flat_map(|entry| entry.completion_quest_ids())
        ).chain(
            lost_land.iter().flat_map(|entry| entry.completion_quest_ids())
        ).chain(c.island_entrance.completion_quest_ids()) {
            let Ok(quest) = u16::try_from(id) else { continue };
            let progress = resources::quests::quest_progress_id(quest);
            if !quests.client_quests.contains(&progress)
                && !milestones.definitions().any(|m| m.id == progress || m.client_quest == Some(quest))
            {
                quests.history_only.entry(progress).or_insert(quest);
            }
        }
        items.register_quest_rewards(&quests.native_quests, quest_rewards)?;
        let mut starter_weapons = BTreeMap::new();
        for (&job, career) in &c.jobs {
            for (grow, &weapon) in career.weapons.iter().enumerate() {
                let grow = u8::try_from(grow)?;
                if weapon > 1 && career.supports_creation(grow) {
                    let template = items.register_starter_weapon(job, grow, weapon)?;
                    starter_weapons.insert((job, grow), template);
                }
            }
        }
        if import_database.is_none()
            && let Some(dir) = config
                .database
                .parent()
                .filter(|p| !p.as_os_str().is_empty())
        {
            fs::create_dir_all(dir)?
        }
        if let Some(vendor) = &config.vendor {
            vendor.validate(&items)?;
        }
        profile.mark("validation");
        profile.begin("database");
        let secondary = config.secondary.map(|entry| crate::AccountId(entry.account_id));
        let database = match import_database {
            Some(database) => database,
            None => Database::open_with_secondary(
                &config.database,
                LOCAL_ACCOUNT,
                &initial_roles(&c, &starter_weapons)?,
                config.shared_materials,
                secondary,
                Some(&|assets| assets.relocate_legacy_materials(&items)),
            )?,
        };
        let mut primary = database.bind(LOCAL_ACCOUNT)?;
        let mut secondary = secondary.map(|id| database.bind(id)).transpose()?;
        let skill_milestones = game::skills::discount_milestones(&c);
        if let Some(store) = &mut secondary {
            store.set_skill_milestones(skill_milestones.clone());
        }
        primary.set_skill_milestones(skill_milestones);
        profile.mark("database");
        let equipment_experience = items.definitions().any(|item| item.kill_experience_bp > 0);
        let resources = Arc::new(Resources {
            experience,
            equipment_experience,
            catalog: c,
            items,
            milestones,
            quests,
            cloister,
            forest,
            ispins,
            warpath,
            gaebolg,
            library,
            lost_land,
            scriptorium,
            white_cloud,
            solidaris,
            solidaris_routes,
            classic_advanced,
            noblesse,
            synopses,
            mist,
            storm_entrances,
            account_warehouse_rules,
            cash_shop,
            collection_boxes,
            gift_boxes,
            vendor: config.vendor.clone(),
            town_shops,
            equipment,
            solo_dungeons,
            bakal,
            borderline_admission,
            arbitrator_menu,
            routes_by_region,
            tutorials,
            #[cfg(debug_assertions)]
            light,
            starter_weapons,
        });
        let wire = Arc::new(wire);
        let instance = Arc::new(());
        let mail_notices = Arc::new(std::sync::Mutex::new(Default::default()));
        let view = |db| {
            let mut app = Self {
                instance: Arc::clone(&instance),
                shared_materials: config.shared_materials,
                mail_policy: config.mail_policy,
                mail_notices: Arc::clone(&mail_notices),
                debug_epic_level_top_up: cfg!(any(debug_assertions, test))
                    && config.features.debug_epic_level_top_up,
                debug_epic_fame_top_up: cfg!(any(debug_assertions, test))
                    && config.features.debug_epic_fame_top_up,
                resources: Shared(Arc::clone(&resources)),
                db,
                wire: Shared(Arc::clone(&wire)),
                dungeon_benefits: None,
                asrahan_recruitment: None,
            };
            if let Some(schedule) = benefits.clone() {
                app.set_dungeon_benefits(move |account, character, at| {
                    schedule.at(account, character, at)
                });
            }
            app
        };
        Ok((view(primary), secondary.map(view)))
    }
    pub fn summary(&self) -> Result<String> {
        let counts = format!(
            "{} roles, {} skills, {} dungeons, {} cards, {} wearables",
            self.db.roster()?.len(),
            self.resources
                .catalog
                .jobs
                .values()
                .map(|career| career.skills.len())
                .sum::<usize>(),
            self.resources.catalog.dungeons.len(),
            self.resources.catalog.cards.len(),
            self.resources
                .items
                .definitions()
                .filter(|item| item.client_equipment.is_some())
                .count()
        );
        let (ordinary, tutorials) = self.resources.solo_dungeons.values().flatten().fold(
            (0, 0),
            |(ordinary, tutorials), route| {
                if route.tutorial.is_some() {
                    (ordinary, tutorials + 1)
                } else {
                    (ordinary + 1, tutorials)
                }
            },
        );
        Ok(format!(
            "{counts}\n{ordinary} ordinary routes, {tutorials} tutorial routes"
        ))
    }
}

fn optional_entrance<T>(
    profile: &mut profile::Timings<'_>,
    name: &str,
    result: Result<Option<T>>,
) -> Option<T> {
    result.unwrap_or_else(|error| {
        profile.skipped(1);
        if profile.details() {
            eprintln!("skipped {name} entrance: {error:#}");
        }
        None
    })
}
