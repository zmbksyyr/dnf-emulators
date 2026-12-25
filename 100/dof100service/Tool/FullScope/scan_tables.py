"""按 PlayersSchema.sql 建表顺序汇总持久化线索。

用法：py scan_tables.py S9A1目录 表清单.tsv
只读 SQL 源文件与生产/测试 C# 源码。用内存 SQLite 解析建表语句，不打开存档。
系统编码按业务手工归类，共用表列出主要使用方。表名文本命中不证明执行、
效果或测试通过。动态拼表、跨行 SQL、其他表、内存及独立文件存储需另查。
按文件分层。同步与迁移包括运行时原生存档读写，不能据此排除玩法已接入。
查询或写入限同一行可见的 SQL 动词，测试包含准备数据的语句。定位列每文件
每类仅保留首处。表名 account 和 character 额外要求大写 SQL 动词，排除英文文案。
"""
import argparse
import csv
import re
import sqlite3
from collections import defaultdict
from pathlib import Path


# 参见 49-系统工作清单.tsv。表名在此省略 native_ 前缀。
GROUPS = {
    "G01,G02": "account",
    "A01,G01": "character",
    "A01": "character_order",
    "A02,H06": "progress",
    "A11,C16": "position previous_town",
    "A03,A04": "advancement",
    "A05,A02": "skills",
    "B02,B03,B04,B05": "quests",
    "B02,B04": "account_quest",
    "B05": "story_book",
    "G04,G03": "play_policy",
    "C03": "inventory item item_protection item_daily",
    "C01": "storage",
    "D02,D03,D06,D07,D09,D14,D15": "item_growth",
    "C07,D08": "item_origin",
    "C02": "account_vault account_vault_item account_common_item crystal_warehouse soul_warehouse",
    "C04": "mail channel3_mail",
    "C06": "cash_wallet cash_points cash_credit",
    "D13,C06": "cash_avatar_period",
    "D11": "cash_skin_owned skin_dynamic_template skin_weapon_owned skin_weapon_card",
    "D17,D11": "skin_pet_instance",
    "C09,C10": "premium premium_rental_day black_diamond",
    "A10,C09": "black_diamond_fatigue",
    "C05": "market_listing auction_favorite",
    "C18": "adventure_account adventure_high",
    "C18,H06": "adventure_growth_capsule",
    "C19": "adventure_challenge",
    "D16": "creature creature_clear",
    "D18": "talisman_instance",
    "E13": "weiyang_compass weiyang_instance",
    "E13,C04": "weiyang_mail_instance",
    "A12": "npc_favor",
    "B12,B13": "dungeon_run dungeon_clear",
    "A10": "dungeon_fatigue fatigue_recovery",
    "B09,B10": "dungeon_daily_reward_v2 dungeon_special_claim dungeon_special_entry "
               "dungeon_special_binding dungeon_disaster_entry dungeon_legacy_count week_dungeon_entry",
    "E15": "dungeon_ruby_week",
    "E18,C04": "dungeon_spirit_mail",
    "E18": "dungeon_spirit_reward",
    "B04": "quest_item_passive_claim",
    "E21": "night_revelation_entry night_revelation_reward",
    "E17": "valley_entry valley_progress valley_reward",
    "E08,E03,E04,E06": "raid2_run raid2_phase_reward wiring_raid_clear",
    "E07,E08": "raid3_run raid3_phase_reward",
    "E12": "black1_run black1_entry black1_reward",
    "E09": "oculus_run oculus_entry oculus_reward",
    "E10": "exile_run exile_entry exile_reward",
    "E11": "evildomwar_run evildomwar_entry",
    "G02": "account_receipt character_receipt",
    "G02,F01,F06,C18,H02,C10": "account_doc",
    "G02,A05,D08,C19": "character_doc",
    "F01": "event_center_config",
    "C11": "pcroom_rental_day",
    "D10": "epic_piece",
}
BY_NAME = {name: code for code, names in GROUPS.items() for name in names.split()}


def system_code(table):
    if table == "native_guild" or table.startswith("native_guild_"):
        return "C13"
    if table.startswith("native_wedding_"):
        return "X01"
    return BY_NAME[table.removeprefix("native_")]


def schema_tables(sql):
    """逐句只执行 CREATE TABLE，使用 SQLite 本身获取复合主键顺序及列信息。"""
    db = sqlite3.connect(":memory:")
    rows = {}
    try:
        for m in re.finditer(r"(?ms)^CREATE TABLE (\w+)\(.*?^\);", sql):
            table = m.group(1)
            db.execute(m.group())
            columns = db.execute("PRAGMA table_info(" + table + ")").fetchall()
            keys = [c[1] for c in sorted(columns, key=lambda c: c[5]) if c[5]]
            forms = ["结构列"]
            if any(c[1] == "state_json" for c in columns):
                forms.append("state_json")
            if any(c[1].endswith("_json") and c[1] != "state_json" for c in columns):
                forms.append("其他JSON列")
            if any(c[1] in ("payload", "document") for c in columns):
                forms.append("文本载荷")
            if any(c[2] == "BLOB" for c in columns):
                forms.append("BLOB")
            rows[table] = [sql.count("\n", 0, m.start()) + 1, len(columns),
                           "+".join(forms), ",".join(keys), ",".join(c[1] for c in columns)]
        if not rows or len(rows) != len(re.findall(r"(?im)^\s*CREATE\s+TABLE\b", sql)):
            raise ValueError("存在无法解析的建表语句，请核对 PlayersSchema.sql")
    finally:
        db.close()
    return rows


# 各列分别列出每个命中文件的第一处位置。同一个文件可同时有查询和修改。
LAYERS = ("业务查询", "业务写入", "业务其他", "同步与迁移", "GM", "归档与转移", "测试")


def layer(path):
    name = path.name
    if path.parts[1] == "tests":
        return "测试"
    if name.startswith(("GmRoleArchive", "GmRoleRestore", "SqliteStateStore.RoleTransfer")):
        return "归档与转移"
    if re.search(r"(^|\.)Gm", name):
        return "GM"
    if name.startswith(("NativeSave", "SqliteSchemaMigrations", "SqliteStateStore.Players",
                        "SqliteStateStore.NativeSave", "SqliteStateStore.NativeItems")):
        return "同步与迁移"
    return None


# 避免把 C# 变量 account/character 计为表引用，要求有 SQL 操作前缀。
TOKEN = re.compile(r"\b(?:native_\w+|account|character)\b", re.I)
OP = re.compile(r'\b(DELETE\s+FROM|INTO|UPDATE|JOIN|FROM|REFERENCES|ON)\s+'
                r'(?:(?:main|temp|players)\.)?["\[\x60]?$', re.I)


def collect(root, tables):
    hits = defaultdict(lambda: defaultdict(dict))
    for folder in ("src", "tests"):
        for path in sorted((root / "Server" / folder).rglob("*.cs")):
            rel = path.relative_to(root)
            if {"obj", "bin", "artifacts"} & set(rel.parts):
                continue
            text = path.read_text(encoding="utf-8-sig")
            if "native_" not in text.lower() and not re.search(
                    r"(?i)\b(?:from|into|join|update|references)\s+(?:account|character)\b", text):
                continue
            category = layer(rel)
            for number, line in enumerate(text.splitlines(), 1):
                line = line.partition("//")[0]
                for token in TOKEN.finditer(line):
                    table = token.group().lower()
                    if table not in tables:
                        continue
                    match = OP.search(line, 0, token.start())
                    op = match.group(1).upper() if match else ""
                    if table in ("account", "character") and (
                            op in ("", "ON") or match.group(1) != op):
                        continue
                    if op in ("JOIN", "FROM"):
                        kind = "业务查询"
                    elif op in ("UPDATE", "INTO") or op.startswith("DELETE"):
                        kind = "业务写入"
                    else:
                        kind = "业务其他"
                    hits[table][category or kind].setdefault(rel.as_posix(), number)
    return hits


def scope(refs):
    if refs["业务写入"]:
        return "有业务写入线索"
    if refs["业务查询"]:
        return "有业务查询线索"
    if refs["业务其他"]:
        return "有其他业务文件提及"
    if any(refs[k] for k in ("同步与迁移", "GM", "归档与转移")):
        return "仅管理、同步或迁移线索"
    return "未见生产代码表名线索"


def generate(root, output):
    sql = (root / "Server/src/Serve100.Infrastructure/Storage/PlayersSchema.sql").read_text(
        encoding="utf-8-sig")
    tables = schema_tables(sql)
    hits = collect(root, tables)
    trigger_lines = defaultdict(list)
    in_trigger = False
    for number, line in enumerate(sql.splitlines(), 1):
        if line.startswith("CREATE TRIGGER "):
            in_trigger = True
        if in_trigger:
            for name in set(TOKEN.findall(line)):
                trigger_lines[name].append(str(number))
            if line.strip().endswith("END;"):
                in_trigger = False
    with output.open("w", encoding="utf-8-sig", newline="") as stream:
        out = csv.writer(stream, delimiter="\t", lineterminator="\n")
        out.writerow(["表名", "系统编码", "Schema行号", "字段数", "存储形态", "主键", "字段清单",
                      "生产表名线索", "触发器涉及行号", *[k + "文件数" for k in LAYERS],
                      *[k + "定位" for k in LAYERS]])
        for table, schema in tables.items():
            refs = hits[table]
            out.writerow([table, system_code(table), *schema, scope(refs),
                          ",".join(trigger_lines[table]), *[len(refs[k]) for k in LAYERS],
                          *[" | ".join(f"{f}:{n}" for f, n in refs[k].items()) for k in LAYERS]])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="S9A1 根目录")
    parser.add_argument("output", type=Path, help="输出 TSV 路径")
    args = parser.parse_args()
    generate(args.root, args.output)
