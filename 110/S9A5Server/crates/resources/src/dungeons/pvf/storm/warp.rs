//! 周常机关由 DGN 定向传送、MAP 实际摆放和被动对象 ACT 共同决定。
use super::*;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Landing {
    pub action: usize,
    pub frame: [u32; 2],
    pub following: Option<u32>,
    pub position: [i32; 3],
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Warp {
    pub from: [u8; 2],
    pub to: [u8; 2],
    pub gate: u32,
    pub position: [i32; 3],
    pub checker: u32,
    pub monsters: BTreeSet<u32>,
    /// 初始动作启用时允许的最大距离。
    pub distance: u32,
    /// 后续动作启用时的距离上限，角色另须已有落点声明的跟随对象。
    pub following_distance: Option<u32>,
    pub landings: Vec<Landing>,
}

fn position(row: &[Token]) -> Result<[i32; 3]> {
    let [x, y, z] = row else {
        bail!("风暴机关坐标缺失")
    };
    ensure!(row.iter().all(|v| v.kind == 0), "风暴机关坐标不是整数");
    Ok([x.value, y.value, z.value])
}

fn behavior(rows: Fields<'_>, owner: &str, index: usize) -> bool {
    matches!(values(rows, "[DO BEHAVIOR]"), Ok([who, n]) if word(who) == Some(owner)
        && n.kind == 0 && usize::try_from(n.value) == Ok(index))
}

fn read_landings(
    fields: Fields<'_>,
    action: usize,
    to: [u8; 2],
    out: &mut Vec<Landing>,
) -> Result<()> {
    let mut next = 0;
    for rows in fields.split(|(k, _)| *k == "[TRIGGER]") {
        let index = next;
        next += rows.iter().filter(|(k, _)| *k == "[BEHAVIOR]").count();
        if !rows.iter().any(|(k, _)| *k == "[MOVE MAP]") {
            continue;
        }
        let [
            ("[FRAME]", [start, end]),
            ("[WHICH PLAYER]", []),
            ("[CHECKUP]", []),
            ("[IS OBJECT TYPE]", [character]),
            ("[/IS OBJECT TYPE]", []),
            extra @ ..,
            ("[/CHECKUP]", []),
            ("[DO BEHAVIOR]", _),
            ("[/TRIGGER]", []),
            ("[BEHAVIOR]", []),
            ("[MOVE MAP]", []),
            ("[POS]", [x, y, xyz @ ..]),
            ("[IS IGNORE STATE CHECK]", []),
            ("[/MOVE MAP]", []),
            ("[/BEHAVIOR]", []),
        ] = rows
        else {
            bail!("风暴传送动作格式不符")
        };
        ensure!(
            word(character) == Some("CHARACTER ONLY")
                && behavior(rows, "CHECKUP OBJECT", index)
                && start.kind == 0
                && end.kind == 0
                && start.value <= end.value
                && coordinates(x, y) == Some(to),
            "风暴机关触发条件或迷宫传送终点不符"
        );
        let following = match extra {
            [] => None,
            [("[HAVE FOLLOWING OBJECT]", [kind, id])] if word(kind) == Some("PASSIVE") => {
                Some(positive(id).context("风暴传送跟随对象无效")?)
            }
            _ => bail!("风暴传送附加条件不符"),
        };
        out.push(Landing {
            action,
            frame: [u32::try_from(start.value)?, u32::try_from(end.value)?],
            following,
            position: position(xyz)?,
        });
    }
    Ok(())
}

// 先等清怪检测器消失，再开启玩家距离检测。这里只保留判定依据，不模拟玩家靠近。
fn gate_conditions(tokens: &[Token]) -> Result<(u32, u32, usize)> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut triggers = fields.split(|(k, _)| *k == "[TRIGGER]").skip(1);
    let wait = triggers.next().context("风暴机关缺少监视器")?;
    let near = triggers.next().context("风暴机关缺少距离条件")?;
    ensure!(
        behavior(wait, "ME", 0)
            && behavior(near, "ME", 1)
            && values(wait, "[WHICH PASSIVE]")?.is_empty()
            && values(wait, "[CHECKED NO]")?.is_empty()
            && number(wait, "[<]")? == 1
            && matches!(values(wait, "[SET TRIGGER ENABLE]")?, [n, on] if positive(n) == Some(1) && word(on) == Some("ON"))
            && matches!(values(near, "[ENABLE]")?, [off] if word(off) == Some("OFF"))
            && values(near, "[WHICH PLAYER]")?.is_empty()
            && matches!(values(near, "[IS OBJECT TYPE]")?, [kind] if word(kind) == Some("CHARACTER ONLY"))
            && values(near, "[DISTANCE]")?.is_empty()
            && values(near, "[CHECKED NO]")?.is_empty()
            && number(near, "[==]")? == 0,
        "风暴机关触发条件不符"
    );
    Ok((
        number(wait, "[IS INDEX]")?,
        number(near, "[>]")?,
        usize::try_from(number(near, "[SET CUSTOM ACTION]")?)?,
    ))
}

// 按行为序号寻找真正启用下一动作的触发器。同一脚本还有跳跃、创建跟随物等独立距离条件。
fn transition(actions: &[Vec<Token>], index: usize) -> Result<(usize, Option<u32>)> {
    let fields = sections(actions.get(index).context("风暴机关动作越界")?).collect::<Vec<_>>();
    let next = usize::try_from(number(&fields, "[SET CUSTOM ACTION]")?)?;
    let target = fields
        .split(|(k, _)| *k == "[BEHAVIOR]")
        .skip(1)
        .position(|block| matches!(block.first(), Some(("[SET CUSTOM ACTION]", _))))
        .context("风暴机关动作缺少对应行为")?;
    let mut triggers = fields
        .split(|(k, _)| *k == "[TRIGGER]")
        .skip(1)
        .filter(|rows| behavior(rows, "ME", target));
    let rows = triggers.next().context("风暴机关动作切换条件缺失")?;
    ensure!(
        triggers.next().is_none()
            && values(rows, "[WHICH PLAYER]")?.is_empty()
            && matches!(values(rows, "[IS OBJECT TYPE]")?, [kind] if word(kind) == Some("CHARACTER ONLY"))
            && values(rows, "[DISTANCE]")?.is_empty(),
        "风暴机关动作切换条件不符"
    );
    if rows.iter().any(|(k, _)| *k == "[CHECKED NO]") {
        ensure!(
            values(rows, "[CHECKED NO]")?.is_empty() && number(rows, "[<]")? == 1,
            "风暴机关距离计数条件不符"
        );
        Ok((next, Some(number(rows, "[>]")?)))
    } else {
        ensure!(number(rows, "[>=]")? == 0, "风暴机关返回动作另有距离限制");
        Ok((next, None))
    }
}

fn following_distance(
    actions: &[Vec<Token>],
    initial: usize,
    landings: &[Landing],
) -> Result<Option<u32>> {
    ensure!(
        landings
            .iter()
            .any(|l| l.action == initial && l.following.is_none()),
        "风暴机关初始传送动作不符"
    );
    if landings.len() == 1 {
        return Ok(None);
    }
    let (wait, None) = transition(actions, initial)? else {
        bail!("风暴机关初始动作回转不符")
    };
    let (follow, Some(limit)) = transition(actions, wait)? else {
        bail!("风暴机关缺少跟随距离")
    };
    ensure!(
        landings.len() == 2
            && follow != initial
            && landings
                .iter()
                .any(|l| l.action == follow && l.following.is_some())
            && transition(actions, follow)? == (wait, None),
        "风暴机关跟随动作或返回动作不符"
    );
    Ok(Some(limit))
}

fn clear_targets(tokens: &[Token]) -> Result<BTreeSet<u32>> {
    let fields = sections(tokens).collect::<Vec<_>>();
    let mut blocks = fields
        .split(|(k, _)| *k == "[TRIGGER]")
        .skip(1)
        .enumerate()
        .filter(|(_, rows)| rows.iter().any(|(k, _)| *k == "[DESTROY]"));
    let (index, trigger) = blocks.next().context("风暴检测器缺少销毁条件")?;
    ensure!(
        blocks.next().is_none()
            && behavior(trigger, "ME", index)
            && matches!(values(trigger, "[ENABLE]")?, [on] if word(on) == Some("ON"))
            && values(trigger, "[WHICH MONSTER]")?.is_empty()
            && values(trigger, "[CHECKED NO]")?.is_empty()
            && number(trigger, "[<]")? == 1,
        "风暴检测器未要求目标清零"
    );
    values(trigger, "[IS INDEX]")?
        .iter()
        .map(positive)
        .collect::<Option<_>>()
        .context("风暴检测器目标无效")
}

pub(super) fn load(archive: &mut Archive, dungeon: &SoloDungeon) -> Result<Vec<Warp>> {
    let mut warps = Vec::new();
    for room in dungeon.rooms.iter().filter(|r| !r.warps.is_empty()) {
        let [to] = room.warps.as_slice() else {
            bail!("风暴传送源房目的不唯一")
        };
        let maps = archive.shared_list("list/map.lst")?;
        let path = maps
            .get(&i32::try_from(room.map)?)
            .context("风暴机关地图未登记")?;
        let map = archive.read_tokens(&crate::towns::map_path(path))?;
        let mut placed = BTreeMap::<u32, Vec<[i32; 3]>>::new();
        for (_, row) in sections(&map).filter(|(k, _)| *k == "[passive object]") {
            let (objects, tail) = row.as_chunks::<4>();
            ensure!(tail.is_empty(), "风暴机关摆放行不完整");
            for object in objects {
                let id = positive(&object[0]).context("风暴机关编号无效")?;
                placed.entry(id).or_default().push(position(&object[1..])?);
            }
        }
        let catalog = archive.shared_list("list/passiveobject.lst")?;
        let path = |id: u32| -> Result<String> {
            Ok(resource_path(
                "passiveobject",
                catalog.get(&i32::try_from(id)?).context("风暴机关未登记")?,
            ))
        };
        let mut found = None;
        for (&gate, positions) in &placed {
            let object_path = path(gate)?;
            let object = archive.read_tokens(&object_path)?;
            let fields = sections(&object).collect::<Vec<_>>();
            let main = archive.read_tokens(&cinematic::action_path(&object_path, &object)?)?;
            ensure!(
                !sections(&main).any(|(k, _)| k == "[MOVE MAP]"),
                "风暴基础动作含额外传送"
            );
            if !fields.iter().any(|(k, _)| *k == "[etc action]") {
                continue;
            }
            let dir = object_path.rsplit_once('/').context("风暴机关缺少目录")?.0;
            let mut landings = Vec::new();
            let mut actions = Vec::new();
            for (action, name) in values(&fields, "[etc action]")?.iter().enumerate() {
                let file = word(name)
                    .context("风暴机关动作路径无效")?
                    .replace('\\', "/");
                let tokens = archive.read_tokens(&format!("{dir}/{file}"))?;
                read_landings(
                    &sections(&tokens).collect::<Vec<_>>(),
                    action,
                    *to,
                    &mut landings,
                )?;
                actions.push(tokens);
            }
            if landings.is_empty() {
                continue;
            }
            let (checker, distance, initial) = gate_conditions(&main)?;
            ensure!(
                found.is_none()
                    && positions.len() == 1
                    && placed.get(&checker).is_some_and(|rows| rows.len() == 1),
                "风暴机关或检测器不唯一"
            );
            let checker_path = path(checker)?;
            let detector = archive.read_tokens(&checker_path)?;
            let basic = archive.read_tokens(&cinematic::action_path(&checker_path, &detector)?)?;
            let monsters = clear_targets(&basic)?;
            ensure!(
                !monsters.is_empty() && monsters == room.enemies().map(|m| m.template).collect(),
                "风暴检测器与源房战斗目标不符"
            );
            found = Some(Warp {
                from: room.cell,
                to: *to,
                gate,
                position: positions[0],
                checker,
                monsters,
                distance,
                following_distance: following_distance(&actions, initial, &landings)?,
                landings,
            });
        }
        warps.push(found.context("风暴源房缺少对应传送机关")?);
    }
    Ok(warps)
}

#[test]
fn storm_warp_rejects_a_divergent_action_or_invalid_behavior() -> Result<()> {
    let n = |value| Token {
        kind: 0,
        value,
        text: None,
    };
    let s = |value: &str| Token {
        kind: 6,
        value: 0,
        text: Some(value.into()),
    };
    let position = [n(2), n(3), n(27), n(-15), n(40)];
    let mut rows: [(&str, &[Token]); 15] = [
        ("[TRIGGER]", &[]),
        ("[FRAME]", &[n(7), n(9)]),
        ("[WHICH PLAYER]", &[]),
        ("[CHECKUP]", &[]),
        ("[IS OBJECT TYPE]", &[s("CHARACTER ONLY")]),
        ("[/IS OBJECT TYPE]", &[]),
        ("[/CHECKUP]", &[]),
        ("[DO BEHAVIOR]", &[s("CHECKUP OBJECT"), n(0)]),
        ("[/TRIGGER]", &[]),
        ("[BEHAVIOR]", &[]),
        ("[MOVE MAP]", &[]),
        ("[POS]", &position),
        ("[IS IGNORE STATE CHECK]", &[]),
        ("[/MOVE MAP]", &[]),
        ("[/BEHAVIOR]", &[]),
    ];
    let mut out = Vec::new();
    read_landings(&rows, 5, [2, 3], &mut out)?;
    assert_eq!(
        out[0],
        Landing {
            action: 5,
            frame: [7, 9],
            following: None,
            position: [27, -15, 40]
        }
    );
    assert!(read_landings(&rows, 6, [2, 4], &mut out).is_err());
    rows[11].1 = &position[..4];
    assert!(read_landings(&rows, 6, [2, 3], &mut out).is_err());
    rows[11].1 = &position;
    let wrong = [s("CHECKUP OBJECT"), n(1)];
    rows[7].1 = &wrong;
    assert!(read_landings(&rows, 6, [2, 3], &mut out).is_err());
    assert_eq!(out.len(), 1);
    Ok(())
}
