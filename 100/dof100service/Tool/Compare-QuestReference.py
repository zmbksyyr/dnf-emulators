"""只读比较本机 PVF 和三个 FreshRoot 任务快照；只写指定的 TSV 及同名 Markdown。"""

import argparse
import csv
import hashlib
import json
import os
import re
import subprocess
from collections import Counter, defaultdict
from itertools import groupby
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
REPOS = ("DNF100CN-Perfect", "poemtry-of-elves", "poetry-of-elves-pvp-fix")
# 同时出现的多组前置按 OR 保留；不能仿旧目录只读首组。
FIELDS = {
    "grade": "类别", "level": "等级", "type": "目标类型", "sub type": "子类",
    "int data": "目标参数", "condition data": "条件参数", "dungeon info": "副本",
    "npc index": "接取NPC", "complete npc index": "交付NPC",
    "pre required quest": "前置", "pre required quest answer": "问答前置",
    "relation quest": "后继", "next relation quest": "关联组", "main quest": "父任务",
    "collision quest": "互斥", "job": "职业", "grow type": "转职", "grow number": "觉醒",
    "job change quest": "转职链", "target character": "角色限制", "non target character": "排除角色",
    "depend give item": "接取物品", "reward type": "奖励类型", "reward int data": "奖励参数",
    "reward selection int data": "自选奖励",
}
TAG = re.compile(r"(?m)^[ \t]*\[([^\]\r\n]+)\][ \t\r]*$")


# 从测试构建读取业务目录（包括专用准备逻辑），不启动 Host，不配置预热缓存或数据库。
# 从内存加载程序集，避免在检查过程中锁定测试输出。
PVF_READER = r"""
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
foreach ($part in 'Game','Protocol','Infrastructure') {
    $path = Join-Path $env:QUEST_BIN "Serve100.$part.dll"
    $stream = [IO.MemoryStream]::new([IO.File]::ReadAllBytes($path))
    try { [void][Runtime.Loader.AssemblyLoadContext]::Default.LoadFromStream($stream) }
    finally { $stream.Dispose() }
}
$pvf = [Serve100.Infrastructure.Resources.PvfResourceProvider]::new(
    (Join-Path $env:QUEST_DATA 'Script.pvf'),(Join-Path $env:QUEST_DATA 'Client100Profile.json'),$null,$null,$false)
try {
    # 与 Server/config/local.example.json 的资源解析模式一致，只影响本次离线子进程。
    [Serve100.Game.ResourcePins]::Strict = $false
    $catalog = [Serve100.Infrastructure.Resources.LocalQuestCatalog]::new($pvf,1)
    $count = $catalog.Prepare()
    $index = $pvf.ReadIndex('quest',1048576).Entries
    if ($count -ne $index.Count) { throw "Quest index: $($index.Count), prepared: $count" }
    foreach ($entry in $index.GetEnumerator()) {
        $q = $catalog.Get($entry.Key)
        $text = $pvf.ReadText($entry.Value,1048576)
        [Console]::WriteLine((ConvertTo-Json -Compress -InputObject @(
            $entry.Key, $text, $q.Kind.ToString(), $q.UnsupportedReason)))
    }
}
finally { $pvf.Dispose() }
"""


def read_local(binary, data):
    result = subprocess.run(["pwsh", "-NoProfile", "-NonInteractive", "-Command", PVF_READER],
                            env={**os.environ, "QUEST_BIN": str(binary), "QUEST_DATA": str(data)},
                            check=True, stdout=subprocess.PIPE, encoding="utf-8-sig")
    local, state = {}, {}
    for line in result.stdout.split("\n"):
        if not line.strip():
            continue
        key, text, kind, issue = json.loads(line)
        local[key] = parse(text)
        state[key] = (kind, issue)
    return local, state


def parse(text):
    # 保留每次出现的标签，不将第二个 [npc index] 等覆盖首个。
    sections = defaultdict(list)
    tags = list(TAG.finditer(text))
    for index, match in enumerate(tags):
        field = match[1].lower()
        if field not in FIELDS and field != "name":
            continue
        end = tags[index + 1].start() if index + 1 < len(tags) else len(text)
        raw = text[match.end():end]
        if field == "condition data":
            # 参考快照省略了计数器的本地化文本，比较数字索引而非格式文案。
            raw = re.sub(r"`[^`]*`", "", raw)
        value = " ".join(raw.split())
        if value:
            if field != "name":
                value = re.sub(r"`\[([^\]]+)\]`", r"\1", value)
            sections[field].append(value.strip("`"))
    return dict(sections)


def read_json(file):
    return json.loads(file.read_text(encoding="utf-8-sig"))


def read_references(folder):
    catalogs, inputs = [], {}
    for repo in REPOS:
        path, = (folder / repo).glob("**/src/FreshRoot/quest-catalog.json")
        rows = read_json(path)
        catalog = {row["Id"]: row for row in rows}
        if len(rows) != len(catalog):
            raise ValueError(f"{repo}: 目录有重复 ID")
        catalogs.append(catalog)
        inputs[repo + "/quest-catalog.json"] = path
    base = inputs[REPOS[0] + "/quest-catalog.json"].parent
    inputs[REPOS[0] + "/past-quest-texts.json"] = base / "past-quest-texts.json"
    scripts = {int(i): parse(text) for i, text in read_json(base / "past-quest-texts.json").items()}
    if any(rows.keys() != scripts.keys() for rows in catalogs):
        raise ValueError("参考目录和原文 ID 集不再相同，请先核对各版本覆盖范围")
    inputs[REPOS[0] + "/quest-names.json"] = base / "quest-names.json"
    names = read_json(base / "quest-names.json")
    return scripts, catalogs, names, inputs


def ids(row, field):
    return [int(value) for block in row.get(field, []) for value in block.split()]


def link_notes(table):
    # relation 不是强制前置；另标非互认，不凭此推断漏实现。
    notes = {}
    for key, row in table.items():
        issues = []
        for field, label in (("pre required quest", "前置"), ("relation quest", "后继"), ("main quest", "父任务")):
            for target in ids(row, field):
                other = table.get(target)
                if other is None:
                    issues.append(f"缺{label}#{target}")
                elif field == "relation quest" and key not in ids(other, "pre required quest") + ids(other, "main quest"):
                    issues.append(f"后继未列本项为前置或父任务#{target}")
        notes[key] = "；".join(issues)
    return notes


def catalog_diff(rows):
    # 两个 GitLab 目录的扩展列和 Perfect 不等价；只比较共同列。
    shared = sorted(set.intersection(*(set(row) for row in rows)) - {"Id"})
    return "；".join(f"{k}=" + " / ".join(json.dumps(r[k], separators=(",", ":")) for r in rows)
                    for k in shared if any(r[k] != rows[0][k] for r in rows[1:]))


def field_values(field, a, b, changed):
    if field in ("reward int data", "reward selection int data"):
        # 职业奖励长达数千个字段。按模板、职业、转职、数量对齐，保留重复行差异。
        def items(value):
            return re.findall(r"\d+ job -?\d+ -?\d+ \d+|\S+", value)

        if changed:
            left, right = Counter(items(a)), Counter(items(b))
            if left == right:
                return "仅顺序不同"
            a = "; ".join((left - right).elements())
            b = "; ".join((right - left).elements())
            return f"差量：{a or '∅'} → {b or '∅'}"
        if len(a or b) > 200:
            return f"长表（{len((a or b).split())} 字段）"
    return f"{a or '∅'} → {b or '∅'}" if changed else a or b


def story_link(key, table):
    # 仅列结构候选，不假定存在特定的关卡入口、结算或后继接取逻辑。
    row = table[key]
    targets = ids(row, "relation quest")
    if len(targets) != 1 or row.get("complete npc index") != ["-1"]:
        return ""
    other = table.get(targets[0], {})
    if (row.get("grade") in (["epic"], ["episode"]) and row["grade"] == other.get("grade")
            and row.get("type") == other.get("type") == ["clear map"]
            and row.get("dungeon info") and row["dungeon info"] == other.get("dungeon info")
            and other.get("pre required quest") == [str(key)]):
        return targets[0]
    return ""


def render(local, states, reference, catalogs, names):
    local_links, ref_links = link_notes(local), link_notes(reference)
    counts, differences, rejected = Counter(), Counter(), Counter()
    table = []
    for key in sorted(local.keys() | reference.keys()):
        left, right = local.get(key, {}), reference.get(key, {})
        changed = [k for k in FIELDS if left.get(k) != right.get(k)] if left and right else []
        differences.update(FIELDS[k] for k in changed)
        result = ("仅参考" if not left else "仅本地" if not right else "字段不同" if changed else "可比字段相同")
        counts[result] += 1
        kind, issue = states.get(key, ("", None))
        if issue:
            rejected[issue] += 1
        variants = catalog_diff([c[key] for c in catalogs]) if right else ""
        counts["参考目录不同"] += bool(variants)
        counts["本地依赖提示"] += bool(local_links.get(key))
        counts["参考依赖提示"] += bool(ref_links.get(key))
        successor = story_link(key, local) if left else ""
        counts["同图候选"] += bool(successor)
        unsupported = sorted({i for i in ids(left, "pre required quest") if i in states and states[i][1]})
        name = next(iter(left.get("name", [])), names.get(str(key), ""))
        row = {
            "ID": key, "任务名": "'" + name if name.startswith(("+", "-", "@", "=")) else name,
            "原文对照": result, "差异字段": "、".join(FIELDS[k] for k in changed),
            "本地依赖提示": local_links.get(key, ""), "参考依赖提示": ref_links.get(key, ""),
            "本地同图衔接候选": successor, "本地前置中普通目录拒绝项": " ".join(map(str, unsupported)),
            "普通目录类型": kind, "普通目录拒绝原因": issue or "",
        }
        # 仅不同的字段并列打印本地与参考值，避免整表成倍膨胀。
        for k, title in FIELDS.items():
            a = " | ".join(left.get(k, []))
            b = " | ".join(right.get(k, []))
            row[title] = field_values(k, a, b, k in changed)
        row["参考目录共同列差异"] = variants
        table.append(row)
    return table, counts, differences, rejected


def id_ranges(ids):
    ranges = []
    for _, group in groupby(enumerate(ids), key=lambda pair: pair[1] - pair[0]):
        values = [key for _, key in group]
        ranges.append(str(values[0]) if len(values) == 1 else f"{values[0]}–{values[-1]}")
    return "、".join(ranges) or "无"


def write_reports(out, table, counts, differences, rejected, inputs):
    with out.open("w", encoding="utf-8-sig", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=table[0], delimiter="\t", lineterminator="\n")
        writer.writeheader()
        writer.writerows(table)
    hashes = []
    for label, path in inputs.items():
        with path.open("rb") as stream:
            hashes.append(f"- `{label}`：`{hashlib.file_digest(stream, 'sha256').hexdigest()}`")
    common = counts["可比字段相同"] + counts["字段不同"]
    story_rejected = [str(r["ID"]) for r in table if r["普通目录拒绝原因"] and r["类别"] in ("epic", "episode")]
    groups = defaultdict(list)
    for row in table:
        if row["原文对照"] != "可比字段相同":
            groups[row["差异字段"] or row["原文对照"]].append(row["ID"])
    group_rows = [f"| {title} | {len(keys)} | {id_ranges(keys)} |" for title, keys in groups.items()]
    summary = f"""# 任务原文逐 ID 对照

[逐项清单]({out.name}) 共 {len(table)} 行。本机 PVF {common + counts['仅本地']} 项，三个参考库各 {common + counts['仅参考']} 项。
同号 {common} 项中，{counts['可比字段相同']} 项可比字段相同、{counts['字段不同']} 项不同；仅本地 {counts['仅本地']}，仅参考 {counts['仅参考']}。

## 按差异组合定位（每项只列一次）

| 差异 | 数量 | 任务 ID |
| --- | ---: | --- |
{chr(10).join(group_rows)}

## 读表方式

- 对照本地 `list/quest.lst` 对应的 .qst 与 DNF100CN-Perfect 的 `past-quest-texts.json`，不对比文案、演出、实际发奖或战斗行为。任务名优先本地，缺名用 Perfect 的 `quest-names.json`。
- 同号行中，`本地 → 参考` 表示不同，∅ 表示无值。重复标签用 `|` 分隔；前置组间为或、组内为且。等级保留 PVF 上限原值。条件参数去掉本地化文案，奖励长表只列字段数或差量（`模板 job 职业 转职 数量` 为一组，其余按词比较）。差异是核查线索，不是自动修复项。
- 分字段差异（每项可重复计入）：{'，'.join(f'{k} {v}' for k, v in differences.most_common()) or '无'}。
- 依赖提示只查各自原文中不存在的前置、父任务、后继及后继未反向声明当前任务的情形。本地 {counts['本地依赖提示']} 行、参考 {counts['参考依赖提示']} 行。关联提示不是强制依赖；活动下线、可选分支或外部目录也可能造成缺号。
- 同图衔接候选 {counts['同图候选']} 项：当前任务无交付 NPC、单一后继，后继唯一前置指回当前，双方同属 epic 或 episode 且都是相同副本的 clear map。未代替具体角色验证职业限制或副本入口。
- 普通目录来自本机测试构建的 `LocalQuestCatalog.Prepare()`（与本地示例配置相同，`StrictContentPins=false`）。拒绝 {sum(rejected.values())} 项，其中 epic、episode 合计 {len(story_rejected)} 项：{', '.join(story_rejected) or '无'}。前置列列出被普通目录拒绝的直接前置，可能有其他可选分支。未检查专项处理器，解析成功亦不代表全流程可玩。
- 最后一列单独比较三份 `quest-catalog.json` 的共同列，依次为 {' / '.join(REPOS)}；{counts['参考目录不同']} 行有差异。扩展列、运行时覆盖、附加任务与主表分开，不把快照当运行时结论。

## 复现

使用 Python 3.11+、PowerShell 7.6+ 和已有的 .NET 10 Release 测试构建。在仓库根目录运行：

```powershell
python Tool/Compare-QuestReference.py --reference-root "三个参考仓库共同的父目录"
```

可用 `--bin` 指定已编译的测试目录。脚本不连接游戏或数据库，只生成这两份报告。

### 输入 SHA-256

{chr(10).join(hashes)}
"""
    out.with_suffix(".md").write_text(summary, encoding="utf-8", newline="\n")
    print(json.dumps({"rows": len(table), **counts, "字段差异": differences, "普通目录拒绝": sum(rejected.values())}, ensure_ascii=False))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reference-root", type=Path, required=True)
    parser.add_argument("--bin", type=Path, default=ROOT / "Server/artifacts/bin/Serve100.Tests/release")
    parser.add_argument("--out", type=Path, default=ROOT / "Docs/Modules/QuestReferenceDiff.tsv")
    args = parser.parse_args()
    data = ROOT / "Server/Data/Pvf"
    reference, catalogs, names, inputs = read_references(args.reference_root)
    local, states = read_local(args.bin.resolve(), data)
    report = render(local, states, reference, catalogs, names)
    write_reports(args.out, *report, {"Script.pvf": data / "Script.pvf", **inputs})


if __name__ == "__main__":
    main()
