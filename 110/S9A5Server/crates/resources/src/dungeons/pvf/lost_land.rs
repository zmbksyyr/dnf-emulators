//! 遗忘之地入口资料，独立于迷宫及探索状态。
use super::*;
use crate::dungeons::FatigueRule;

const DUNGEON: u32 = 4000;
const NPC: u32 = 146;

pub struct Entrance {
    pub region: (u32, u32),
    pub dungeon: u32,
    pub npc: u32,
    pub daily_limit: u8,
    pub minimum_level: u8,
    rules: Rules,
}

impl Entrance {
    pub fn gate(&self) -> u32 {
        self.rules.gate
    }

    pub fn completion_quest_ids(&self) -> impl Iterator<Item = u32> + '_ {
        // 城镇本身的阶段任务由 town_history_quests 注册。
        self.rules.dungeon_quests.iter().copied()
    }

    pub fn matches_request(
        &self,
        region: (u32, u32),
        npc: u32,
        gate: u32,
        dungeon: u32,
        difficulty: u8,
        members: u8,
    ) -> bool {
        region == self.region
            && npc == self.npc
            && gate == self.gate()
            && dungeon == self.dungeon
            && difficulty == 0
            && members == 1
    }

    /// 已知静态角色条件。每日剩余次数由实际入场账本核对。
    pub fn meets_role_requirements(
        &self,
        towns: &crate::shops::Catalog,
        level: u8,
        completed: &[u32],
        active: &[u32],
    ) -> bool {
        level >= self.minimum_level
            && self.rules.allows(completed, active)
            && towns.has_quest_npc(self.region, level, completed, active, self.npc)
    }
}

fn one<'a>(fields: &[(&str, &'a [Token])], key: &str) -> Result<&'a [Token]> {
    let mut rows = fields.iter().filter(|(tag, _)| *tag == key);
    let row = rows
        .next()
        .with_context(|| format!("遗忘之地缺少 {key}"))?
        .1;
    ensure!(rows.next().is_none(), "遗忘之地重复声明 {key}");
    Ok(row)
}

fn scalar(fields: &[(&str, &[Token])], key: &str) -> Result<i32> {
    let [token] = one(fields, key)? else {
        bail!("遗忘之地需要单值 {key}");
    };
    ensure!(token.kind == 0, "遗忘之地需要整数 {key}");
    Ok(token.value)
}

fn daily_limit(tokens: &[Token], id: u32) -> Result<u8> {
    let fields = sections(tokens).collect::<Vec<_>>();
    ensure!(
        !fields
            .iter()
            .any(|(key, row)| *key == "[sub incount on clear dungeon]"
                && row.iter().any(|value| positive(value) == Some(id))),
        "遗忘之地需要入场扣次规则"
    );
    let mut rows = one(&fields, "[dungeon incount info]")?;
    ensure!(
        rows.iter().all(|token| token.kind == 0),
        "副本入场次数表含非数字"
    );
    let mut found = None;
    while !rows.is_empty() {
        let [reset, count, tail @ ..] = rows else {
            bail!("副本入场次数表截断");
        };
        let n = usize::try_from(positive(count).context("副本次数分组数量无效")?)?;
        let (dungeons, rest) = tail.split_at_checked(n).context("缺少副本次数分组")?;
        let [daily, shared, end, tail @ ..] = rest else {
            bail!("副本入场次数表缺少扣次规则");
        };
        rows = tail;
        if dungeons.iter().any(|item| positive(item) == Some(id)) {
            ensure!(
                reset.value == 0
                    && n == 1
                    && shared.value == 0
                    && end.value == -1
                    && found.is_none(),
                "遗忘之地需要唯一的角色每日入场规则"
            );
            found = Some(u8::try_from(positive(daily).context("入场次数无效")?)?);
        }
    }
    found.context("遗忘之地缺少每日入场次数")
}

impl DungeonLoader<'_> {
    pub fn lost_land_entrance(&mut self) -> Result<Entrance> {
        let source = PvfDungeon {
            id: DUNGEON,
            town: 40,
            area: 0,
            maze: 0,
            selection: 0,
            drops: Default::default(),
            clear_experience: None,
        };
        let rules = Rules::load(self.archive, &source, &mut self.worlds)?;
        let worlds = self.archive.shared_list("list/worldmap.lst")?;
        let world = worlds
            .get(&i32::try_from(rules.gate)?)
            .context("遗忘之地门未登记")?;
        let wdm = self
            .archive
            .read_tokens(&resource_path("worldmap", world))?;
        ensure!(
            rules.gate == 101
                && matches!(one(&sections(&wdm).collect::<Vec<_>>(), "[dungeon]")?,
            [id, end] if positive(id) == Some(DUNGEON) && end.kind == 0 && end.value == -1),
            "遗忘之地需要独立选图表"
        );

        let npcs = self.archive.shared_list("list/npc.lst")?;
        let actor = npcs.get(&(NPC as i32)).context("遗忘之地入口角色未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("npc", actor))?;
        ensure!(
            one(&sections(&tokens).collect::<Vec<_>>(), "[role]")?
                .chunks_exact(2)
                .any(|row| word(&row[0]) == Some("[golden commerce]")
                    && row[1].kind == 0
                    && row[1].value == 0),
            "当前角色不提供遗忘之地入口"
        );

        let dungeons = self.archive.shared_list("list/dungeon.lst")?;
        let path = dungeons.get(&(DUNGEON as i32)).context("遗忘之地未登记")?;
        let tokens = self.archive.read_tokens(&resource_path("dungeon", path))?;
        let fields = sections(&tokens).collect::<Vec<_>>();
        ensure!(
            matches!(one(&fields, "[dungeon type]")?, [kind] if word(kind) == Some("lost land"))
                && scalar(&fields, "[limit party count]")? == 1
                && scalar(&fields, "[difficulty]")? == 0
                && FatigueRule::read(&fields, 0) == FatigueRule::Exempt
                && !fields.iter().any(|(tag, row)| matches!(
                    *tag,
                    "[required item]"
                        | "[quest connection]"
                        | "[enter limit anti evil]"
                        | "[linked dungeon]"
                ) && !row.is_empty()),
            "遗忘之地原生入口资格不符"
        );
        let mut mazes = fields.split(|(tag, _)| *tag == "[maze info]");
        let header = mazes.next().unwrap();
        ensure!(
            mazes.next().is_some() && mazes.next().is_none(),
            "遗忘之地需要独立迷宫"
        );
        let minimum_level = u8::try_from(scalar(header, "[minimum required level]")?)?;
        ensure!(minimum_level > 0, "遗忘之地缺少最低等级");
        let counts = self
            .archive
            .read_tokens("etc/dungeonetc/dungeonincountinfo.etc")?;
        Ok(Entrance {
            region: (source.town, source.area),
            dungeon: DUNGEON,
            npc: NPC,
            daily_limit: daily_limit(&counts, DUNGEON)?,
            minimum_level: minimum_level.max(rules.minimum_level),
            rules,
        })
    }
}

#[test]
fn lost_land_daily_limit_rejects_shared_clear_and_conflicting_rows() -> Result<()> {
    let number = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let tag = |name: &str| Token {
        kind: 3,
        value: 0,
        text: Some(name.into()),
    };
    let mut tokens = vec![tag("[dungeon incount info]")];
    tokens.extend([0, 2, 7, 8, 2, 0, -1, 0, 1, 9, 3, 0, -1].map(number));
    assert_eq!(daily_limit(&tokens, 9)?, 3);
    assert!(daily_limit(&tokens, 7).is_err());
    assert!(daily_limit(&tokens, 10).is_err());
    let mut duplicate = tokens.clone();
    duplicate.extend([0, 1, 9, 3, 0, -1].map(number));
    assert!(daily_limit(&duplicate, 9).is_err());
    let mut on_clear = tokens.clone();
    on_clear.extend([tag("[sub incount on clear dungeon]"), number(9)]);
    assert!(daily_limit(&on_clear, 9).is_err());
    tokens.pop();
    assert!(daily_limit(&tokens, 9).is_err());
    Ok(())
}
